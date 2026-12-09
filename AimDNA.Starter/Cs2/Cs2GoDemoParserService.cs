using System.Diagnostics;

namespace AimDNA.Starter;

internal sealed class Cs2GoDemoParserService
{
    private static readonly string[] SearchPaths =
    [
        Path.Combine(AppContext.BaseDirectory, "go-parser", "mysz-demo-parser.exe"),
        Path.Combine(AppContext.BaseDirectory, "mysz-demo-parser.exe"),
        Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? string.Empty,
            "go-parser", "mysz-demo-parser.exe")
    ];

    public async Task<string> ParseToJsonAsync(
        string demoPath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(demoPath))
        {
            throw new FileNotFoundException("Demo file does not exist.", demoPath);
        }

        var exePath = ResolveExecutable();
        Directory.CreateDirectory(outputDirectory);

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"-demo \"{demoPath}\" -output \"{outputDirectory}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        var stdout = (await stdoutTask).Trim();
        var stderr = (await stderrTask).Trim();

        if (process.ExitCode != 0)
        {
            var message = !string.IsNullOrWhiteSpace(stderr) ? stderr : $"Go parser exited with code {process.ExitCode}";
            throw new InvalidOperationException($"Go demo parser failed: {message}");
        }

        if (string.IsNullOrWhiteSpace(stdout) || !File.Exists(stdout))
        {
            throw new InvalidOperationException(
                $"Go parser did not produce expected output. stdout=\"{stdout}\" stderr=\"{stderr}\"");
        }

        return stdout;
    }

    private static string ResolveExecutable()
    {
        foreach (var path in SearchPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException(
            "Nie znaleziono mysz-demo-parser.exe. " +
            "Skompiluj go-parser (go build -o mysz-demo-parser.exe) i umieść obok aplikacji lub w podfolderze go-parser/.");
    }
}
