using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.Ui;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3102 part 2 (plan D4672): the player's image AI choice and what the service is told at its start.</summary>
public sealed class ImageAiTests
{
    private static readonly GlassWorld.Contracts.UiTokens Tokens = UiStyle.FromJson(
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "ui", "tokens.json")),
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "ui", "frames.json"))).Tokens;

    private static readonly MixPlayerRange Volume = ContractSerializer
        .Deserialize<SoundMix>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "mix.json"))).PlayerVolumeDb;

    private static readonly GlassWorld.Simulation.Safety.TextGuard Guard =
        GlassWorld.Simulation.Safety.TextGuard.FromJson(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "safety", "rules.json")));

    private static readonly SettingsLimits Limits = new(Tokens, ["de", "en"], Volume, 24, Guard);

    private static readonly string[] RowKeys = ["ui.settings.image_ai", "ui.settings.image_ai.desc"];

    [Fact]
    public void AutoUsesThePlayersComfyUiAndOffOnlyPlainPictures()
    {
        Assert.Equal("auto", ImageAi.Environment(ImageAi.Auto)[ImageAi.BackendVariable]);
        Assert.Equal("mock", ImageAi.Environment(ImageAi.Off)[ImageAi.BackendVariable]);
        Assert.Equal("auto", ImageAi.Backend("hand-edited"));
        Assert.Equal("auto", ImageAi.Backend(null));
    }

    [Fact]
    public void TheChoiceIsSavedAutoByDefaultAndAHandEditedOneIsAuto()
    {
        var fresh = PlayerSettings.Parse(null, Limits);
        Assert.Equal(ImageAi.Auto, fresh.ImageAi);
        Assert.Equal(ImageAi.Off, PlayerSettings.Parse((fresh with { ImageAi = ImageAi.Off }).ToJson(), Limits).ImageAi);
        Assert.Equal(ImageAi.Auto, PlayerSettings.Parse("""{ "image_ai": "sometimes" }""", Limits).ImageAi);
        Assert.Equal(ImageAi.Auto, PlayerSettings.Parse("""{ "image_ai": null }""", Limits).ImageAi);
    }

    [Fact]
    public void TheServiceGetsThePlayersChoicesButACheckRunNone()
    {
        var settings = PlayerSettings.Parse(null, Limits) with { OllamaStart = OllamaStart.Always, ImageAi = ImageAi.Off };

        var player = AiStart.Environment(settings, checkRun: false);
        Assert.Equal("true", player[OllamaStart.ConsentVariable]);
        Assert.Equal("mock", player[ImageAi.BackendVariable]);

        // A check run keeps the service's own configuration (a run script may set a variable itself).
        Assert.Empty(AiStart.Environment(settings, checkRun: true));

        // 'ask' gives no consent, the image AI is always told.
        Assert.Equal([ImageAi.BackendVariable], AiStart.Environment(PlayerSettings.Parse(null, Limits), checkRun: false).Keys);
    }

    [Fact]
    public void AChoiceChangedWhileTheServiceStartedIsSentOnceItAnswers()
    {
        var auto = ImageAi.Environment(ImageAi.Auto);
        Assert.False(ImageAi.NeedsResend(auto, ImageAi.Auto));
        Assert.True(ImageAi.NeedsResend(auto, ImageAi.Off)); // switched to 'off' while it started with 'auto'
        Assert.True(ImageAi.NeedsResend(ImageAi.Environment(ImageAi.Off), ImageAi.Auto));
        Assert.False(ImageAi.NeedsResend(AiStart.Environment(PlayerSettings.Parse(null, Limits), checkRun: true), ImageAi.Off)); // check run
        Assert.False(ImageAi.NeedsResend(null, ImageAi.Off));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void EveryTextOfTheSettingExists(string lang)
    {
        var keys = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", lang + ".json")))
            .RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("key").GetString()).ToHashSet(StringComparer.Ordinal);
        Assert.All(RowKeys.Concat(ImageAi.Choices.Select(ImageAi.ChoiceKey)), k => Assert.Contains(k, keys));
    }
}
