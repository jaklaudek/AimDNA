using System.Buffers.Binary;
using System.Numerics;

namespace AimDNA.Ingest;

/// <summary>Fields packed into a CS2 match share code (<c>CSGO-xxxxx-xxxxx-xxxxx-xxxxx-xxxxx</c>).</summary>
/// <param name="MatchId">64-bit match id.</param>
/// <param name="ReservationId">64-bit "outcome id"; equals the reservation id used in the replay file name.</param>
/// <param name="Token">Low 16 bits of the replay <c>tv_port</c>.</param>
public readonly record struct ShareCodeData(ulong MatchId, ulong ReservationId, ushort Token);

public static class ShareCode
{
    public const string Dictionary = "ABCDEFGHJKLMNOPQRSTUVWXYZabcdefhijkmnopqrstuvwxyz23456789";
    public const int PayloadLength = 25;
    private const int ByteLength = 18;

    /// <summary>Trims, validates the alphabet and length; returns the canonical <c>CSGO-…</c> text or null.</summary>
    public static string? Normalize(string? code)
    {
        if (!TryDecode(code, out var data))
        {
            return null;
        }

        return Encode(data);
    }

    public static bool TryDecode(string? code, out ShareCodeData data)
    {
        data = default;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var text = code.Trim();
        if (text.StartsWith("CSGO", StringComparison.Ordinal))
        {
            text = text[4..];
        }

        text = text.Replace("-", "", StringComparison.Ordinal);
        if (text.Length != PayloadLength)
        {
            return false;
        }

        BigInteger value = BigInteger.Zero;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var digit = Dictionary.IndexOf(text[i]);
            if (digit < 0)
            {
                return false;
            }

            value = value * Dictionary.Length + digit;
        }

        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (bytes.Length > ByteLength)
        {
            return false;
        }

        var padded = new byte[ByteLength];
        bytes.CopyTo(padded, ByteLength - bytes.Length);
        data = new ShareCodeData(
            BinaryPrimitives.ReadUInt64LittleEndian(padded.AsSpan(0, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(padded.AsSpan(8, 8)),
            BinaryPrimitives.ReadUInt16LittleEndian(padded.AsSpan(16, 2)));
        return true;
    }

    public static ShareCodeData Decode(string code) =>
        TryDecode(code, out var data) ? data : throw new FormatException($"Invalid CS2 share code: '{code}'.");

    public static string Encode(ShareCodeData data)
    {
        var le = new byte[ByteLength];
        BinaryPrimitives.WriteUInt64LittleEndian(le.AsSpan(0, 8), data.MatchId);
        BinaryPrimitives.WriteUInt64LittleEndian(le.AsSpan(8, 8), data.ReservationId);
        BinaryPrimitives.WriteUInt16LittleEndian(le.AsSpan(16, 2), data.Token);

        var value = new BigInteger(le, isUnsigned: true, isBigEndian: true);
        var chars = new char[PayloadLength];
        for (var i = 0; i < PayloadLength; i++)
        {
            value = BigInteger.DivRem(value, Dictionary.Length, out var rem);
            chars[i] = Dictionary[(int)rem];
        }

        var s = new string(chars);
        return "CSGO-" + string.Join('-', Enumerable.Range(0, 5).Select(i => s.Substring(i * 5, 5)));
    }

    /// <summary>Console command that makes CS2 fetch and play the match (needs the demo to still exist on Valve's servers).</summary>
    public static string ConsoleCommand(string code) => $"csgo_download_match {code}";

    /// <summary>Steam URL that hands the same command to CS2 as a launch argument.</summary>
    public static string SteamUrl(string code) =>
        $"steam://rungame/730/76561202255233023/+csgo_download_match%20{code}";
}
