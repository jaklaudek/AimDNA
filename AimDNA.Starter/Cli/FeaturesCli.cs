namespace AimDNA.Starter;

/// <summary>
/// CLI:
/// <list type="bullet">
/// <item><c>features (rt pair arguments) [--config &lt;json&gt;] [--series-csv]</c> — one pair given by paths;</item>
/// <item><c>features (--manifest &lt;json&gt;)… [--batch &lt;dir&gt;] --out &lt;dir&gt; [--config] [--series-csv] [--steam &lt;id&gt;]
/// [--allow-integrity-fail]</c> — pairs from manifests (relative paths resolved against the manifest), summary CSV;</item>
/// <item><c>features init-manifest --mouse &lt;log&gt; (--demo-json | --demo) [--keyboard] [--steam] [--participant &lt;id&gt;]
/// --write &lt;json&gt;</c> — manifest for an existing pair (SessionId read from the mouse log).</item>
/// </list>
/// </summary>
internal static class FeaturesCli
{
    public static int Run(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "init-manifest")
            {
                return InitManifest(args.Skip(1).ToArray());
            }

            string? configPath = null;
            string? batchDir = null;
            var seriesCsv = false;
            var manifests = new List<string>();
            var rest = new List<string>();
            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value after {args[i]}");
                switch (args[i])
                {
                    case "--config":
                        configPath = Next();
                        break;
                    case "--series-csv":
                        seriesCsv = true;
                        break;
                    case "--manifest":
                        manifests.Add(Next());
                        break;
                    case "--batch":
                        batchDir = Next();
                        break;
                    default:
                        rest.Add(args[i]);
                        break;
                }
            }

            var config = FeatureConfig.Load(configPath);
            var pathMode = rest.Contains("--mouse");
            if (!pathMode && (manifests.Count > 0 || batchDir is not null))
            {
                return RunBatch(manifests, batchDir, rest, config, seriesCsv);
            }

            if (manifests.Count > 1 || batchDir is not null)
            {
                throw new ArgumentException("--batch / several --manifest cannot be combined with --mouse.");
            }

            if (manifests.Count == 1)
            {
                rest.AddRange(new[] { "--manifest", manifests[0] });
            }

            return RunSingle(Program.ParseRtArgs(rest.ToArray()), config, seriesCsv);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int RunSingle(Program.RtCliOptions opts, FeatureConfig config, bool seriesCsv)
    {
        PairManifest? manifest = null;
        if (!string.IsNullOrWhiteSpace(opts.ManifestPath))
        {
            manifest = PairManifest.LoadAsync(opts.ManifestPath).GetAwaiter().GetResult();
        }

        var request = new ReactionTimePipelineRequest
        {
            DemoPath = opts.DemoPath,
            ParsedDemoJsonPath = opts.DemoJsonPath,
            MouseLogPath = opts.MousePath,
            KeyboardLogPath = opts.KeyboardPath,
            OutputDirectory = opts.OutDir,
            LocalPlayerSteamId = opts.SteamId,
            Manifest = manifest,
            RequireIntegrityPass = !opts.AllowIntegrityFail,
            FeatureConfig = config
        };

        var output = new FeaturesPipeline().RunAsync(request, config, seriesCsv).GetAwaiter().GetResult();
        Console.WriteLine(output.FeaturesPath);
        if (output.SeriesCsvPath is not null)
        {
            Console.WriteLine(output.SeriesCsvPath);
        }

        Console.WriteLine(StatusLine(output.Report));
        return output.Report.SyncPassed ? 0 : 2;
    }

    private static int RunBatch(List<string> manifests, string? batchDir, List<string> rest, FeatureConfig config, bool seriesCsv)
    {
        string? outDir = null;
        ulong? steam = null;
        var allowIntegrityFail = false;
        for (var i = 0; i < rest.Count; i++)
        {
            switch (rest[i])
            {
                case "--out" when i + 1 < rest.Count:
                    outDir = rest[++i];
                    break;
                case "--steam" when i + 1 < rest.Count:
                    steam = ulong.TryParse(rest[++i], out var sid) ? sid : throw new ArgumentException("Invalid --steam value.");
                    break;
                case "--allow-integrity-fail":
                    allowIntegrityFail = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete argument in manifest mode: {rest[i]}");
            }
        }

        if (batchDir is not null)
        {
            manifests.AddRange(FeaturesBatch.FindManifests(batchDir));
        }

        if (manifests.Count == 0)
        {
            throw new ArgumentException("No pair manifests found.");
        }

        outDir ??= batchDir ?? Path.GetDirectoryName(Path.GetFullPath(manifests[0]))!;
        var items = FeaturesBatch.RunAsync(manifests, outDir, config, seriesCsv, !allowIntegrityFail, steam).GetAwaiter().GetResult();
        foreach (var item in items)
        {
            Console.WriteLine($"{item.Name}: {item.Status}" +
                              (item.Report is null ? $" ({item.Error})" : " " + StatusLine(item.Report)));
        }

        Console.WriteLine(Path.Combine(outDir, FeaturesBatch.SummaryCsvName));
        return items.Any(i => i.Status == "error") ? 3 : items.All(i => i.Status == "ok") ? 0 : 2;
    }

    private static int InitManifest(string[] args)
    {
        string? write = null;
        string? participant = null;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--write" when i + 1 < args.Length:
                    write = args[++i];
                    break;
                case "--participant" when i + 1 < args.Length:
                    participant = args[++i];
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(write))
        {
            throw new ArgumentException("init-manifest needs --write <manifest.json>.");
        }

        var opts = Program.ParseRtArgs(rest.ToArray());
        var mouse = Path.GetFullPath(opts.MousePath);
        var (sessionGuid, startMs, endMs) = Cs2FusionService.ReadMouseSessionBounds(mouse);
        var manifest = new PairManifest
        {
            SessionId = sessionGuid,
            ParticipantId = participant,
            LocalPlayerSteamId = opts.SteamId,
            DemoPath = opts.DemoPath is null ? null : Path.GetFullPath(opts.DemoPath),
            ParsedDemoJsonPath = opts.DemoJsonPath is null ? null : Path.GetFullPath(opts.DemoJsonPath),
            MouseLogPath = mouse,
            KeyboardLogPath = opts.KeyboardPath is null ? null : Path.GetFullPath(opts.KeyboardPath),
            SessionStartUtc = startMs is long s ? DateTimeOffset.FromUnixTimeMilliseconds(s) : null,
            SessionEndUtc = endMs is long e ? DateTimeOffset.FromUnixTimeMilliseconds(e) : null,
            Notes = "Created by features init-manifest for an existing pair."
        };
        manifest.SaveAsync(write).GetAwaiter().GetResult();
        Console.WriteLine(Path.GetFullPath(write));
        return 0;
    }

    private static string StatusLine(MatchFeaturesReport report)
    {
        var v = report.ViewValidation;
        var profile = report.Profile;
        var profileText = profile is null
            ? "Profile=n/a"
            : $"ProfileOverall={profile.Overall:F1} Archetype={profile.Archetype} Tilt={profile.TiltMeter:F1}";
        return $"SyncPassed={report.SyncPassed} ViewValidation={(v is null ? "n/a" : v.Passed ? "pass" : "fail")} " +
               $"{profileText} Flags=[{string.Join(",", report.QualityFlags)}]";
    }
}
