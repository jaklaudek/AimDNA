using System.Text.Json;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class CrosshairCvarsTests
{
    [Fact]
    public void FromMetadataJson_ParsesCrosshairCvarsWhenPresent()
    {
        var metadata = JsonSerializer.Serialize(new
        {
            GameCvars = new Dictionary<string, string>
            {
                ["sensitivity"] = "2.2",
                ["m_yaw"] = "0.022",
                ["m_pitch"] = "0.022",
                ["zoom_sensitivity_ratio"] = "1",
                ["cl_crosshairstyle"] = "4",
                ["cl_crosshairsize"] = "1",
                ["cl_crosshairthickness"] = "1",
                ["cl_crosshairgap"] = "-3",
                ["cl_crosshaircolor"] = "1",
                ["cl_crosshaircolor_r"] = "50",
                ["cl_crosshaircolor_g"] = "250",
                ["cl_crosshaircolor_b"] = "50",
                ["cl_crosshairalpha"] = "200",
                ["cl_crosshairusealpha"] = "1",
                ["cl_crosshairdot"] = "0",
                ["cl_crosshair_t"] = "1",
                ["cl_crosshairoutlinethickness"] = "1",
            },
        });

        var cvars = MouseCvars.FromMetadataJson(metadata);

        Assert.NotNull(cvars);
        Assert.NotNull(cvars!.Crosshair);
        Assert.Equal(4, cvars.Crosshair!.Style);
        Assert.Equal(1d, cvars.Crosshair.Size);
        Assert.Equal(-3d, cvars.Crosshair.Gap);
        Assert.Equal(1, cvars.Crosshair.ColorIndex);
        Assert.True(cvars.Crosshair.TStyle);
        Assert.False(cvars.Crosshair.Dot);
    }

    [Fact]
    public void FromMetadataJson_LeavesCrosshairNullForOlderLogsWithoutIt()
    {
        var metadata = JsonSerializer.Serialize(new
        {
            GameCvars = new Dictionary<string, string>
            {
                ["sensitivity"] = "2.2",
                ["m_yaw"] = "0.022",
            },
        });

        var cvars = MouseCvars.FromMetadataJson(metadata);

        Assert.NotNull(cvars);
        Assert.Null(cvars!.Crosshair);
    }
}
