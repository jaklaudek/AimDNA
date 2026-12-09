using System.Globalization;
using System.Security.Cryptography;
using AimDNA.Ingest;

namespace AimDNA.Starter;

internal sealed class PipelineRequest
{
    public string? DemoPath { get; init; }

    /// <summary>Already parsed demo JSON (legacy sessions); skips the Go parser.</summary>
    public string? ParsedJsonPath { get; init; }

    public required string WorkDirectory { get; init; }
    public required string LogsDirectory { get; init; }
    public ulong? LocalSteamId { get; init; }
    public long? MatchId { get; init; }
    public ulong? ReservationId { get; init; }
    public uint? TvPort { get; init; }
    public string? ShareCodeText { get; init; }
    public DateTimeOffset? MatchEndUtc { get; init; }

    /// <summary>
    /// Valve's <c>matchtime</c> (GC / .dem.info) marks the start of the match (it precedes the demo's first tick by a few minutes),
    /// so the end is derived from it plus the demo length. Ignored when <see cref="MatchEndUtc"/> is known.
    /// </summary>
    public DateTimeOffset? MatchStartUtc { get; init; }

    public string Source { get; init; } = "steam";
    public bool AnonymizeOthers { get; init; }
    public int LogRetentionDays { get; init; } = 30;

    /// <summary><see cref="MatchSubjects.Other"/> when the analysed player is not the application owner (manual upload).</summary>
    public string? Subject { get; init; }

    /// <summary>SteamID64 of the player to analyse (manual upload with player choice).</summary>
    public string? AnalysedSteamId { get; init; }

    public string? MouseLogPath { get; init; }
    public string? KeyboardLogPath { get; init; }

    /// <summary>Existing cs2_features_*.json (legacy migration); the features pipeline is not re-run.</summary>
    public string? ExistingFeaturesPath { get; init; }
}

internal sealed record PipelineResult(
    long MatchId,
    string SyncStatus,
    string? SyncDetail,
    string? ParsedJsonPath,
    string? UsedMouseLog,
    MatchRowCounts Counts);

/// <summary>demo → Go parser → slim document → pairing with logs → features/profile → SQLite.</summary>
internal sealed class IngestPipeline
{
    private readonly MatchStore _store;
    private readonly Cs2GoDemoParserService _parser = new();
    private readonly Action<string> _step;

    public IngestPipeline(MatchStore store, Action<string>? step = null)
    {
        _store = store;
        _step = step ?? (_ => { });
    }

    public async Task<PipelineResult> RunAsync(PipelineRequest request, CancellationToken ct = default)
    {
        Directory.CreateDirectory(request.WorkDirectory);

        string parsedPath;
        if (!string.IsNullOrWhiteSpace(request.ParsedJsonPath))
        {
            parsedPath = request.ParsedJsonPath;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.DemoPath) || !File.Exists(request.DemoPath))
            {
                throw new FileNotFoundException("Brak pliku demo do przetworzenia.", request.DemoPath);
            }

            _step("parse");
            parsedPath = await _parser.ParseToJsonAsync(request.DemoPath, request.WorkDirectory, ct).ConfigureAwait(false);
        }

        _step("slim");
        var slim = SlimDemo.ExtractFromFile(parsedPath);
        var subjectSteam = ParseSteamId(request.AnalysedSteamId) ?? request.LocalSteamId;
        var preliminary = MatchAnalyzer.Analyze(slim, subjectSteam);
        var duration = TimeSpan.FromSeconds(preliminary.PlaybackSeconds is > 60 ? preliminary.PlaybackSeconds.Value : 30 * 60);
        var endUtc = request.MatchEndUtc
                     ?? (request.MatchStartUtc is { } matchStart ? (DateTimeOffset?)(matchStart + duration) : null)
                     ?? (request.DemoPath is not null && File.Exists(request.DemoPath)
                         ? new DateTimeOffset(File.GetLastWriteTimeUtc(request.DemoPath), TimeSpan.Zero)
                         : DateTimeOffset.UtcNow);

        _step("pair");
        var pairing = ResolveLogs(request, endUtc, duration);
        // Manual uploads often pass the browser's file last-modified as MatchEndUtc.
        // For CS2 that is usually when the .dem finished downloading — hours after the
        // real match — so prefer the mouse-log epoch end when the user attached logs.
        if (pairing.Chosen is { } chosenLogs && !string.IsNullOrWhiteSpace(request.MouseLogPath))
        {
            endUtc = chosenLogs.EndUtc;
        }

        string featuresJson;
        string status;
        string? detail = null;
        string? usedMouse = pairing.Chosen?.MousePath;
        string? replayJson = null;

        if (request.ExistingFeaturesPath is not null)
        {
            featuresJson = await File.ReadAllTextAsync(request.ExistingFeaturesPath, ct).ConfigureAwait(false);
            var existing = FeaturesSummary.Parse(featuresJson);
            status = existing.SyncPassed ? SyncStatuses.Ok : SyncStatuses.SyncFailed;
            detail = existing.SyncFailureReason;
        }
        else if (pairing.Chosen is null)
        {
            var steamForDemo = request.Source == JobSources.Manual ? subjectSteam : request.LocalSteamId;
            featuresJson = FeaturesSummary.BuildDemoOnlyDocument(preliminary.MapName, preliminary.LocalName, steamForDemo, "no_input_logs");
            status = SyncStatuses.NoLogs;
            detail = request is { Source: JobSources.Manual, Subject: MatchSubjects.Other } && string.IsNullOrWhiteSpace(request.MouseLogPath)
                ? "Analiza tylko z demo (wgranie ręczne bez logów myszy) — profil demonstracyjny, nie wpływa na Twój archetyp."
                : pairing.Reason;
        }
        else
        {
            _step("features");
            try
            {
                var output = await RunFeaturesAsync(request, pairing.Chosen, parsedPath, ct).ConfigureAwait(false);
                replayJson = TryBuildReplay(output.SeriesCsvPath);
                featuresJson = await File.ReadAllTextAsync(output.FeaturesPath, ct).ConfigureAwait(false);
                status = output.Report.SyncPassed ? SyncStatuses.Ok : SyncStatuses.SyncFailed;
                detail = output.Report.SyncPassed ? null : output.Report.SyncReport?.FailureReason ?? "Synchronizacja logów z demo nie przeszła bramek jakości.";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                featuresJson = FeaturesSummary.BuildDemoOnlyDocument(preliminary.MapName, preliminary.LocalName, subjectSteam ?? request.LocalSteamId, "sync_failed");
                status = SyncStatuses.SyncFailed;
                detail = ex.Message;
            }
        }

        _step("store");
        var summary = FeaturesSummary.Parse(featuresJson);
        var localSteam = summary.LocalSteamId ?? subjectSteam ?? request.LocalSteamId;
        var analysis = MatchAnalyzer.Analyze(slim, localSteam);

        var anonymized = false;
        if (request.AnonymizeOthers && localSteam is { } local && analysis.Players.Count > 0)
        {
            var anon = new Anonymizer(local, analysis.Players.Select(p => (ulong.Parse(p.SteamId, CultureInfo.InvariantCulture), p.Name)));
            slim = anon.Apply(slim);
            featuresJson = anon.Apply(featuresJson);
            analysis = MatchAnalyzer.Analyze(slim, localSteam);
            anonymized = true;
            summary = FeaturesSummary.Parse(featuresJson);
        }

        var matchId = request.MatchId ?? SyntheticMatchId(request, slim);
        var write = new MatchWrite
        {
            Id = matchId,
            ReservationId = request.ReservationId,
            TvPort = request.TvPort,
            ShareCode = request.ShareCodeText,
            MapName = analysis.MapName,
            Mode = analysis.Mode,
            StartedUtc = endUtc - duration,
            EndedUtc = endUtc,
            ScoreLocal = analysis.ScoreLocal,
            ScoreEnemy = analysis.ScoreEnemy,
            LocalSideStart = analysis.LocalSideStart,
            Result = analysis.Result,
            LocalPlayerName = analysis.LocalName ?? summary.LocalName,
            LocalSteamId = localSteam?.ToString(CultureInfo.InvariantCulture),
            DemoSha256 = await Sha256Async(request.DemoPath, ct).ConfigureAwait(false),
            InputLogSessionGuid = pairing.Chosen?.SessionGuid.ToString("N"),
            HasInputLogs = pairing.Chosen is not null || request.ExistingFeaturesPath is not null,
            SyncStatus = status,
            SyncDetail = detail,
            Overall = summary.Overall,
            Archetype = summary.Archetype,
            Anonymized = anonymized,
            SchemaVersion = 1,
            Source = request.Source,
            Subject = string.IsNullOrWhiteSpace(request.Subject) ? MatchSubjects.Owner : request.Subject,
            FeaturesJson = featuresJson,
            ReplayJson = replayJson,
            SlimJson = slim,
            FeaturesSchemaVersion = summary.SchemaVersion,
            ConfigSchemaVersion = summary.ConfigSchemaVersion,
            ProfileJson = summary.ProfileJson,
            SummaryJson = summary.ToSummaryJson()
        };
        write.Players.AddRange(analysis.Players);
        write.Rounds.AddRange(analysis.Rounds);
        write.Events.AddRange(analysis.Events);
        foreach (var (key, value) in summary.Metrics)
        {
            write.Metrics[key] = value;
        }

        if (analysis.Players.FirstOrDefault(p => p.IsLocal) is { } me)
        {
            AddMetric(write, "demo.kills", me.Kills);
            AddMetric(write, "demo.deaths", me.Deaths);
            AddMetric(write, "demo.adr", me.Adr);
            AddMetric(write, "demo.hs_percent", me.HsPercent);
        }

        _store.SaveMatch(write);

        if (pairing.Chosen is { } logs)
        {
            _store.UpsertSession(logs.SessionGuid.ToString("N"), logs.StartUtc, logs.EndUtc, logs.MousePath, logs.KeyboardPath);
            if (request.LogRetentionDays > 0)
            {
                _store.MarkSessionIngested(logs.SessionGuid.ToString("N"), matchId, DateTimeOffset.UtcNow.AddDays(request.LogRetentionDays));
            }
        }

        return new PipelineResult(matchId, status, detail, parsedPath, usedMouse, _store.CountRows(matchId));
    }

    private static void AddMetric(MatchWrite write, string name, double? value)
    {
        if (value is { } v)
        {
            write.Metrics[name] = v;
        }
    }

    private static void AddMetric(MatchWrite write, string name, int? value) =>
        AddMetric(write, name, value is null ? null : (double?)value.Value);

    private static LogPairingResult ResolveLogs(PipelineRequest request, DateTimeOffset endUtc, TimeSpan duration)
    {
        if (!string.IsNullOrWhiteSpace(request.MouseLogPath))
        {
            var bounds = Cs2FusionService.ReadMouseSessionBounds(request.MouseLogPath);
            var start = bounds.EpochStartMs is { } s ? DateTimeOffset.FromUnixTimeMilliseconds(s) : endUtc - duration;
            var end = bounds.EpochEndMs is { } e ? DateTimeOffset.FromUnixTimeMilliseconds(e) : endUtc;
            return new LogPairingResult(
                new LogCandidate(request.MouseLogPath, request.KeyboardLogPath, bounds.SessionGuid, start, end), 0, null);
        }

        var candidates = new List<LogCandidate>();
        if (Directory.Exists(request.LogsDirectory))
        {
            var from = endUtc - duration - TimeSpan.FromHours(12);
            var to = endUtc + TimeSpan.FromHours(12);
            foreach (var mouse in Directory.EnumerateFiles(request.LogsDirectory, "mouse_log_*.mll.gz"))
            {
                var written = new DateTimeOffset(File.GetLastWriteTimeUtc(mouse), TimeSpan.Zero);
                if (written < from || written > to)
                {
                    continue;
                }

                try
                {
                    var bounds = Cs2FusionService.ReadMouseSessionBounds(mouse);
                    if (bounds.EpochStartMs is not { } s || bounds.EpochEndMs is not { } e)
                    {
                        continue;
                    }

                    var keyboard = Directory
                        .EnumerateFiles(request.LogsDirectory, $"keyboard_log_{bounds.SessionGuid:N}_*.csv.gz")
                        .FirstOrDefault();
                    candidates.Add(new LogCandidate(
                        mouse, keyboard, bounds.SessionGuid,
                        DateTimeOffset.FromUnixTimeMilliseconds(s), DateTimeOffset.FromUnixTimeMilliseconds(e)));
                }
                catch
                {
                    // Unreadable/in-progress log: not a candidate.
                }
            }
        }

        return LogPairing.PickBest(candidates, endUtc, duration);
    }

    private static async Task<FeaturesPipelineOutput> RunFeaturesAsync(
        PipelineRequest request,
        LogCandidate logs,
        string parsedPath,
        CancellationToken ct)
    {
        var featuresPlayer = ParseSteamId(request.AnalysedSteamId) ?? request.LocalSteamId;
        // PairIntegrityChecker compares this window to the mouse-log epochs. Using the
        // demo/file-mtime window fails for manual uploads (download time ≠ match time).
        // LogPairing.PickBest already validated auto-picked logs against the demo window;
        // for explicit MouseLogPath the user asserted the pair. SessionId still must match.
        var manifest = new PairManifest
        {
            SessionId = logs.SessionGuid,
            LocalPlayerSteamId = featuresPlayer,
            ParsedDemoJsonPath = parsedPath,
            DemoPath = request.DemoPath,
            MouseLogPath = logs.MousePath,
            KeyboardLogPath = logs.KeyboardPath,
            SessionStartUtc = logs.StartUtc - LogPairing.Slack,
            SessionEndUtc = logs.EndUtc + LogPairing.Slack,
            Notes = "Created by automatic ingest."
        };
        var config = FeatureConfig.Default;
        var req = new ReactionTimePipelineRequest
        {
            ParsedDemoJsonPath = parsedPath,
            MouseLogPath = logs.MousePath,
            KeyboardLogPath = logs.KeyboardPath,
            OutputDirectory = request.WorkDirectory,
            LocalPlayerSteamId = featuresPlayer,
            Manifest = manifest,
            RequireIntegrityPass = true,
            FeatureConfig = config
        };
        // Series CSV feeds the dashboard round replay (ReplayTrack); it stays in the work directory.
        return await new FeaturesPipeline().RunAsync(req, config, writeSeriesCsv: true, ct).ConfigureAwait(false);
    }

    /// <summary>Movement + mouse track for the 2D round replay; a failure here must not fail the import.</summary>
    private static string? TryBuildReplay(string? seriesPath)
    {
        if (string.IsNullOrWhiteSpace(seriesPath) || !File.Exists(seriesPath))
        {
            return null;
        }

        try
        {
            return ReplayTrack.FromSeriesCsvFile(seriesPath)?.ToJson();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private static async Task<string?> Sha256Async(string? path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    /// <summary>Negative id derived from the content, for matches whose real Valve match id is unknown.</summary>
    internal static long SyntheticMatchId(PipelineRequest request, string slimJson)
    {
        var key = request.DemoPath is not null && File.Exists(request.DemoPath)
            ? $"{new FileInfo(request.DemoPath).Length}|{Path.GetFileName(request.DemoPath)}|{slimJson.Length}"
            : $"{request.ParsedJsonPath}|{slimJson.Length}";
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return -(long)(BitConverter.ToUInt64(hash, 0) >> 1) - 1;
    }

    private static ulong? ParseSteamId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !ulong.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        return id;
    }
}
