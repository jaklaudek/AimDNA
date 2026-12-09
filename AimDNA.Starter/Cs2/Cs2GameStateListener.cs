using System.Net;
using System.Text;
using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>
/// Minimal HTTP listener for Counter-Strike 2 Game State Integration (POST JSON).
/// Place <c>gamestate_integration_*.cfg</c> in <c>.../game/csgo/cfg/</c> with the same URI/port.
/// </summary>
internal sealed class Cs2GameStateListener : IDisposable
{
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public int Port { get; }

    public DateTimeOffset LastPayloadUtc { get; private set; }

    /// <summary>
    /// True if a payload arrived within the last ~15 seconds.
    /// </summary>
    public bool IsReceiving => DateTimeOffset.UtcNow - LastPayloadUtc < TimeSpan.FromSeconds(15);

    /// <summary>
    /// Heuristic: map present with a name and phase indicates an active match context.
    /// </summary>
    public bool IsLikelyInGameplay { get; private set; }

    /// <summary>
    /// Session recording is allowed only when GSI is actively sending data and gameplay heuristics match.
    /// </summary>
    public bool CanRecordSession => IsReceiving && IsLikelyInGameplay;

    public string? LastError { get; private set; }

    public Cs2GameStateListener(int port = 3000)
    {
        Port = port;
    }

    public void Start()
    {
        Stop();

        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return;
        }

        LastError = null;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                _ = Task.Run(() => HandleRequest(ctx), ct);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void HandleRequest(HttpListenerContext ctx)
    {
        try
        {
            if (ctx.Request.HttpMethod != "POST")
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.Close();
                return;
            }

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var json = reader.ReadToEnd();
            LastPayloadUtc = DateTimeOffset.UtcNow;
            IsLikelyInGameplay = ParseInGameplay(json);
            TrackMatchEnd(ParsePhase(json));

            var buffer = Encoding.UTF8.GetBytes("ok");
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentLength64 = buffer.Length;
            ctx.Response.OutputStream.Write(buffer, 0, buffer.Length);
            ctx.Response.OutputStream.Close();
        }
        catch
        {
            try
            {
                ctx.Response.Abort();
            }
            catch
            {
                // Ignore.
            }
        }
    }

    /// <summary>Raised once when <c>map.phase</c> becomes <c>gameover</c> (the match has just ended).</summary>
    public event Action? MatchEnded;

    public string? LastPhase { get; private set; }

    private DateTimeOffset _lastMatchEndUtc = DateTimeOffset.MinValue;

    private void TrackMatchEnd(string? phase)
    {
        var previous = LastPhase;
        LastPhase = phase;
        if (!IsMatchEndTransition(previous, phase, _lastMatchEndUtc, DateTimeOffset.UtcNow))
        {
            return;
        }

        _lastMatchEndUtc = DateTimeOffset.UtcNow;
        try
        {
            MatchEnded?.Invoke();
        }
        catch
        {
            // A faulty subscriber must not break the GSI response.
        }
    }

    /// <summary>True on the first payload with phase <c>gameover</c>; payload repeats within 2 minutes are ignored.</summary>
    internal static bool IsMatchEndTransition(string? previousPhase, string? phase, DateTimeOffset lastFiredUtc, DateTimeOffset nowUtc) =>
        phase == "gameover" &&
        previousPhase != "gameover" &&
        nowUtc - lastFiredUtc > TimeSpan.FromMinutes(2);

    internal static string? ParsePhase(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("map", out var map) &&
                   map.TryGetProperty("phase", out var phase) &&
                   phase.ValueKind == JsonValueKind.String
                ? phase.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool ParseInGameplay(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("map", out var map))
            {
                return false;
            }

            if (!map.TryGetProperty("name", out var nameProp))
            {
                return false;
            }

            var name = nameProp.GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            if (!map.TryGetProperty("phase", out var phaseProp))
            {
                return true;
            }

            var phase = phaseProp.GetString() ?? "";
            return phase is "warmup" or "live" or "overtime" or "intermission" or "freezetime";
        }
        catch
        {
            return false;
        }
    }

    public void Stop()
    {
        try
        {
            _listener?.Stop();
        }
        catch
        {
            // Ignore.
        }

        try
        {
            _listener?.Close();
        }
        catch
        {
            // Ignore.
        }

        _listener = null;
        _cts?.Cancel();
        try
        {
            _loopTask?.Wait(1500);
        }
        catch
        {
            // Ignore.
        }

        _cts?.Dispose();
        _cts = null;
        _loopTask = null;
    }

    public void Dispose()
    {
        Stop();
    }
}
