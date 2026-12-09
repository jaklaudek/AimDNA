using System.Runtime.InteropServices;

namespace AimDNA.Starter;

internal sealed class GlobalHotkeyService : IDisposable
{
    public const int WmHotkey = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private IntPtr _hwnd;
    private bool _registered;

    public event Action? HotkeyPressed;

    public string? LastError { get; private set; }

    public bool TryRegister(IntPtr hwnd)
    {
        Unregister();

        _hwnd = hwnd;
        var ok = RegisterHotKey(
            _hwnd,
            TrayUiSettings.HotkeyId,
            (uint)TrayUiSettings.HotkeyModifiers,
            (uint)TrayUiSettings.HotkeyKey);

        _registered = ok;
        LastError = ok ? null : $"RegisterHotKey failed (Win32={Marshal.GetLastWin32Error()})";
        return ok;
    }

    public bool ProcessHotkeyMessage(int msg, IntPtr wParam)
    {
        if (msg != WmHotkey)
        {
            return false;
        }

        if ((int)wParam != TrayUiSettings.HotkeyId)
        {
            return false;
        }

        HotkeyPressed?.Invoke();
        return true;
    }

    public void Unregister()
    {
        if (_registered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, TrayUiSettings.HotkeyId);
        }

        _registered = false;
        _hwnd = IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
    }
}
