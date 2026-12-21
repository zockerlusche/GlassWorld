using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A1394 part 6b (B9 R28, A3161): which of the core's marks on things are drawn and how - each mark the look data name
/// (look/objects.json marks), once per thing and mark; a mark without an entry is not drawn. Without Godot.
/// </summary>
public static class ThingMarkLooks
{
    /// <summary>The marks to draw, keyed "thing|mark", in a fixed order.</summary>
    public static IReadOnlyList<(string Key, string Thing, LookThingMark Look)> Drawn(IEnumerable<(string Thing, string Mark)> marks, IEnumerable<LookThingMark>? looks)
    {
        ArgumentNullException.ThrowIfNull(marks);
        if (looks is null)
        {
            return [];
        }

        var byMark = looks.GroupBy(l => l.Mark, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return [.. marks
            .Where(m => byMark.ContainsKey(m.Mark))
            .Select(m => ($"{m.Thing}|{m.Mark}", m.Thing, byMark[m.Mark]))
            .DistinctBy(m => m.Item1, StringComparer.Ordinal)
            .OrderBy(m => m.Item1, StringComparer.Ordinal)];
    }
}
