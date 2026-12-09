using System.Text;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class ShareCodeTests
{
    [Fact]
    public void PremierCodeDecodesToTheKnownMatchReservationAndToken()
    {
        var data = ShareCode.Decode(SampleCodes.Premier);

        Assert.Equal(3851295651757294089UL, data.MatchId);
        Assert.Equal(3851300034771419495UL, data.ReservationId);
        Assert.Equal((ushort)57232, data.Token);
        // tv_port 734519184 in the replay file name: only its low 16 bits live in the share code.
        Assert.Equal((ushort)(734519184 & 0xFFFF), data.Token);
    }

    [Fact]
    public void EncodeIsTheInverseOfDecode()
    {
        var data = new ShareCodeData(3851295651757294089UL, 3851300034771419495UL, 57232);

        Assert.Equal(SampleCodes.Premier, ShareCode.Encode(data));
    }

    [Theory]
    [InlineData(SampleCodes.Premier)]
    [InlineData(SampleCodes.CodeA)]
    [InlineData(SampleCodes.CodeB)]
    public void PublishedCodesRoundTrip(string code)
    {
        Assert.True(ShareCode.TryDecode(code, out var data));
        Assert.Equal(code, ShareCode.Encode(data));
    }

    [Fact]
    public void RandomValuesRoundTrip()
    {
        var random = new Random(1234);
        for (var i = 0; i < 200; i++)
        {
            var data = new ShareCodeData(
                (ulong)random.NextInt64(),
                (ulong)random.NextInt64() * 2 + (ulong)random.Next(2),
                (ushort)random.Next(0, 65536));

            Assert.True(ShareCode.TryDecode(ShareCode.Encode(data), out var back));
            Assert.Equal(data, back);
        }
    }

    [Fact]
    public void ExtremeValuesRoundTrip()
    {
        foreach (var data in new[]
                 {
                     new ShareCodeData(0, 0, 0),
                     new ShareCodeData(ulong.MaxValue, ulong.MaxValue, ushort.MaxValue),
                     new ShareCodeData(1, 0, 0)
                 })
        {
            Assert.True(ShareCode.TryDecode(ShareCode.Encode(data), out var back));
            Assert.Equal(data, back);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("CSGO-qvw6W-pcSuz-UVyRA-4rNyA")]
    [InlineData("CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTiAA")]
    [InlineData("CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTi0")]
    [InlineData("CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTi1")]
    [InlineData("CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTil")]
    [InlineData("not a share code at all......")]
    public void InvalidCodesAreRejected(string text)
    {
        Assert.False(ShareCode.TryDecode(text, out _));
        Assert.Null(ShareCode.Normalize(text));
    }

    [Fact]
    public void NullIsRejectedAndDecodeThrows()
    {
        Assert.False(ShareCode.TryDecode(null, out _));
        Assert.Throws<FormatException>(() => ShareCode.Decode("CSGO-bad"));
    }

    [Fact]
    public void NormalizeAcceptsWhitespaceAndMissingDashes()
    {
        Assert.Equal(SampleCodes.Premier, ShareCode.Normalize("  " + SampleCodes.Premier + "\n"));
        Assert.Equal(SampleCodes.Premier, ShareCode.Normalize("CSGOqvw6WpcSuzUVyRA4rNyAUqTiA"));
    }

    [Fact]
    public void ConsoleCommandAndSteamUrlCarryTheCode()
    {
        Assert.Equal("csgo_download_match " + SampleCodes.Premier, ShareCode.ConsoleCommand(SampleCodes.Premier));
        var url = ShareCode.SteamUrl(SampleCodes.Premier);
        Assert.StartsWith("steam://rungame/730/", url);
        Assert.Contains("+csgo_download_match", url);
        Assert.EndsWith(SampleCodes.Premier, url);
    }
}

public sealed class DemoInfoTests
{
    private static void Varint(List<byte> bytes, ulong value)
    {
        while (value >= 0x80)
        {
            bytes.Add((byte)(value | 0x80));
            value >>= 7;
        }

        bytes.Add((byte)value);
    }

    private static void VarintField(List<byte> bytes, int field, ulong value)
    {
        Varint(bytes, (ulong)(field << 3));
        Varint(bytes, value);
    }

    private static void BytesField(List<byte> bytes, int field, byte[] payload)
    {
        Varint(bytes, (ulong)((field << 3) | 2));
        Varint(bytes, (ulong)payload.Length);
        bytes.AddRange(payload);
    }

    private static byte[] BuildInfo(ulong matchId, long matchTime, uint tvPort, ulong reservation, string? url)
    {
        var watchable = new List<byte>();
        VarintField(watchable, 2, tvPort);
        var round = new List<byte>();
        VarintField(round, 1, reservation);
        if (url is not null)
        {
            BytesField(round, 3, Encoding.UTF8.GetBytes(url));
        }

        var root = new List<byte>();
        VarintField(root, 1, matchId);
        VarintField(root, 2, (ulong)matchTime);
        BytesField(root, 3, watchable.ToArray());
        BytesField(root, 5, round.ToArray());
        return root.ToArray();
    }

    [Fact]
    public void ParsesMatchMetadataFromTheProtobuf()
    {
        var bytes = BuildInfo(3851295651757294089UL, 1793401373, 734519184, 3851300034771419495UL,
            "http://replay388.valve.net/730/003851300034771419495_0734519184.dem.bz2");

        var info = DemoInfo.Parse(bytes);

        Assert.Equal(3851295651757294089UL, info.MatchId);
        Assert.Equal(734519184u, info.TvPort);
        Assert.Equal(3851300034771419495UL, info.ReservationId);
        Assert.Equal("http://replay388.valve.net/730/003851300034771419495_0734519184.dem.bz2", info.DemoUrl);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793401373), info.MatchTimeUtc);
    }

    [Fact]
    public void NonHttpUrlsAreIgnored()
    {
        var info = DemoInfo.Parse(BuildInfo(1, 1, 2, 3, "ftp://evil/x.dem"));

        Assert.Null(info.DemoUrl);
    }

    [Fact]
    public void MissingUrlLeavesItNull()
    {
        var info = DemoInfo.Parse(BuildInfo(1, 0, 2, 3, null));

        Assert.Null(info.DemoUrl);
        Assert.Null(info.MatchTimeUtc);
    }

    [Fact]
    public void TruncatedProtobufThrowsAndTryParseFileReturnsNull()
    {
        var bytes = BuildInfo(1, 1, 2, 3, "http://replay1.valve.net/a.dem.bz2");
        Assert.Throws<FormatException>(() => DemoInfo.Parse(bytes.AsSpan(0, bytes.Length - 5)));

        using var fixture = new IngestFixture();
        var path = Path.Combine(fixture.Dir, "broken.dem.info");
        File.WriteAllBytes(path, bytes[..(bytes.Length - 5)]);
        Assert.Null(DemoInfo.TryParseFile(path));
        Assert.Null(DemoInfo.TryParseFile(Path.Combine(fixture.Dir, "missing.dem.info")));
    }

    [Fact]
    public void ReplayFileNameParsesAllSuffixes()
    {
        const string stem = "match730_003851300034771419495_0734519184_388";
        foreach (var suffix in new[] { "", ".dem", ".dem.info", ".dem.bz2" })
        {
            var name = ReplayFileName.TryParse(@"C:\games\replays\" + stem + suffix);
            Assert.NotNull(name);
            Assert.Equal(3851300034771419495UL, name!.ReservationId);
            Assert.Equal(734519184u, name.TvPort);
            Assert.Equal(388, name.Cluster);
            Assert.Equal(stem, name.BaseName);
        }
    }

    [Fact]
    public void ReplayFileNameDerivesTheCdnUrl()
    {
        var name = ReplayFileName.TryParse("match730_003851300034771419495_0734519184_388.dem")!;

        Assert.Equal("http://replay388.valve.net/730/003851300034771419495_0734519184.dem.bz2", name.DemoUrl);
        Assert.True(DemoDownloader.IsAllowedUrl(name.DemoUrl));
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("match730_abc_1_2.dem")]
    [InlineData("match730_1_2.dem")]
    [InlineData("match730_1_2_3.mp4")]
    public void UnrelatedFileNamesAreNotReplays(string file)
    {
        Assert.Null(ReplayFileName.TryParse(file));
    }

    [Theory]
    [InlineData("http://replay388.valve.net/730/x.dem.bz2", true)]
    [InlineData("https://replay1.valve.net/730/x.dem.bz2", true)]
    [InlineData("http://evil.example.com/730/x.dem.bz2", false)]
    [InlineData("http://replay388.valve.net.evil.com/x", false)]
    [InlineData("http://valve.net/x", false)]
    [InlineData("ftp://replay388.valve.net/x", false)]
    [InlineData("file:///C:/Windows/system.ini", false)]
    [InlineData("not a url", false)]
    public void OnlyValveReplayHostsAreAllowedForDownload(string url, bool allowed)
    {
        Assert.Equal(allowed, DemoDownloader.IsAllowedUrl(url));
    }
}

public sealed class Cs2MatchListDemoUrlTests
{
    [Fact]
    public void ExtractsHttpUrlFromLastRoundstatsMap()
    {
        const string url = "http://replay388.valve.net/730/003851300034771419495_0734519184.dem.bz2";
        var list = new SteamKit2.GC.CSGO.Internal.CMsgGCCStrike15_v2_MatchList();
        var match = new SteamKit2.GC.CSGO.Internal.CDataGCCStrike15_v2_MatchInfo();
        match.roundstatsall.Add(new SteamKit2.GC.CSGO.Internal.CMsgGCCStrike15_v2_MatchmakingServerRoundStats { map = "de_dust2" });
        match.roundstatsall.Add(new SteamKit2.GC.CSGO.Internal.CMsgGCCStrike15_v2_MatchmakingServerRoundStats { map = url });
        list.matches.Add(match);

        Assert.Equal(url, Cs2MatchListDemoUrl.Extract(list));
    }

    [Fact]
    public void RejectsNonValveHostsInMapField()
    {
        var list = new SteamKit2.GC.CSGO.Internal.CMsgGCCStrike15_v2_MatchList();
        var match = new SteamKit2.GC.CSGO.Internal.CDataGCCStrike15_v2_MatchInfo();
        match.roundstatsall.Add(new SteamKit2.GC.CSGO.Internal.CMsgGCCStrike15_v2_MatchmakingServerRoundStats
        {
            map = "http://evil.example.com/730/x.dem.bz2"
        });
        list.matches.Add(match);

        Assert.Null(Cs2MatchListDemoUrl.Extract(list));
    }
}

public sealed class ReplayScannerTests
{
    private const string Stem = "match730_003851300034771419495_0734519184_388";

    [Fact]
    public void DemoIsCompleteOnlyAfterItsSizeStaysStable()
    {
        using var fixture = new IngestFixture();
        var replays = fixture.NewDirectory("replays");
        File.WriteAllText(Path.Combine(replays, Stem + ".dem"), "12345");
        var scanner = new ReplayScanner(fixture.Clock.Now) { StableFor = TimeSpan.FromSeconds(6) };

        Assert.False(scanner.Scan(replays).Single().DemoComplete);

        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        Assert.False(scanner.Scan(replays).Single().DemoComplete);

        fixture.Clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(scanner.Scan(replays).Single().DemoComplete);
    }

    [Fact]
    public void GrowingFileRestartsTheStabilityWindow()
    {
        using var fixture = new IngestFixture();
        var replays = fixture.NewDirectory("replays");
        var dem = Path.Combine(replays, Stem + ".dem");
        File.WriteAllText(dem, "12345");
        var scanner = new ReplayScanner(fixture.Clock.Now);

        scanner.Scan(replays);
        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        File.AppendAllText(dem, "6789");

        Assert.False(scanner.Scan(replays).Single().DemoComplete);
    }

    [Fact]
    public void LockedFileIsNeverComplete()
    {
        using var fixture = new IngestFixture();
        var replays = fixture.NewDirectory("replays");
        var dem = Path.Combine(replays, Stem + ".dem");
        File.WriteAllText(dem, "12345");
        var scanner = new ReplayScanner(fixture.Clock.Now);
        scanner.Scan(replays);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        using var writer = new FileStream(dem, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        Assert.False(scanner.Scan(replays).Single().DemoComplete);
    }

    [Fact]
    public void ScansPairsDemoWithInfoAndIgnoresOtherFiles()
    {
        using var fixture = new IngestFixture();
        var replays = fixture.NewDirectory("replays");
        File.WriteAllText(Path.Combine(replays, Stem + ".dem"), "demo");
        File.WriteAllText(Path.Combine(replays, "readme.txt"), "x");
        File.WriteAllBytes(Path.Combine(replays, Stem + ".dem.info"), new byte[] { 0x08, 0x2A });

        var entry = new ReplayScanner(fixture.Clock.Now).Scan(replays).Single();

        Assert.NotNull(entry.DemoPath);
        Assert.NotNull(entry.InfoPath);
        Assert.Equal(42UL, entry.Info!.MatchId);
    }

    [Fact]
    public void MissingDirectoryYieldsNothing()
    {
        Assert.Empty(new ReplayScanner().Scan(@"Z:\does\not\exist"));
        Assert.Empty(new ReplayScanner().Scan(""));
    }

    private static IngestJob JobFor(IngestFixture fixture, string code = SampleCodes.Premier) =>
        fixture.Queue.EnqueueShareCode(code, approved: true, "test").Job;

    private static ReplayEntry Entry(string stem, DemoInfo? info) =>
        new(ReplayFileName.TryParse(stem + ".dem")!, "x.dem", null, info, true);

    [Fact]
    public void MatcherUsesMatchIdFromDemInfoFirst()
    {
        using var fixture = new IngestFixture();
        var job = JobFor(fixture);
        var info = new DemoInfo((ulong)job.MatchId!.Value, 0, 1, 1, null);

        Assert.True(ReplayMatcher.Matches(job, Entry("match730_000000000000000000001_0000000001_1", info)));
    }

    [Fact]
    public void MatcherFallsBackToReservationAndTokenFromTheFileName()
    {
        using var fixture = new IngestFixture();
        var job = JobFor(fixture);

        Assert.True(ReplayMatcher.Matches(job, Entry(Stem, null)));
        // Same reservation, different tv_port low bits: another match.
        Assert.False(ReplayMatcher.Matches(job, Entry("match730_003851300034771419495_0734519185_388", null)));
        // Different reservation.
        Assert.False(ReplayMatcher.Matches(job, Entry("match730_003851300034771419496_0734519184_388", null)));
    }

    [Fact]
    public void MatcherIgnoresMismatchingMatchIdWhenNothingElseAgrees()
    {
        using var fixture = new IngestFixture();
        var job = JobFor(fixture);
        var info = new DemoInfo(999, 0, 1, 1, null);

        Assert.False(ReplayMatcher.Matches(job, Entry("match730_000000000000000000001_0000000001_1", info)));
    }
}

public sealed class SteamLocatorTests
{
    [Fact]
    public void ParsesLibraryPathsFromVdf()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "label"		""
                }
                "1"
                {
                    "path"		"D:\\SteamLibrary"
                }
            }
            """;

        var paths = SteamLocator.ParseLibraryPaths(vdf);

        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, paths);
    }

    [Fact]
    public void CandidateDirectoriesPointAtTheCs2ReplaysFolder()
    {
        var candidates = SteamLocator.CandidateReplayDirectories(@"C:\Steam").ToList();

        Assert.Contains(candidates, c => c.EndsWith(@"game\csgo\replays", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(SteamLocator.CandidateReplayDirectories(null));
    }
}
