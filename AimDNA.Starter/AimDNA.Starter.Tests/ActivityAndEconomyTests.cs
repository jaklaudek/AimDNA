namespace AimDNA.Starter.Tests;

public sealed class ActivityAndEconomyTests
{
    private const ushort Left = RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN;
    private const ushort Right = RawInputInterop.RI_MOUSE_RIGHT_BUTTON_DOWN;

    private static Cs2EconomySnapshot FreezeEnd(int tick) => new(tick, null, Array.Empty<Cs2PlayerEconomy>());

    private static Cs2RoundEndEvent RoundEnd(int tick, string winner) => new(tick, null, winner, 0, 0, 0);

    private static KeyboardFrame Key(double ms, char key, bool down) => new(MatchFixture.QpcAtMs(ms), key, (byte)(down ? 1 : 0));

    [Fact]
    public void Input_activity_counts_presses_per_phase_and_ignores_auto_repeat()
    {
        // Two rounds of 25 s: freeze time 10 s (ticks 0–640, 1600–2240), round ends at 1280 and 3000.
        var frames = Enumerable.Range(0, 801).Select(i => MatchFixture.Frame(i * 4, 0)).ToList();
        var demo = MatchFixture.Demo(
            frames,
            3200,
            new[] { 0, 1600 },
            economy: new[] { FreezeEnd(640), FreezeEnd(2240) },
            roundEnds: new[] { RoundEnd(1280, "CT"), RoundEnd(3000, "T") });
        var keyboard = new[]
        {
            Key(1000, 'W', true), Key(1500, 'W', true), Key(1530, 'W', true), Key(1900, 'A', true),
            Key(2000, 'W', false), Key(2100, 'A', false),
            Key(15000, 'D', true), Key(15100, 'D', false),
            Key(15300, ' ', true), Key(15350, ' ', false), Key(16000, ' ', false),
        };
        var mouse = new[]
        {
            MatchFixture.Report(21000, 0, 0, Left),
            MatchFixture.Report(30000, 0, 0, Right),
            MatchFixture.Report(40000, 0, 0, (ushort)(Left | Right)),
        };
        var inputs = MatchFixture.Inputs(demo, mouse, keyboard);
        var opening = new FovOnset(960, 960, inputs.Sync.MsAtTick(960), 2, null, "p2", 1, "spotted", 960, 0, null,
            false, "weapon_ak47", 500, 2, 1, 1, 0, 0);

        var a = InputActivity.Compute(inputs, new InputActivityConfig(), new[] { opening });

        Assert.Equal((4, 2, 4), (a.KeyPresses, a.KeyAutoRepeatsIgnored, a.MousePresses));
        var p = a.Phases.ToDictionary(x => x.Phase);
        Assert.Equal((50d, 9.6), (p["all"].DurationSeconds, p["all"].Apm!.Value));
        Assert.Equal((20d, 1, 2, 9.0), (p["freeze_time"].DurationSeconds, p["freeze_time"].MousePresses, p["freeze_time"].KeyPresses, p["freeze_time"].Apm!.Value));
        Assert.Equal((21.88, 2, 2, 11.0), (p["round_live"].DurationSeconds, p["round_live"].MousePresses, p["round_live"].KeyPresses, p["round_live"].Apm!.Value));
        Assert.Equal((8.12, 1, 0, 7.4), (p["post_round"].DurationSeconds, p["post_round"].MousePresses, p["post_round"].KeyPresses, p["post_round"].Apm!.Value));
        Assert.Equal((3d, 0, 2, 40.0), (p["engagement"].DurationSeconds, p["engagement"].MousePresses, p["engagement"].KeyPresses, p["engagement"].Apm!.Value));

        Assert.Equal(150d, a.MedianDwellMs);
        Assert.Equal(new[] { "Space", "A", "D", "W" }, a.DwellByKey.Select(k => k.Key));
        Assert.Equal(1000d, a.DwellByKey.Single(k => k.Key == "W").MedianDwellMs);
        Assert.Equal(2, a.FlightSamples);
        Assert.Equal(50d, a.MedianFlightMs);
        Assert.Equal(0.5, a.OverlapShare);
    }

    [Fact]
    public void Round_without_freeze_end_is_all_live()
    {
        var demo = MatchFixture.Demo(new[] { MatchFixture.Frame(0, 0), MatchFixture.Frame(1000, 0) }, 1000);
        var inputs = MatchFixture.Inputs(demo, Array.Empty<MouseFrame>());

        var round = Assert.Single(RoundTimeline.Build(inputs));

        Assert.Null(round.FreezeEndTick);
        Assert.Equal(RoundPhase.RoundLive, round.PhaseAt(10));
    }

    [Fact]
    public void Economy_classifies_buys_force_save_and_team_alignment()
    {
        // (start money, money after buy, own equipment, teammate equipment) per round; enemy has 9999 equipment.
        var rounds = new[]
        {
            (Start: 800, After: 0, Eq: 1000, Mates: new[] { 200, 200 }),
            (Start: 3000, After: 500, Eq: 2700, Mates: new[] { 200, 300 }),
            (Start: 1500, After: 1400, Eq: 400, Mates: new[] { 600, 800 }),
            (Start: 6000, After: 1000, Eq: 5000, Mates: new[] { 4500, 5000 }),
        };
        int[] starts = { 0, 1600, 3200, 4800 };
        var frames = new List<Cs2PlayerStateSample>();
        for (var t = 0; t <= 6400; t += 4)
        {
            var r = Array.FindLastIndex(starts, s => s <= t);
            var bought = t >= starts[r] + 640;
            var x = rounds[r];
            frames.Add(MatchFixture.Frame(t, 0, team: "CT") with { Money = bought ? x.After : x.Start, EquipmentValue = bought ? x.Eq : 200 });
            frames.Add(MatchFixture.Frame(t, 0, userId: 2, team: "CT") with { Money = 0, EquipmentValue = bought ? x.Mates[0] : 200 });
            var deadMate = r == 3;
            frames.Add(MatchFixture.Frame(t, 0, userId: 3, team: "CT", alive: !deadMate) with { Money = 0, EquipmentValue = bought ? x.Mates[1] : 200 });
            frames.Add(MatchFixture.Frame(t, 0, userId: 4, team: "T") with { Money = 0, EquipmentValue = 9999 });
        }

        var demo = MatchFixture.Demo(
            frames,
            6400,
            starts,
            economy: starts.Select(s => FreezeEnd(s + 640)).ToList(),
            roundEnds: new[] { RoundEnd(1280, "CT"), RoundEnd(3000, "T"), RoundEnd(4500, "CT") });
        var inputs = MatchFixture.Inputs(demo, Array.Empty<MouseFrame>());

        var e = EconomyCalculator.Compute(inputs, new EconomyConfig());

        Assert.Equal(4, e.Rounds);
        Assert.Equal(new[] { "pistol", "semi_buy", "eco", "full_buy" }, e.RoundList.Select(x => x.BuyType));
        Assert.Equal(new[] { 800, 2500, 100, 5000 }, e.RoundList.Select(x => x.Spent!.Value));
        Assert.Equal(new[] { false, true, false, false }, e.RoundList.Select(x => x.ForceBuy));
        Assert.Equal(new[] { false, false, true, false }, e.RoundList.Select(x => x.Save));
        Assert.Equal(new bool?[] { null, false, true, true }, e.RoundList.Select(x => x.AlignedWithTeam));
        Assert.Equal(new double?[] { 200, 250, 700, 4500 }, e.RoundList.Select(x => x.TeamMeanEquipmentValue));
        Assert.Equal(1, e.RoundList[3].TeammatesCounted);
        Assert.Equal(500d, e.RoundList[3].EquipmentVsTeam);
        Assert.Equal(new[] { "won", "lost", "won", null }, e.RoundList.Select(x => x.Outcome));
        Assert.Equal((1, 1, 3, 1, 2), (e.ForceBuys, e.Saves, e.RoundsComparedWithTeam, e.MisalignedWithTeam, e.RoundsWon));
        Assert.Equal(2100d, e.MeanSpent);
        Assert.Equal(1, e.BuyTypeCounts["full_buy"]);
    }

    [Fact]
    public void Force_needs_a_sub_full_buy_result_and_armour_only_is_a_save()
    {
        // Premier-derived cases (round 1 = pistol): kept weapons make 5600 equipment a full buy although 2700 was spent.
        var rounds = new[]
        {
            (Start: 800, After: 150, Eq: 850),
            (Start: 3700, After: 1000, Eq: 5600), // spent 2700 of 3700 but ends with full-buy equipment: not a force buy
            (Start: 3500, After: 2500, Eq: 1200), // armour only (spent exactly 1000): save
            (Start: 3700, After: 1000, Eq: 2700), // spent 2700 of 3700, equipment below full buy: force buy
            (Start: 3950, After: 0, Eq: 4150), // all money spent, equipment ≥ 4000: full buy
        };
        int[] starts = { 0, 1600, 3200, 4800, 6400 };
        var frames = new List<Cs2PlayerStateSample>();
        for (var t = 0; t <= 8000; t += 4)
        {
            var r = Array.FindLastIndex(starts, s => s <= t);
            var bought = t >= starts[r] + 640;
            frames.Add(MatchFixture.Frame(t, 0, team: "CT") with
            {
                Money = bought ? rounds[r].After : rounds[r].Start,
                EquipmentValue = bought ? rounds[r].Eq : 200
            });
        }

        var demo = MatchFixture.Demo(frames, 8000, starts, economy: starts.Select(s => FreezeEnd(s + 640)).ToList());
        var e = EconomyCalculator.Compute(MatchFixture.Inputs(demo, Array.Empty<MouseFrame>()), new EconomyConfig());

        Assert.Equal(new[] { false, false, false, true, false }, e.RoundList.Select(x => x.ForceBuy));
        Assert.Equal(new[] { false, false, true, false, false }, e.RoundList.Select(x => x.Save));
        Assert.Equal(new[] { "pistol", "full_buy", "semi_eco", "semi_buy", "full_buy" }, e.RoundList.Select(x => x.BuyType));
    }
}
