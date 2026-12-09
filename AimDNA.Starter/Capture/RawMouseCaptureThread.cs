using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AimDNA.Starter;

/// <summary>
/// Dedicated Raw Input mouse reader: message-only window registered with RIDEV_INPUTSINK, batched reads via
/// GetRawInputBuffer, TIME_CRITICAL + MMCSS "Pro Audio", timeBeginPeriod(1). The read loop does no managed
/// allocation and no I/O; samples go to <see cref="MouseLogWriter.TryWrite"/> (SPSC ring).
/// RAWINPUT carries no timestamp, so the N reports of one read get QPCs spread backwards from the read time
/// with step 1/pollRate (never earlier than the previous read); the read delta and batch size are logged.
/// Windows 11 throttles background raw-mouse listeners to ~125 Hz (coalesced); with <c>tryUnthrottled</c> the
/// registration adds <see cref="RawInputInterop.RIDEV_BACKGROUND_UNTHROTTLED"/> and falls back to plain
/// RIDEV_INPUTSINK if the OS rejects it.
/// </summary>
internal sealed class RawMouseCaptureThread : IDisposable
{
    private const int BufferBytes = 64 * 1024;
    private const int MaxDevices = 16;
    private const int HeaderSize = 24; // RAWINPUTHEADER on x64
    private static readonly nint HwndMessage = new(-3);

    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly nint[] _waitHandles = new nint[1];
    private readonly nint[] _deviceHandles = new nint[MaxDevices];
    private readonly MouseSample[] _batch = new MouseSample[BufferBytes / (HeaderSize + 24)];
    private readonly long _nominalStepQpc;
    private Thread? _thread;
    private nint _buffer;
    private long _prevReadQpc;
    private uint _batchSeq;
    private int _prevAbsX = -1;
    private int _prevAbsY = -1;
    private long _rawReports;
    private long _batches;
    private readonly long[] _intervalHist = new long[MouseReportRateStats.BinCount];
    private readonly long _maxGapQpc = Stopwatch.Frequency * MouseReportRateStats.MaxGapMicros / 1_000_000;
    private long _prevMoveReadQpc;

    private volatile MouseLogWriter? _sink;
    private volatile bool _requireForeground = true;

    public RawMouseCaptureThread(int declaredPollingHz, bool tryUnthrottled = true)
    {
        DeclaredPollingHz = Math.Clamp(declaredPollingHz, 125, 8000);
        _nominalStepQpc = Math.Max(1, Stopwatch.Frequency / DeclaredPollingHz);
        UnthrottledRequested = tryUnthrottled;
    }

    public int DeclaredPollingHz { get; }

    public long NominalStepQpc => _nominalStepQpc;

    public bool MmcssEnabled { get; private set; }

    public bool UnthrottledRequested { get; }

    /// <summary>dwFlags actually accepted by RegisterRawInputDevices (0 until started).</summary>
    public uint RegistrationFlags { get; private set; }

    public bool Unthrottled => (RegistrationFlags & RawInputInterop.RIDEV_BACKGROUND_UNTHROTTLED) != 0;

    /// <summary>Win32 error when the unthrottled registration was rejected and plain INPUTSINK was used.</summary>
    public string? UnthrottledFallbackReason { get; private set; }

    /// <summary>Process opted out of EcoQoS / timer-resolution throttling (SetProcessInformation).</summary>
    public bool PowerThrottlingOptOut { get; private set; }

    public string CaptureMethod => Unthrottled
        ? $"RawInput/GetRawInputBuffer (RIDEV_INPUTSINK|0x8000 background-unthrottled, flags=0x{RegistrationFlags:X}, dedicated thread)"
        : $"RawInput/GetRawInputBuffer (RIDEV_INPUTSINK, flags=0x{RegistrationFlags:X}, dedicated thread; Win11 background throttle applies)";

    public string? StartError { get; private set; }

    /// <summary>
    /// Copy of the cumulative per-report interval histogram (<see cref="MouseReportRateStats"/> bins), counted for every
    /// movement report regardless of session/foreground filtering. Reads race benignly with the capture thread.
    /// </summary>
    public long[] ReportIntervalSnapshot()
    {
        var copy = new long[_intervalHist.Length];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = Volatile.Read(ref _intervalHist[i]);
        }

        return copy;
    }

    /// <summary>Raw mouse reports read since start (before session/foreground filtering).</summary>
    public long RawReportsSeen => Volatile.Read(ref _rawReports);

    /// <summary>Raw Input reads (GetRawInputBuffer calls / single reads) that returned at least one record.</summary>
    public long BatchesRead => Volatile.Read(ref _batches);

    public MouseLogWriter? Sink
    {
        get => _sink;
        set => _sink = value;
    }

    public bool RequireForeground
    {
        get => _requireForeground;
        set => _requireForeground = value;
    }

    /// <summary>Invoked on the capture thread for every Mouse1 down (QPC). Keep handlers trivial.</summary>
    public Action<long>? LeftButtonDown { get; set; }

    public bool Start()
    {
        if (!Environment.Is64BitProcess)
        {
            StartError = "Raw Input buffer layout assumes a 64-bit process.";
            return false;
        }

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "AimDNA raw mouse capture"
        };
        _thread.Start();
        _ready.Wait(5000);
        return StartError is null;
    }

    private void Run()
    {
        PowerThrottlingOptOut = OptOutOfPowerThrottling();
        _ = RawInputInterop.timeBeginPeriod(1);
        RawInputInterop.SetThreadPriority(RawInputInterop.GetCurrentThread(), RawInputInterop.THREAD_PRIORITY_TIME_CRITICAL);
        uint taskIndex = 0;
        var avrt = RawInputInterop.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
        MmcssEnabled = avrt != nint.Zero;

        var window = new NativeWindow();
        try
        {
            window.CreateHandle(new CreateParams { Parent = HwndMessage });
            if (UnthrottledRequested)
            {
                var flags = RawInputInterop.RIDEV_INPUTSINK | RawInputInterop.RIDEV_BACKGROUND_UNTHROTTLED;
                if (RegisterMouse(window.Handle, flags))
                {
                    RegistrationFlags = flags;
                }
                else
                {
                    UnthrottledFallbackReason = $"RegisterRawInputDevices(0x{flags:X}) failed. Win32Error={Marshal.GetLastWin32Error()}";
                }
            }

            if (RegistrationFlags == 0)
            {
                if (!RegisterMouse(window.Handle, RawInputInterop.RIDEV_INPUTSINK))
                {
                    StartError = $"RegisterRawInputDevices(mouse) failed. Win32Error={Marshal.GetLastWin32Error()}";
                    _ready.Set();
                    return;
                }

                RegistrationFlags = RawInputInterop.RIDEV_INPUTSINK;
            }

            _buffer = Marshal.AllocHGlobal(BufferBytes);
            _waitHandles[0] = _stopEvent.SafeWaitHandle.DangerousGetHandle();
            _ready.Set();
            Loop();
        }
        catch (Exception ex)
        {
            StartError ??= ex.Message;
            _ready.Set();
        }
        finally
        {
            if (_buffer != nint.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = nint.Zero;
            }

            window.DestroyHandle();
            if (avrt != nint.Zero)
            {
                RawInputInterop.AvRevertMmThreadCharacteristics(avrt);
            }

            _ = RawInputInterop.timeEndPeriod(1);
        }
    }

    private static bool RegisterMouse(nint hwnd, uint flags)
    {
        var devices = new[]
        {
            new RawInputInterop.RAWINPUTDEVICE
            {
                usUsagePage = RawInputInterop.HID_USAGE_PAGE_GENERIC,
                usUsage = RawInputInterop.HID_USAGE_GENERIC_MOUSE,
                dwFlags = flags,
                hwndTarget = hwnd
            }
        };
        return RawInputInterop.RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawInputInterop.RAWINPUTDEVICE>());
    }

    /// <summary>Opt the process out of EcoQoS and of "ignore timer resolution" (applied to hidden-window processes).</summary>
    private static bool OptOutOfPowerThrottling()
    {
        var state = new RawInputInterop.PROCESS_POWER_THROTTLING_STATE
        {
            Version = RawInputInterop.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = RawInputInterop.PROCESS_POWER_THROTTLING_EXECUTION_SPEED |
                          RawInputInterop.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
            StateMask = 0
        };
        return RawInputInterop.SetProcessInformation(
            RawInputInterop.GetCurrentProcess(),
            RawInputInterop.ProcessPowerThrottling,
            ref state,
            (uint)Marshal.SizeOf<RawInputInterop.PROCESS_POWER_THROTTLING_STATE>());
    }

    private void Loop()
    {
        while (true)
        {
            var wait = RawInputInterop.MsgWaitForMultipleObjectsEx(
                1,
                _waitHandles,
                RawInputInterop.INFINITE,
                RawInputInterop.QS_ALLINPUT,
                RawInputInterop.MWMO_INPUTAVAILABLE);
            if (wait == RawInputInterop.WAIT_OBJECT_0)
            {
                return;
            }

            while (true)
            {
                var size = (uint)BufferBytes;
                var count = RawInputInterop.GetRawInputBuffer(_buffer, ref size, HeaderSize);
                if (count == 0 || count == uint.MaxValue)
                {
                    break;
                }

                ProcessBuffer((int)count, Stopwatch.GetTimestamp());
            }

            // Anything still queued (incl. a WM_INPUT that raced the buffered read) is dispatched so the
            // queue drains; DefWindowProc releases leftover raw input handles.
            while (RawInputInterop.PeekMessage(out var msg, nint.Zero, 0, 0, RawInputInterop.PM_REMOVE))
            {
                if (msg.message == RawInputInterop.WM_INPUT)
                {
                    ReadSingle(msg.lParam);
                }

                RawInputInterop.DispatchMessage(ref msg);
            }
        }
    }

    private void ReadSingle(nint hRawInput)
    {
        var size = (uint)BufferBytes;
        var read = RawInputInterop.GetRawInputData(hRawInput, RawInputInterop.RID_INPUT, _buffer, ref size, HeaderSize);
        if (read != uint.MaxValue && read > 0)
        {
            ProcessBuffer(1, Stopwatch.GetTimestamp());
        }
    }

    private void ProcessBuffer(int count, long readQpc)
    {
        var ptr = _buffer;
        var n = 0;
        var moves = 0;
        Volatile.Write(ref _batches, _batches + 1);
        for (var i = 0; i < count && n < _batch.Length; i++)
        {
            var type = Marshal.ReadInt32(ptr, 0);
            var recordSize = Marshal.ReadInt32(ptr, 4);
            if (type == RawInputInterop.RIM_TYPEMOUSE)
            {
                Volatile.Write(ref _rawReports, _rawReports + 1);
                var mouse = new RawInputInterop.RAWMOUSE
                {
                    usFlags = (ushort)Marshal.ReadInt16(ptr, HeaderSize),
                    ulButtons = (uint)Marshal.ReadInt32(ptr, HeaderSize + 4),
                    lLastX = Marshal.ReadInt32(ptr, HeaderSize + 12),
                    lLastY = Marshal.ReadInt32(ptr, HeaderSize + 16)
                };
                RawMouseDeltas.GetMovementDeltas(in mouse, ref _prevAbsX, ref _prevAbsY, out var dx, out var dy);
                if (dx != 0 || dy != 0)
                {
                    moves++;
                }

                if (dx != 0 || dy != 0 || mouse.usButtonFlags != 0)
                {
                    ref var s = ref _batch[n++];
                    s.DeltaX = dx;
                    s.DeltaY = dy;
                    s.ButtonFlags = mouse.usButtonFlags;
                    s.ButtonData = mouse.usButtonData;
                    s.DeviceId = DeviceIndex(Marshal.ReadIntPtr(ptr, 8));
                }
            }

            // NEXTRAWINPUTBLOCK: records are QWORD-aligned on x64.
            ptr = (nint)(((long)ptr + recordSize + 7) & ~7L);
        }

        if (moves > 0)
        {
            RecordMoveInterval(moves, readQpc);
        }

        if (n == 0)
        {
            return;
        }

        var batchSeq = ++_batchSeq;
        var step = _nominalStepQpc;
        if (_prevReadQpc > 0 && n > 1)
        {
            step = Math.Min(step, Math.Max(0, (readQpc - _prevReadQpc) / n));
        }

        _prevReadQpc = readQpc;
        var sink = _sink;
        var capture = sink is { IsSessionActive: true } &&
                      (!_requireForeground || ProcessForegroundHelper.IsForegroundCounterStrike2());
        if (!capture)
        {
            return;
        }

        var onLeftDown = LeftButtonDown;
        for (var i = 0; i < n; i++)
        {
            ref var s = ref _batch[i];
            var back = (n - 1 - i) * step;
            s.Qpc = readQpc - back;
            s.ReadDeltaQpc = (uint)Math.Min(back, uint.MaxValue);
            s.BatchSeq = batchSeq;
            s.BatchSize = (ushort)Math.Min(n, ushort.MaxValue);
            sink!.TryWrite(in s);
            if (onLeftDown is not null && (s.ButtonFlags & RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN) != 0)
            {
                onLeftDown(s.Qpc);
            }
        }
    }

    /// <summary>Per-report interval = gap since the previous read with motion / reports in this read.</summary>
    private void RecordMoveInterval(int moves, long readQpc)
    {
        var gap = readQpc - _prevMoveReadQpc;
        _prevMoveReadQpc = readQpc;
        if (gap <= 0 || gap > _maxGapQpc)
        {
            return;
        }

        var micros = gap * 1_000_000 / Stopwatch.Frequency / moves;
        var bin = (int)Math.Min(micros / MouseReportRateStats.BinMicros, MouseReportRateStats.BinCount - 1);
        Volatile.Write(ref _intervalHist[bin], _intervalHist[bin] + moves);
    }

    private byte DeviceIndex(nint hDevice)
    {
        for (var i = 0; i < MaxDevices; i++)
        {
            if (_deviceHandles[i] == hDevice)
            {
                return (byte)i;
            }

            if (_deviceHandles[i] == nint.Zero)
            {
                _deviceHandles[i] = hDevice;
                return (byte)i;
            }
        }

        return MaxDevices - 1;
    }

    public void Dispose()
    {
        _stopEvent.Set();
        _thread?.Join(2000);
        _stopEvent.Dispose();
        _ready.Dispose();
    }
}
