using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>
/// Cumulative recoil of one weapon: where bullet k would land relative to the first bullet when the mouse does not move,
/// in view degrees. <c>Up[k] &gt; 0</c> = above, <c>Right[k] &gt; 0</c> = to the right; index 0 is the first bullet (0, 0).
/// Perfect compensation = the mouse has turned the view down by <c>Up[k]</c> and left by <c>Right[k]</c> when bullet k fires.
/// </summary>
internal sealed record RecoilPattern(string Weapon, IReadOnlyList<double> Up, IReadOnlyList<double> Right, string Source)
{
    public int Length => Math.Min(Up.Count, Right.Count);
}

/// <summary>
/// ZAŁOŻENIE (do kalibracji): wbudowane wzorce to <b>przybliżenia</b> kształtu sprayu CS2 odczytane z publicznie
/// dostępnych wykresów (pierwsze ~20 pocisków, łączny odrzut pocisków = punch × weapon_recoil_scale 2.0). Nie są to
/// wartości z plików gry. Kształt (najpierw pion, potem lewo/prawo) jest wiarygodny, skala ±20–30 %. Dokładne wzorce można
/// podać w pliku JSON (<see cref="AnalysisConfig.RecoilPatternsPath"/>) w formacie
/// <c>{ "weapon_ak47": { "Up": [0, 0.4, ...], "Right": [0, 0, ...] } }</c> (wartości skumulowane, stopnie).
/// Wskaźniki niezależne od wzorca (trafienia wg numeru pocisku, powtarzalność sprayu) działają dla każdej broni automatycznej.
/// </summary>
internal sealed class RecoilPatternLibrary
{
    public const string BuiltInSource = "builtin-approx-v1";

    private readonly Dictionary<string, RecoilPattern> _patterns;

    private RecoilPatternLibrary(Dictionary<string, RecoilPattern> patterns) => _patterns = patterns;

    public static RecoilPatternLibrary BuiltIn { get; } = new(BuildBuiltIn());

    public IReadOnlyCollection<string> Weapons => _patterns.Keys;

    public RecoilPattern? Get(string? weapon) =>
        AnalysisMath.NormalizeWeapon(weapon) is { } key && _patterns.TryGetValue(key, out var p) ? p : null;

    public static RecoilPatternLibrary LoadOrDefault(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return BuiltIn;
        }

        return FromJson(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>Patterns from JSON override the built-in ones weapon by weapon; the rest stay built-in.</summary>
    public static RecoilPatternLibrary FromJson(string json, string source)
    {
        var merged = BuildBuiltIn();
        using var doc = JsonDocument.Parse(json);
        foreach (var weapon in doc.RootElement.EnumerateObject())
        {
            if (weapon.Value.ValueKind != JsonValueKind.Object ||
                !weapon.Value.TryGetProperty("Up", out var up) || !weapon.Value.TryGetProperty("Right", out var right))
            {
                continue;
            }

            var key = AnalysisMath.NormalizeWeapon(weapon.Name)!;
            merged[key] = new RecoilPattern(
                key,
                up.EnumerateArray().Select(v => v.GetDouble()).ToList(),
                right.EnumerateArray().Select(v => v.GetDouble()).ToList(),
                source);
        }

        return new RecoilPatternLibrary(merged);
    }

    /// <summary>Weapons whose primary fire is automatic (sprays are only searched for these).</summary>
    public static bool IsAutomatic(string? weapon) =>
        AnalysisMath.NormalizeWeapon(weapon) is { } key && Automatic.Contains(key);

    private static readonly HashSet<string> Automatic = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_ak47", "weapon_m4a1", "weapon_m4a1_silencer", "weapon_galilar", "weapon_famas", "weapon_aug", "weapon_sg556",
        "weapon_mp9", "weapon_mac10", "weapon_mp7", "weapon_mp5sd", "weapon_ump45", "weapon_p90", "weapon_bizon",
        "weapon_m249", "weapon_negev", "weapon_cz75a"
    };

    private static Dictionary<string, RecoilPattern> BuildBuiltIn()
    {
        // Per-bullet increments (up, right) in view degrees; accumulated below. Approximate shapes, see class summary.
        var d = new Dictionary<string, RecoilPattern>(StringComparer.OrdinalIgnoreCase);
        void Add(string weapon, double[] dUp, double[] dRight)
        {
            var n = Math.Min(dUp.Length, dRight.Length);
            var up = new double[n];
            var right = new double[n];
            for (var i = 1; i < n; i++)
            {
                up[i] = Math.Round(up[i - 1] + dUp[i], 3);
                right[i] = Math.Round(right[i - 1] + dRight[i], 3);
            }

            d[weapon] = new RecoilPattern(weapon, up, right, BuiltInSource);
        }

        // AK-47: ~9 bullets almost straight up (≈ 6°), then left (bullets 10–15), then right (16–20).
        Add("weapon_ak47",
            new[] { 0, 0.45, 0.65, 0.80, 0.85, 0.80, 0.70, 0.60, 0.45, 0.30, 0.20, 0.15, 0.10, 0.05, 0.05, 0.05, 0.00, 0.00, 0.00, 0.00 },
            new[] { 0, 0.00, 0.05, 0.00, -0.05, 0.05, 0.10, 0.05, -0.10, -0.35, -0.45, -0.40, -0.20, 0.10, 0.40, 0.55, 0.50, 0.40, 0.20, -0.10 });
        // M4A4: lower climb (≈ 4.5°), slight right then left drift.
        Add("weapon_m4a1",
            new[] { 0, 0.35, 0.50, 0.60, 0.60, 0.55, 0.50, 0.40, 0.30, 0.20, 0.15, 0.10, 0.05, 0.05, 0.00, 0.00, 0.00, 0.00, 0.00, 0.00 },
            new[] { 0, 0.00, 0.05, 0.05, 0.05, 0.00, -0.05, -0.15, -0.25, -0.30, -0.20, 0.05, 0.25, 0.35, 0.30, 0.15, -0.05, -0.20, -0.25, -0.15 });
        // M4A1-S: smallest climb (≈ 3.6°), 20-round magazine.
        Add("weapon_m4a1_silencer",
            new[] { 0, 0.30, 0.42, 0.50, 0.50, 0.45, 0.40, 0.32, 0.24, 0.16, 0.10, 0.06, 0.04, 0.02, 0.00, 0.00, 0.00, 0.00, 0.00, 0.00 },
            new[] { 0, 0.00, 0.03, 0.03, 0.00, -0.03, -0.08, -0.15, -0.20, -0.18, -0.05, 0.10, 0.20, 0.25, 0.20, 0.05, -0.10, -0.15, -0.10, -0.05 });
        // Galil AR: like the AK, a little lower and wider.
        Add("weapon_galilar",
            new[] { 0, 0.40, 0.58, 0.70, 0.72, 0.68, 0.60, 0.50, 0.38, 0.26, 0.18, 0.12, 0.08, 0.05, 0.03, 0.00, 0.00, 0.00, 0.00, 0.00 },
            new[] { 0, 0.00, 0.05, 0.05, 0.00, -0.05, -0.10, -0.20, -0.35, -0.40, -0.30, 0.00, 0.30, 0.45, 0.45, 0.30, 0.10, -0.10, -0.25, -0.25 });
        // FAMAS: moderate climb (≈ 4°), drifts right then left.
        Add("weapon_famas",
            new[] { 0, 0.32, 0.46, 0.55, 0.56, 0.52, 0.46, 0.38, 0.28, 0.20, 0.14, 0.09, 0.05, 0.03, 0.00, 0.00, 0.00, 0.00, 0.00, 0.00 },
            new[] { 0, 0.00, 0.05, 0.10, 0.10, 0.05, 0.00, 0.10, 0.20, 0.25, 0.15, -0.05, -0.25, -0.35, -0.30, -0.15, 0.05, 0.15, 0.20, 0.10 });
        return d;
    }
}
