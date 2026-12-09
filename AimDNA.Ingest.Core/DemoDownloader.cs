using System.Net;
using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.BZip2;

namespace AimDNA.Ingest;

public sealed class DemoGoneException : Exception
{
    public DemoGoneException(string message) : base(message)
    {
    }
}

public sealed record DownloadResult(string DemoPath, long CompressedBytes, long DemoBytes, bool Md5Verified);

/// <summary>Downloads <c>replay*.valve.net/…dem.bz2</c> and unpacks it next to <c>destination</c> atomically.</summary>
public sealed class DemoDownloader
{
    private readonly HttpClient _http;

    public DemoDownloader(HttpClient http)
    {
        _http = http;
    }

    /// <summary>Only Valve's replay CDN is ever contacted, whatever a local .dem.info claims.</summary>
    public static bool IsAllowedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        uri.Host.StartsWith("replay", StringComparison.OrdinalIgnoreCase) &&
        uri.Host.EndsWith(".valve.net", StringComparison.OrdinalIgnoreCase);

    public async Task<DownloadResult> DownloadAsync(string url, string destinationDem, CancellationToken ct = default)
    {
        if (!IsAllowedUrl(url))
        {
            throw new InvalidOperationException("Adres demo nie wskazuje na replay*.valve.net.");
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(destinationDem))!;
        Directory.CreateDirectory(dir);
        var bzPath = destinationDem + ".bz2.part";
        var demPart = destinationDem + ".part";

        try
        {
            string? expectedMd5 = null;
            long compressed;
            string actualMd5;
            using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden)
                {
                    throw new DemoGoneException($"Serwer Valve nie ma już tego demo (HTTP {(int)response.StatusCode}).");
                }

                response.EnsureSuccessStatusCode();
                if (response.Headers.TryGetValues("x-goog-hash", out var hashes))
                {
                    expectedMd5 = hashes.SelectMany(h => h.Split(','))
                        .Select(p => p.Trim())
                        .FirstOrDefault(p => p.StartsWith("md5=", StringComparison.OrdinalIgnoreCase))?[4..];
                }

                using var md5 = MD5.Create();
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var file = new FileStream(bzPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
                var buffer = new byte[1 << 20];
                compressed = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    md5.TransformBlock(buffer, 0, read, null, 0);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    compressed += read;
                }

                md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                actualMd5 = Convert.ToBase64String(md5.Hash!);
            }

            var verified = false;
            if (!string.IsNullOrEmpty(expectedMd5))
            {
                if (!string.Equals(expectedMd5, actualMd5, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Suma MD5 pobranego pliku nie zgadza się z nagłówkiem serwera.");
                }

                verified = true;
            }

            long demoBytes;
            await using (var input = new FileStream(bzPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            await using (var output = new FileStream(demPart, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                BZip2.Decompress(input, output, isStreamOwner: false);
                demoBytes = output.Length;
            }

            File.Move(demPart, destinationDem, overwrite: true);
            return new DownloadResult(destinationDem, compressed, demoBytes, verified);
        }
        finally
        {
            TryDelete(bzPath);
            TryDelete(demPart);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best effort.
        }
    }
}
