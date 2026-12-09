namespace AimDNA.Starter;

/// <summary>One detected spray (≥ <see cref="AnalysisConfig.SprayMinShots"/> shots of one automatic weapon in a row).</summary>
/// <param name="MeanErrorDeg">Mean distance between the pattern and the mouse compensation over the compared bullets (null without a pattern).</param>
/// <param name="VerticalCompensationRatio">Σ mouse pull-down / Σ pattern climb; 1 = perfect, &lt; 1 = bullets go up, &gt; 1 = pulled too much.</param>
/// <param name="HorizontalBiasDeg">Mean of (pattern right − mouse left); &gt; 0 = the spray drifts right of the aim point.</param>
internal sealed record SprayRecord(
    int Tick,
    int? RoundIndex,
    string Weapon,
    int Shots,
    double DurationMs,
    bool HasPattern,
    double? MeanErrorDeg,
    double? VerticalCompensationRatio,
    double? HorizontalBiasDeg,
    int BulletsHit);

/// <summary>Per bullet number (1 = first shot) over all sprays of one weapon.</summary>
/// <param name="MedianMouseDownDeg">How far the player had pulled the view down when this bullet fired (pattern-free).</param>
/// <param name="MedianResidualUpDeg">Pattern climb − mouse pull-down; &gt; 0 = this bullet lands above the aim point.</param>
internal sealed record SprayBulletStats(
    int Bullet,
    int Samples,
    double? PatternUpDeg,
    double? PatternRightDeg,
    double? MedianMouseDownDeg,
    double? MedianMouseLeftDeg,
    double? MedianResidualUpDeg,
    double? MedianResidualRightDeg,
    int Hits,
    double? HitRate);

internal sealed record WeaponSprayStats(
    string Weapon,
    int Sprays,
    string? PatternSource,
    double? MedianShots,
    double? MedianErrorDeg,
    double? MedianVerticalCompensationRatio,
    double? MedianHorizontalBiasDeg,
    /// <summary>Median over bullet numbers of the spread of the mouse path between sprays (pattern-free repeatability, degrees).</summary>
    double? ConsistencyDeg,
    double? HitRateFirst3,
    double? HitRateAfter3,
    string Verdict,
    IReadOnlyList<SprayBulletStats> Bullets);

internal sealed record SprayAnalysis(
    int GunShots,
    int Sprays,
    int SpraysWithPattern,
    double? MedianVerticalCompensationRatio,
    double? MedianErrorDeg,
    double? HitRateFirst3,
    double? HitRateAfter3,
    string Verdict,
    IReadOnlyList<WeaponSprayStats> ByWeapon,
    IReadOnlyList<SprayRecord> SprayList,
    IReadOnlyList<AnalysisInsight> Insights,
    string Note);

/// <summary>
/// Backlog 1: spray and recoil control. Sprays come from the local <c>weapon_fire</c> events; for bullet k the cumulative
/// mouse movement since the first bullet (raw counts → view degrees via cvars, already synced to the demo axis) is compared
/// with the weapon's recoil pattern. Needs a passed sync and GameCvars.
/// </summary>
internal static class SprayAnalyzer
{
    public const string VerdictUnder = "under_compensation";
    public const string VerdictOver = "over_compensation";
    public const string VerdictOk = "ok";
    public const string VerdictNoData = "insufficient_data";
    public const int HeadHitGroup = 1;

    public static SprayAnalysis Compute(MatchInputs inputs, AnalysisConfig config, RecoilPatternLibrary patterns)
    {
        var (start, end) = inputs.LiveWindow;
        var shots = (inputs.Demo.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>())
            .Where(e => e.Tick is int t && t >= start && t <= end && inputs.Local.Matches(e.UserId, e.SteamId) &&
                        WeaponClassifier.IsClickFiredGun(e.Weapon))
            .OrderBy(e => e.Tick)
            .ToList();
        var hurtTicks = (inputs.Demo.CombatEvents ?? Array.Empty<Cs2CombatEvent>())
            .Where(e => e.EventType == "player_hurt" && e.Tick.HasValue &&
                        inputs.Local.Matches(e.AttackerUserId, e.AttackerSteamId) &&
                        !inputs.Local.Matches(e.VictimUserId, e.VictimSteamId) &&
                        WeaponClassifier.IsClickFiredGun(e.Weapon))
            .Select(e => e.Tick!.Value)
            .OrderBy(t => t)
            .ToArray();

        var mouse = new MouseIntegral(inputs.Mouse);
        var groups = GroupSprays(shots, inputs, config);
        var records = new List<SprayRecord>();
        var perWeapon = new Dictionary<string, WeaponAccumulator>(StringComparer.Ordinal);

        foreach (var group in groups)
        {
            var weapon = AnalysisMath.NormalizeWeapon(group[0].Weapon)!;
            var firstTick = group[0].Tick!.Value;
            var frame = inputs.LocalTrack.FrameAtOrBefore(firstTick);
            if (frame is { IsAlive: false } || frame?.IsScoped == true)
            {
                continue;
            }

            var pattern = patterns.Get(weapon);
            var t0 = inputs.Sync.MsAtTick(firstTick);
            var (y0, p0) = mouse.At(t0);
            var acc = perWeapon.TryGetValue(weapon, out var existing) ? existing : perWeapon[weapon] = new WeaponAccumulator(weapon, pattern);
            acc.Sprays++;
            acc.ShotCounts.Add(group.Count);

            var hits = HitBullets(group, hurtTicks);
            var compared = Math.Min(group.Count, config.SprayMaxBulletsCompared);
            double sumUp = 0, sumDown = 0, sumErr = 0, sumRight = 0;
            var nErr = 0;
            for (var k = 0; k < group.Count; k++)
            {
                var bullet = acc.Bullet(k);
                bullet.Samples++;
                if (hits.Contains(k))
                {
                    bullet.Hits++;
                }

                if (k == 0 || k >= compared)
                {
                    continue;
                }

                var (yk, pk) = mouse.At(inputs.Sync.MsAtTick(group[k].Tick!.Value));
                var down = pk - p0; // pitch grows downwards
                var left = yk - y0; // yaw grows to the left
                bullet.Down.Add(down);
                bullet.Left.Add(left);
                if (pattern is not null && k < pattern.Length)
                {
                    var resUp = pattern.Up[k] - down;
                    var resRight = pattern.Right[k] - left;
                    bullet.ResUp.Add(resUp);
                    bullet.ResRight.Add(resRight);
                    sumErr += Math.Sqrt(resUp * resUp + resRight * resRight);
                    sumRight += resRight;
                    nErr++;
                    if (pattern.Up[k] > 0)
                    {
                        sumUp += pattern.Up[k];
                        sumDown += down;
                    }
                }
            }

            double? ratio = sumUp >= 0.5 ? Math.Round(sumDown / sumUp, 3) : null;
            double? meanErr = nErr > 0 ? Math.Round(sumErr / nErr, 3) : null;
            double? hBias = nErr > 0 ? Math.Round(sumRight / nErr, 3) : null;
            if (ratio.HasValue)
            {
                acc.Ratios.Add(ratio.Value);
            }

            if (meanErr.HasValue)
            {
                acc.Errors.Add(meanErr.Value);
                acc.HBias.Add(hBias!.Value);
            }

            var lastTick = group[^1].Tick!.Value;
            records.Add(new SprayRecord(
                firstTick,
                inputs.RoundIndexAt(firstTick),
                weapon,
                group.Count,
                Math.Round(inputs.Sync.MsAtTick(lastTick) - t0, 1),
                pattern is not null,
                meanErr,
                ratio,
                hBias,
                hits.Count));
        }

        var byWeapon = perWeapon.Values.OrderByDescending(w => w.Sprays).ThenBy(w => w.Weapon, StringComparer.Ordinal)
            .Select(w => w.ToStats(config))
            .ToList();
        var allRatios = records.Where(r => r.VerticalCompensationRatio.HasValue).Select(r => r.VerticalCompensationRatio!.Value).ToList();
        var allErrors = records.Where(r => r.MeanErrorDeg.HasValue).Select(r => r.MeanErrorDeg!.Value).ToList();
        var medianRatio = AnalysisMath.R(AnalysisMath.Median(allRatios), 3);
        var verdict = Verdict(medianRatio, allRatios.Count, config);
        var (first3, after3) = HitRates(perWeapon.Values.SelectMany(w => w.Bullets));

        return new SprayAnalysis(
            shots.Count,
            records.Count,
            records.Count(r => r.HasPattern),
            medianRatio,
            AnalysisMath.R(AnalysisMath.Median(allErrors), 3),
            first3,
            after3,
            verdict,
            byWeapon,
            records,
            Insights(verdict, medianRatio, byWeapon, first3, after3, records.Count),
            $"Spray = ≥ {config.SprayMinShots} shots of one automatic weapon, gaps ≤ {config.SprayMaxGapCycles} × cycle time + " +
            $"{config.SprayGapSlackMs} ms. Mouse path since the first bullet (view degrees) vs the recoil pattern for bullets 2–" +
            $"{config.SprayMaxBulletsCompared}. ZAŁOŻENIE: wzorce odrzutu są przybliżone ({RecoilPatternLibrary.BuiltInSource}, " +
            "AK-47, M4A4, M4A1-S, Galil, FAMAS); śledzenie ruchomego celu też porusza myszą, więc pojedynczy spray jest zaszumiony — " +
            "wnioski z median. Trafienia wg numeru pocisku i powtarzalność nie zależą od wzorca.");
    }

    /// <summary>Consecutive shots of the same automatic weapon with gaps ≤ max-gap; groups shorter than the minimum are dropped.</summary>
    internal static List<List<Cs2WeaponFireEvent>> GroupSprays(
        IReadOnlyList<Cs2WeaponFireEvent> shots,
        MatchInputs inputs,
        AnalysisConfig config)
    {
        var result = new List<List<Cs2WeaponFireEvent>>();
        List<Cs2WeaponFireEvent>? current = null;
        foreach (var s in shots)
        {
            var weapon = AnalysisMath.NormalizeWeapon(s.Weapon);
            var automatic = RecoilPatternLibrary.IsAutomatic(weapon);
            if (current is not null)
            {
                var prev = current[^1];
                var cycleMs = (WeaponClassifier.GetCycleTimeSeconds(weapon) ?? 0.1) * 1000d;
                var gap = inputs.Sync.MsAtTick(s.Tick!.Value) - inputs.Sync.MsAtTick(prev.Tick!.Value);
                if (automatic && weapon == AnalysisMath.NormalizeWeapon(prev.Weapon) &&
                    gap <= config.SprayMaxGapCycles * cycleMs + config.SprayGapSlackMs)
                {
                    current.Add(s);
                    continue;
                }

                Close();
            }

            current = automatic ? new List<Cs2WeaponFireEvent> { s } : null;
        }

        Close();
        return result;

        void Close()
        {
            if (current is { } c && c.Count >= config.SprayMinShots)
            {
                result.Add(c);
            }

            current = null;
        }
    }

    /// <summary>0-based bullet numbers that drew a hit: each hurt goes to the latest shot at or before it.</summary>
    private static HashSet<int> HitBullets(IReadOnlyList<Cs2WeaponFireEvent> spray, int[] hurtTicks)
    {
        var hits = new HashSet<int>();
        var first = spray[0].Tick!.Value;
        var last = spray[^1].Tick!.Value + 2;
        var i = Array.BinarySearch(hurtTicks, first);
        if (i < 0)
        {
            i = ~i;
        }

        while (i > 0 && hurtTicks[i - 1] == first)
        {
            i--;
        }

        for (; i < hurtTicks.Length && hurtTicks[i] <= last; i++)
        {
            var k = -1;
            for (var j = 0; j < spray.Count && spray[j].Tick <= hurtTicks[i]; j++)
            {
                k = j;
            }

            if (k >= 0)
            {
                hits.Add(k);
            }
        }

        return hits;
    }

    internal static string Verdict(double? medianRatio, int sprays, AnalysisConfig config) =>
        medianRatio is null || sprays < config.SprayMinSpraysForVerdict ? VerdictNoData
        : medianRatio < config.SprayUnderCompensationRatio ? VerdictUnder
        : medianRatio > config.SprayOverCompensationRatio ? VerdictOver
        : VerdictOk;

    private static (double? First3, double? After3) HitRates(IEnumerable<BulletAccumulator> bullets)
    {
        int s1 = 0, h1 = 0, s2 = 0, h2 = 0;
        foreach (var b in bullets)
        {
            if (b.Index < 3)
            {
                s1 += b.Samples;
                h1 += b.Hits;
            }
            else
            {
                s2 += b.Samples;
                h2 += b.Hits;
            }
        }

        return (AnalysisMath.Share(h1, s1), AnalysisMath.Share(h2, s2));
    }

    private static IReadOnlyList<AnalysisInsight> Insights(
        string verdict,
        double? ratio,
        IReadOnlyList<WeaponSprayStats> byWeapon,
        double? first3,
        double? after3,
        int sprays)
    {
        var list = new List<AnalysisInsight>();
        var main = byWeapon.FirstOrDefault(w => w.MedianVerticalCompensationRatio.HasValue)?.Weapon?.Replace("weapon_", "");
        if (verdict == VerdictUnder)
        {
            list.Add(new AnalysisInsight("spray-under", "Spray / odrzut",
                "Za słabo ściągasz spray w dół",
                $"Mediana kompensacji pionowej {ratio:0.00} (1,00 = idealnie){(main is null ? "" : $", głównie {main}")}: kolejne pociski idą nad cel. " +
                "Ćwicz pierwsze 10 pocisków na ścianie (recoil master / workshop) — mocniejszy, płynny ruch w dół od 2. pocisku.",
                "warning"));
        }
        else if (verdict == VerdictOver)
        {
            list.Add(new AnalysisInsight("spray-over", "Spray / odrzut",
                "Za mocno ściągasz spray w dół",
                $"Mediana kompensacji pionowej {ratio:0.00} (1,00 = idealnie): celownik ucieka pod cel. Zmniejsz siłę ruchu w dół, " +
                "szczególnie po 8.–10. pocisku, gdzie odrzut pionowy już słabnie.",
                "warning"));
        }

        if (first3 is double f && after3 is double a && sprays >= 5 && f > 0 && a < 0.5 * f)
        {
            list.Add(new AnalysisInsight("spray-falloff", "Spray / odrzut",
                "Trafienia gasną po 3. pocisku",
                $"Trafienia z pocisków 1–3: {AnalysisMath.Pct(f)}, z dalszych: {AnalysisMath.Pct(a)}. " +
                "Na średnim i dalekim dystansie strzelaj seriami 3–5 pocisków zamiast pełnego sprayu."));
        }

        return list;
    }

    /// <summary>Prefix sums of the mouse view deltas on the demo time axis.</summary>
    private sealed class MouseIntegral
    {
        private readonly double[] _times;
        private readonly double[] _yaw;
        private readonly double[] _pitch;

        public MouseIntegral(IReadOnlyList<MouseAngleSample> mouse)
        {
            _times = mouse.Select(m => m.TimeMs).ToArray();
            _yaw = new double[mouse.Count + 1];
            _pitch = new double[mouse.Count + 1];
            for (var i = 0; i < mouse.Count; i++)
            {
                _yaw[i + 1] = _yaw[i] + mouse[i].DYawDeg;
                _pitch[i + 1] = _pitch[i] + mouse[i].DPitchDeg;
            }
        }

        /// <summary>Cumulative (yaw, pitch) of all reports with time ≤ <paramref name="ms"/>.</summary>
        public (double Yaw, double Pitch) At(double ms)
        {
            int lo = 0, hi = _times.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (_times[mid] <= ms)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            return (_yaw[lo], _pitch[lo]);
        }
    }

    private sealed class BulletAccumulator(int index)
    {
        public int Index { get; } = index;
        public int Samples;
        public int Hits;
        public readonly List<double> Down = new();
        public readonly List<double> Left = new();
        public readonly List<double> ResUp = new();
        public readonly List<double> ResRight = new();
    }

    private sealed class WeaponAccumulator(string weapon, RecoilPattern? pattern)
    {
        public string Weapon { get; } = weapon;
        public int Sprays;
        public readonly List<int> ShotCounts = new();
        public readonly List<double> Ratios = new();
        public readonly List<double> Errors = new();
        public readonly List<double> HBias = new();
        public readonly List<BulletAccumulator> Bullets = new();

        public BulletAccumulator Bullet(int k)
        {
            while (Bullets.Count <= k)
            {
                Bullets.Add(new BulletAccumulator(Bullets.Count));
            }

            return Bullets[k];
        }

        public WeaponSprayStats ToStats(AnalysisConfig config)
        {
            var spreads = Bullets
                .Where(b => b.Down.Count >= 3)
                .Select(b => Math.Sqrt(Variance(b.Down) + Variance(b.Left)))
                .ToList();
            var (f3, a3) = HitRates(Bullets);
            var ratio = AnalysisMath.R(AnalysisMath.Median(Ratios), 3);
            return new WeaponSprayStats(
                Weapon,
                Sprays,
                pattern?.Source,
                AnalysisMath.Median(ShotCounts.Select(c => (double)c)),
                AnalysisMath.R(AnalysisMath.Median(Errors), 3),
                ratio,
                AnalysisMath.R(AnalysisMath.Median(HBias), 3),
                AnalysisMath.R(AnalysisMath.Median(spreads), 3),
                f3,
                a3,
                SprayAnalyzer.Verdict(ratio, Ratios.Count, config),
                Bullets.Select(b => new SprayBulletStats(
                    b.Index + 1,
                    b.Samples,
                    pattern is not null && b.Index < pattern.Length ? pattern.Up[b.Index] : null,
                    pattern is not null && b.Index < pattern.Length ? pattern.Right[b.Index] : null,
                    AnalysisMath.R(AnalysisMath.Median(b.Down), 3),
                    AnalysisMath.R(AnalysisMath.Median(b.Left), 3),
                    AnalysisMath.R(AnalysisMath.Median(b.ResUp), 3),
                    AnalysisMath.R(AnalysisMath.Median(b.ResRight), 3),
                    b.Hits,
                    AnalysisMath.Share(b.Hits, b.Samples))).ToList());
        }

        private static double Variance(List<double> xs)
        {
            var m = xs.Average();
            return xs.Sum(x => (x - m) * (x - m)) / xs.Count;
        }
    }
}
