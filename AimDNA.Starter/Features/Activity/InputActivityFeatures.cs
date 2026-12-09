namespace AimDNA.Starter;

internal sealed record PhaseActivity(
    string Phase,
    double DurationSeconds,
    int MousePresses,
    int KeyPresses,
    double? Apm,
    double? MouseApm,
    double? KeyApm);

internal sealed record KeyDwellStats(string Key, int Presses, int Released, double? MedianDwellMs, double? P90DwellMs);

internal sealed record InputActivityFeatures(
    int KeyPresses,
    int KeyAutoRepeatsIgnored,
    int MousePresses,
    IReadOnlyList<PhaseActivity> Phases,
    double? MedianDwellMs,
    double? P90DwellMs,
    IReadOnlyList<KeyDwellStats> DwellByKey,
    int FlightSamples,
    double MaxFlightGapMs,
    double? MedianFlightMs,
    double? P10FlightMs,
    double? P90FlightMs,
    double? OverlapShare,
    string Note);

/// <summary>
/// B5 activity from the input logs on the demo time axis (needs a passed sync). An action is a key press
/// (down while the key was up — OS auto-repeat downs are ignored) or a mouse button down (any of the five buttons).
/// </summary>
internal static class InputActivity
{
    public const string AllPhases = "all";
    public const string EngagementPhase = "engagement";

    private static readonly ushort[] MouseDownFlags =
    {
        RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN,
        RawInputInterop.RI_MOUSE_RIGHT_BUTTON_DOWN,
        RawInputInterop.RI_MOUSE_MIDDLE_BUTTON_DOWN,
        RawInputInterop.RI_MOUSE_BUTTON_4_DOWN,
        RawInputInterop.RI_MOUSE_BUTTON_5_DOWN,
    };

    internal readonly record struct KeyPress(ushort VKey, double PressMs, double PressTick, double? ReleaseMs);

    public static InputActivityFeatures Compute(
        MatchInputs inputs,
        InputActivityConfig config,
        IReadOnlyList<FovOnset>? engagementOpenings)
    {
        var (start, end) = inputs.LiveWindow;
        var sync = inputs.Sync;
        bool Live(double tick) => tick >= start && tick <= end;

        var (presses, repeats) = KeyPresses(inputs.Keyboard, sync);
        presses = presses.Where(p => Live(p.PressTick)).ToList();
        var mouseDowns = new List<double>();
        foreach (var m in inputs.Mouse)
        {
            if (m.Buttons == 0 || !Live(m.Tick))
            {
                continue;
            }

            foreach (var flag in MouseDownFlags)
            {
                if ((m.Buttons & flag) != 0)
                {
                    mouseDowns.Add(m.Tick);
                }
            }
        }

        var rounds = RoundTimeline.Build(inputs);
        var msPerTick = sync.MsPerTick;
        var phases = new List<PhaseActivity>
        {
            Phase(AllPhases, (end - start) * msPerTick, mouseDowns.Count, presses.Count)
        };
        foreach (var name in new[] { RoundPhase.FreezeTime, RoundPhase.RoundLive, RoundPhase.PostRound })
        {
            var ticks = rounds.Sum(r => PhaseTicks(r, name, start, end));
            bool In(double t) => RoundTimeline.RoundAt(rounds, t)?.PhaseAt(t) == name;
            phases.Add(Phase(name, ticks * msPerTick, mouseDowns.Count(In), presses.Count(p => In(p.PressTick))));
        }

        if (engagementOpenings is not null)
        {
            var windows = Union(engagementOpenings
                .Select(o => (From: o.OnsetTick, To: o.OnsetTick + config.EngagementActivityMs / msPerTick))
                .Select(w => (Math.Max(w.From, start), Math.Min(w.To, end)))
                .Where(w => w.Item2 > w.Item1));
            bool InEngagement(double t) => windows.Any(w => t >= w.From && t < w.To);
            phases.Add(Phase(
                EngagementPhase,
                windows.Sum(w => w.To - w.From) * msPerTick,
                mouseDowns.Count(InEngagement),
                presses.Count(p => InEngagement(p.PressTick))));
        }

        var dwell = presses.Where(p => p.ReleaseMs.HasValue).Select(p => p.ReleaseMs!.Value - p.PressMs).OrderBy(v => v).ToList();
        var byKey = presses
            .GroupBy(p => p.VKey)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var d = g.Where(p => p.ReleaseMs.HasValue).Select(p => p.ReleaseMs!.Value - p.PressMs).OrderBy(v => v).ToList();
                return new KeyDwellStats(KeyName(g.Key), g.Count(), d.Count, R(PsychomotorFeatures.Median(d), 1), R(FovOnsetDetector.Quantile(d, 0.9), 1));
            })
            .ToList();

        var flights = Flights(presses, config.MaxFlightGapMs).OrderBy(v => v).ToList();
        return new InputActivityFeatures(
            presses.Count,
            repeats,
            mouseDowns.Count,
            phases,
            R(PsychomotorFeatures.Median(dwell), 1),
            R(FovOnsetDetector.Quantile(dwell, 0.9), 1),
            byKey,
            flights.Count,
            config.MaxFlightGapMs,
            R(PsychomotorFeatures.Median(flights), 1),
            R(FovOnsetDetector.Quantile(flights, 0.1), 1),
            R(FovOnsetDetector.Quantile(flights, 0.9), 1),
            flights.Count == 0 ? null : Math.Round(flights.Count(f => f < 0) / (double)flights.Count, 4),
            "APM = (key presses + mouse button downs) per minute of the phase. The keyboard logger records only the keys it " +
            "is configured for (v2–v4: W, A, S, D, Space), so key APM and dwell/flight describe movement keys. " +
            "Dwell = press → release of the same key; flight = release of a key → next press of any key (negative = overlap), " +
            "only when the presses are ≤ MaxFlightGapMs apart.");
    }

    internal static (List<KeyPress> Presses, int AutoRepeats) KeyPresses(IReadOnlyList<KeyboardFrame> keyboard, SyncTimeModel sync)
    {
        var presses = new List<KeyPress>();
        var open = new Dictionary<ushort, int>();
        var repeats = 0;
        foreach (var k in keyboard.OrderBy(k => k.TimestampQpc))
        {
            var ms = sync.MsAtQpc(k.TimestampQpc);
            if (k.State == 1)
            {
                if (open.ContainsKey(k.VKey))
                {
                    repeats++;
                    continue;
                }

                open[k.VKey] = presses.Count;
                presses.Add(new KeyPress(k.VKey, ms, sync.TickAt(k.TimestampQpc), null));
            }
            else if (open.Remove(k.VKey, out var idx))
            {
                presses[idx] = presses[idx] with { ReleaseMs = ms };
            }
        }

        return (presses, repeats);
    }

    internal static IEnumerable<double> Flights(IReadOnlyList<KeyPress> presses, double maxGapMs)
    {
        var ordered = presses.OrderBy(p => p.PressMs).ToList();
        for (var i = 0; i + 1 < ordered.Count; i++)
        {
            var (a, b) = (ordered[i], ordered[i + 1]);
            if (a.ReleaseMs is double release && b.PressMs - a.PressMs <= maxGapMs)
            {
                yield return b.PressMs - release;
            }
        }
    }

    private static double PhaseTicks(RoundPhase r, string phase, int liveStart, int liveEnd)
    {
        var playFrom = r.FreezeEndTick ?? r.StartTick;
        var postFrom = r.EndTick ?? r.NextStartTick;
        var (from, to) = phase switch
        {
            RoundPhase.FreezeTime => (r.StartTick, playFrom),
            RoundPhase.RoundLive => (playFrom, postFrom),
            _ => (postFrom, r.NextStartTick),
        };
        return Math.Max(0, Math.Min(to, liveEnd) - Math.Max(from, liveStart));
    }

    private static List<(double From, double To)> Union(IEnumerable<(double From, double To)> windows)
    {
        var result = new List<(double From, double To)>();
        foreach (var w in windows.OrderBy(w => w.From))
        {
            if (result.Count > 0 && w.From <= result[^1].To)
            {
                result[^1] = (result[^1].From, Math.Max(result[^1].To, w.To));
            }
            else
            {
                result.Add(w);
            }
        }

        return result;
    }

    private static PhaseActivity Phase(string name, double durationMs, int mouse, int keys)
    {
        var minutes = durationMs / 60000d;
        double? PerMin(int n) => minutes <= 0 ? null : Math.Round(n / minutes, 1);
        return new PhaseActivity(name, Math.Round(durationMs / 1000d, 2), mouse, keys, PerMin(mouse + keys), PerMin(mouse), PerMin(keys));
    }

    internal static string KeyName(ushort vkey) => vkey switch
    {
        0x20 => "Space",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vkey).ToString(),
        0x10 or 0xA0 or 0xA1 => "Shift",
        0x11 or 0xA2 or 0xA3 => "Ctrl",
        _ => $"VK_{vkey:X2}",
    };

    private static double? R(double? v, int digits) => v is null ? null : Math.Round(v.Value, digits);
}
