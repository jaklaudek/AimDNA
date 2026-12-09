using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public class ReplayTrackTests
{
    private const string Header =
        "tick,time_ms,mouse_reports,sum_dx,sum_dy,dyaw_deg,dpitch_deg,left_downs,right_downs,key_downs,key_ups," +
        "is_demo_frame,yaw,pitch,mouse_yaw,mouse_pitch,x,y,z,speed2d,is_alive,is_scoped,is_ducking,active_weapon,spotted_enemies,view_frozen,zoom_level";

    private static string Row(int tick, double dyaw, double dpitch, int left, double? x, double? y, double? yaw, int? alive) =>
        $"{tick},0,1,0,0,{F(dyaw)},{F(dpitch)},{left},0,0,0,1,{F(yaw)},0,,,{F(x)},{F(y)},0,0,{alive?.ToString() ?? ""},0,0,weapon_ak47,0,0,";

    private static string F(double? v) => v?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";

    [Fact]
    public void FromSeriesCsv_BucketsByStride_SumsMouseAndKeepsLastPosition()
    {
        var csv = string.Join('\n', Header,
            Row(0, 0.5, 0.1, 0, 10, 20, 90, 1),
            Row(1, 0.25, 0, 1, 11, 21, 91, 1),
            Row(2, 0, 0, 0, null, null, null, 1),
            Row(3, -1, 0, 0, 13, 23, 93.5, 1),
            Row(4, 2, -0.5, 1, 14, 24, 94, 0));

        var track = ReplayTrack.FromSeriesCsv(new StringReader(csv), stride: 4)!;

        Assert.Equal(2, track.Count);
        Assert.Equal(new[] { 3, 4 }, track.Tick);
        Assert.Equal(13, track.X[0]);
        Assert.Equal(935, track.Yaw[0]);
        Assert.Equal(-25, track.MouseYaw[0]);   // 0.5 + 0.25 - 1 = -0.25° → -25 centi-degrees
        Assert.Equal(10, track.MousePitch[0]);
        Assert.Equal(1, track.Clicks[0]);
        Assert.Equal(0, track.Alive[1]);
        Assert.Equal(200, track.MouseYaw[1]);
    }

    [Fact]
    public void Json_RoundTrip_And_Slice()
    {
        var csv = string.Join('\n', new[] { Header }.Concat(Enumerable.Range(0, 64).Select(t => Row(t, 0.1, 0, 0, t, -t, 0, 1))));
        var track = ReplayTrack.FromSeriesCsv(new StringReader(csv))!;
        var back = ReplayTrack.FromJson(track.ToJson())!;

        Assert.Equal(16, back.Count);
        var slice = back.Slice(20, 40);
        Assert.All(slice.Tick, t => Assert.InRange(t, 20, 40));
        Assert.Equal(new[] { 23, 27, 31, 35, 39 }, slice.Tick);
    }

    [Fact]
    public void FromSeriesCsv_WithoutPositionColumns_ReturnsNull()
    {
        Assert.Null(ReplayTrack.FromSeriesCsv(new StringReader("tick,dyaw_deg\n1,0.5\n")));
        Assert.Null(ReplayTrack.FromJson("{not json"));
    }
}
