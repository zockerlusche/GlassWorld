using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1505 (B2594): the clouds drift slowly with the wind and lay soft shadows on the land.</summary>
public sealed class CloudDriftTests
{
    private static CloudDrift Drift() => new(perWind: 0.3, maxMPerS: 2.0, cellM: 60);

    private static string Shader(string name) => File.ReadAllText(Path.Combine(TestPaths.Root, "game", "shaders", name));

    [Fact]
    public void TheSpeedGrowsWithTheWindUpToTheCalmMost()
    {
        var drift = Drift();
        Assert.Equal(0, drift.SpeedMPerS(0));
        Assert.Equal(0.45, drift.SpeedMPerS(0.15), 9);
        Assert.Equal(2.0, drift.SpeedMPerS(0.85), 9);
        Assert.Equal(2.0, drift.SpeedMPerS(5), 9);
        Assert.Equal(0, drift.SpeedMPerS(double.NaN));
    }

    [Fact]
    public void ThePatternMovesWithTheWindSteadily()
    {
        var drift = Drift();
        drift.Update(1, 0, 0.5, 30);
        Assert.Equal(0.75, drift.X, 9); // 0.3 m/s per tenth * 5 tenths = 1.5 m/s, 30 s = 45 m = 0.75 cells of 60 m
        Assert.Equal(0, drift.Z, 9);
        drift.Update(1, 0, 0.5, 30);
        Assert.Equal(1.5, drift.X, 9);
    }

    [Fact]
    public void APauseOrNoWindHoldsTheClouds()
    {
        var drift = Drift();
        drift.Update(0, 1, 1, 0);
        drift.Update(0, 0, 1, 10);
        drift.Update(0, 1, 0, 10);
        drift.Update(0, 1, 1, double.NaN);
        Assert.Equal((0.0, 0.0), (drift.X, drift.Z));
    }

    [Fact]
    public void TheShiftWrapsWhereThePatternRepeatsSoItNeverJumps()
    {
        var drift = Drift();
        for (var i = 0; i < 100; i++)
        {
            drift.Update(-1, -1, 1, 3600);
        }

        Assert.InRange(drift.X, 0, CloudDrift.PeriodCells);
        Assert.InRange(drift.Z, 0, CloudDrift.PeriodCells);
        Assert.Contains($"const float CLOUD_PERIOD = {CloudDrift.PeriodCells}.0;", Shader("clouds.gdshaderinc"), StringComparison.Ordinal);
    }

    [Fact]
    public void ShadowsNeedSomeCoverAndTheSunAndFadeUnderAFullCover()
    {
        Assert.Equal(0, CloudDrift.ShadowStrength(0.25, 0, 1));
        Assert.Equal(0.25, CloudDrift.ShadowStrength(0.25, 0.15, 1), 9);
        Assert.Equal(0.25, CloudDrift.ShadowStrength(0.25, 0.7, 1), 9);
        Assert.Equal(0, CloudDrift.ShadowStrength(0.25, 1, 1));
        Assert.True(CloudDrift.ShadowStrength(0.25, 0.92, 1) is > 0 and < 0.25);
        Assert.Equal(0, CloudDrift.ShadowStrength(0.25, 0.7, 0));
        Assert.Equal(0, CloudDrift.ShadowStrength(double.NaN, 0.7, 1));
    }

    [Fact]
    public void SkyAndLandShareOnePatternAndTheLandIsShadedOnlyBySunlight()
    {
        Assert.Contains("#include \"res://shaders/clouds.gdshaderinc\"", Shader("island_sky.gdshader"), StringComparison.Ordinal);
        Assert.Contains("cloud_cover_at(p, clouds, cloud_softness)", Shader("island_sky.gdshader"), StringComparison.Ordinal);
        var comic = Shader("warm_comic.gdshaderinc");
        Assert.Contains("#include \"res://shaders/clouds.gdshaderinc\"", comic, StringComparison.Ordinal);
        Assert.Contains("float clouds = LIGHT_IS_DIRECTIONAL ? cloud_light : 1.0;", comic, StringComparison.Ordinal);
        var project = File.ReadAllText(Path.Combine(TestPaths.Root, "game", "project.godot"));
        Assert.Contains("cloud_drift={", project, StringComparison.Ordinal);
        Assert.Contains("cloud_shadow={", project, StringComparison.Ordinal);
    }
}
