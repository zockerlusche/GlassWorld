namespace GlassWorld.Presentation.Ui;

/// <summary>
/// A3145 (B6 R13, plan D4567 option A, GWTL #52681): the player's name passes the AI text check before the game uses it.
/// An unchecked name is stored but shown nowhere - not in the chronicle title, its export or what the player sends; the
/// chronicle then has its plain title. The check runs once a world's AI service is up (at the start and when the name
/// changes); no verdict leaves the name unchecked for a later try, a refused name is dropped. Pure transitions, so the
/// game and its settings window take the same step from the same verdict.
/// </summary>
public static class PlayerNameCheck
{
    /// <summary>The settings window's line while a check runs.</summary>
    public const string CheckingKey = "ui.settings.name.checking";

    /// <summary>The settings window's line for a name that waits for a world with its AI.</summary>
    public const string LaterKey = "ui.settings.name.later";

    /// <summary>The settings window's line for a refused name (the same calm line as the prefilter's).</summary>
    public const string RefusedKey = "ui.settings.problem.name_blocked";

    /// <summary>
    /// A3155 (GW3 #52833): the hint on screen for a name refused while the settings window is closed (the check at a
    /// world's start) - it says where to choose another, since the window's own line is not there to say it.
    /// </summary>
    public const string RefusedHintKey = "msg.hint.player_name_refused";

    /// <summary>The hint's group: one at a time on the board.</summary>
    public const string HintGroup = "player_name";

    /// <summary>
    /// A3155: the hint after a verdict - only for a refusal no open settings window shows (it has its own line);
    /// null otherwise. A refused name is dropped, so the hint comes once per name.
    /// </summary>
    public static ToastMessage? Hint(bool? allowed, bool windowShowsIt) =>
        allowed == false && !windowShowsIt
            ? new ToastMessage(RefusedHintKey, new Dictionary<string, string>(), HintGroup)
            : null;

    /// <summary>
    /// A3155 (GW3 #52833): true when the self-check says the language AI is ready (its model loaded) - then a name
    /// check that got no verdict at the start is worth one more try. No self-check = not ready.
    /// </summary>
    public static bool LanguageReady(GlassWorld.Contracts.SelfCheck? check) =>
        check is not null && check.Checks.Any(c => c.Ai == GlassWorld.Contracts.AiCheckAi.Language
            && c.State == GlassWorld.Contracts.AiCheckState.Ok);

    /// <summary>The name the game may use: only a checked one, otherwise none.</summary>
    public static string? Shown(PlayerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.PlayerNameChecked ? settings.PlayerName : null;
    }

    /// <summary>True when there is a name that has not passed the check yet.</summary>
    public static bool Needed(PlayerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.PlayerName is not null && !settings.PlayerNameChecked;
    }

    /// <summary>The player entered a name (null = none): a new name starts unchecked, the same one keeps its state.</summary>
    public static PlayerSettings Entered(PlayerSettings settings, string? name)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return string.Equals(settings.PlayerName, name, StringComparison.Ordinal)
            ? settings
            : settings with { PlayerName = name, PlayerNameChecked = false };
    }

    /// <summary>
    /// The verdict on <paramref name="name"/>: allowed marks it checked, refused drops it, no verdict (null) changes
    /// nothing. A verdict on a name that is no longer the stored one (changed meanwhile) changes nothing either.
    /// Unchanged settings come back as the same instance.
    /// </summary>
    public static PlayerSettings Judged(PlayerSettings settings, string name, bool? allowed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (allowed is null || !string.Equals(settings.PlayerName, name, StringComparison.Ordinal))
        {
            return settings;
        }

        if (allowed.Value)
        {
            return settings.PlayerNameChecked ? settings : settings with { PlayerNameChecked = true };
        }

        return settings with { PlayerName = null, PlayerNameChecked = false };
    }

    /// <summary>The settings window's line after a verdict: none when allowed, the calm refusal, or 'later'.</summary>
    public static string VerdictKey(bool? allowed) => allowed switch
    {
        true => string.Empty,
        false => RefusedKey,
        null => LaterKey,
    };
}
