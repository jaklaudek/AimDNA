using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>Accepts multipart uploads on the server, writes files under the logger's <see cref="ManualUploads.Root"/>, then notifies the tray over the bridge.</summary>
public static class ManualMatchUploadEndpoint
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/matches/upload", async (HttpContext ctx, LoggerLinkService logger, CancellationToken ct) =>
        {
            // Belt-and-suspenders vs global Kestrel limit (CS2 demos often 200–400 MB).
            var maxBody = ManualUploads.DefaultMaxDemoBytes + (2L * ManualUploads.MaxLogBytes);
            var sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is { IsReadOnly: false })
            {
                sizeFeature.MaxRequestBodySize = maxBody;
            }

            if (!ctx.Request.HasFormContentType)
            {
                return Results.BadRequest("Oczekiwano multipart/form-data.");
            }

            var form = await ctx.Request.ReadFormAsync(ct);
            var id = ManualUploads.NewUploadId();
            var root = ManualUploads.Root();
            var dir = Path.Combine(root, id);
            Directory.CreateDirectory(dir);

            var demo = form.Files.GetFile("demo");
            if (demo is null || demo.Length == 0)
            {
                TryDeleteDir(dir);
                return Results.BadRequest("Brak pliku demo.");
            }

            if (demo.Length > ManualUploads.DefaultMaxDemoBytes)
            {
                TryDeleteDir(dir);
                return Results.BadRequest("Plik demo jest zbyt duży.");
            }

            var storedName = ManualUploads.DemoStoredName(demo.FileName);
            if (storedName is null)
            {
                TryDeleteDir(dir);
                return Results.BadRequest("Dozwolone rozszerzenia: .dem, .dem.bz2, .zip.");
            }

            var demoPath = Path.Combine(dir, storedName);
            await using (var output = File.Create(demoPath))
            {
                await demo.CopyToAsync(output, ct);
            }

            using (var check = File.OpenRead(demoPath))
            {
                var head = new byte[8];
                if (check.Read(head, 0, head.Length) < head.Length)
                {
                    TryDeleteDir(dir);
                    return Results.BadRequest("Plik demo jest za krótki.");
                }

                if (!ManualUploads.HasExpectedSignature(UploadKind.Demo, storedName, head))
                {
                    TryDeleteDir(dir);
                    return Results.BadRequest("Plik nie wygląda na demo CS2, .bz2 ani .zip.");
                }
            }

            string? mouseName = null;
            var mouse = form.Files.GetFile("mouse");
            if (mouse is { Length: > 0 })
            {
                if (mouse.Length > ManualUploads.MaxLogBytes)
                {
                    TryDeleteDir(dir);
                    return Results.BadRequest("Plik logu myszy jest zbyt duży.");
                }

                if (!ManualUploads.IsMouseLogName(mouse.FileName))
                {
                    TryDeleteDir(dir);
                    return Results.BadRequest("Log myszy musi mieć rozszerzenie .mll.gz (jak w logach V4).");
                }

                mouseName = ManualUploads.MouseFileName;
                await using (var output = File.Create(Path.Combine(dir, mouseName)))
                {
                    await mouse.CopyToAsync(output, ct);
                }
            }

            string? keyboardName = null;
            var keyboard = form.Files.GetFile("keyboard");
            if (keyboard is { Length: > 0 })
            {
                if (keyboard.Length > ManualUploads.MaxLogBytes)
                {
                    TryDeleteDir(dir);
                    return Results.BadRequest("Plik logu klawiatury jest zbyt duży.");
                }

                if (!ManualUploads.IsKeyboardLogName(keyboard.FileName))
                {
                    TryDeleteDir(dir);
                    return Results.BadRequest("Log klawiatury musi mieć rozszerzenie .csv.gz.");
                }

                keyboardName = ManualUploads.KeyboardFileName;
                await using (var output = File.Create(Path.Combine(dir, keyboardName)))
                {
                    await keyboard.CopyToAsync(output, ct);
                }
            }

            DateTimeOffset? fileTime = null;
            var ft = form["fileTimeUtc"].ToString();
            if (!string.IsNullOrWhiteSpace(ft) &&
                DateTimeOffset.TryParse(ft, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                fileTime = parsed;
            }

            var uploader = form["uploaderSteamId"].ToString().Trim();
            ulong? uploaderId = null;
            if (!string.IsNullOrEmpty(uploader) && SteamInputs.TryParseSteamId64(uploader, out var sid))
            {
                uploaderId = sid;
            }

            var forcePlayer = form["forcePlayerChoice"].ToString().Trim();
            var forcePlayerChoice = forcePlayer is "1" or "true" or "on" or "yes";

            var bridgeReq = new BridgeUploadRequest(
                id,
                storedName,
                mouseName,
                keyboardName,
                ManualUploads.SafeDisplayName(demo.FileName),
                fileTime,
                uploaderId?.ToString(CultureInfo.InvariantCulture),
                forcePlayerChoice);

            var (ok, message, jobId) = await logger.UploadMatchAsync(bridgeReq, ct);
            if (!ok)
            {
                TryDeleteDir(dir);
                return Results.Json(new { ok, message });
            }

            return Results.Json(new { ok, message, jobId });
        }).DisableAntiforgery().RejectCrossSite().WithTags("matches");
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}
