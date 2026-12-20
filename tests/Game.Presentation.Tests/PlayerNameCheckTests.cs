using GlassWorld.Contracts;
using GlassWorld.Presentation.Ui;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A3145 (plan D4567 option A, GWTL #52681, review points GW3 #52774): the player's name is used only after the AI text
/// check passed; an unchecked or refused name stands nowhere, no verdict waits for a later try.
/// </summary>
public sealed class PlayerNameCheckTests
{
    private static readonly GlassWorld.Contracts.UiTokens Tokens = UiStyle.FromJson(
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "ui", "tokens.json")),
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "ui", "frames.json"))).Tokens;

    private static readonly GlassWorld.Contracts.MixPlayerRange Volume = GlassWorld.Contracts.Validation.ContractSerializer
        .Deserialize<GlassWorld.Contracts.SoundMix>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "mix.json"))).PlayerVolumeDb;

    private static readonly GlassWorld.Simulation.Safety.TextGuard Guard =
        GlassWorld.Simulation.Safety.TextGuard.FromJson(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "safety", "rules.json")));

    private static readonly SettingsLimits Limits = new(Tokens, ["de", "en"], Volume, 24, Guard);

    [Fact]
    public void AnUncheckedNameStandsNowhere()
    {
        var entered = PlayerNameCheck.Entered(new PlayerSettings(), "Marcel");

        Assert.Equal("Marcel", entered.PlayerName); // stored ...
        Assert.False(entered.PlayerNameChecked);
        Assert.Null(PlayerNameCheck.Shown(entered)); // ... but not used: chronicle title, export and sending read Shown
        Assert.True(PlayerNameCheck.Needed(entered));
    }

    [Fact]
    public void AnAllowedNameIsUsed()
    {
        var judged = PlayerNameCheck.Judged(PlayerNameCheck.Entered(new PlayerSettings(), "Ayşe"), "Ayşe", allowed: true);

        Assert.Equal("Ayşe", PlayerNameCheck.Shown(judged));
        Assert.False(PlayerNameCheck.Needed(judged));
        Assert.Equal(string.Empty, PlayerNameCheck.VerdictKey(true));
    }

    [Fact]
    public void ARefusedNameIsDroppedWithTheCalmLine()
    {
        var judged = PlayerNameCheck.Judged(PlayerNameCheck.Entered(new PlayerSettings(), "Knife Killer"), "Knife Killer", allowed: false);

        Assert.Null(judged.PlayerName);
        Assert.Null(PlayerNameCheck.Shown(judged));
        Assert.False(PlayerNameCheck.Needed(judged)); // nothing left to check again at the next start
        Assert.Equal("ui.settings.problem.name_blocked", PlayerNameCheck.VerdictKey(false));
    }

    [Fact]
    public void NoVerdictWaitsForALaterTry()
    {
        var entered = PlayerNameCheck.Entered(new PlayerSettings(), "Marcel");
        var judged = PlayerNameCheck.Judged(entered, "Marcel", allowed: null);

        Assert.Same(entered, judged);
        Assert.True(PlayerNameCheck.Needed(judged));
        Assert.Null(PlayerNameCheck.Shown(judged));
        Assert.Equal("ui.settings.name.later", PlayerNameCheck.VerdictKey(null));
    }

    [Fact]
    public void AVerdictOnAnOlderNameChangesNothing()
    {
        // The player typed another name while the first was being checked: the late verdict must not mark the new one.
        var now = PlayerNameCheck.Entered(PlayerNameCheck.Entered(new PlayerSettings(), "Anna"), "Lena");

        Assert.Same(now, PlayerNameCheck.Judged(now, "Anna", allowed: true));
        Assert.Same(now, PlayerNameCheck.Judged(now, "Anna", allowed: false));
        Assert.Null(PlayerNameCheck.Shown(now));
    }

    [Fact]
    public void ANewNameStartsUncheckedTheSameKeepsItsState()
    {
        var checkedName = new PlayerSettings { PlayerName = "Marcel", PlayerNameChecked = true };

        Assert.Same(checkedName, PlayerNameCheck.Entered(checkedName, "Marcel"));
        Assert.False(PlayerNameCheck.Entered(checkedName, "Marco").PlayerNameChecked);
        Assert.Null(PlayerNameCheck.Entered(checkedName, null).PlayerName);
        Assert.False(PlayerNameCheck.Needed(PlayerNameCheck.Entered(checkedName, null)));
    }

    [Fact]
    public void TheCheckSurvivesTheFileButOnlyForTheVeryName()
    {
        var checkedName = new PlayerSettings { PlayerName = "Marcel", PlayerNameChecked = true };
        Assert.Equal("Marcel", PlayerNameCheck.Shown(PlayerSettings.Parse(checkedName.ToJson(), Limits)));

        // A hand-edited file: a name the cleaning changes (too long, cut) or drops is not the checked one.
        var tooLong = new PlayerSettings { PlayerName = new string('a', 30), PlayerNameChecked = true }.Clamp(Limits);
        Assert.False(tooLong.PlayerNameChecked);
        Assert.False(new PlayerSettings { PlayerName = null, PlayerNameChecked = true }.Clamp(Limits).PlayerNameChecked);

        // An older file without the field: the name waits for the check (option A - nothing unchecked is shown).
        var old = PlayerSettings.Parse("{\"version\":1,\"player_name\":\"Marcel\"}", Limits);
        Assert.Equal("Marcel", old.PlayerName);
        Assert.Null(PlayerNameCheck.Shown(old));
    }

    [Fact]
    public void ARefusalTheWindowDoesNotShowGetsOneCalmHint()
    {
        // A3155 (GW3 #52833): the check at a world's start refuses while the settings window is closed.
        var hint = PlayerNameCheck.Hint(false, windowShowsIt: false);
        Assert.NotNull(hint);
        Assert.Equal(PlayerNameCheck.RefusedHintKey, hint.TextKey);
        Assert.Equal(PlayerNameCheck.HintGroup, hint.Group);
        Assert.Empty(hint.Args);

        Assert.Null(PlayerNameCheck.Hint(false, windowShowsIt: true)); // the window has its own line
        Assert.Null(PlayerNameCheck.Hint(true, windowShowsIt: false));
        Assert.Null(PlayerNameCheck.Hint(null, windowShowsIt: false)); // no verdict: the name just waits

        // Once per name: the refusal drops it, so nothing is left to check and refuse again.
        var refused = PlayerNameCheck.Judged(new PlayerSettings { PlayerName = "Bad" }, "Bad", false);
        Assert.False(PlayerNameCheck.Needed(refused));
    }

    [Fact]
    public void TheSecondTryWaitsForTheLanguageAiToBeReady()
    {
        static SelfCheck With(AiCheckAi ai, AiCheckState state) => new()
        {
            ContractVersion = ContractInfo.Version,
            Checks = [new AiCheck { Ai = ai, State = state, Reason = "x", MessageKey = "m" }],
        };

        Assert.True(PlayerNameCheck.LanguageReady(With(AiCheckAi.Language, AiCheckState.Ok)));
        Assert.False(PlayerNameCheck.LanguageReady(With(AiCheckAi.Language, AiCheckState.Preparing)));
        Assert.False(PlayerNameCheck.LanguageReady(With(AiCheckAi.Language, AiCheckState.Problem)));
        Assert.False(PlayerNameCheck.LanguageReady(With(AiCheckAi.Image, AiCheckState.Ok)));
        Assert.False(PlayerNameCheck.LanguageReady(null));
    }

    [Fact]
    public void TheHintHasItsTextInBothLanguages()
    {
        foreach (var language in new[] { "de", "en" })
        {
            var catalogue = File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", language + ".json"));
            Assert.Contains("\"" + PlayerNameCheck.RefusedHintKey + "\"", catalogue, StringComparison.Ordinal);
        }
    }
}
