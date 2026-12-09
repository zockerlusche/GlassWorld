using GlassWorld.Simulation;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A1500 (D682): the readable name of a kind of thing - the one rule for every text that names a type. Runtime types
/// have no vocabulary key, and showing the key ("vocab.object.inv_831d6252b1e8") is what Marcel saw in the questions:
/// an invention is named by its inhabitants' name, a process variant (a cooled, dried, … thing) by the type it came from,
/// and a type nobody named reads as "something unknown" - never a key.
/// </summary>
public static class ThingNames
{
    /// <summary>Text of a thing nobody has a name for.</summary>
    public const string SomethingKey = "ui.chronicle.something";

    // Variants of variants are followed this far at most (each step is one process; real chains are short).
    private const int MostRoots = 8;

    /// <summary>
    /// The name of <paramref name="typeId"/> in the language of now: <paramref name="tr"/> translates a key (returning the
    /// key when unknown), <paramref name="english"/> picks the invention's English name; <paramref name="host"/> knows the
    /// inventions and variants of the running world (null: content names only).
    /// </summary>
    public static string Of(string typeId, Func<string, string> tr, SimulationHost? host, bool english)
    {
        ArgumentNullException.ThrowIfNull(typeId);
        ArgumentNullException.ThrowIfNull(tr);
        var type = typeId;
        for (var step = 0; step < MostRoots; step++)
        {
            if (host?.Inventions.Invention(type) is { } invention)
            {
                return english ? invention.Name.En : invention.Name.De;
            }

            if (host?.Processes?.RootOf(type) is not { } root || root == type)
            {
                break;
            }

            type = root;
        }

        return Named(type, tr);
    }

    /// <summary>The vocabulary name of a type, or "something unknown" when the vocabulary has none.</summary>
    public static string Named(string typeId, Func<string, string> tr)
    {
        ArgumentNullException.ThrowIfNull(typeId);
        ArgumentNullException.ThrowIfNull(tr);
        var key = VocabKeys.ObjectType(typeId);
        var text = tr(key);
        return string.IsNullOrEmpty(text) || text == key ? tr(SomethingKey) : text;
    }
}
