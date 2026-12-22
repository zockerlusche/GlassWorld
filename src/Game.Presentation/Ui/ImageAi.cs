namespace GlassWorld.Presentation.Ui;

/// <summary>
/// A3102 part 2 (plan D4672): the player's choice of the image AI. 'auto' = the service uses the player's own ComfyUI when it
/// finds one ready on this computer (127.0.0.1 only, B2459) and otherwise makes a plain stand-in picture that the core asks
/// for again later; 'off' = always the plain picture, nothing is searched. Godot-free.
/// </summary>
public static class ImageAi
{
    /// <summary>The player's ComfyUI when it is ready, else a plain picture.</summary>
    public const string Auto = "auto";

    /// <summary>Plain pictures only.</summary>
    public const string Off = "off";

    /// <summary>The service's setting for the image backend at its start (A3102 part 1: mock | auto | comfyui).</summary>
    public const string BackendVariable = "GW_AI_IMAGE_BACKEND";

    /// <summary>The choices in the order the settings show them.</summary>
    public static IReadOnlyList<string> Choices { get; } = [Auto, Off];

    /// <summary>Text key of a choice in the settings.</summary>
    public static string ChoiceKey(string choice) => "ui.settings.image_ai." + choice;

    /// <summary>A choice the game knows, else <see cref="Auto"/> (a hand-edited file).</summary>
    public static string Clean(string? choice) => choice is not null && Choices.Contains(choice, StringComparer.Ordinal) ? choice : Auto;

    /// <summary>The service's backend for a choice: 'auto' stays, 'off' is the plain picture ('mock').</summary>
    public static string Backend(string? choice) => string.Equals(Clean(choice), Off, StringComparison.Ordinal) ? "mock" : "auto";

    /// <summary>
    /// A3102 (review GWTL #54195): whether the service still runs with another image AI than the player's choice - the
    /// choice changed while the service was starting (its POST found no service). Then the game sends it once the service
    /// answers. A service started without the variable (a check run) is never corrected.
    /// </summary>
    /// <param name="started">What the service was told at its start (<see cref="AiStart.Environment"/>).</param>
    /// <param name="choice">The player's choice now.</param>
    public static bool NeedsResend(IReadOnlyDictionary<string, string>? started, string? choice) =>
        started is not null
        && started.TryGetValue(BackendVariable, out var backend)
        && !string.Equals(backend, Backend(choice), StringComparison.Ordinal);

    /// <summary>What the service is told at its start for the image AI.</summary>
    public static IReadOnlyDictionary<string, string> Environment(string? choice) =>
        new Dictionary<string, string>(StringComparer.Ordinal) { [BackendVariable] = Backend(choice) };
}

/// <summary>A3108 + A3102: the player's AI choices for the service's start, all in one place.</summary>
public static class AiStart
{
    /// <summary>
    /// The settings the service gets from the player's choices. A check run (smoke, pictures, benchmark) passes none: the
    /// service keeps its own configuration, and a run script may still set a variable itself (the process inherits it).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Environment(PlayerSettings settings, bool checkRun)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        if (checkRun)
        {
            return environment;
        }

        foreach (var (key, value) in OllamaStart.Environment(settings.OllamaStart).Concat(ImageAi.Environment(settings.ImageAi)))
        {
            environment[key] = value;
        }

        return environment;
    }
}
