namespace AimDNA.Ingest;

/// <summary>
/// Maps Valve <c>game_type</c> / <c>game_mode</c> convars (and optional player-count fallback)
/// to AimDNA mode labels stored in <c>matches.mode</c>.
/// </summary>
public static class GameModeLabels
{
    public const string Wingman = "wingman";
    public const string Competitive = "competitive";
    public const string Premier = "premier";
    public const string Casual = "casual";
    public const string Other = "other";

    /// <summary>
    /// Valve pairing: Wingman = 0/2, Competitive = 0/1, Casual = 0/0, Deathmatch = 1/2, …
    /// Premier uses competitive rules on Valve MM (same 0/1) — without extra MM signals we keep competitive.
    /// </summary>
    public static string FromValve(int? gameType, int? gameMode, int? playingCount = null)
    {
        if (gameType is { } gt && gameMode is { } gm)
        {
            return (gt, gm) switch
            {
                (0, 2) => Wingman,
                (0, 1) => Competitive,
                (0, 0) => Casual,
                (0, 3) => "weapons_expert",
                (0, 5) => "retakes",
                (1, 0) => "arms_race",
                (1, 2) => "deathmatch",
                _ => Other
            };
        }

        if (playingCount is { } n)
        {
            if (n > 0 && n <= 4)
            {
                return Wingman;
            }

            if (n >= 8)
            {
                return Competitive;
            }
        }

        return Other;
    }

    public static string DisplayName(string? label) => label?.Trim().ToLowerInvariant() switch
    {
        Wingman => "Wingman",
        Premier => "Premier",
        Competitive => "Competitive",
        Casual => "Casual",
        "weapons_expert" => "Weapons Expert",
        "retakes" => "Retakes",
        "arms_race" => "Arms Race",
        "deathmatch" => "Deathmatch",
        null or "" or Other => "Other",
        _ => char.ToUpperInvariant(label![0]) + label[1..]
    };

    public static bool IsWingman(string? label) =>
        string.Equals(label?.Trim(), Wingman, StringComparison.OrdinalIgnoreCase);
}
