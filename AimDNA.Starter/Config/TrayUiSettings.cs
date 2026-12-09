namespace AimDNA.Starter;

/// <summary>
/// Konfiguracja globalnego skrótu klawiszowego otwierającego pop-up tray.
/// Zmień wartości tutaj, aby dostosować skrót (np. Ctrl+Shift+L).
/// </summary>
internal static class TrayUiSettings
{
    public const int HotkeyId = 0x4D59; // 'MY'

    public static Keys HotkeyKey { get; set; } = Keys.L;

    public static HotkeyModifiers HotkeyModifiers { get; set; } =
        HotkeyModifiers.Control | HotkeyModifiers.Shift;
}

[Flags]
internal enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008
}
