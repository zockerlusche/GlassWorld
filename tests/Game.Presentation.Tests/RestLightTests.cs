using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1394 part 4 (B9 R28, A3159, B2466): the soft light under one who is fading and lies asleep.</summary>
public sealed class RestLightTests
{
    [Fact]
    public void OnlyOneFadingAndLyingHasTheLightAndItGrowsWeakerWithTheWill()
    {
        Assert.Equal(0, RestLight.Share(fading: false, lies: true, will: 0.1, fadingBelow: 0.2, minShare: 0.3));
        Assert.Equal(0, RestLight.Share(fading: true, lies: false, will: 0.1, fadingBelow: 0.2, minShare: 0.3)); // awake: none
        Assert.Equal(1, RestLight.Share(true, true, 0.2, 0.2, 0.3)); // just fading: full
        Assert.Equal(0.5, RestLight.Share(true, true, 0.1, 0.2, 0.3), 6);
        Assert.Equal(0.3, RestLight.Share(true, true, 0.0, 0.2, 0.3), 6); // never to nothing while it lives
    }

    [Fact]
    public void AfterTheDeathTheLightFadesOutSoftly()
    {
        Assert.Equal(0.4, RestLight.AfterDeath(0.4, 0, 8), 6);
        var middle = RestLight.AfterDeath(0.4, 4, 8);
        Assert.InRange(middle, 0.15, 0.25);
        Assert.True(RestLight.AfterDeath(0.4, 6, 8) < middle);
        Assert.Equal(0, RestLight.AfterDeath(0.4, 8, 8));
    }

    [Fact]
    public void TheDataKeepTheLightSoft()
    {
        var figures = ContractSerializer.Deserialize<LookFigures>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")));
        var light = Assert.IsType<FigureRestLight>(figures.RestLight);
        Assert.True(light.Strength <= 0.6, "a soft light, never a glare (B2472)");
        Assert.True(light.MinShare > 0, "while it lives the light never goes out");
        Assert.True(light.FadeOutS >= 3, "after the death it fades out slowly, never at once");
    }
}
