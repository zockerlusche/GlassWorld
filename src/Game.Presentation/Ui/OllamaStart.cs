using GlassWorld.Contracts;

namespace GlassWorld.Presentation.Ui;

/// <summary>What the player answered to the question at world start (A3108, GWTL #53868).</summary>
/// <param name="Setting">The choice saved in the settings (<see cref="OllamaStart.Choices"/>).</param>
/// <param name="StartNow">True when the game asks the service to start Ollama now (<c>POST /setup/ollama/start</c>).</param>
public sealed record OllamaStartChoice(string Setting, bool StartNow);

/// <summary>
/// A3108 (finding of the test package A3082, GWTL #53868, #54123): whether the game may start the player's own installed
/// Ollama. Without Ollama the inhabitants think by simple rules - a new player would never find the setting, so the game
/// asks once at a world's start when the self-check says Ollama is installed but not running. Nothing is forced and nothing
/// goes online (B2459): the service starts the program on this computer and ends it again with the game. Godot-free.
/// </summary>
public static class OllamaStart
{
    /// <summary>Ask once at a world's start (until the player chose).</summary>
    public const string Ask = "ask";

    /// <summary>Start it at every game start (the service is told at its start: <see cref="ConsentVariable"/>).</summary>
    public const string Always = "always";

    /// <summary>Never start it and never ask again (the player said no; changeable in Settings › AI).</summary>
    public const string Never = "never";

    /// <summary>The service's setting for the saved consent (A3108 part 1).</summary>
    public const string ConsentVariable = "GW_AI_OLLAMA_START_CONSENT";

    /// <summary>The self-check reason: Ollama is installed but does not run.</summary>
    public const string Stopped = "runtime_stopped";

    /// <summary>The answers of the question, as button keys, in the order shown (the main action last, D366).</summary>
    public const string AnswerNo = "ui.ollama_start.no";

    /// <summary>Start it this time only; nothing is saved (the question comes again at the next start).</summary>
    public const string AnswerNow = "ui.ollama_start.now";

    /// <summary>Start it now and at every game start.</summary>
    public const string AnswerAlways = "ui.ollama_start.always";

    /// <summary>The choices in the order the settings show them.</summary>
    public static IReadOnlyList<string> Choices { get; } = [Ask, Always, Never];

    /// <summary>Text key of a choice in the settings.</summary>
    public static string ChoiceKey(string choice) => "ui.settings.ollama_start." + choice;

    /// <summary>A choice the game knows, else <see cref="Ask"/> (a hand-edited file).</summary>
    public static string Clean(string? choice) => choice is not null && Choices.Contains(choice, StringComparer.Ordinal) ? choice : Ask;

    /// <summary>Whether the self-check says Ollama is installed but not running.</summary>
    public static bool IsStopped(SelfCheck? check) =>
        check?.Checks.Any(c => c.Ai == AiCheckAi.Language && string.Equals(c.Reason, Stopped, StringComparison.Ordinal)) == true;

    /// <summary>Whether to ask at this world's start: Ollama stopped and the player has not chosen yet.</summary>
    public static bool ShouldAsk(SelfCheck? check, string? setting) =>
        string.Equals(Clean(setting), Ask, StringComparison.Ordinal) && IsStopped(check);

    /// <summary>What the service is told at its start: the consent only with 'always'.</summary>
    public static IReadOnlyDictionary<string, string> Environment(string? setting) =>
        string.Equals(Clean(setting), Always, StringComparison.Ordinal)
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [ConsentVariable] = "true" }
            : new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// What an answer does: 'always' saves the consent and starts now; 'only now' starts now and saves nothing (GWTL #54123);
    /// 'no' is saved, so the question does not come at every start.
    /// </summary>
    public static OllamaStartChoice Answer(string answerKey, string? setting) => answerKey switch
    {
        AnswerAlways => new OllamaStartChoice(Always, true),
        AnswerNow => new OllamaStartChoice(Clean(setting), true),
        AnswerNo => new OllamaStartChoice(Never, false),
        _ => throw new ArgumentOutOfRangeException(nameof(answerKey), answerKey, "not an answer of the question"),
    };
}
