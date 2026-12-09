using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Safety;

namespace GlassWorld.Presentation.World;

/// <summary>What the player chose for a new world (B6 R3); options come from content/player.</summary>
/// <param name="Name">World name (player input, checked).</param>
/// <param name="Seed">World seed (shown, so a world can be made again).</param>
/// <param name="Size">Size option id.</param>
/// <param name="Climate">Climate option id.</param>
/// <param name="StartFavor">Start favour, one of the start options of content/player/favor.json.</param>
/// <param name="Resources">A1770: resources option id (poor/normal/rich), or null = the data's default.</param>
/// <param name="StartPairs">A1770: pairs of inhabitants at the start, or null = the preset's pairs.</param>
/// <param name="Terrain">A1833: terrain option id (flat/hilly/mountainous), or null = the data's default.</param>
/// <param name="Distribution">A1833: distribution option id (scattered/normal/clustered), or null = the data's default.</param>
/// <param name="Inhabitants">A1774: the start inhabitants the player designed, in start order, or null = all drawn from the seed.</param>
/// <param name="Extended">A1773: the option chosen per further 'Erweitert' control (control id to option id); null = the data's defaults.</param>
public sealed record NewWorldChoice(string Name, ulong Seed, string Size, string Climate, int StartFavor, string? Resources = null, int? StartPairs = null, string? Terrain = null, string? Distribution = null, IReadOnlyList<Simulation.State.StartInhabitantSpec>? Inhabitants = null, IReadOnlyDictionary<string, string>? Extended = null);

/// <summary>
/// Checks of the "new world" form without Godot: the name is a player input with a length limit from
/// the data and goes through the content guard (R13); the seed is a number or empty (then one is drawn
/// and shown).
/// </summary>
public static class NewWorldModel
{
    /// <summary>Text key of the problem with a world name, or null if it is fine.</summary>
    public static string? NameProblem(string? name, WorldOptions options, TextGuard guard)
    {
        ArgumentNullException.ThrowIfNull(options);
        return InputProblem(name, options.NameMaxLength, guard) switch
        {
            "empty" => "ui.new_world.problem.name_empty",
            "long" => "ui.new_world.problem.name_long",
            "characters" => "ui.new_world.problem.name_characters",
            "blocked" => "ui.new_world.problem.name_blocked",
            _ => null,
        };
    }

    /// <summary>
    /// Problem of a short player input (names): <c>empty</c>, <c>long</c>, <c>characters</c>,
    /// <c>blocked</c> (content guard, R13), or null if it is fine. Callers map it to their own full
    /// text keys (whole literals, so the text check sees them).
    /// </summary>
    public static string? InputProblem(string? text, int maxLength, TextGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return "empty";
        }

        if (trimmed.Length > maxLength)
        {
            return "long";
        }

        if (trimmed.Any(char.IsControl))
        {
            return "characters";
        }

        return guard.Check(trimmed).Allowed ? null : "blocked";
    }

    /// <summary>Reads the seed field: empty = draw one (<c>Ok</c> with null), a whole number, or not ok.</summary>
    public static (bool Ok, ulong? Seed) ParseSeed(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return (true, null);
        }

        return ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var seed) ? (true, seed) : (false, null);
    }

    /// <summary>
    /// A fresh seed from the wall clock when the player leaves the field empty. Presentation only: the
    /// seed is then fixed, shown and stored, so the world itself stays reproducible.
    /// </summary>
    public static ulong DrawSeed(DateTimeOffset now)
    {
        // SplitMix64 finaliser: nearby times give unrelated seeds.
        var z = (ulong)now.ToUnixTimeMilliseconds() + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return (z ^ (z >> 31)) % 1_000_000_000UL;
    }
}
