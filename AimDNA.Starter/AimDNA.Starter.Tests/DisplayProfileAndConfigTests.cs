using System.Text.Json;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class DisplayProfileAndConfigTests
{
    [Theory]
    [InlineData(1920, 1080, 106.26, 73.74)]
    [InlineData(1280, 960, 90.00, 73.74)]
    [InlineData(1680, 1050, 100.39, 73.74)]
    [InlineData(2560, 1080, 121.28, 73.74)]
    public void FovFollowsRenderAspect(int width, int height, double expectedH, double expectedV)
    {
        var profile = DisplayProfile.CreateCustom(width, height, stretched: false, width, height);

        Assert.Equal(expectedH, profile.HorizontalFovDeg, 2);
        Assert.Equal(expectedV, profile.VerticalFovDeg, 2);
    }

    [Fact]
    public void DefaultIsNative1920x1080()
    {
        var d = DisplayProfile.Default;

        Assert.Equal((1920, 1080, false), (d.Width, d.Height, d.Stretched));
        Assert.Equal(DisplayProfile.Native1920x1080, d.Preset);
    }

    [Fact]
    public void StretchedAndBlackBarsShareFovButMapDifferentlyOnScreen()
    {
        var stretched = DisplayProfile.FromPreset(DisplayProfile.Stretched1280x960);
        var bars = DisplayProfile.FromPreset(DisplayProfile.BlackBars1280x960);
        var edge = Math.Tan(45d * Math.PI / 180d); // right edge of a 90° horizontal FOV

        var s = stretched.ProjectToMonitor(edge, 0);
        var b = bars.ProjectToMonitor(edge, 0);

        Assert.Equal(90d, stretched.HorizontalFovDeg, 6);
        Assert.Equal(stretched.HorizontalFovDeg, bars.HorizontalFovDeg, 9);
        Assert.Equal(960d, s.OffsetXPx, 6);            // full 1920 px monitor width
        Assert.Equal(720d, b.OffsetXPx, 6);            // 1440 px image centred between bars
        Assert.True(s.InFov && b.InFov);
        Assert.False(stretched.ProjectToMonitor(edge * 1.01, 0).InFov);
    }

    [Fact]
    public void VerticalMappingUsesFullMonitorHeight()
    {
        var native = DisplayProfile.Default;
        var top = Math.Tan(native.VerticalFovDeg / 2d * Math.PI / 180d);

        Assert.Equal(540d, native.ProjectToMonitor(0, top).OffsetYPx, 6);
    }

    [Fact]
    public void ResolvePrefersManifestThenLogHeaderThenDefault()
    {
        var bars = DisplayProfile.FromPreset(DisplayProfile.BlackBars1280x960);
        var stretchedJson = JsonSerializer.Serialize(new { Writer = "x", Display = DisplayProfile.FromPreset(DisplayProfile.Stretched1280x960) });

        Assert.Equal(("manifest", DisplayProfile.BlackBars1280x960), Pick(DisplayProfile.Resolve(bars, stretchedJson)));
        Assert.Equal(("mouse_log_metadata", DisplayProfile.Stretched1280x960), Pick(DisplayProfile.Resolve(null, stretchedJson)));
        Assert.Equal(("default", DisplayProfile.Native1920x1080), Pick(DisplayProfile.Resolve(null, "{\"Writer\":\"old\"}")));
        Assert.Equal(("default", DisplayProfile.Native1920x1080), Pick(DisplayProfile.Resolve(null, null)));

        static (string, string) Pick((DisplayProfile Profile, string Source) r) => (r.Source, r.Profile.Preset);
    }

    [Fact]
    public void CustomRejectsTinyResolution()
        => Assert.Throws<ArgumentException>(() => DisplayProfile.CreateCustom(100, 100, false, 1920, 1080));

    [Fact]
    public void SettingsStoreKeepsDisplayWhenHostSavesWithoutIt()
    {
        var path = Path.Combine(Path.GetTempPath(), "mysz-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new AppSettingsStore(path);
            var withDisplay = AppSettings.Default();
            withDisplay.Display = DisplayProfile.FromPreset(DisplayProfile.Stretched1280x960);
            store.Save(withDisplay);

            var hostRebuilt = new AppSettings { LogsDirectory = "C:\\logs", LocalPlayerSteamId = 42 };
            store.Save(hostRebuilt);

            var loaded = store.Load();
            Assert.Equal(DisplayProfile.Stretched1280x960, loaded.Display!.Preset);
            Assert.Equal(42UL, loaded.LocalPlayerSteamId);
            Assert.DoesNotContain("EffectiveDisplay", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FeatureConfigDefaultsMatchPlanAndRoundTrip()
    {
        var config = FeatureConfig.Default;
        config.Validate();

        Assert.Equal(5.0, config.CounterStrafe.MaxSpeedUnitsPerSecond);
        Assert.Equal(4, config.CounterStrafe.LookbackTicks);
        Assert.Equal(30d, config.Overshoot.CorrectionWindowMs);
        Assert.Equal(100d, config.Jitter.WindowMs);
        Assert.Equal((120d, 1000d), (config.Rt.AnticipationMs, config.Rt.RejectMs));

        var path = Path.Combine(Path.GetTempPath(), "mysz-features-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(config with { Jitter = config.Jitter with { WindowMs = 50 } }));
            Assert.Equal(50d, FeatureConfig.Load(path).Jitter.WindowMs);

            File.WriteAllText(path, JsonSerializer.Serialize(config with { Rt = config.Rt with { RejectMs = 50 } }));
            Assert.Throws<InvalidOperationException>(() => FeatureConfig.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
