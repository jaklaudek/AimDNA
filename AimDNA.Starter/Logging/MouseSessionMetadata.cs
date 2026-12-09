using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AimDNA.Starter;

/// <summary>Session metadata stored as JSON in the MYSZ v4 header.</summary>
internal static class MouseSessionMetadata
{
    private static readonly Regex VidPid = new(@"VID_([0-9A-F]{4}).*?PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);

    /// <summary>Minimum session intervals for the session-window rate; below that the since-start histogram is used.</summary>
    private const long MinSessionIntervals = 200;

    /// <param name="sessionBaseline">
    /// <see cref="RawMouseCaptureThread.ReportIntervalSnapshot"/> taken at session start; the measured rate covers
    /// the reports between that snapshot and this call (header write).
    /// </param>
    public static string Build(RawMouseCaptureThread capture, int? dpi, string captureMode, long[]? sessionBaseline = null)
    {
        var current = capture.ReportIntervalSnapshot();
        var rate = MouseReportRateStats.FromHistogram("session-start-to-header", current, sessionBaseline);
        if (sessionBaseline is null || rate.Intervals < MinSessionIntervals)
        {
            rate = MouseReportRateStats.FromHistogram("since-capture-start", current);
        }

        var meta = new
        {
            Writer = "AimDNA.Starter",
            Build = typeof(MouseSessionMetadata).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? "unknown",
            Capture = capture.CaptureMethod,
            CaptureMode = captureMode,
            RawInputFlags = $"0x{capture.RegistrationFlags:X}",
            BackgroundUnthrottled = capture.Unthrottled,
            capture.UnthrottledFallbackReason,
            MeasuredReportRate = rate,
            RawMouseThrottleRegistry = ReadThrottleRegistry(),
            capture.PowerThrottlingOptOut,
            WindowsVersion = Environment.OSVersion.VersionString,
            Is64BitProcess = Environment.Is64BitProcess,
            QpcFrequency = Stopwatch.Frequency,
            DeclaredPollingHz = capture.DeclaredPollingHz,
            TimestampStepQpc = capture.NominalStepQpc,
            TimestampModel = "qpc = t_read - (batchSize-1-i)*min(step, (t_read - t_prevRead)/batchSize); readDeltaQpc = t_read - qpc",
            MmcssProAudio = capture.MmcssEnabled,
            Dpi = dpi,
            MouseDevices = EnumerateMouseDevices(),
            GameCvars = ConfigScanner.ReadMouseCvars(),
            Display = new AppSettingsStore().Load().EffectiveDisplay
        };
        return JsonSerializer.Serialize(meta);
    }

    /// <summary>HKCU\Control Panel\Mouse RawMouseThrottle* values (null = not set, Windows defaults 1/0/8/2).</summary>
    private static Dictionary<string, int?> ReadThrottleRegistry()
    {
        var result = new Dictionary<string, int?>();
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Mouse");
            foreach (var name in new[] { "RawMouseThrottleEnabled", "RawMouseThrottleForced", "RawMouseThrottleDuration", "RawMouseThrottleLeeway" })
            {
                result[name] = key?.GetValue(name) is int v ? v : null;
            }
        }
        catch
        {
            // Informational only.
        }

        return result;
    }

    private static List<object> EnumerateMouseDevices()
    {
        var result = new List<object>();
        try
        {
            uint count = 0;
            var entrySize = (uint)Marshal.SizeOf<RawInputInterop.RAWINPUTDEVICELIST>();
            RawInputInterop.GetRawInputDeviceList(null, ref count, entrySize);
            if (count == 0)
            {
                return result;
            }

            var list = new RawInputInterop.RAWINPUTDEVICELIST[count];
            var got = RawInputInterop.GetRawInputDeviceList(list, ref count, entrySize);
            if (got == uint.MaxValue)
            {
                return result;
            }

            for (var i = 0; i < got; i++)
            {
                if (list[i].dwType != RawInputInterop.RIM_TYPEMOUSE)
                {
                    continue;
                }

                var name = GetDeviceName(list[i].hDevice);
                var m = name is null ? null : VidPid.Match(name);
                result.Add(new
                {
                    Name = name,
                    Vid = m is { Success: true } ? m.Groups[1].Value.ToUpperInvariant() : null,
                    Pid = m is { Success: true } ? m.Groups[2].Value.ToUpperInvariant() : null
                });
            }
        }
        catch
        {
            // Device list is informational only.
        }

        return result;
    }

    private static string? GetDeviceName(nint hDevice)
    {
        uint chars = 0;
        RawInputInterop.GetRawInputDeviceInfo(hDevice, RawInputInterop.RIDI_DEVICENAME, nint.Zero, ref chars);
        if (chars == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)chars * 2);
        try
        {
            var got = RawInputInterop.GetRawInputDeviceInfo(hDevice, RawInputInterop.RIDI_DEVICENAME, buffer, ref chars);
            return got == uint.MaxValue ? null : Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
