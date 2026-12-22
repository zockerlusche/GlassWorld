using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.Ui;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3108 (GWTL #53868, #54123): the game asks once whether it may start the player's installed Ollama.</summary>
public sealed class OllamaStartTests
{
    private static readonly GlassWorld.Contracts.UiTokens Tokens = UiStyle.FromJson(
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "ui", "tokens.json")),
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "ui", "frames.json"))).Tokens;

    private static readonly MixPlayerRange Volume = ContractSerializer
        .Deserialize<SoundMix>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "mix.json"))).PlayerVolumeDb;

    private static readonly GlassWorld.Simulation.Safety.TextGuard Guard =
        GlassWorld.Simulation.Safety.TextGuard.FromJson(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "safety", "rules.json")));

    private static readonly SettingsLimits Limits = new(Tokens, ["de", "en"], Volume, 24, Guard);

    /// <summary>A self-check whose language line has the given reason.</summary>
    private static SelfCheck Check(string languageReason)
    {
        var check = ContractSerializer.Deserialize<SelfCheck>(
            File.ReadAllText(Path.Combine(TestPaths.Root, "contracts", "examples", "valid", "self-check.nodes-missing.json")));
        var language = check.Checks.Single(c => c.Ai == AiCheckAi.Language);
        language.State = AiCheckState.Problem;
        language.Reason = languageReason;
        return check;
    }

    [Fact]
    public void ItAsksOnlyWhenOllamaIsInstalledButStoppedAndThePlayerNeverChose()
    {
        Assert.True(OllamaStart.ShouldAsk(Check(OllamaStart.Stopped), OllamaStart.Ask));
        Assert.False(OllamaStart.ShouldAsk(Check(OllamaStart.Stopped), OllamaStart.Never)); // 'no' is not asked again
        Assert.False(OllamaStart.ShouldAsk(Check(OllamaStart.Stopped), OllamaStart.Always)); // the service starts it itself
        Assert.False(OllamaStart.ShouldAsk(Check("runtime_missing"), OllamaStart.Ask)); // not installed: nothing to start
        Assert.False(OllamaStart.ShouldAsk(null, OllamaStart.Ask)); // no self-check (no service, smoke): never
        Assert.True(OllamaStart.ShouldAsk(Check(OllamaStart.Stopped), "hand-edited")); // unknown = ask
    }

    [Fact]
    public void TheAnswersSaveAndStartAsAgreed()
    {
        Assert.Equal(new OllamaStartChoice(OllamaStart.Always, true), OllamaStart.Answer(OllamaStart.AnswerAlways, OllamaStart.Ask));
        Assert.Equal(new OllamaStartChoice(OllamaStart.Ask, true), OllamaStart.Answer(OllamaStart.AnswerNow, OllamaStart.Ask)); // nothing saved
        Assert.Equal(new OllamaStartChoice(OllamaStart.Never, false), OllamaStart.Answer(OllamaStart.AnswerNo, OllamaStart.Ask));
        Assert.Throws<ArgumentOutOfRangeException>(() => OllamaStart.Answer("ui.ollama_start.maybe", OllamaStart.Ask));
    }

    [Fact]
    public void OnlyAlwaysTellsTheServiceItsConsent()
    {
        Assert.Equal("true", OllamaStart.Environment(OllamaStart.Always)[OllamaStart.ConsentVariable]);
        Assert.Empty(OllamaStart.Environment(OllamaStart.Ask));
        Assert.Empty(OllamaStart.Environment(OllamaStart.Never));
        Assert.Empty(OllamaStart.Environment(null));
    }

    [Fact]
    public void TheChoiceIsSavedAsksByDefaultAndAHandEditedOneAsksAgain()
    {
        var fresh = PlayerSettings.Parse(null, Limits);
        Assert.Equal(OllamaStart.Ask, fresh.OllamaStart);

        var saved = PlayerSettings.Parse((fresh with { OllamaStart = OllamaStart.Never }).ToJson(), Limits);
        Assert.Equal(OllamaStart.Never, saved.OllamaStart);

        Assert.Equal(OllamaStart.Ask, PlayerSettings.Parse("""{ "ollama_start": "sometimes" }""", Limits).OllamaStart);
        Assert.Equal(OllamaStart.Ask, PlayerSettings.Parse("""{ "ollama_start": null }""", Limits).OllamaStart);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void EveryTextOfTheQuestionAndTheSettingExists(string lang)
    {
        var keys = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", lang + ".json")))
            .RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("key").GetString()).ToHashSet(StringComparer.Ordinal);
        var needed = new[] { "ui.ollama_start.title", "ui.ollama_start.text", OllamaStart.AnswerNo, OllamaStart.AnswerNow, OllamaStart.AnswerAlways, "ui.settings.ollama_start_now" }
            .Concat(OllamaStart.Choices.Select(OllamaStart.ChoiceKey));
        Assert.All(needed, k => Assert.Contains(k, keys));
    }
}
