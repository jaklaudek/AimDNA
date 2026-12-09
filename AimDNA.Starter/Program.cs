using System.Runtime.InteropServices;
using System.Text;

namespace AimDNA.Starter;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        AimDNA.Ingest.AppDataPaths.MigrateLegacy();

#if LOGGER_ONLY
        if (args.Length > 0)
        {
            EnsureCliConsole();
            Console.Error.WriteLine(
                "Wersja logger-only: uruchom AimDNA.Starter.exe bez argumentów (ikona w trayu). " +
                "Polecenia rt/features nie są dostępne.");
            Environment.ExitCode = 1;
            return;
        }
#else
        if (args.Length > 0 &&
            string.Equals(args[0], "rt", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCliConsole();
            Environment.ExitCode = RunReactionTimeCli(args.Skip(1).ToArray());
            return;
        }

        if (args.Length > 0 &&
            string.Equals(args[0], "features", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCliConsole();
            Environment.ExitCode = FeaturesCli.Run(args.Skip(1).ToArray());
            return;
        }

        if (args.Length > 0 &&
            string.Equals(args[0], "ingest", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCliConsole();
            Environment.ExitCode = IngestCli.Run(args.Skip(1).ToArray());
            return;
        }
#endif

        ApplicationConfiguration.Initialize();

        if (args.Length > 1 && string.Equals(args[0], "render-setup", StringComparison.OrdinalIgnoreCase))
        {
            // Documentation screenshots of the tray setup wizard: AimDNA.Starter.exe render-setup <folder>
            SetupWizardForm.RenderSamples(args[1]);
            return;
        }

        // Prevent stacked tray icons / zombie hosts from repeated launches.
        using var singleInstance = new Mutex(
            initiallyOwned: true,
            name: @"Local\AimDNA.Starter.SingleInstance",
            createdNew: out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                $"{AppBranding.Name} już działa.\n\nSzukaj ikony w trayu obok zegara (albo w „Ukryte ikony” ^).",
                AppBranding.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        Application.Run(new RawInputHostForm());
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    /// <summary>
    /// WinExe has no console. Attach to the parent (bat/PowerShell) or allocate one, then re-bind
    /// <see cref="Console"/> so stdin/stdout work (password prompts, --password-stdin, Steam Guard).
    /// </summary>
    private static void EnsureCliConsole()
    {
        if (!AttachConsole(ATTACH_PARENT_PROCESS))
        {
            _ = AllocConsole();
        }

        // AttachConsole alone leaves Console.In/Out pointing at the old null handles on WinExe.
        Console.SetIn(new StreamReader(Console.OpenStandardInput(), Console.InputEncoding));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), Console.OutputEncoding) { AutoFlush = true });
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
        }
        catch
        {
            // Some hosts reject encoding changes — ignore.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    /// <summary>
    /// CLI: AimDNA.Starter.exe rt --mouse &lt;log&gt; (--demo-json &lt;json&gt; | --demo &lt;dem&gt;)
    ///   [--keyboard &lt;log&gt;] [--manifest &lt;json&gt;] [--steam &lt;id&gt;] [--out &lt;dir&gt;]
    ///   [--allow-integrity-fail]
    /// </summary>
    private static int RunReactionTimeCli(string[] args)
    {
        try
        {
            var opts = ParseRtArgs(args);
            PairManifest? manifest = null;
            if (!string.IsNullOrWhiteSpace(opts.ManifestPath))
            {
                manifest = PairManifest.LoadAsync(opts.ManifestPath).GetAwaiter().GetResult();
            }

            var request = new ReactionTimePipelineRequest
            {
                DemoPath = opts.DemoPath,
                ParsedDemoJsonPath = opts.DemoJsonPath,
                MouseLogPath = opts.MousePath!,
                KeyboardLogPath = opts.KeyboardPath,
                OutputDirectory = opts.OutDir,
                LocalPlayerSteamId = opts.SteamId,
                Manifest = manifest,
                RequireIntegrityPass = !opts.AllowIntegrityFail
            };

            var pipeline = new ReactionTimePipeline();
            var output = pipeline.RunAsync(request).GetAwaiter().GetResult();
            Console.WriteLine(output.ReactionTimeReportPath);
            Console.WriteLine(
                $"SyncPassed={output.Report.SyncPassed} ExcludedFromRt={output.Report.ExcludedFromRt} " +
                $"AcceptedN={output.Report.ReactionTime?.AcceptedCount ?? 0} " +
                $"Anticipation={output.Report.ReactionTime?.AnticipationCount ?? 0} " +
                $"Reject={output.Report.ReactionTime?.RejectCount ?? 0}");
            return output.Report.SyncPassed ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static RtCliOptions ParseRtArgs(string[] args)
    {
        string? mouse = null;
        string? demoJson = null;
        string? demo = null;
        string? keyboard = null;
        string? manifest = null;
        string? outDir = null;
        ulong? steam = null;
        var allowIntegrityFail = false;

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next()
            {
                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"Missing value after {a}");
                }

                return args[++i];
            }

            switch (a)
            {
                case "--mouse":
                    mouse = Next();
                    break;
                case "--demo-json":
                    demoJson = Next();
                    break;
                case "--demo":
                    demo = Next();
                    break;
                case "--keyboard":
                    keyboard = Next();
                    break;
                case "--manifest":
                    manifest = Next();
                    break;
                case "--out":
                    outDir = Next();
                    break;
                case "--steam":
                    if (!ulong.TryParse(Next(), out var sid))
                    {
                        throw new ArgumentException("Invalid --steam value.");
                    }

                    steam = sid;
                    break;
                case "--allow-integrity-fail":
                    allowIntegrityFail = true;
                    break;
                case "--help":
                case "-h":
                    throw new ArgumentException(
                        "Usage: rt --mouse <log> (--demo-json <json> | --demo <dem>) " +
                        "[--keyboard <log>] [--manifest <json>] [--steam <id>] [--out <dir>] " +
                        "[--allow-integrity-fail]");
                default:
                    throw new ArgumentException($"Unknown argument: {a}");
            }
        }

        if (string.IsNullOrWhiteSpace(mouse))
        {
            throw new ArgumentException("--mouse is required.");
        }

        if (string.IsNullOrWhiteSpace(demoJson) && string.IsNullOrWhiteSpace(demo))
        {
            throw new ArgumentException("Either --demo-json or --demo is required.");
        }

        outDir ??= Path.GetDirectoryName(Path.GetFullPath(mouse)) ?? Directory.GetCurrentDirectory();

        return new RtCliOptions(mouse, demoJson, demo, keyboard, manifest, outDir, steam, allowIntegrityFail);
    }

    internal sealed record RtCliOptions(
        string MousePath,
        string? DemoJsonPath,
        string? DemoPath,
        string? KeyboardPath,
        string? ManifestPath,
        string OutDir,
        ulong? SteamId,
        bool AllowIntegrityFail);
}
