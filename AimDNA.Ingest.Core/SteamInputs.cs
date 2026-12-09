using System.Globalization;
using System.Text.RegularExpressions;

namespace AimDNA.Ingest;

/// <summary>Format checks for the values the user has to provide to the importer (no network calls).</summary>
public static partial class SteamInputs
{
    /// <summary>First SteamID64 of the "individual / public universe" range (account id 0).</summary>
    public const ulong IndividualBase = 76561197960265728UL;

    public const ulong IndividualMax = IndividualBase + uint.MaxValue;

    [GeneratedRegex("^[A-Z0-9]{4}-[A-Z0-9]{5}-[A-Z0-9]{4}$")]
    private static partial Regex AuthCodePattern();

    [GeneratedRegex("^[0-9A-Fa-f]{32}$")]
    private static partial Regex ApiKeyPattern();

    public static bool TryParseSteamId64(string? text, out ulong steamId)
    {
        steamId = 0;
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length != 17 ||
            !ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return false;
        }

        if (id < IndividualBase || id > IndividualMax)
        {
            return false;
        }

        steamId = id;
        return true;
    }

    /// <summary>Game Authentication Code: <c>AAAA-AAAAA-AAAA</c> (letters and digits); returns the canonical upper-case form.</summary>
    public static string? NormalizeAuthCode(string? text)
    {
        var trimmed = text?.Trim().ToUpperInvariant();
        return trimmed is not null && AuthCodePattern().IsMatch(trimmed) ? trimmed : null;
    }

    /// <summary>Steam Web API key: 32 hexadecimal characters.</summary>
    public static string? NormalizeApiKey(string? text)
    {
        var trimmed = text?.Trim();
        return trimmed is not null && ApiKeyPattern().IsMatch(trimmed) ? trimmed : null;
    }
}

public sealed record InputValidation(
    ulong? SteamId,
    string? AuthCode,
    string? ShareCode,
    IReadOnlyDictionary<string, string> Errors)
{
    public bool IsValid => Errors.Count == 0;

    public const string SteamIdField = "steamId";
    public const string AuthCodeField = "authCode";
    public const string ShareCodeField = "shareCode";
}

public static class SteamInputValidator
{
    /// <summary>
    /// Validates the three onboarding values. An empty auth code / share code is allowed only when
    /// <paramref name="allowEmptyAuthCode"/> / <paramref name="allowEmptyShareCode"/> say the importer already has one.
    /// </summary>
    public static InputValidation Validate(
        string? steamId,
        string? authCode,
        string? shareCode,
        bool allowEmptyAuthCode = false,
        bool allowEmptyShareCode = false)
    {
        var errors = new Dictionary<string, string>();

        ulong? steam = null;
        if (SteamInputs.TryParseSteamId64(steamId, out var parsedSteam))
        {
            steam = parsedSteam;
        }
        else
        {
            errors[InputValidation.SteamIdField] = "SteamID64 to 17 cyfr (7656119…).";
        }

        string? auth = null;
        if (string.IsNullOrWhiteSpace(authCode))
        {
            if (!allowEmptyAuthCode)
            {
                errors[InputValidation.AuthCodeField] = "Wklej Game Authentication Code (format AAAA-AAAAA-AAAA).";
            }
        }
        else
        {
            auth = SteamInputs.NormalizeAuthCode(authCode);
            if (auth is null)
            {
                errors[InputValidation.AuthCodeField] = "Niepoprawny format. Kod wygląda tak: AAAA-AAAAA-AAAA (litery i cyfry).";
            }
        }

        string? share = null;
        if (string.IsNullOrWhiteSpace(shareCode))
        {
            if (!allowEmptyShareCode)
            {
                errors[InputValidation.ShareCodeField] = "Wklej kod ostatniego meczu (CSGO-xxxxx-xxxxx-xxxxx-xxxxx-xxxxx).";
            }
        }
        else
        {
            share = ShareCode.Normalize(shareCode);
            if (share is null)
            {
                errors[InputValidation.ShareCodeField] = "Niepoprawny share code. Powinien mieć 25 znaków po „CSGO-”.";
            }
        }

        return new InputValidation(steam, auth, share, errors);
    }
}

/// <summary>Links to Valve pages the user has to visit.</summary>
public static partial class SteamHelpLinks
{
    public const string DefaultLanguage = "pl";

    /// <summary>Languages offered in the UI (two-letter codes used by help.steampowered.com).</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages =
    [
        ("pl", "Polski"),
        ("en", "English"),
        ("de", "Deutsch"),
        ("fr", "Français"),
        ("es", "Español"),
        ("ru", "Русский"),
        ("pt", "Português"),
        ("cs", "Čeština")
    ];

    [GeneratedRegex("^[a-z]{2}$")]
    private static partial Regex LanguagePattern();

    /// <summary>Returns a supported language code; anything unknown falls back to <see cref="DefaultLanguage"/>.</summary>
    public static string NormalizeLanguage(string? lang)
    {
        var code = lang?.Trim().ToLowerInvariant();
        if (code is not null)
        {
            var dash = code.IndexOfAny(['-', '_']);
            if (dash > 0)
            {
                code = code[..dash];
            }
        }

        return code is not null && LanguagePattern().IsMatch(code) && Languages.Any(l => l.Code == code)
            ? code
            : DefaultLanguage;
    }

    /// <summary>Help-with-game-issue wizard page that issues the Game Authentication Code for CS2.</summary>
    public static string AuthCodeUrl(string? lang) =>
        $"https://help.steampowered.com/{NormalizeLanguage(lang)}/wizard/HelpWithGameIssue/?appid=730&issueid=128&gamepad=0";

    public const string ApiKeyUrl = "https://steamcommunity.com/dev/apikey";
}
