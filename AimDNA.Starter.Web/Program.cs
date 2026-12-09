using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using AimDNA.Ingest;
using AimDNA.Starter.Web;
using AimDNA.Starter.Web.Components;

// Skipped under the test host so test runs never touch the real %LOCALAPPDATA%.
if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "AimDNA.Starter.Web")
{
    AppDataPaths.MigrateLegacy();
}

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment())
{
    // Outside Development the framework assets (_framework/blazor.web.js) are only found when the
    // static web asset manifest is loaded explicitly; no-op for published output.
    builder.WebHost.UseStaticWebAssets();
}

// CS2 demos are routinely 200–400+ MB. Kestrel defaults (~30 MB) and FormOptions (~128 MB) reject
// the Blazor → /api/matches/upload POST with HttpRequestException "Error while copying content to a stream."
var maxUploadBytes = ManualUploads.DefaultMaxDemoBytes + (2L * ManualUploads.MaxLogBytes);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = maxUploadBytes;
});
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = maxUploadBytes;
});

builder.Services.AddSingleton<ReportCatalogService>();
builder.Services.AddSingleton<FeaturesCatalogService>();
builder.Services.AddSingleton<FeatureDashboardService>();
builder.Services.AddSingleton<TrainingGoalsService>();
builder.Services.AddSingleton<WeeklyReportService>();
builder.Services.AddSingleton<MapCatalogService>();
builder.Services.AddSingleton<CsIconCatalog>();
builder.Services.AddSingleton<WeaponImageCache>();
builder.Services.AddSingleton<SkinMetaCache>();
builder.Services.AddSingleton<MatchEventsService>();
builder.Services.AddSingleton<MatchMomentsService>();
builder.Services.AddSingleton<RoundReplayService>();
builder.Services.AddSingleton<MatchExportService>();
builder.Services.AddSingleton<MatchTrendService>();
builder.Services.Configure<SteamWebOptions>(builder.Configuration.GetSection("Steam"));
// Named client for Steam/bridge singletons. Scoped HttpClient below is for Blazor pages (own BaseAddress).
// RemoveAllLoggers: factory's logging handler would write request URLs, which carry the API key.
builder.Services.AddHttpClient(LoggerLinkService.HttpClientName, client =>
{
    // Skin meta may pull ByMyKel + Valve polish tokens (~few MB) on first boot.
    client.Timeout = TimeSpan.FromSeconds(90);
}).RemoveAllLoggers();
builder.Services.AddSingleton<SteamKeyProvider>();
builder.Services.AddSingleton(sp => new SteamOpenId(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(LoggerLinkService.HttpClientName),
    sp.GetRequiredService<IOptions<SteamWebOptions>>().Value.OpenIdEndpoint));
builder.Services.AddSingleton(sp =>
{
    var steam = sp.GetRequiredService<IOptions<SteamWebOptions>>().Value;
    return new SteamProfileApi(
        sp.GetRequiredService<IHttpClientFactory>().CreateClient(LoggerLinkService.HttpClientName),
        steam.ApiBaseUrl,
        steam.CommunityBaseUrl);
});
builder.Services.AddSingleton<SteamProfileService>();
builder.Services.AddSingleton<SteamAuthService>();
builder.Services.AddSingleton<SteamInventoryService>();
builder.Services.AddSingleton<LoggerLinkService>();
builder.Services.AddScoped(sp =>
{
    var nav = sp.GetRequiredService<NavigationManager>();
    // Large demos over localhost still need headroom (SignalR read + multipart POST).
    return new HttpClient
    {
        BaseAddress = new Uri(nav.BaseUri),
        Timeout = TimeSpan.FromMinutes(30)
    };
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "aimdna.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true;
        options.LoginPath = "/auth/steam/login";
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddHubOptions(options =>
    {
        // InputFile already chunks within this size; raise slightly for file-list metadata.
        // Long ClientTimeout: streaming a 300+ MB dem over the circuit can take minutes.
        options.MaximumReceiveMessageSize = 64 * 1024;
        options.ClientTimeoutInterval = TimeSpan.FromMinutes(15);
        options.HandshakeTimeout = TimeSpan.FromSeconds(30);
    });

var app = builder.Build();
app.MapStaticAssets();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
    SteamAuthEndpoints.Map(app);
    ManualMatchUploadEndpoint.Map(app);

// Block until skin rarity index is ready so the first scoreboard paint has glow.
await app.Services.GetRequiredService<SkinMetaCache>().EnsureLoadedAsync();

app.MapGet("/api/reports", (ReportCatalogService catalog) =>
{
    return Results.Ok(catalog.GetSummaries());
});

app.MapGet("/api/reports/{reportId}", (string reportId, ReportCatalogService catalog) =>
{
    var report = catalog.GetReport(reportId);
    return report is null ? Results.NotFound() : Results.Ok(report);
});

app.MapGet("/api/features", (FeatureDashboardService dashboard) =>
    Results.Ok(dashboard.GetSessions()));

app.MapGet("/api/features/{sessionId}/sync", (string sessionId, FeatureDashboardService dashboard) =>
{
    var sync = dashboard.GetSyncReport(sessionId);
    return sync is null ? Results.NotFound() : Results.Ok(sync);
});

app.MapGet("/api/features/{sessionId}/combat", (string sessionId, FeatureDashboardService dashboard) =>
{
    var combat = dashboard.GetCombatSummary(sessionId);
    return combat is null ? Results.NotFound() : Results.Ok(combat);
});

app.MapGet("/api/features/{sessionId}/radar", (string sessionId, FeatureDashboardService dashboard) =>
{
    var radar = dashboard.GetProfileRadar(sessionId);
    return radar is null ? Results.NotFound() : Results.Ok(radar);
});

app.MapGet("/api/features/{sessionId}/rounds", (string sessionId, MatchEventsService events) =>
    Results.Ok(events.GetRounds(sessionId)));

app.MapGet("/api/features/{sessionId}/rounds/{roundNumber:int}/timeline", (string sessionId, int roundNumber, MatchEventsService events) =>
{
    var timeline = events.GetRoundTimeline(sessionId, roundNumber);
    return timeline is null ? Results.NotFound() : Results.Ok(timeline);
});

PanelEndpoints.Map(app);

// Raport tygodniowy jako JSON (krótkie podsumowanie + nagłówki), np. do testów lub innych klientów.
app.MapGet("/api/weekly-report", (string? week, WeeklyReportService reports) =>
{
    DateOnly? day = DateOnly.TryParse(week, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    var r = reports.Build(day).Report;
    return Results.Json(new
    {
        weekStart = r.WeekStart,
        isoWeek = r.IsoWeek,
        matches = r.Matches.Count,
        r.Wins,
        r.Losses,
        r.Draws,
        summary = WeeklyReports.ShortSummary(r),
        r.Headlines,
        best = r.Best?.Match.SessionId,
        worst = r.Worst?.Match.SessionId,
        archetype = new { r.Archetype.Current, r.Archetype.Previous, r.Archetype.Changed },
        trends = r.Trends.Where(t => t.ThisWeek is not null).Select(t => new { t.Definition.Id, t.ThisWeek, t.Reference, t.Delta, direction = t.Direction.ToString() }),
        goals = r.Goals.Select(g => new { g.Goal.Id, change = g.Change.ToString(), before = g.Before.MatchesMet, after = g.After.MatchesMet })
    });
});

app.MapGet("/api/features/{sessionId}/heatmap", (string sessionId, MatchEventsService events) =>
{
    var heatmap = events.GetHeatmap(sessionId);
    return heatmap is null ? Results.NotFound() : Results.Ok(heatmap);
});

app.MapGet("/api/features/{sessionId}/scoreboard", (string sessionId, MatchEventsService events) =>
{
    var score = events.GetScoreboard(sessionId);
    return score is null ? Results.NotFound() : Results.Ok(score);
});

app.MapGet("/api/features/{sessionId}/best-performer", (string sessionId, FeatureDashboardService dashboard) =>
{
    var best = dashboard.GetBestPerformer(sessionId);
    return best is null ? Results.NotFound() : Results.Ok(best);
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapGet("/", () => Results.Redirect("/blazor"));
// The old static panel (wwwroot/index.html + app.js) is retired: Blazor is the only dashboard.
// Unknown page URLs go to /blazor; unknown /api routes stay 404.
app.MapFallback("{*path:nonfile}", (HttpContext ctx) =>
    ctx.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.Redirect("/blazor"));
app.Run();

public partial class Program;
