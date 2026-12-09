using System.Globalization;

namespace AimDNA.Ingest;

/// <summary>
/// User-facing settings edited by the setup wizard. The logger (tray app) owns them in settings.json; the Web panel reads
/// and writes them only through the bridge, so the tray and the page always show the same values.
/// </summary>
public sealed record SetupProfile
{
    public int? MouseDpi { get; init; }

    public int MousePollingHz { get; init; } = 1000;

    /// <summary>CS2 <c>sensitivity</c> confirmed by the user (pre-filled from the game's config).</summary>
    public double? Sensitivity { get; init; }

    public double? ZoomSensitivityRatio { get; init; }

    public string DisplayPreset { get; init; } = SetupDisplayPresets.Native1920x1080;

    public int RenderWidth { get; init; } = 1920;

    public int RenderHeight { get; init; } = 1080;

    public bool Stretched { get; init; }

    public int MonitorWidth { get; init; } = 1920;

    public int MonitorHeight { get; init; } = 1080;

    public IngestMode ImportMode { get; init; } = IngestMode.Notify;

    public bool KeepDemo { get; init; }

    public bool AnonymizeOthers { get; init; }

    /// <summary>The user went through the whole wizard at least once.</summary>
    public bool Completed { get; init; }

    /// <summary>Copies the resolution fields of a fixed preset (custom keeps the values as they are).</summary>
    public SetupProfile WithDisplayPreset(string preset) =>
        SetupDisplayPresets.Find(preset) is { } p
            ? this with
            {
                DisplayPreset = p.Name, RenderWidth = p.RenderWidth, RenderHeight = p.RenderHeight, Stretched = p.Stretched,
                MonitorWidth = p.MonitorWidth, MonitorHeight = p.MonitorHeight
            }
            : this with { DisplayPreset = SetupDisplayPresets.Custom };
}

/// <summary>Mouse cvars the logger found in the CS2 config files of this computer (null = not found).</summary>
public sealed record SetupDetected(double? Sensitivity, double? ZoomSensitivityRatio, double? MYaw, bool? CustomAccel, string? Source);

/// <param name="SteamId">Account the logger imports matches for.</param>
/// <param name="HasAuthCode">The logger has a Game Authentication Code for it.</param>
/// <param name="HasShareCode">The logger knows the last share code of that account.</param>
/// <param name="ImportAvailable">False in the logger-only build (no Steam / import steps).</param>
/// <param name="Revision">Grows with every save; clients reload when it changes.</param>
public sealed record SetupState(
    SetupProfile Profile,
    SetupDetected Detected,
    string? SteamId,
    string? SteamName,
    bool HasAuthCode,
    bool HasShareCode,
    bool ImportAvailable,
    string? UpdatedVia,
    DateTimeOffset? UpdatedUtc,
    long Revision)
{
    public bool SteamLinked => SteamId is not null && HasAuthCode && HasShareCode;
}

/// <param name="Step">Step being confirmed (validation is limited to its fields); null = whole profile.</param>
/// <param name="Source">"web" or "tray" - shown on the other side as where the last change came from.</param>
public sealed record SetupSaveRequest(SetupProfile Profile, string? Step, string? Source = "web");

public sealed record SetupSaveResult(bool Saved, string Message, IReadOnlyDictionary<string, string>? FieldErrors, SetupState? State);

public sealed record SetupDisplayPreset(string Name, string Label, int RenderWidth, int RenderHeight, bool Stretched, int MonitorWidth, int MonitorHeight);

public static class SetupDisplayPresets
{
    // Same names as DisplayProfile presets in the logger, so settings.json stays compatible.
    public const string Native1920x1080 = "1920x1080 16:9";
    public const string Stretched1280x960 = "1280x960 4:3 stretched";
    public const string BlackBars1280x960 = "1280x960 4:3";
    public const string Custom = "custom";

    public static readonly IReadOnlyList<SetupDisplayPreset> All =
    [
        new(Native1920x1080, "1920×1080 (16:9, natywna)", 1920, 1080, false, 1920, 1080),
        new(Stretched1280x960, "1280×960 (4:3, rozciągnięta)", 1280, 960, true, 1920, 1080),
        new(BlackBars1280x960, "1280×960 (4:3, czarne pasy)", 1280, 960, false, 1920, 1080),
    ];

    public static SetupDisplayPreset? Find(string? name) => All.FirstOrDefault(p => p.Name == name);
}

public sealed record SetupHelp(string Title, string Text);

/// <param name="Id">Stable id used in URLs (<c>/setup?step=dpi</c>) and by both UIs.</param>
/// <param name="Question">Short call to action shown as the step's heading.</param>
/// <param name="Optional">The step can be skipped ("Pomiń").</param>
/// <param name="NeedsImport">Hidden in the logger-only build.</param>
public sealed record SetupStep(string Id, string Label, string Question, string Lead, IReadOnlyList<SetupHelp> Help, bool Optional = false, bool NeedsImport = false);

/// <summary>One list of steps and texts for the tray wizard and the Web page.</summary>
public static class SetupSteps
{
    public const string Dpi = "dpi";
    public const string Sensitivity = "sens";
    public const string Polling = "polling";
    public const string Display = "display";
    public const string Steam = "steam";
    public const string Import = "import";
    public const string Done = "done";

    public static readonly IReadOnlyList<SetupStep> All =
    [
        new(Dpi, "DPI", "Podaj swoje DPI",
            "DPI (czasem CPI) to liczba punktów, o jaką mysz przesuwa kursor na cal ruchu. Razem z czułością z CS2 daje eDPI i cm/360, czyli to, ile centymetrów trzeba przesunąć mysz, żeby obrócić się o 360°.",
            [
                new("Program producenta myszy", "Logitech G HUB, Razer Synapse, SteelSeries GG, Corsair iCUE, HyperX NGENUITY, Glorious Core, Pulsar Fusion itp. Zakładka „Czułość”, „DPI” albo „Wydajność”; aktywny poziom jest zwykle podświetlony."),
                new("Mysz bez programu", "Zowie, część Vaxee i tańszych myszy zmienia DPI przyciskiem lub przełącznikiem pod spodem, a kolor diody oznacza wartość. Tabelę kolorów znajdziesz w instrukcji albo na stronie produktu."),
                new("Specyfikacja", "Jeśli DPI nigdy nie było zmieniane, mysz działa na wartości fabrycznej ze strony producenta lub pudełka (często 400, 800 albo 1600)."),
                new("Nie zgaduj", "Zła wartość przekłamie cm/360 i porównania z innymi graczami. Ustawienie „Szybkość wskaźnika” w Windows nie ma znaczenia, bo CS2 czyta surowe dane myszy."),
            ]),
        new(Sensitivity, "Czułość", "Potwierdź czułość w CS2",
            "Odczytaliśmy ją z plików konfiguracyjnych CS2 na tym komputerze. Sprawdź, czy się zgadza, albo popraw, jeśli grasz na innym configu.",
            [
                new("W grze", "Ustawienia → Klawiatura / Mysz → „Czułość myszy”."),
                new("W konsoli", "Wpisz sensitivity i naciśnij Enter, gra wypisze aktualną wartość. Analogicznie zoom_sensitivity_ratio dla lunet."),
                new("W pliku", @"Steam\userdata\<twoje ID>\730\local\cfg\cs2_user_convars_0_slot0.vcfg, linia „sensitivity”. Autoexec.cfg nadpisuje tę wartość."),
            ]),
        new(Polling, "Polling", "Jaki masz polling rate?",
            "Polling rate to liczba raportów myszy na sekundę. Pomaga poprawnie rozłożyć w czasie próbki, które Windows dostarcza paczkami.",
            [
                new("Gdzie sprawdzić", "W tym samym programie producenta co DPI: „Częstotliwość raportowania”, „Report rate” albo „Polling rate”."),
                new("Typowe wartości", "1000 Hz to standard myszy do gier. 2000–8000 Hz mają tylko nowsze modele, zwykle z osobnym odbiornikiem."),
                new("Kiedy zadziała", "Zmiana obowiązuje od następnego uruchomienia aplikacji w zasobniku."),
            ]),
        new(Display, "Ekran", "W jakiej rozdzielczości grasz?",
            "Rozdzielczość i proporcje w grze zmieniają pole widzenia (FOV), a od niego zależy pomiar czasu reakcji i położenia celownika.",
            [
                new("W grze", "Ustawienia → Wideo: „Rozdzielczość”, „Proporcje obrazu” i „Tryb skalowania” (rozciągnięty albo czarne pasy)."),
                new("Monitor", "Ustawienia Windows → System → Ekran → „Rozdzielczość ekranu” (zalecana)."),
            ]),
        new(Steam, "Steam", "Połącz konto Steam",
            "Logowanie przez Steam i dwa kody pozwalają aplikacji samej znajdować i importować Twoje nowe mecze. Hasło wpisujesz tylko na steamcommunity.com.",
            [
                new("Game Authentication Code", "Strona pomocy Steam „Uwierzytelnianie dostępu do historii meczów” (przycisk „Pobierz kod” w kreatorze). Kod wygląda tak: AAAA-AAAAA-AAAA."),
                new("Kod ostatniego meczu", "W CS2: Oglądaj → Twoje mecze, przy ostatnim meczu skopiuj kod udostępniania (zaczyna się od CSGO-). Mecz musi być z ostatniego miesiąca."),
                new("Bez Steam", "Możesz pominąć ten krok i wgrywać dema ręcznie na stronie Mecze."),
            ], Optional: true, NeedsImport: true),
        new(Import, "Import", "Jak importować nowe mecze?",
            "Aplikacja w zasobniku sprawdza Steam co kilka minut. Wybierz, czy ma od razu liczyć statystyki, czy najpierw zapytać.",
            [
                new("Automatycznie", "Wszystko dzieje się w tle; dostaniesz powiadomienie, gdy statystyki będą gotowe."),
                new("Powiadomienie", "Po meczu pojawi się powiadomienie Windows; analiza startuje po kliknięciu."),
                new("Wyłączony", "Nic nie jest pobierane; mecze wgrywasz ręcznie."),
            ], NeedsImport: true),
        new(Done, "Gotowe", "Wszystko ustawione",
            "Sprawdź podsumowanie. Każdą wartość możesz później zmienić tutaj albo w aplikacji w zasobniku, a zmiana pojawi się w obu miejscach.",
            []),
    ];

    public static IReadOnlyList<SetupStep> For(bool importAvailable) =>
        All.Where(s => importAvailable || !s.NeedsImport).ToList();

    public static SetupStep? Find(string? id) => All.FirstOrDefault(s => s.Id == id);
}

public static class SetupFields
{
    public const string MouseDpi = "mouseDpi";
    public const string MousePollingHz = "mousePollingHz";
    public const string Sensitivity = "sensitivity";
    public const string ZoomSensitivityRatio = "zoomSensitivityRatio";
    public const string Display = "display";
}

public static class SetupValidator
{
    public const int MinDpi = 50;
    public const int MaxDpi = 35000;
    public static readonly IReadOnlyList<int> PollingRates = [125, 250, 500, 1000, 2000, 4000, 8000];

    /// <summary>Checks the fields of <paramref name="step"/> (all fields when null). Keys are <see cref="SetupFields"/>.</summary>
    public static IReadOnlyDictionary<string, string> Validate(SetupProfile profile, string? step = null)
    {
        var errors = new Dictionary<string, string>();
        bool Checks(string id) => step is null || step == id || step == SetupSteps.Done;

        if (Checks(SetupSteps.Dpi))
        {
            if (profile.MouseDpi is null)
            {
                errors[SetupFields.MouseDpi] = "Wpisz DPI myszy (np. 400, 800, 1600).";
            }
            else if (profile.MouseDpi is < MinDpi or > MaxDpi)
            {
                errors[SetupFields.MouseDpi] = $"DPI powinno być między {MinDpi} a {MaxDpi}.";
            }
        }

        if (Checks(SetupSteps.Sensitivity))
        {
            if (profile.Sensitivity is null)
            {
                errors[SetupFields.Sensitivity] = "Podaj czułość z CS2 (np. 1.25).";
            }
            else if (!double.IsFinite(profile.Sensitivity.Value) || profile.Sensitivity is <= 0 or > 20)
            {
                errors[SetupFields.Sensitivity] = "Czułość w CS2 mieści się w zakresie 0.01–20.";
            }

            if (profile.ZoomSensitivityRatio is { } zoom && (!double.IsFinite(zoom) || zoom is < 0.01 or > 5))
            {
                errors[SetupFields.ZoomSensitivityRatio] = "zoom_sensitivity_ratio mieści się w zakresie 0.01–5.";
            }
        }

        if (Checks(SetupSteps.Polling) && !PollingRates.Contains(profile.MousePollingHz))
        {
            errors[SetupFields.MousePollingHz] = "Wybierz jedną z wartości: " + string.Join(", ", PollingRates) + " Hz.";
        }

        if (Checks(SetupSteps.Display) &&
            (profile.RenderWidth is < 320 or > 16384 || profile.RenderHeight is < 200 or > 16384 ||
             profile.MonitorWidth is < 320 or > 16384 || profile.MonitorHeight is < 200 or > 16384))
        {
            errors[SetupFields.Display] = "Rozdzielczość gry i monitora musi mieć co najmniej 320×200.";
        }

        return errors;
    }

    /// <summary>Accepts "1,25" as well as "1.25".</summary>
    public static bool TryParseDecimal(string? text, out double value) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value);
}

public static class SetupMath
{
    public const double DefaultMYaw = 0.022;

    /// <summary>eDPI = DPI × sensitivity.</summary>
    public static double? Edpi(int? dpi, double? sensitivity) =>
        dpi is > 0 && sensitivity is > 0 ? dpi.Value * sensitivity.Value : null;

    /// <summary>Centimetres of mouse travel for a full 360° turn.</summary>
    public static double? CmPer360(int? dpi, double? sensitivity, double mYaw = DefaultMYaw) =>
        dpi is > 0 && sensitivity is > 0 && mYaw > 0 ? 360d / (mYaw * sensitivity.Value * dpi.Value) * 2.54 : null;

    public static string Describe(int? dpi, double? sensitivity, double mYaw = DefaultMYaw)
    {
        var edpi = Edpi(dpi, sensitivity);
        var cm = CmPer360(dpi, sensitivity, mYaw);
        return edpi is null || cm is null
            ? "—"
            : string.Create(CultureInfo.InvariantCulture, $"eDPI {edpi:0.#} · {cm:0.#} cm/360°");
    }
}
