using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

internal sealed class FakeBridgeHandler : IBridgeHandler
{
    public List<BridgeConfigureRequest> Configured { get; } = new();

    public int StatusCalls;

    public Func<BridgeConfigureRequest, BridgeConfigureResult>? OnConfigure { get; set; }

    public Exception? Throw { get; set; }

    public string? ApiKey { get; set; }

    public int ApiKeyCalls;

    public Task<string?> GetApiKeyAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref ApiKeyCalls);
        return Task.FromResult(ApiKey);
    }

    public List<BridgeJobRequest> JobRequests { get; } = new();

    public Func<BridgeJobRequest, BridgeJobResult>? OnJob { get; set; }

    public Task<BridgeJobResult> JobActionAsync(BridgeJobRequest request, CancellationToken ct)
    {
        lock (JobRequests)
        {
            JobRequests.Add(request);
        }

        return Task.FromResult(OnJob?.Invoke(request) ?? new BridgeJobResult(true, 1, "ok"));
    }

    public Task<BridgeStatus> GetStatusAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref StatusCalls);
        if (Throw is not null)
        {
            throw Throw;
        }

        return Task.FromResult(new BridgeStatus(
            "1.2.3", "76561198000000001", true, false, SampleCodes.Premier, "Notify", "web",
            DateTimeOffset.UtcNow, "Kowalski", false, 4, 1, null, "brak nowych meczów", "Gotowy"));
    }

    public Task<BridgeConfigureResult> ConfigureAsync(BridgeConfigureRequest request, CancellationToken ct)
    {
        if (Throw is not null)
        {
            throw Throw;
        }

        lock (Configured)
        {
            Configured.Add(request);
        }

        return Task.FromResult(OnConfigure?.Invoke(request) ?? new BridgeConfigureResult(true, "NoNewMatch", "ok"));
    }

    public Task<BridgeUploadResult> UploadAsync(BridgeUploadRequest request, CancellationToken ct) =>
        Task.FromResult(new BridgeUploadResult(false, null, "test stub"));
}

internal sealed class BridgeFixture : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aimdna-bridge-" + Guid.NewGuid().ToString("N"));

    public BridgeFixture()
    {
        Directory.CreateDirectory(_dir);
        InfoPath = Path.Combine(_dir, "bridge.json");
        PipeName = "AimDNA.Test." + Guid.NewGuid().ToString("N");
    }

    public string InfoPath { get; }

    public string PipeName { get; }

    public FakeBridgeHandler Handler { get; } = new();

    public BridgeServer Server { get; private set; } = null!;

    public BridgeClient Client => new(InfoPath);

    public BridgeServer StartServer(string? token = null)
    {
        Server = new BridgeServer(Handler, PipeName, token, InfoPath);
        Server.Start();
        return Server;
    }

    public void WriteInfo(BridgeInfo info) =>
        File.WriteAllText(InfoPath, JsonSerializer.Serialize(info, BridgeProtocol.Json));

    public async Task<byte[]?> RawAsync(byte[] bytes)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(cts.Token);
        await pipe.WriteAsync(bytes, cts.Token);
        await pipe.FlushAsync(cts.Token);
        return await BridgeProtocol.ReadFrameAsync(pipe, cts.Token);
    }

    public static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    public void Dispose()
    {
        Server?.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temp folder cleanup is best effort.
        }
    }
}

public sealed class BridgeTests
{
    private static BridgeConfigureRequest Request(string? auth = "ABCD-EFGHI-JKLM", string? share = null, string steam = "76561198000000001") =>
        new(steam, auth, share ?? SampleCodes.Premier, null, "Kowalski");

    [Fact]
    public async Task StatusTravelsThroughThePipeWhenTheTokenMatches()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.GetStatusAsync();

        Assert.True(result.Ok);
        Assert.Equal("76561198000000001", result.Data!.SteamId);
        Assert.Equal("web", result.Data.ConfiguredVia);
        Assert.Equal(4, result.Data.MatchesInDb);
        Assert.Equal(1, fixture.Handler.StatusCalls);
    }

    [Fact]
    public async Task ApiKeyTravelsThroughThePipeWhenTheTokenMatches()
    {
        using var fixture = new BridgeFixture();
        fixture.Handler.ApiKey = "0123456789abcdef0123456789ABCDEF";
        fixture.StartServer();

        var result = await fixture.Client.GetApiKeyAsync();

        Assert.True(result.Ok);
        Assert.Equal("0123456789abcdef0123456789ABCDEF", result.Data!.ApiKey);
    }

    [Fact]
    public async Task ApiKeyIsNullWhenTheLoggerHasNone()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.GetApiKeyAsync();

        Assert.True(result.Ok);
        Assert.Null(result.Data!.ApiKey);
    }

    [Fact]
    public async Task ApiKeyWithAWrongTokenIsRefusedAndNeverReachesTheHandler()
    {
        using var fixture = new BridgeFixture();
        fixture.Handler.ApiKey = "0123456789abcdef0123456789ABCDEF";
        fixture.StartServer();
        fixture.WriteInfo(new BridgeInfo(1, fixture.PipeName, "wrong-token", Environment.ProcessId, DateTimeOffset.UtcNow));

        var result = await fixture.Client.GetApiKeyAsync();

        Assert.Equal(BridgeOutcome.Unauthorized, result.Outcome);
        Assert.Null(result.Data);
        Assert.DoesNotContain("0123456789abcdef", result.Message ?? "");
        Assert.Equal(0, fixture.Handler.ApiKeyCalls);
    }

    [Fact]
    public async Task MalformedStoredKeyIsNeverHandedOut()
    {
        using var fixture = new BridgeFixture();
        fixture.Handler.ApiKey = "not-a-key";
        fixture.StartServer();

        var result = await fixture.Client.GetApiKeyAsync();

        Assert.True(result.Ok);
        Assert.Null(result.Data!.ApiKey);
    }

    [Fact]
    public async Task InfoFilePublishesPipeTokenAndPidAndDisappearsOnShutdown()
    {
        using var fixture = new BridgeFixture();
        var server = fixture.StartServer();

        var info = JsonSerializer.Deserialize<BridgeInfo>(File.ReadAllText(fixture.InfoPath), BridgeProtocol.Json)!;
        Assert.Equal(fixture.PipeName, info.Pipe);
        Assert.Equal(server.Token, info.Token);
        Assert.Equal(Environment.ProcessId, info.Pid);
        Assert.True(server.Token.Length >= 40);

        server.Dispose();
        Assert.False(File.Exists(fixture.InfoPath));
    }

    [Fact]
    public async Task WrongTokenIsRejectedAndNeverReachesTheHandler()
    {
        using var fixture = new BridgeFixture();
        var server = fixture.StartServer();
        fixture.WriteInfo(new BridgeInfo(1, fixture.PipeName, "attacker-guess", Environment.ProcessId, DateTimeOffset.UtcNow));

        var status = await fixture.Client.GetStatusAsync();
        var configure = await fixture.Client.ConfigureAsync(Request());

        Assert.Equal(BridgeOutcome.Unauthorized, status.Outcome);
        Assert.Equal(BridgeOutcome.Unauthorized, configure.Outcome);
        Assert.Equal(0, fixture.Handler.StatusCalls);
        Assert.Empty(fixture.Handler.Configured);
        Assert.DoesNotContain(server.Token, status.Message ?? "");
    }

    [Fact]
    public async Task MissingTokenAndEmptyTokenAreRejected()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var none = await fixture.RawAsync(BridgeFixture.Frame("""{"v":1,"cmd":"status"}"""));
        var empty = await fixture.RawAsync(BridgeFixture.Frame("""{"v":1,"token":"","cmd":"status"}"""));

        Assert.Contains("unauthorized", Encoding.UTF8.GetString(none!));
        Assert.Contains("unauthorized", Encoding.UTF8.GetString(empty!));
        Assert.Equal(0, fixture.Handler.StatusCalls);
    }

    [Fact]
    public async Task UnknownCommandWithTheRightTokenIsRefusedAndWithAWrongTokenLooksUnauthorized()
    {
        using var fixture = new BridgeFixture();
        var server = fixture.StartServer();

        var right = await fixture.RawAsync(BridgeFixture.Frame($$"""{"v":1,"token":"{{server.Token}}","cmd":"format-disk"}"""));
        var wrong = await fixture.RawAsync(BridgeFixture.Frame("""{"v":1,"token":"nope","cmd":"format-disk"}"""));

        Assert.Contains("unknown_command", Encoding.UTF8.GetString(right!));
        Assert.Contains("unauthorized", Encoding.UTF8.GetString(wrong!));
    }

    [Fact]
    public async Task NoInfoFileMeansTheLoggerIsNotRunning()
    {
        using var fixture = new BridgeFixture();

        var result = await fixture.Client.GetStatusAsync();

        Assert.Equal(BridgeOutcome.NotRunning, result.Outcome);
    }

    [Fact]
    public async Task InfoFileOfADeadProcessMeansNotRunning()
    {
        using var fixture = new BridgeFixture();
        fixture.WriteInfo(new BridgeInfo(1, fixture.PipeName, "token", int.MaxValue - 7, DateTimeOffset.UtcNow));

        var result = await fixture.Client.GetStatusAsync();

        Assert.Equal(BridgeOutcome.NotRunning, result.Outcome);
    }

    [Fact]
    public async Task InfoFileWithoutAListeningPipeMeansNotRunning()
    {
        using var fixture = new BridgeFixture();
        fixture.WriteInfo(new BridgeInfo(1, fixture.PipeName, "token", Environment.ProcessId, DateTimeOffset.UtcNow));

        var result = await fixture.Client.GetStatusAsync();

        Assert.Equal(BridgeOutcome.NotRunning, result.Outcome);
    }

    [Fact]
    public async Task CorruptInfoFileMeansNotRunning()
    {
        using var fixture = new BridgeFixture();
        File.WriteAllText(fixture.InfoPath, "{ not json");

        Assert.Equal(BridgeOutcome.NotRunning, (await fixture.Client.GetStatusAsync()).Outcome);
    }

    [Fact]
    public async Task RestartedLoggerPublishesANewTokenAndTheClientFollowsIt()
    {
        using var fixture = new BridgeFixture();
        var first = fixture.StartServer();
        var firstToken = first.Token;
        Assert.True((await fixture.Client.GetStatusAsync()).Ok);
        first.Dispose();

        var second = fixture.StartServer();

        Assert.NotEqual(firstToken, second.Token);
        Assert.True((await fixture.Client.GetStatusAsync()).Ok);
    }

    [Fact]
    public async Task ClientRereadsTheInfoFileWhenItsTokenWentStale()
    {
        using var fixture = new BridgeFixture();
        var server = fixture.StartServer();
        fixture.WriteInfo(new BridgeInfo(1, fixture.PipeName, "stale", Environment.ProcessId, DateTimeOffset.UtcNow));
        var fix = Task.Run(async () =>
        {
            await Task.Delay(150);
            fixture.WriteInfo(new BridgeInfo(1, fixture.PipeName, server.Token, Environment.ProcessId, DateTimeOffset.UtcNow));
        });

        var result = await fixture.Client.GetStatusAsync();
        await fix;

        Assert.True(result.Ok);
    }

    [Fact]
    public void SecondLoggerCannotTakeOverTheSamePipe()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();
        using var intruder = new BridgeServer(new FakeBridgeHandler(), fixture.PipeName, null, Path.Combine(Path.GetTempPath(), "intruder-" + Guid.NewGuid().ToString("N") + ".json"));

        Assert.ThrowsAny<Exception>(() => intruder.Start());
    }

    [Fact]
    public async Task ConfigurePassesNormalizedValuesToTheHandler()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.ConfigureAsync(
            new BridgeConfigureRequest(" 76561198000000001 ", "abcd-efghi-jklm", "  " + SampleCodes.Premier + " ", "0123456789ABCDEF0123456789ABCDEF", "Ala\u0007 Bob", "something-else"));

        Assert.True(result.Ok);
        Assert.True(result.Data!.Saved);
        var received = Assert.Single(fixture.Handler.Configured);
        Assert.Equal("76561198000000001", received.SteamId);
        Assert.Equal("ABCD-EFGHI-JKLM", received.AuthCode);
        Assert.Equal(SampleCodes.Premier, received.ShareCode);
        Assert.Equal("0123456789ABCDEF0123456789ABCDEF", received.ApiKey);
        Assert.Equal("Ala Bob", received.Name);
        Assert.Equal("web", received.Source);
    }

    [Fact]
    public async Task ConfigureAllowsOmittingCodesTheLoggerAlreadyHas()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.ConfigureAsync(new BridgeConfigureRequest("76561198000000001", null, null, null, null));

        Assert.True(result.Ok);
        var received = Assert.Single(fixture.Handler.Configured);
        Assert.Null(received.AuthCode);
        Assert.Null(received.ShareCode);
    }

    [Theory]
    [InlineData("76561198000000001", "nope", null, "authCode")]
    [InlineData("76561198000000001", null, "CSGO-nope", "shareCode")]
    [InlineData("123", null, null, "steamId")]
    public async Task InvalidValuesAreRejectedWithFieldErrorsBeforeTheHandler(string steam, string? auth, string? share, string field)
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.ConfigureAsync(new BridgeConfigureRequest(steam, auth, share, null, null));

        Assert.Equal(BridgeOutcome.Rejected, result.Outcome);
        Assert.Contains(field, result.FieldErrors!.Keys);
        Assert.Empty(fixture.Handler.Configured);
    }

    [Fact]
    public async Task InvalidApiKeyIsRejected()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.ConfigureAsync(new BridgeConfigureRequest("76561198000000001", null, null, "short", null));

        Assert.Equal(BridgeOutcome.Rejected, result.Outcome);
        Assert.Contains("apiKey", result.FieldErrors!.Keys);
        Assert.Empty(fixture.Handler.Configured);
    }

    [Fact]
    public async Task HandlerFailureIsReportedGenericallyWithoutLeakingDetails()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();
        fixture.Handler.Throw = new InvalidOperationException("secret path C:\\Users\\x\\secrets.bin");

        var result = await fixture.Client.GetStatusAsync();

        Assert.Equal(BridgeOutcome.Error, result.Outcome);
        Assert.DoesNotContain("secrets.bin", result.Message ?? "");
    }

    [Fact]
    public async Task OversizedFrameIsDroppedAndTheServerKeepsWorking()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, BridgeProtocol.MaxFrameBytes + 1);

        var reply = await fixture.RawAsync(header);

        Assert.Null(reply);
        Assert.True((await fixture.Client.GetStatusAsync()).Ok);
        Assert.Equal(1, fixture.Handler.StatusCalls);
    }

    [Fact]
    public async Task NegativeOrZeroLengthFramesAreDropped()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        Assert.Null(await fixture.RawAsync(new byte[4]));
        var negative = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(negative, -5);
        Assert.Null(await fixture.RawAsync(negative));
        Assert.True((await fixture.Client.GetStatusAsync()).Ok);
    }

    [Fact]
    public async Task GarbageJsonAndWrongProtocolVersionAreBadRequests()
    {
        using var fixture = new BridgeFixture();
        var server = fixture.StartServer();

        var garbage = await fixture.RawAsync(BridgeFixture.Frame("this is not json"));
        var version = await fixture.RawAsync(BridgeFixture.Frame($$"""{"v":99,"token":"{{server.Token}}","cmd":"status"}"""));

        Assert.Contains("bad_request", Encoding.UTF8.GetString(garbage!));
        Assert.Contains("bad_request", Encoding.UTF8.GetString(version!));
        Assert.Equal(0, fixture.Handler.StatusCalls);
    }

    [Fact]
    public async Task ManyParallelCallsAllSucceed()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => fixture.Client.GetStatusAsync()));

        Assert.All(results, r => Assert.True(r.Ok, r.Message));
        Assert.Equal(12, fixture.Handler.StatusCalls);
    }

    [Fact]
    public void TokensAreRandomAndPipeNamesStablePerUser()
    {
        var tokens = Enumerable.Range(0, 50).Select(_ => BridgeProtocol.NewToken()).ToHashSet();

        Assert.Equal(50, tokens.Count);
        Assert.All(tokens, t => Assert.Matches("^[A-Za-z0-9_-]{40,}$", t));
        Assert.Equal(BridgeProtocol.PipeNameForCurrentUser(), BridgeProtocol.PipeNameForCurrentUser());
        Assert.StartsWith("AimDNA.Bridge.", BridgeProtocol.PipeNameForCurrentUser());
    }

    [Fact]
    public async Task ResponsesNeverContainTheTokenOrSecrets()
    {
        using var fixture = new BridgeFixture();
        var server = fixture.StartServer();

        var raw = await fixture.RawAsync(BridgeFixture.Frame($$"""{"v":1,"token":"{{server.Token}}","cmd":"status"}"""));

        var text = Encoding.UTF8.GetString(raw!);
        Assert.DoesNotContain(server.Token, text);
        Assert.DoesNotContain("authCode", text, StringComparison.Ordinal);
        Assert.Contains("hasAuthCode", text);
    }
}
