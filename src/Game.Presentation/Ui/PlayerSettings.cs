using System.Text.Json;
using System.Text.Json.Serialization;
using GlassWorld.Contracts;

namespace GlassWorld.Presentation.Ui;

/// <summary>What a setting may be: UI tokens, the game's languages and the volume range of the mix data.</summary>
/// <param name="Tokens">UI tokens (UI and text size, hint duration).</param>
/// <param name="Locales">Languages with a text catalog.</param>
/// <param name="VolumeDb">Range of the volume sliders (content/sound/mix.json).</param>
/// <param name="PlayerNameMaxLength">Longest player name (content/player/world_options.json).</param>
/// <param name="Guard">Content guard (R13); a blocked name from a hand-edited file is dropped.</param>
/// <param name="MixDefaultsVersion">Version of the default bus volumes (mix.json); saved volumes of another version are reset.</param>
public sealed record SettingsLimits(UiTokens Tokens, IReadOnlyCollection<string> Locales, MixPlayerRange VolumeDb, int PlayerNameMaxLength, GlassWorld.Simulation.Safety.TextGuard Guard, int MixDefaultsVersion = 1)
{
    /// <summary>B3051: saved volumes of this defaults version or newer are kept when the defaults change (0 = all reset).</summary>
    public int MixKeepFrom { get; init; }

    /// <summary>B3051: per bus key, the defaults version from which its default applies (absent = 1).</summary>
    public IReadOnlyDictionary<string, int> BusDefaultSince { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>A1748: the quality levels of content/look/quality.json (ids), empty when unknown.</summary>
    public IReadOnlyList<string> QualityLevels { get; init; } = [];

    /// <summary>A1748: the data's default quality level (shown when the player chose none).</summary>
    public string? QualityDefault { get; init; }

    /// <summary>A1815: the actions whose key the player may lay anew (the settings data's key rows).</summary>
    public IReadOnlyList<string> KeyActions { get; init; } = [];

}

/// <summary>
/// The player's settings (B6 R4): stored in the game's data folder (<c>settings.json</c>, GameData A1787), never in a
/// world save and never sent to the AI. Unknown or broken files fall back to the defaults; values are
/// clamped to the token ranges, so a hand-edited file cannot break the UI.
/// </summary>
public sealed record PlayerSettings
{
    /// <summary>Format version of the file.</summary>
    public int Version { get; init; } = 1;

    /// <summary>Game language (one with a text catalog); null = system language on first start.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// The player's name (B2535): used outside the aquarium (chronicle, hints, how the game addresses the player);
    /// inhabitants learn it only when the player tells them (sent with what the player says, A2816). The AI service
    /// sees it first for its text check (A3145); until that passed the game uses it nowhere. Null = no name.
    /// </summary>
    public string? PlayerName { get; init; }

    /// <summary>
    /// A3145 (GWTL #52681 A): true once <see cref="PlayerName"/> passed the AI text check; until then the game shows and
    /// sends the name nowhere (<see cref="PlayerNameCheck.Shown"/>). A new name starts unchecked.
    /// </summary>
    public bool PlayerNameChecked { get; init; }

    /// <summary>UI size 0.75..2 (B2513).</summary>
    public double UiScale { get; init; } = 1;

    /// <summary>Text size 0.75..2 (XAG 101).</summary>
    public double TextScale { get; init; } = 1;

    /// <summary>High-contrast palette (XAG 102).</summary>
    public bool HighContrast { get; init; }

    /// <summary>No UI animation, no glass tremor (XAG 117).</summary>
    public bool ReduceMotion { get; init; }

    /// <summary>Feeling symbols above the heads (B2541; on by default, can be switched off).</summary>
    public bool FeelingSymbols { get; init; } = true;

    /// <summary>Hint display time factor 1..max (XAG 116).</summary>
    public int HintDurationFactor { get; init; } = 1;

    /// <summary>Hints stay until closed (XAG 116).</summary>
    public bool HintsUntilDismissed { get; init; }

    /// <summary>Hide everything that is not interactive (XAG 117: watch the world only).</summary>
    public bool HideUi { get; init; }

    /// <summary>Volume per bus in dB (missing = default of the mix data).</summary>
    public Dictionary<string, double> BusVolumesDb { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Mix defaults version the saved volumes belong to (review #106: new defaults reset old volumes once).</summary>
    public int MixDefaultsVersion { get; init; }

    /// <summary>A1749: when the world saves itself (<see cref="GameOptions.AutoSaveModes"/>); every game day by default.</summary>
    public string AutoSave { get; init; } = GameOptions.AutoSaveDay;

    /// <summary>A1749: a knock pauses the world (off by default: a knock is quiet, D957 v4 question 3).</summary>
    public bool PauseOnKnock { get; init; }

    /// <summary>
    /// A3108: may the game start the player's own installed Ollama (<see cref="Ui.OllamaStart.Choices"/>)? 'ask' until the
    /// player answered the question at a world's start; 'always' tells the service at every start, 'never' never asks again.
    /// </summary>
    public string OllamaStart { get; init; } = Ui.OllamaStart.Ask;

    /// <summary>
    /// A3102: the image AI (<see cref="Ui.ImageAi.Choices"/>) - 'auto' uses the player's own ComfyUI when it is ready, 'off'
    /// only plain pictures. Told to the service at its start and sent at once when changed in a running world.
    /// </summary>
    public string ImageAi { get; init; } = Ui.ImageAi.Auto;

    /// <summary>A1815: the player's own key per action (its physical place, e.g. 'W'); an action without one keeps its defaults.</summary>
    public Dictionary<string, string> KeyBindings { get; init; } = new(StringComparer.Ordinal);

    /// <summary>A1789 (B2826): where the player put each kind of window ('x,y' by title key).</summary>
    public Dictionary<string, string> WindowPlaces { get; init; } = new(StringComparer.Ordinal);

    /// <summary>A1749 (B2825): turning with the mouse goes the other way across.</summary>
    public bool InvertTurnX { get; init; }

    /// <summary>A1749 (B2825): tilting with the mouse goes the other way up and down.</summary>
    public bool InvertTurnY { get; init; }

    /// <summary>A1749 (B2825): moving the view with the mouse goes the other way across.</summary>
    public bool InvertPanX { get; init; }

    /// <summary>A1749 (B2825): moving the view with the mouse goes the other way up and down.</summary>
    public bool InvertPanY { get; init; }

    /// <summary>A1749: the mouse axes for the camera.</summary>
    public MouseAxes ToMouseAxes() => new(InvertTurnX, InvertTurnY, InvertPanX, InvertPanY);

    /// <summary>A1748: window mode (<see cref="DisplayChoices.WindowModes"/>), null = as the game starts.</summary>
    public string? WindowMode { get; init; }

    /// <summary>A1748: window size 'WIDTHxHEIGHT' in window mode (one of the data's), null = as the game starts.</summary>
    public string? Resolution { get; init; }

    /// <summary>A1748: wait for the screen's refresh (no tearing).</summary>
    public bool Vsync { get; init; } = true;

    /// <summary>A1748: frame rate limit (one of the data's choices), 0 = none.</summary>
    public int MaxFps { get; init; }

    /// <summary>A1748: quality level id (content/look/quality.json), null = the data's default; takes effect when a world is loaded.</summary>
    public string? Quality { get; init; }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Reads settings; a missing, unreadable or newer file gives the defaults.</summary>
    public static PlayerSettings Parse(string? json, SettingsLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new PlayerSettings().Clamp(limits);
        }

        try
        {
            var settings = JsonSerializer.Deserialize<PlayerSettings>(json, Json);
            return settings is null || settings.Version > 1 ? new PlayerSettings().Clamp(limits) : settings.Clamp(limits);
        }
        catch (JsonException)
        {
            return new PlayerSettings().Clamp(limits);
        }
    }

    /// <summary>Writes the settings as JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The UI part for <see cref="UiStyle"/>.</summary>
    public UiSettings ToUiSettings() => new(UiScale, TextScale, HighContrast, ReduceMotion);

    /// <summary>The hint part for <see cref="ToastBoard"/>.</summary>
    public ToastSettings ToToastSettings() => new(HintDurationFactor, HintsUntilDismissed);

    /// <summary>
    /// A hand-edited name: trimmed, no control characters, cut to the length limit, and through the
    /// content guard like an input in the window (GW1 review #58 C1); empty or blocked = null.
    /// </summary>
    private static string? CleanName(string? name, int maxLength, GlassWorld.Simulation.Safety.TextGuard guard)
    {
        var clean = new string((name ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        clean = clean.Length > maxLength ? clean[..maxLength].TrimEnd() : clean;
        return clean.Length == 0 || !guard.Check(clean).Allowed ? null : clean;
    }

    /// <summary>Values forced into the allowed ranges.</summary>
    public PlayerSettings Clamp(SettingsLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var tokens = limits.Tokens;
        var name = CleanName(PlayerName, limits.PlayerNameMaxLength, limits.Guard);
        return this with
        {
            Language = Language is not null && limits.Locales.Contains(Language, StringComparer.Ordinal) ? Language : null,
            PlayerName = name,

            // A3145: the check holds only for the very name it judged - a name the cleaning changed is checked anew.
            PlayerNameChecked = PlayerNameChecked && name is not null && string.Equals(name, PlayerName, StringComparison.Ordinal),
            UiScale = UiScaling.Snap(UiScale, tokens.UiScale),
            TextScale = UiScaling.Snap(TextScale, tokens.TextScale),
            HintDurationFactor = Math.Clamp(HintDurationFactor, 1, tokens.Toast.MaxDurationFactor),

            // A1748: only the choices of the data; anything else (hand-edited) is 'as the game starts' / no limit / default.
            WindowMode = WindowMode is not null && DisplayChoices.WindowModes.Contains(WindowMode, StringComparer.Ordinal) ? WindowMode : null,
            Resolution = Resolution is not null && tokens.Graphics.Resolutions.Contains(Resolution, StringComparer.Ordinal) ? Resolution : null,
            MaxFps = tokens.Graphics.FpsChoices.Contains(MaxFps) ? MaxFps : 0,
            Quality = Quality is not null && limits.QualityLevels.Contains(Quality, StringComparer.Ordinal) ? Quality : null,

            // A1815: only the data's actions, no empty or reserved key.
            KeyBindings = Ui.KeyBindings.Clean(KeyBindings, limits.KeyActions),

            // A1789: only readable places, not too many.
            WindowPlaces = WindowPlacement.Clean(WindowPlaces),

            // A1749: a mode or speed the game does not know (hand-edited) falls back to the default.
            AutoSave = AutoSave is not null && GameOptions.AutoSaveModes.Contains(AutoSave, StringComparer.Ordinal) ? AutoSave : GameOptions.AutoSaveDay,

            // A3108: a choice the game does not know (hand-edited) asks again.
            OllamaStart = Ui.OllamaStart.Clean(OllamaStart),

            // A3102: a choice the game does not know (hand-edited) is 'auto'.
            ImageAi = Ui.ImageAi.Clean(ImageAi),

            // A hand-edited "bus_volumes_db": null must not break the UI either.
            MixDefaultsVersion = limits.MixDefaultsVersion,
            BusVolumesDb = KeptVolumes(BusVolumesDb, MixDefaultsVersion, limits)
                .Where(v => !string.IsNullOrEmpty(v.Key))
                .ToDictionary(v => v.Key, v => Math.Clamp(v.Value, limits.VolumeDb.Min, limits.VolumeDb.Max), StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// The saved volumes that stay: all of the same defaults version; of an older one from limits.MixKeepFrom on, those of
    /// buses whose default did not change since (B3051: Marcel's set values stay, a new default reaches only its bus);
    /// older ones none (review #106).
    /// </summary>
    private static IEnumerable<KeyValuePair<string, double>> KeptVolumes(IReadOnlyDictionary<string, double>? saved, int savedVersion, SettingsLimits limits)
    {
        if (saved is null)
        {
            return [];
        }

        if (savedVersion == limits.MixDefaultsVersion)
        {
            return saved;
        }

        return limits.MixKeepFrom > 0 && savedVersion >= limits.MixKeepFrom
            ? saved.Where(v => limits.BusDefaultSince.GetValueOrDefault(v.Key, 1) <= savedVersion)
            : [];
    }
}
