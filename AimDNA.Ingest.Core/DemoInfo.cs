using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AimDNA.Ingest;

/// <summary>
/// Metadata the game stores next to a downloaded demo (<c>match730_….dem.info</c>): a serialised
/// <c>CDataGCCStrike15_v2_MatchInfo</c> protobuf.
/// </summary>
public sealed record DemoInfo(
    ulong MatchId,
    long MatchTimeUnix,
    uint TvPort,
    ulong ReservationId,
    string? DemoUrl)
{
    public DateTimeOffset? MatchTimeUtc =>
        MatchTimeUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(MatchTimeUnix) : null;

    public static DemoInfo Parse(ReadOnlySpan<byte> data)
    {
        ulong matchId = 0;
        long matchTime = 0;
        uint tvPort = 0;
        ulong reservation = 0;
        string? url = null;

        foreach (var (field, wire, value, bytes) in ProtoReader.Fields(data))
        {
            switch (field)
            {
                case 1 when wire == 0:
                    matchId = value;
                    break;
                case 2 when wire == 0:
                    matchTime = (long)value;
                    break;
                case 3 when wire == 2:
                    foreach (var (f2, w2, v2, _) in ProtoReader.Fields(bytes))
                    {
                        if (f2 == 2 && w2 == 0)
                        {
                            tvPort = (uint)v2;
                        }
                    }

                    break;
                case 5 when wire == 2:
                    ulong res = 0;
                    string? map = null;
                    foreach (var (f2, w2, v2, b2) in ProtoReader.Fields(bytes))
                    {
                        if (f2 == 1 && w2 == 0)
                        {
                            res = v2;
                        }
                        else if (f2 == 3 && w2 == 2)
                        {
                            map = Encoding.UTF8.GetString(b2);
                        }
                    }

                    if (res != 0)
                    {
                        reservation = res;
                    }

                    if (!string.IsNullOrWhiteSpace(map))
                    {
                        url = map;
                    }

                    break;
            }
        }

        if (url is not null && !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            url = null;
        }

        return new DemoInfo(matchId, matchTime, tvPort, reservation, url);
    }

    public static DemoInfo? TryParseFile(string path)
    {
        try
        {
            return Parse(File.ReadAllBytes(path));
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Minimal protobuf wire reader (varint / fixed / length-delimited).</summary>
internal static class ProtoReader
{
    public static List<(int Field, int Wire, ulong Value, byte[] Bytes)> Fields(ReadOnlySpan<byte> data)
    {
        var list = new List<(int, int, ulong, byte[])>();
        var i = 0;
        while (i < data.Length)
        {
            var key = Varint(data, ref i);
            var field = (int)(key >> 3);
            var wire = (int)(key & 7);
            switch (wire)
            {
                case 0:
                    list.Add((field, wire, Varint(data, ref i), Array.Empty<byte>()));
                    break;
                case 1:
                    list.Add((field, wire, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i, 8)), Array.Empty<byte>()));
                    i += 8;
                    break;
                case 2:
                    var len = (int)Varint(data, ref i);
                    if (len < 0 || i + len > data.Length)
                    {
                        throw new FormatException("Truncated protobuf field.");
                    }

                    list.Add((field, wire, 0, data.Slice(i, len).ToArray()));
                    i += len;
                    break;
                case 5:
                    list.Add((field, wire, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i, 4)), Array.Empty<byte>()));
                    i += 4;
                    break;
                default:
                    throw new FormatException($"Unsupported protobuf wire type {wire}.");
            }
        }

        return list;
    }

    private static ulong Varint(ReadOnlySpan<byte> data, ref int i)
    {
        ulong result = 0;
        var shift = 0;
        while (true)
        {
            if (i >= data.Length || shift > 63)
            {
                throw new FormatException("Bad protobuf varint.");
            }

            var b = data[i++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }

            shift += 7;
        }
    }
}

/// <summary>Replay file name <c>match730_&lt;reservation:21&gt;_&lt;tv_port:10&gt;_&lt;cluster&gt;</c>.</summary>
public sealed record ReplayFileName(ulong ReservationId, uint TvPort, int Cluster)
{
    private static readonly Regex Pattern = new(
        @"^match730_(?<res>\d{1,21})_(?<tv>\d{1,10})_(?<cluster>\d+)(\.dem(\.info|\.bz2)?)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public string BaseName =>
        string.Create(CultureInfo.InvariantCulture, $"match730_{ReservationId:D21}_{TvPort:D10}_{Cluster}");

    /// <summary>CDN location of the compressed demo, derived purely from the file name.</summary>
    public string DemoUrl =>
        string.Create(CultureInfo.InvariantCulture,
            $"http://replay{Cluster}.valve.net/730/{ReservationId:D21}_{TvPort:D10}.dem.bz2");

    public static ReplayFileName? TryParse(string fileNameOrPath)
    {
        var name = Path.GetFileName(fileNameOrPath);
        var m = Pattern.Match(name);
        if (!m.Success ||
            !ulong.TryParse(m.Groups["res"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var res) ||
            !uint.TryParse(m.Groups["tv"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var tv) ||
            !int.TryParse(m.Groups["cluster"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var cluster))
        {
            return null;
        }

        return new ReplayFileName(res, tv, cluster);
    }
}
