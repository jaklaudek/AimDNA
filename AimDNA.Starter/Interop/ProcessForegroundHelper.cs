using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AimDNA.Starter;

internal static class ProcessForegroundHelper
{
    private const uint GaRoot = 2;

    /// <summary>(pid &lt;&lt; 1) | isCs2 of the last resolved foreground process; -1 = none yet.</summary>
    private static long _lastPidResult = -1;

    /// <summary>
    /// Returns true if the foreground window belongs to a process named "cs2" (CS2 executable).
    /// Uses the root top-level window so child controls (console, UI) still map to cs2.exe.
    /// The process name is resolved only when the foreground PID changes, so this is cheap on the input path.
    /// </summary>
    public static bool IsForegroundCounterStrike2()
    {
        var hwnd = RawInputInterop.GetForegroundWindow();
        if (hwnd == nint.Zero)
        {
            return false;
        }

        var root = GetAncestor(hwnd, GaRoot);
        if (root != nint.Zero)
        {
            hwnd = root;
        }

        RawInputInterop.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return false;
        }

        var cached = Interlocked.Read(ref _lastPidResult);
        if (cached >= 0 && (cached >> 1) == pid)
        {
            return (cached & 1) != 0;
        }

        bool isCs2;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            isCs2 = string.Equals(p.ProcessName, "cs2", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            isCs2 = false;
        }

        Interlocked.Exchange(ref _lastPidResult, ((long)pid << 1) | (isCs2 ? 1L : 0L));
        return isCs2;
    }

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint gaFlags);
}
