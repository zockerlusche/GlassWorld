using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.Audio;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A2789 (B2579/B2580, Marcel F5637 = B): the sleepers breathe and snore softly in the compute night's dream scene - one
/// breath every every_s real seconds while the scene shows and someone sleeps, fading with the scene.
/// </summary>
public sealed class NightSnoreTests
{
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");

    private static readonly LookNight Night =
        ContractSerializer.Deserialize<LookNight>(File.ReadAllText(Path.Combine(Content, "look", "night.json")));

    private static readonly SynthRecipes Recipes =
        ContractSerializer.Deserialize<SynthRecipes>(File.ReadAllText(Path.Combine(Content, "sound", "synth_recipes.json")));

    private static readonly SoundMixer Mixer =
        SoundMixer.FromJson(File.ReadAllText(Path.Combine(Content, "sound", "mix.json")));

    [Fact]
    public void TheShippedSnoreIsAQuietRecipeOfTheSynthOnTheVoicesBusWhichTheDataLeaveOn()
    {
        var snore = Night.Snore;
        Assert.NotNull(snore);
        var recipe = Assert.Single(Recipes.Recipes, r => r.Id == snore.Sound);

        // GWTL #50969: a breath is a voice of the sleepers (the player's voices slider); a bus the data switch off
        // (W1699: ambience, animals) would keep it silent for good.
        var bus = SoundDirector.BusOf(recipe.Bus);
        Assert.Equal(MixBusId.Voices, bus);
        Assert.DoesNotContain(Mixer.Mix.Buses, b => b.Id == bus && b.Off == true);
        Assert.True(recipe.DurationS < snore.EveryS, "a short pause between two breaths");
        Assert.True(snore.VolumeDb <= -12, "quiet: a calm world (B2466)");
    }

    [Fact]
    public void ABreathComesOnlyWhileTheSceneShowsAndSomeoneSleepsThenEveryEverySeconds()
    {
        var data = new NightSnoreSettings { Sound = "sleep.snore", EveryS = 5, VolumeDb = -20 };
        var snore = new NightSnore(data);

        Assert.Null(snore.Update(1, sceneShown: false, scene: 0, sleepers: 2));
        Assert.Null(snore.Update(1, sceneShown: true, scene: 1, sleepers: 0));

        var first = snore.Update(0.1, sceneShown: true, scene: 0.5, sleepers: 2);
        Assert.Equal(new SnoreBreath("sleep.snore", 0, 0.5, -20), first);
        Assert.Null(snore.Update(4.8, sceneShown: true, scene: 1, sleepers: 2));
        Assert.Null(snore.Update(0, sceneShown: true, scene: 1, sleepers: 2)); // paused: nothing moves on
        var second = snore.Update(0.3, sceneShown: true, scene: 1, sleepers: 2);
        Assert.NotNull(second);
        Assert.Equal((1, 1.0), (second.Variant, second.Gain));

        // The morning: silent, and the next night begins with a breath again.
        Assert.Null(snore.Update(1, sceneShown: false, scene: 0, sleepers: 2));
        Assert.NotNull(snore.Update(0.1, sceneShown: true, scene: 0.2, sleepers: 1));
    }

    [Fact]
    public void WithoutDataTheSleepersStaySilent()
    {
        var snore = new NightSnore(null);
        Assert.Null(snore.Update(10, sceneShown: true, scene: 1, sleepers: 2));
    }
}
