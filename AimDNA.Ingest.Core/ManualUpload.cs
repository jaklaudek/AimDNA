using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ICSharpCode.SharpZipLib.BZip2;

namespace AimDNA.Ingest;

/// <summary>Who a stored match describes: the application's user or another player analysed from an uploaded demo.</summary>
public static class MatchSubjects
{
    public const string Owner = "owner";
    public const string Other = "other";
}

public static class JobSources
{
    /// <summary>Demo uploaded by hand on the match list page.</summary>
    public const string Manual = "manual";
}

/// <summary>A player found in an uploaded demo, offered for selection on the match list page.</summary>
public sealed record ManualPlayer(string SteamId, string? Name, string? Team, int? Kills, int? Deaths);

/// <summary>State of a manual upload, stored in <c>jobs.payload_json</c>.</summary>
public sealed class ManualJobPayload
{
    /// <summary>Folder under <see cref="ManualUploads.Root"/> holding this upload's files.</summary>
    public string UploadDirectory { get; set; } = "";

    /// <summary>File name as chosen in the browser (display only).</summary>
    public string OriginalName { get; set; } = "";

    public string? MouseLogPath { get; set; }
    public string? KeyboardLogPath { get; set; }

    /// <summary>Last-modified time of the uploaded file as reported by the browser (approximates the end of the match).</summary>
    public DateTimeOffset? FileTimeUtc { get; set; }

    /// <summary>SteamID64 of the person signed in on the Web page when uploading (default choice when that player is in the demo).</summary>
    public string? UploaderSteamId { get; set; }

    /// <summary>
    /// Dev/manual override: always stop at <c>awaiting_player</c> instead of auto-selecting the uploader when they appear in the demo.
    /// </summary>
    public bool ForcePlayerChoice { get; set; }

    public string? DemoSha256 { get; set; }
    public string? ParsedJsonPath { get; set; }
    public DateTimeOffset? LogStartUtc { get; set; }
    public DateTimeOffset? LogEndUtc { get; set; }
    public List<ManualPlayer> Players { get; set; } = new();
    public string? SelectedSteamId { get; set; }
    public string? SelectedName { get; set; }

    public bool HasInputLogs => !string.IsNullOrWhiteSpace(MouseLogPath);

    public string ToJson() => JsonSerializer.Serialize(this, ManualUploads.Json);

    public static ManualJobPayload? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ManualJobPayload>(json, ManualUploads.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public enum UploadKind
{
    Demo,
    MouseLog,
    KeyboardLog
}

/// <summary>Rules shared by the Web upload endpoint and the logger for hand-uploaded matches.</summary>
public static class ManualUploads
{
    public const long DefaultMaxDemoBytes = 3L * 1024 * 1024 * 1024;
    public const long MaxLogBytes = 1L * 1024 * 1024 * 1024;

    /// <summary>Unpacked demos larger than this are treated as a broken or hostile archive.</summary>
    public const long MaxUnpackedDemoBytes = 6L * 1024 * 1024 * 1024;

    public const string MouseFileName = "mouse_log_upload.mll.gz";
    public const string KeyboardFileName = "keyboard_log_upload.csv.gz";
    public const string UnpackedDemoName = "demo.dem";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly byte[] DemoMagic = "PBDEMS2\0"u8.ToArray();
    private static readonly byte[] Bzip2Magic = "BZh"u8.ToArray();
    private static readonly byte[] ZipMagic = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] GzipMagic = [0x1F, 0x8B];

    public static string Root(string? workRoot = null) => Path.Combine(workRoot ?? IngestSettings.DefaultWorkRoot(), "uploads");

    /// <summary>Upload ids are 32 lowercase hex characters (a GUID in "N" format); nothing else can name a folder.</summary>
    public static bool IsValidUploadId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static string NewUploadId() => Guid.NewGuid().ToString("N");

    /// <summary>Stored name of the demo for an accepted browser file name, or null when the extension is not supported.</summary>
    public static string? DemoStoredName(string? originalName)
    {
        var name = (originalName ?? "").Trim().ToLowerInvariant();
        return name.EndsWith(".dem.bz2", StringComparison.Ordinal) || name.EndsWith(".bz2", StringComparison.Ordinal) ? "upload.dem.bz2"
            : name.EndsWith(".zip", StringComparison.Ordinal) ? "upload.zip"
            : name.EndsWith(".dem", StringComparison.Ordinal) ? "upload.dem"
            : null;
    }

    public static bool IsMouseLogName(string? name) =>
        name is not null && name.Trim().EndsWith(".mll.gz", StringComparison.OrdinalIgnoreCase);

    public static bool IsKeyboardLogName(string? name) =>
        name is not null && name.Trim().EndsWith(".csv.gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks the first bytes of a stored upload against its expected format.</summary>
    public static bool HasExpectedSignature(UploadKind kind, string storedName, ReadOnlySpan<byte> head) => kind switch
    {
        UploadKind.Demo when storedName.EndsWith(".bz2", StringComparison.Ordinal) => head.StartsWith(Bzip2Magic),
        UploadKind.Demo when storedName.EndsWith(".zip", StringComparison.Ordinal) => head.StartsWith(ZipMagic),
        UploadKind.Demo => head.StartsWith(DemoMagic),
        _ => head.StartsWith(GzipMagic)
    };

    /// <summary>Display-safe file name: no folders, no control characters, at most 120 characters.</summary>
    public static string SafeDisplayName(string? name)
    {
        var file = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
        var cleaned = new string(file.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0)
        {
            return "demo";
        }

        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> itself or lies inside it (after normalisation).</summary>
    public static bool IsInside(string root, string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return (full + Path.DirectorySeparatorChar).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns a plain <c>.dem</c> for the uploaded file: the file itself, or <see cref="UnpackedDemoName"/> unpacked next to it
    /// from <c>.bz2</c> / <c>.zip</c> (the largest <c>.dem</c> entry; entry names are never used as paths).
    /// </summary>
    public static string EnsurePlainDemo(string uploadedPath, long maxUnpackedBytes = MaxUnpackedDemoBytes)
    {
        var lower = uploadedPath.ToLowerInvariant();
        if (lower.EndsWith(".dem", StringComparison.Ordinal))
        {
            return uploadedPath;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(uploadedPath))!;
        var target = Path.Combine(dir, UnpackedDemoName);
        var part = target + ".part";
        try
        {
            if (lower.EndsWith(".bz2", StringComparison.Ordinal))
            {
                using var input = File.OpenRead(uploadedPath);
                using var bz = new BZip2InputStream(input);
                CopyLimited(bz, part, maxUnpackedBytes);
            }
            else if (lower.EndsWith(".zip", StringComparison.Ordinal))
            {
                using var zip = ZipFile.OpenRead(uploadedPath);
                var entry = zip.Entries
                                .Where(e => e.FullName.EndsWith(".dem", StringComparison.OrdinalIgnoreCase) && e.Length > 0)
                                .OrderByDescending(e => e.Length)
                                .FirstOrDefault()
                            ?? throw new InvalidDataException("Archiwum ZIP nie zawiera pliku .dem.");
                using var stream = entry.Open();
                CopyLimited(stream, part, maxUnpackedBytes);
            }
            else
            {
                throw new InvalidDataException("Nieobsługiwany format pliku demo (dozwolone: .dem, .dem.bz2, .zip).");
            }

            using (var check = File.OpenRead(part))
            {
                var head = new byte[DemoMagic.Length];
                if (check.Read(head, 0, head.Length) != head.Length || !head.AsSpan().StartsWith(DemoMagic))
                {
                    throw new InvalidDataException("Rozpakowany plik nie jest demem CS2 (brak nagłówka PBDEMS2).");
                }
            }

            File.Move(part, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is ICSharpCode.SharpZipLib.SharpZipBaseException or InvalidOperationException)
        {
            throw new InvalidDataException("Nie udało się rozpakować pliku demo: " + ex.Message, ex);
        }
        finally
        {
            if (File.Exists(part))
            {
                File.Delete(part);
            }
        }
    }

    private static void CopyLimited(Stream source, string destination, long maxBytes)
    {
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var buffer = new byte[1 << 20];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException("Rozpakowane demo jest zbyt duże.");
            }

            output.Write(buffer, 0, read);
        }
    }

    public static string Sha256OfFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Negative id for a hand-uploaded match, stable per (demo content, analysed player): uploading the same demo again for the
    /// same player replaces that analysis, while analysing a second player of the same demo keeps both.
    /// </summary>
    public static long MatchId(string demoSha256, string steamId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"manual|{demoSha256}|{steamId}"));
        return -(long)(BitConverter.ToUInt64(hash, 0) >> 1) - 1;
    }
}
