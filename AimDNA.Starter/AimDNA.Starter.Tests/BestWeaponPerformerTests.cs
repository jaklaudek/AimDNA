using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public class BestWeaponPerformerTests
{
    [Fact]
    public void Select_prefers_high_kill_share_with_strong_accuracy_and_hs()
    {
        var byWeapon = new[]
        {
            new WeaponCombatBucket("weapon_glock", 40, 10, 2, 2, 200, 0.25, 0.2),
            new WeaponCombatBucket("weapon_ak47", 30, 18, 9, 8, 900, 0.6, 0.5),
            new WeaponCombatBucket("weapon_awp", 5, 3, 0, 3, 450, 0.6, 0.0),
            new WeaponCombatBucket("weapon_knife", 0, 0, 0, 2, 0, null, null),
        };

        var ttk = BestWeaponPerformer.MedianTtkByWeapon(new[]
        {
            new WeaponTtkSample("weapon_ak47", 400),
            new WeaponTtkSample("weapon_ak47", 600),
            new WeaponTtkSample("weapon_awp", 250),
            new WeaponTtkSample("weapon_glock", 900),
        });

        var best = BestWeaponPerformer.Select(byWeapon, ttk);
        Assert.NotNull(best);
        Assert.Equal("weapon_ak47", best!.WeaponKey);
        Assert.Equal(8, best.Kills);
        Assert.Equal(13, best.TotalGunKills); // knife excluded
        Assert.True(best.KillShare > 0.5);
        Assert.Equal(500, best.MedianTtkMs);
        Assert.Contains("Best Performer", best.Definition);
    }

    [Fact]
    public void Select_excludes_utility_and_requires_at_least_one_gun_kill()
    {
        var onlyNades = new[]
        {
            new WeaponCombatBucket("weapon_hegrenade", 0, 0, 0, 2, 80, null, null),
            new WeaponCombatBucket("weapon_ak47", 10, 0, 0, 0, 0, 0, null),
        };
        Assert.Null(BestWeaponPerformer.Select(onlyNades));
    }

    [Fact]
    public void TtkToScore_is_higher_for_faster_kills()
    {
        Assert.True(BestWeaponPerformer.TtkToScore(200) > BestWeaponPerformer.TtkToScore(1500));
        Assert.Equal(0.5, BestWeaponPerformer.TtkToScore(null));
        Assert.Equal(0, BestWeaponPerformer.TtkToScore(BestWeaponPerformer.TtkSoftCapMs));
    }

    [Fact]
    public void MedianTtkByWeapon_groups_and_ignores_missing()
    {
        var map = BestWeaponPerformer.MedianTtkByWeapon(new[]
        {
            new WeaponTtkSample("ak47", 100),
            new WeaponTtkSample("weapon_ak47", 300),
            new WeaponTtkSample("weapon_ak47", null),
            new WeaponTtkSample("weapon_deagle", 800),
        });
        Assert.Equal(200, map["weapon_ak47"]);
        Assert.Equal(800, map["weapon_deagle"]);
    }
}
