using Xunit;

namespace AimDNA.Starter.Tests;

public class CounterStrafeCalculatorTests
{
    [Fact]
    public void Evaluate_Succeeds_WhenSpeedDropsNearZeroBeforeFire()
    {
        const int fireTick = 100;
        var samples = new VelocitySample[]
        {
            new(96, 120, 0, 0),
            new(97, 60, 0, 0),
            new(98, 20, 0, 0),
            new(99, 2, 0, 0),
            new(100, 1, 0, 0),
        };

        var result = CounterStrafeCalculator.Evaluate(samples, fireTick);

        Assert.True(result.Succeeded);
        Assert.Equal(fireTick, result.FireTick);
        // Default lookback 4 → window (96, 100] → ticks 97..100
        Assert.Equal(4, result.SampleCountInWindow);
        Assert.NotNull(result.MinSpeedInWindow);
        Assert.True(result.MinSpeedInWindow <= CounterStrafeThresholds.Default.MaxSpeedUnitsPerSecond);
        Assert.Null(result.Reason);
    }

    [Fact]
    public void Evaluate_Fails_WhenStillMovingInWindow()
    {
        const int fireTick = 50;
        var samples = new VelocitySample[]
        {
            new(47, 80, 0, 0),
            new(48, 70, 0, 0),
            new(49, 65, 0, 0),
            new(50, 60, 0, 0),
        };

        var result = CounterStrafeCalculator.Evaluate(samples, fireTick);

        Assert.False(result.Succeeded);
        Assert.Equal(4, result.SampleCountInWindow);
        Assert.True(result.MinSpeedInWindow > CounterStrafeThresholds.Default.MaxSpeedUnitsPerSecond);
        Assert.Contains("threshold", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_ReturnsNoSamplesReason_WhenWindowEmpty()
    {
        var samples = new VelocitySample[]
        {
            new(1, 0, 0, 0),
            new(2, 0, 0, 0),
        };

        var result = CounterStrafeCalculator.Evaluate(samples, weaponFireTick: 100);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.SampleCountInWindow);
        Assert.Null(result.MinSpeedInWindow);
        Assert.Contains("No velocity samples", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_RespectsCustomThresholds_AndIgnoresVerticalWhenHorizontal()
    {
        const int fireTick = 20;
        // Horizontal ≈ 0, large Vz — should still succeed with UseHorizontalSpeed.
        var samples = new VelocitySample[]
        {
            new(17, 0, 0, 200),
            new(18, 0.5, 0, 200),
            new(19, 0, 0, 200),
            new(20, 0, 0, 200),
        };

        var thresholds = new CounterStrafeThresholds
        {
            MaxSpeedUnitsPerSecond = 1.0,
            LookbackTicks = 3,
            UseHorizontalSpeed = true
        };

        var result = CounterStrafeCalculator.Evaluate(samples, fireTick, thresholds);

        Assert.True(result.Succeeded);
        Assert.Equal(0.0, result.MinSpeedInWindow);
    }

    [Fact]
    public void Evaluate_UsesFull3D_WhenConfigured()
    {
        const int fireTick = 10;
        var samples = new VelocitySample[]
        {
            new(8, 0, 0, 50),
            new(9, 0, 0, 40),
            new(10, 0, 0, 30),
        };

        var thresholds = new CounterStrafeThresholds
        {
            MaxSpeedUnitsPerSecond = 5.0,
            LookbackTicks = 3,
            UseHorizontalSpeed = false
        };

        var result = CounterStrafeCalculator.Evaluate(samples, fireTick, thresholds);

        Assert.False(result.Succeeded);
        Assert.True(result.MinSpeedInWindow >= 30);
    }
}
