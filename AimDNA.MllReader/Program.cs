using System.IO.Compression;
using System.Text;

namespace AimDNA.MllReader;

/// <summary>
/// Reads AimDNA binary mouse logs (.mll.gz): gzip stream, then header + fixed-size records (v2/v3).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
        {
            Console.WriteLine("AimDNA.MllReader — odczyt plików .mll.gz");
            Console.WriteLine();
            Console.WriteLine("Użycie:");
            Console.WriteLine("  AimDNA.MllReader <ścieżka.mll.gz> [--max N] [--csv]");
            Console.WriteLine();
            Console.WriteLine("  --max N   Maksymalna liczba rekordów (domyślnie 500).");
            Console.WriteLine("  --csv     Nagłówek CSV + wiersze (sequence,timestamp_qpc,...).");
            return args.Length == 0 ? 1 : 0;
        }

        var path = args[0];
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"Nie znaleziono pliku: {path}");
            return 2;
        }

        var max = 500;
        var csv = false;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--max" && i + 1 < args.Length && int.TryParse(args[i + 1], out var n))
            {
                max = Math.Max(1, n);
                i++;
            }
            else if (args[i] == "--csv")
            {
                csv = true;
            }
        }

        try
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var br = new BinaryReader(gz, Encoding.UTF8, leaveOpen: false);

            if (br.ReadByte() != (byte)'M' || br.ReadByte() != (byte)'Y' || br.ReadByte() != (byte)'S' || br.ReadByte() != (byte)'Z')
            {
                Console.Error.WriteLine("Nieprawidłowa magia pliku (oczekiwano MYSZ).");
                return 3;
            }

            var version = br.ReadByte();
            var qpcFrequency = br.ReadInt64();
            long headerFieldA;
            long headerFieldB = 0;
            if (version == 2)
            {
                headerFieldA = br.ReadInt64(); // DateTime.UtcNow.Ticks
            }
            else if (version == 3)
            {
                headerFieldA = br.ReadInt64(); // epochStartMs
                headerFieldB = br.ReadInt64(); // qpcStart
            }
            else
            {
                Console.Error.WriteLine($"Nieobsługiwana wersja pliku: {version} (obsługiwane: 2, 3).");
                return 4;
            }

            var guidBytes = br.ReadBytes(16);
            if (guidBytes.Length != 16)
            {
                Console.Error.WriteLine("Niepełny nagłówek (GUID).");
                return 5;
            }

            var sessionId = new Guid(guidBytes);
            Console.WriteLine($"version={version}");
            Console.WriteLine($"qpc_frequency={qpcFrequency}");
            if (version == 2)
            {
                Console.WriteLine($"session_start_utc={new DateTime(headerFieldA, DateTimeKind.Utc):O}");
            }
            else
            {
                Console.WriteLine($"epoch_start_ms={headerFieldA}");
                Console.WriteLine($"qpc_start={headerFieldB}");
                Console.WriteLine($"session_start_utc={DateTimeOffset.FromUnixTimeMilliseconds(headerFieldA):O}");
            }

            Console.WriteLine($"session_id={sessionId}");
            Console.WriteLine();

            if (csv)
            {
                if (version >= 3)
                {
                    Console.WriteLine("sequence,timestamp_qpc,epoch_ms,delta_x,delta_y,button_flags,button_data");
                }
                else
                {
                    Console.WriteLine("sequence,timestamp_qpc,delta_x,delta_y,button_flags,button_data");
                }
            }

            var count = 0;
            while (count < max)
            {
                long seq;
                long ts;
                long epochMs = 0;
                int dx;
                int dy;
                ushort bf;
                ushort bd;
                try
                {
                    seq = br.ReadInt64();
                    ts = br.ReadInt64();
                    if (version >= 3)
                    {
                        epochMs = br.ReadInt64();
                    }

                    dx = br.ReadInt32();
                    dy = br.ReadInt32();
                    bf = br.ReadUInt16();
                    bd = br.ReadUInt16();
                }
                catch (EndOfStreamException)
                {
                    break;
                }

                if (csv)
                {
                    if (version >= 3)
                    {
                        Console.WriteLine($"{seq},{ts},{epochMs},{dx},{dy},{bf},{bd}");
                    }
                    else
                    {
                        Console.WriteLine($"{seq},{ts},{dx},{dy},{bf},{bd}");
                    }
                }
                else
                {
                    if (version >= 3)
                    {
                        Console.WriteLine($"seq={seq} ts_qpc={ts} epoch_ms={epochMs} dx={dx} dy={dy} flags={bf} data={bd}");
                    }
                    else
                    {
                        Console.WriteLine($"seq={seq} ts_qpc={ts} dx={dx} dy={dy} flags={bf} data={bd}");
                    }
                }

                count++;
            }

            Console.WriteLine();
            Console.WriteLine($"Wypisano rekordów: {count}");
            return 0;
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"Błąd dekompresji / formatu: {ex.Message}");
            return 6;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 7;
        }
    }
}
