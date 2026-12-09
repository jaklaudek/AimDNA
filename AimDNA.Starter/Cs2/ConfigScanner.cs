using System.Text.RegularExpressions;

namespace AimDNA.Starter;

/// <summary>
/// Parses CS2 key bindings from VDF / cfg and builds a whitelist of virtual keys for movement-related actions only.
/// </summary>
internal static class ConfigScanner
{
    private static readonly HashSet<string> TrackedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "+forward",
        "+back",
        "+left",
        "+right",
        "+duck",
        "+jump",
        "+sprint",
        "+speed",
    };

    private static readonly Regex BindQuoted = new(
        @"^\s*bind\s+""([^""]+)""\s+""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BindFirstQuoted = new(
        @"^\s*bind\s+(\S+)\s+""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] TrackedCvarNames =
    {
        "sensitivity", "zoom_sensitivity_ratio", "m_yaw", "m_pitch", "m_customaccel",
        "cl_crosshairstyle", "cl_crosshairsize", "cl_crosshairthickness", "cl_crosshairgap",
        "cl_crosshairgap_useweaponvalue", "cl_crosshaircolor", "cl_crosshaircolor_r", "cl_crosshaircolor_g",
        "cl_crosshaircolor_b", "cl_crosshairalpha", "cl_crosshairusealpha", "cl_crosshairdot",
        "cl_crosshair_t", "cl_crosshairoutlinethickness", "cl_fixedcrosshairgap",
    };

    private static readonly Regex MouseCvarLine = new(
        @"^\s*""?(" + string.Join('|', TrackedCvarNames) + @")""?\s+""?(-?[0-9]*\.?[0-9]+)""?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>
    /// Best-effort read of mouse and crosshair cvars (<see cref="TrackedCvarNames"/>) from CS2 user
    /// convars / autoexec / config. Later files override earlier ones. Crosshair cvars are local-player
    /// only (not networked in the demo), so this only ever describes the machine this logger runs on.
    /// </summary>
    public static Dictionary<string, string> ReadMouseCvars()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var steam = ResolveSteamRoot();
        if (steam is null)
        {
            return result;
        }

        var candidates = new List<string>();
        var userdata = Path.Combine(steam, "userdata");
        if (Directory.Exists(userdata))
        {
            foreach (var accountDir in Directory.EnumerateDirectories(userdata))
            {
                candidates.Add(Path.Combine(accountDir, "730", "local", "cfg", "cs2_user_convars_0_slot0.vcfg"));
            }
        }

        foreach (var gameRoot in EnumerateCs2GameRoots(steam))
        {
            candidates.Add(Path.Combine(gameRoot, "game", "csgo", "cfg", "config.cfg"));
            candidates.Add(Path.Combine(gameRoot, "game", "csgo", "cfg", "autoexec.cfg"));
        }

        foreach (var path in candidates.Where(File.Exists))
        {
            try
            {
                foreach (Match m in MouseCvarLine.Matches(File.ReadAllText(path)))
                {
                    result[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value;
                }
            }
            catch
            {
                // Ignore unreadable files.
            }
        }

        return result;
    }

    public static HashSet<ushort> BuildMovementWhitelistOrDefaults()
    {
        var keys = new HashSet<ushort>();
        foreach (var path in EnumerateCandidateConfigPaths())
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var text = File.ReadAllText(path);
                ParseBindLines(text, keys);
            }
            catch
            {
                // Ignore unreadable files.
            }
        }

        if (keys.Count == 0)
        {
            ApplyDefaultCs2Layout(keys);
        }

        return keys;
    }

    private static void ApplyDefaultCs2Layout(HashSet<ushort> keys)
    {
        keys.Add(0x57);
        keys.Add(0x41);
        keys.Add(0x53);
        keys.Add(0x44);
        keys.Add(0x20);
        keys.Add(0xA2);
        keys.Add(0xA0);
    }

    private static IEnumerable<string> EnumerateCandidateConfigPaths()
    {
        var steam = ResolveSteamRoot();
        if (steam is null)
        {
            yield break;
        }

        var userdata = Path.Combine(steam, "userdata");
        if (Directory.Exists(userdata))
        {
            foreach (var accountDir in Directory.EnumerateDirectories(userdata))
            {
                var vdf = Path.Combine(accountDir, "730", "local", "cfg", "cs2_user_keys_0_slot0.vdf");
                yield return vdf;
            }
        }

        foreach (var gameRoot in EnumerateCs2GameRoots(steam))
        {
            yield return Path.Combine(gameRoot, "game", "csgo", "cfg", "autoexec.cfg");
            yield return Path.Combine(gameRoot, "game", "csgo", "cfg", "config.cfg");
        }
    }

    private static IEnumerable<string> EnumerateCs2GameRoots(string steamRoot)
    {
        var common = Path.Combine(steamRoot, "steamapps", "common");
        if (!Directory.Exists(common))
        {
            yield break;
        }

        foreach (var name in new[] { "Counter-Strike Global Offensive", "Counter-Strike 2" })
        {
            var p = Path.Combine(common, name);
            if (Directory.Exists(p))
            {
                yield return p;
            }
        }
    }

    private static string? ResolveSteamRoot()
    {
        var candidates = new List<string>();
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(pf86))
        {
            candidates.Add(Path.Combine(pf86, "Steam"));
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(pf))
        {
            candidates.Add(Path.Combine(pf, "Steam"));
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            candidates.Add(Path.Combine(local, "Steam"));
        }

        foreach (var c in candidates)
        {
            if (Directory.Exists(c) && File.Exists(Path.Combine(c, "steam.exe")))
            {
                return c;
            }
        }

        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static void ParseBindLines(string text, HashSet<ushort> keys)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            Match m = BindQuoted.Match(trimmed);
            if (!m.Success)
            {
                m = BindFirstQuoted.Match(trimmed);
            }

            if (!m.Success || m.Groups.Count < 3)
            {
                continue;
            }

            var keyToken = m.Groups[1].Value.Trim();
            var command = m.Groups[2].Value.Trim();
            if (!TrackedCommands.Contains(command))
            {
                continue;
            }

            if (KeyNameMapper.TryMapToVirtualKey(keyToken, out var vk))
            {
                keys.Add(vk);
            }
        }
    }
}
