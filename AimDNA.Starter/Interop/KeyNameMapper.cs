using System.Globalization;

namespace AimDNA.Starter;

/// <summary>
/// Maps CS2 bind key names (e.g. space, ctrl) to Windows virtual-key codes for whitelist matching.
/// </summary>
internal static class KeyNameMapper
{
    private static readonly Dictionary<string, ushort> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = 0x20,
        ["spacebar"] = 0x20,
        ["ctrl"] = 0xA2,
        ["lctrl"] = 0xA2,
        ["rctrl"] = 0xA3,
        ["shift"] = 0xA0,
        ["lshift"] = 0xA0,
        ["rshift"] = 0xA1,
        ["alt"] = 0xA4,
        ["lalt"] = 0xA4,
        ["ralt"] = 0xA5,
        ["tab"] = 0x09,
        ["capslock"] = 0x14,
        ["enter"] = 0x0D,
        ["escape"] = 0x1B,
        ["backspace"] = 0x08,
        ["uparrow"] = 0x26,
        ["downarrow"] = 0x28,
        ["leftarrow"] = 0x25,
        ["rightarrow"] = 0x27,
        ["pgup"] = 0x21,
        ["pgdn"] = 0x22,
        ["ins"] = 0x2D,
        ["del"] = 0x2E,
        ["home"] = 0x24,
        ["end"] = 0x23,
        ["kp_ins"] = 0x2D,
        ["kp_enter"] = 0x0D,
        ["kp_del"] = 0x2E,
        ["kp_5"] = 0x0C,
        ["kp_multiply"] = 0x6A,
        ["kp_minus"] = 0x6D,
        ["kp_plus"] = 0x6B,
        ["kp_slash"] = 0x6F,
        ["semicolon"] = 0xBA,
        ["["] = 0xDB,
        ["]"] = 0xDD,
        ["\\"] = 0xDC,
        ["`"] = 0xC0,
        ["'"] = 0xDE,
        [","] = 0xBC,
        ["."] = 0xBE,
        ["/"] = 0xBF,
        ["-"] = 0xBD,
        ["="] = 0xBB,
    };

    /// <summary>
    /// Returns false for mouse wheel / unknown non-keyboard tokens (VKey 0).
    /// </summary>
    public static bool TryMapToVirtualKey(string keyToken, out ushort vkey)
    {
        vkey = 0;
        if (string.IsNullOrWhiteSpace(keyToken))
        {
            return false;
        }

        var t = keyToken.Trim();
        if (NamedKeys.TryGetValue(t, out vkey))
        {
            return vkey != 0;
        }

        if (t.Length == 1)
        {
            var c = t[0];
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                vkey = char.ToUpperInvariant(c);
                return true;
            }

            if (c is >= '0' and <= '9')
            {
                vkey = (ushort)c;
                return true;
            }
        }

        if (t.StartsWith("f", StringComparison.OrdinalIgnoreCase)
            && t.Length >= 2
            && int.TryParse(t.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fn)
            && fn is >= 1 and <= 24)
        {
            vkey = (ushort)(0x70 + (fn - 1));
            return true;
        }

        if (t.StartsWith("kp_", StringComparison.OrdinalIgnoreCase))
        {
            var rest = t[3..];
            if (rest.Length == 1 && rest[0] is >= '0' and <= '9')
            {
                vkey = rest[0] == '0' ? (ushort)0x60 : (ushort)(0x60 + (rest[0] - '0'));
                return true;
            }
        }

        return false;
    }
}
