using System.Net;
using System.Text;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public List<Uri> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return Task.FromResult(_respond(request));
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static string Query(HttpRequestMessage request, string name) =>
        System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)[name] ?? "";
}

public sealed class SteamWebApiTests
{
    private const string Key = "TESTKEY0123456789ABCDEF";
    private const string Auth = "ABCD-EFGHI-JKLM";

    private static async Task<NextCodeResult> Call(StubHandler handler) =>
        await new SteamWebApi(new HttpClient(handler)).GetNextMatchSharingCodeAsync(Key, "76561198294090615", Auth, SampleCodes.Premier);

    [Fact]
    public async Task SendsKeyAuthCodeSteamIdAndKnownCode()
    {
        var handler = new StubHandler(_ => StubHandler.Json("{\"result\":{\"nextcode\":\"n/a\"}}"));

        await Call(handler);

        var uri = handler.Requests.Single();
        Assert.StartsWith(SteamWebApi.Endpoint, uri.ToString());
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal(Key, query["key"]);
        Assert.Equal("76561198294090615", query["steamid"]);
        Assert.Equal(Auth, query["steamidkey"]);
        Assert.Equal(SampleCodes.Premier, query["knowncode"]);
    }

    [Fact]
    public async Task ReturnsNormalisedCodeWhenSteamKnowsAnewerMatch()
    {
        var handler = new StubHandler(_ => StubHandler.Json("{\"result\":{\"nextcode\":\"" + SampleCodes.CodeA + "\"}}"));

        var result = await Call(handler);

        Assert.Equal(NextCodeStatus.NewCode, result.Status);
        Assert.Equal(SampleCodes.CodeA, result.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted, "", NextCodeStatus.NoNewMatch)]
    [InlineData(HttpStatusCode.OK, "{\"result\":{\"nextcode\":\"n/a\"}}", NextCodeStatus.NoNewMatch)]
    [InlineData(HttpStatusCode.OK, "{\"result\":{\"nextcode\":\"\"}}", NextCodeStatus.NoNewMatch)]
    [InlineData(HttpStatusCode.PreconditionFailed, "", NextCodeStatus.BadKnownCode)]
    [InlineData(HttpStatusCode.Forbidden, "", NextCodeStatus.Unauthorized)]
    [InlineData(HttpStatusCode.Unauthorized, "", NextCodeStatus.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, "", NextCodeStatus.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, "", NextCodeStatus.Error)]
    [InlineData(HttpStatusCode.OK, "<html>", NextCodeStatus.Error)]
    [InlineData(HttpStatusCode.OK, "{\"result\":{}}", NextCodeStatus.Error)]
    [InlineData(HttpStatusCode.OK, "{\"result\":{\"nextcode\":\"CSGO-bad\"}}", NextCodeStatus.Error)]
    public async Task MapsHttpOutcomesToStatuses(HttpStatusCode http, string body, NextCodeStatus expected)
    {
        var handler = new StubHandler(_ => StubHandler.Json(body, http));

        Assert.Equal(expected, (await Call(handler)).Status);
    }

    [Fact]
    public async Task RateLimitCarriesTheRetryHint()
    {
        var handler = new StubHandler(_ =>
        {
            var response = StubHandler.Json("", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(7));
            return response;
        });

        var result = await Call(handler);

        Assert.Equal(TimeSpan.FromMinutes(7), result.RetryAfter);
    }

    [Fact]
    public async Task NetworkErrorsNeverLeakTheKeyOrAuthCode()
    {
        var handler = new StubHandler(request =>
            throw new HttpRequestException($"Connection failed for {request.RequestUri}"));

        var result = await Call(handler);

        Assert.Equal(NextCodeStatus.Error, result.Status);
        Assert.DoesNotContain(Key, result.Message);
        Assert.DoesNotContain(Auth, result.Message);
    }

    [Fact]
    public void RedactReplacesEverySecret()
    {
        var text = SteamWebApi.Redact($"https://x?key={Key}&steamidkey={Auth}", Key, Auth, "");

        Assert.DoesNotContain(Key, text);
        Assert.DoesNotContain(Auth, text);
        Assert.Contains("***", text);
    }
}

public sealed class ShareCodePollerTests
{
    private const string Steam = "76561198294090615";

    private static StubHandler Chain(params (string Known, string Next)[] links) =>
        new(request =>
        {
            var known = StubHandler.Query(request, "knowncode");
            var link = links.FirstOrDefault(l => l.Known == known);
            return link.Known is null
                ? StubHandler.Json("{\"result\":{\"nextcode\":\"n/a\"}}")
                : StubHandler.Json("{\"result\":{\"nextcode\":\"" + link.Next + "\"}}");
        });

    private static ShareCodePoller Poller(IngestFixture fixture, StubHandler handler) =>
        new(fixture.Store, fixture.Queue, new SteamWebApi(new HttpClient(handler)));

    [Fact]
    public async Task WithoutAStartingCodeNothingIsRequested()
    {
        using var fixture = new IngestFixture();
        var handler = Chain();

        var result = await Poller(fixture, handler).PollAsync("k", Steam, "a", autoApprove: false);

        Assert.Equal(NextCodeStatus.BadKnownCode, result.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task FollowsTheChainEnqueuesEveryMatchAndStoresTheLastCode()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SetChain(Steam, SampleCodes.Premier);
        var handler = Chain((SampleCodes.Premier, SampleCodes.CodeA), (SampleCodes.CodeA, SampleCodes.CodeB));

        var result = await Poller(fixture, handler).PollAsync("k", Steam, "a", autoApprove: false);

        Assert.Equal(NextCodeStatus.NoNewMatch, result.Status);
        Assert.Equal(2, result.NewJobs.Count);
        Assert.Equal(new[] { SampleCodes.CodeA, SampleCodes.CodeB }, result.NewJobs.Select(j => j.ShareCode).ToArray());
        Assert.All(result.NewJobs, j => Assert.Equal(JobStates.Discovered, j.State));
        Assert.Equal(SampleCodes.CodeB, fixture.Store.GetChain(Steam));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task AutoApproveQueuesMatchesStraightForDownload()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SetChain(Steam, SampleCodes.Premier);

        var result = await Poller(fixture, Chain((SampleCodes.Premier, SampleCodes.CodeA)))
            .PollAsync("k", Steam, "a", autoApprove: true);

        Assert.Equal(JobStates.DemoPending, result.NewJobs.Single().State);
        Assert.True(result.NewJobs.Single().Approved);
    }

    [Fact]
    public async Task PollingTwiceDoesNotDuplicateJobs()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SetChain(Steam, SampleCodes.Premier);
        var handler = Chain((SampleCodes.Premier, SampleCodes.CodeA));
        var poller = Poller(fixture, handler);

        await poller.PollAsync("k", Steam, "a", false);
        var second = await poller.PollAsync("k", Steam, "a", false);

        Assert.Empty(second.NewJobs);
        Assert.Single(fixture.Queue.List());
    }

    [Fact]
    public async Task ChainIsNotAdvancedPastAnAuthorisationFailure()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SetChain(Steam, SampleCodes.Premier);
        var handler = new StubHandler(_ => StubHandler.Json("", HttpStatusCode.Forbidden));

        var result = await Poller(fixture, handler).PollAsync("k", Steam, "a", false);

        Assert.Equal(NextCodeStatus.Unauthorized, result.Status);
        Assert.Equal(SampleCodes.Premier, fixture.Store.GetChain(Steam));
        Assert.Empty(fixture.Queue.List());
    }

    [Fact]
    public async Task EndlessChainsAreCappedPerPoll()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SetChain(Steam, SampleCodes.Premier);
        var codes = new[] { SampleCodes.CodeA, SampleCodes.CodeB };
        var calls = 0;
        var handler = new StubHandler(_ =>
            StubHandler.Json("{\"result\":{\"nextcode\":\"" + codes[calls++ % 2] + "\"}}"));

        await Poller(fixture, handler).PollAsync("k", Steam, "a", false, maxSteps: 5);

        Assert.Equal(5, handler.Requests.Count);
    }
}
