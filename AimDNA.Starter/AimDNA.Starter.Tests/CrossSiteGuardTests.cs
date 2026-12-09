using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using AimDNA.Starter.Web;

namespace AimDNA.Starter.Tests;

public sealed class CrossSiteGuardTests : IClassFixture<WebFixture>
{
    private readonly WebFixture _web;

    public CrossSiteGuardTests(WebFixture web) => _web = web;

    private static HttpRequest Request(string host, params (string Name, string Value)[] headers)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Host = new HostString(host);
        foreach (var (name, value) in headers)
        {
            ctx.Request.Headers[name] = value;
        }

        return ctx.Request;
    }

    [Fact]
    public void No_browser_headers_is_allowed_for_server_side_blazor_client() =>
        Assert.False(CrossSiteGuard.IsCrossSite(Request("localhost:5013")));

    [Theory]
    [InlineData("same-origin")]
    [InlineData("none")]
    public void Same_origin_fetch_metadata_is_allowed(string site) =>
        Assert.False(CrossSiteGuard.IsCrossSite(Request("localhost:5013", ("Sec-Fetch-Site", site))));

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public void Foreign_fetch_metadata_is_rejected(string site) =>
        Assert.True(CrossSiteGuard.IsCrossSite(Request("localhost:5013", ("Sec-Fetch-Site", site))));

    [Fact]
    public void Matching_origin_is_allowed() =>
        Assert.False(CrossSiteGuard.IsCrossSite(Request("localhost:5013", ("Origin", "http://localhost:5013"))));

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost:9999")]
    [InlineData("null")]
    [InlineData("not a url")]
    public void Foreign_or_malformed_origin_is_rejected(string origin) =>
        Assert.True(CrossSiteGuard.IsCrossSite(Request("localhost:5013", ("Origin", origin))));

    [Fact]
    public async Task Upload_endpoint_answers_403_to_cross_site_post()
    {
        using var client = _web.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/matches/upload")
        {
            Content = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "demo", "x.dem" } }
        };
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Upload_endpoint_still_reaches_handler_without_browser_headers()
    {
        using var client = _web.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/matches/upload")
        {
            Content = new StringContent("x")
        };

        var response = await client.SendAsync(request);

        // Handler's own validation (not multipart), proving the guard let the request through.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
