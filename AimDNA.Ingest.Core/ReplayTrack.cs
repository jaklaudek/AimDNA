using System.Globalization;
using System.Text.Json;

namespace AimDNA.Ingest;

/// <summary>
/// Compact movement + mouse track of the analysed player for the dashboard's 2D round replay.
/// One sample per <see cref="Stride"/> ticks, stored column-wise so a whole match stays small
/// (≈40 min · 16 Hz ≈ 40k samples). Built from the fused tick series (cs2_series_*.csv layout).
/// </summary>
public sealed class ReplayTrack
{
    /// <summary>Kind of the gzip document in <c>match_documents</c>.</summary>
    public const string DocumentKind = "replay";

    public const int DefaultStride = 4;

    public int Version { get; set; } = 1;

    public int Stride { get; set; } = DefaultStride;

    /// <summary>Last tick of each sample bucket.</summary>
    public List<int> Tick { get; set; } = new();

    /// <summary>World position (units, rounded); null while the demo has no frame for the player.</summary>
    public List<int?> X { get; set; } = new();

    public List<int?> Y { get; set; } = new();

    public List<int?> Z { get; set; } = new();

    /// <summary>Demo view angles in tenths of a degree.</summary>
    public List<int?> Yaw { get; set; } = new();

    public List<int?> Pitch { get; set; } = new();

    /// <summary>Mouse-derived Δyaw summed over the bucket, hundredths of a degree (positive = turn left).</summary>
    public List<int> MouseYaw { get; set; } = new();

    /// <summary>Mouse-derived Δpitch summed over the bucket, hundredths of a degree (positive = look down).</summary>
    public List<int> MousePitch { get; set; } = new();

    /// <summary>Left button presses in the bucket.</summary>
    public List<int> Clicks { get; set; } = new();

    /// <summary>1 alive, 0 dead, null unknown.</summary>
    public List<int?> Alive { get; set; } = new();

    public int Count => Tick.Count;

    public string ToJson() => JsonSerializer.Serialize(this);

    public static ReplayTrack? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var track = JsonSerializer.Deserialize<ReplayTrack>(json);
            return track is { Count: > 0 } && track.IsConsistent() ? track : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Samples whose tick lies in [<paramref name="fromTick"/>, <paramref name="toTick"/>].</summary>
    public ReplayTrack Slice(int fromTick, int toTick)
    {
        var slice = new ReplayTrack { Version = Version, Stride = Stride };
        var start = LowerBound(fromTick);
        for (var i = start; i < Count && Tick[i] <= toTick; i++)
        {
            slice.Add(Tick[i], X[i], Y[i], Z[i], Yaw[i], Pitch[i], MouseYaw[i], MousePitch[i], Clicks[i], Alive[i]);
        }

        return slice;
    }

    /// <summary>
    /// Reads the fused tick series CSV (header as written by TickTimeSeries.WriteCsv) and buckets it.
    /// Returns null when the CSV lacks the columns the replay needs or holds no rows.
    /// </summary>
    public static ReplayTrack? FromSeriesCsv(TextReader reader, int stride = DefaultStride)
    {
        if (stride < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stride));
        }

        var header = reader.ReadLine();
        if (header is null)
        {
            return null;
        }

        var cols = header.Split(',');
        int Col(string name) => Array.FindIndex(cols, c => string.Equals(c.Trim(), name, StringComparison.OrdinalIgnoreCase));
        int cTick = Col("tick"), cX = Col("x"), cY = Col("y"), cZ = Col("z"), cYaw = Col("yaw"), cPitch = Col("pitch"),
            cDYaw = Col("dyaw_deg"), cDPitch = Col("dpitch_deg"), cLeft = Col("left_downs"), cAlive = Col("is_alive");
        if (cTick < 0 || cX < 0 || cY < 0)
        {
            return null;
        }

        var track = new ReplayTrack { Stride = stride };
        var bucket = int.MinValue;
        int lastTick = 0, clicks = 0;
        double mYaw = 0, mPitch = 0;
        double? x = null, y = null, z = null, yaw = null, pitch = null;
        int? alive = null;
        var any = false;

        void Flush()
        {
            if (!any)
            {
                return;
            }

            track.Add(lastTick, R(x), R(y), R(z), R(yaw * 10), R(pitch * 10),
                (int)Math.Round(mYaw * 100), (int)Math.Round(mPitch * 100), clicks, alive);
            any = false;
            clicks = 0;
            mYaw = mPitch = 0;
            x = y = z = yaw = pitch = null;
            alive = null;
        }

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var f = line.Split(',');
            if (!int.TryParse(Get(f, cTick), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tick))
            {
                continue;
            }

            var b = (int)Math.Floor(tick / (double)stride);
            if (b != bucket)
            {
                Flush();
                bucket = b;
            }

            any = true;
            lastTick = tick;
            mYaw += D(Get(f, cDYaw)) ?? 0;
            mPitch += D(Get(f, cDPitch)) ?? 0;
            clicks += (int)(D(Get(f, cLeft)) ?? 0);
            if (D(Get(f, cX)) is { } vx && D(Get(f, cY)) is { } vy)
            {
                x = vx;
                y = vy;
                z = D(Get(f, cZ)) ?? z;
            }

            yaw = D(Get(f, cYaw)) ?? yaw;
            pitch = D(Get(f, cPitch)) ?? pitch;
            if (D(Get(f, cAlive)) is { } a)
            {
                alive = a > 0.5 ? 1 : 0;
            }
        }

        Flush();
        return track.Count > 0 ? track : null;
    }

    public static ReplayTrack? FromSeriesCsvFile(string path, int stride = DefaultStride)
    {
        using var reader = new StreamReader(path);
        return FromSeriesCsv(reader, stride);
    }

    private void Add(int tick, int? x, int? y, int? z, int? yaw, int? pitch, int mYaw, int mPitch, int clicks, int? alive)
    {
        Tick.Add(tick);
        X.Add(x);
        Y.Add(y);
        Z.Add(z);
        Yaw.Add(yaw);
        Pitch.Add(pitch);
        MouseYaw.Add(mYaw);
        MousePitch.Add(mPitch);
        Clicks.Add(clicks);
        Alive.Add(alive);
    }

    private bool IsConsistent()
    {
        var n = Tick.Count;
        return X.Count == n && Y.Count == n && Z.Count == n && Yaw.Count == n && Pitch.Count == n &&
               MouseYaw.Count == n && MousePitch.Count == n && Clicks.Count == n && Alive.Count == n;
    }

    private int LowerBound(int tick)
    {
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Tick[mid] < tick)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static string? Get(string[] fields, int index) => index >= 0 && index < fields.Length ? fields[index] : null;

    private static double? D(string? s) =>
        !string.IsNullOrWhiteSpace(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v
            : null;

    private static int? R(double? v) => v is { } d ? (int)Math.Round(d) : null;
}
