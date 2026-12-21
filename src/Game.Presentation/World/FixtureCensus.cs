namespace GlassWorld.Presentation.World;

/// <summary>What a loaded world holds of the family and culture pieces (Spec 34 A13): counted, not judged.</summary>
/// <param name="Generations">Persons in the longest line from a child up to its oldest known forebear (1: no births).</param>
/// <param name="Graves">Graves (remains of the death data's grave type).</param>
/// <param name="Babies">Inhabitants in the baby stage.</param>
/// <param name="Boats">Things that carry on the water (the crossing data's craft properties).</param>
/// <param name="Settlements">Settlements.</param>
public sealed record FixtureCount(int Generations, int Graves, int Babies, int Boats, int Settlements);

/// <summary>
/// A1394 part 8 (Spec 34 A13): counts what a world loaded for the smoke check holds - generations from the core's births
/// (child, both parents), graves, babies, boats and settlements. Without Godot.
/// </summary>
public static class FixtureCensus
{
    /// <summary>Persons in the longest line from a child up through its parents (1 when there is no birth; a loop counts once).</summary>
    public static int Generations(IEnumerable<(string Child, string A, string B)> births)
    {
        ArgumentNullException.ThrowIfNull(births);
        var parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (child, a, b) in births)
        {
            if (!parents.TryGetValue(child, out var list))
            {
                parents[child] = list = [];
            }

            list.AddRange(new[] { a, b }.Where(p => p != child && !list.Contains(p)));
        }

        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        int Depth(string id, HashSet<string> path)
        {
            if (depth.TryGetValue(id, out var known))
            {
                return known;
            }

            if (!parents.TryGetValue(id, out var up) || !path.Add(id))
            {
                return 1;
            }

            var deepest = 1 + up.Select(p => Depth(p, path)).DefaultIfEmpty(0).Max();
            path.Remove(id);
            depth[id] = deepest;
            return deepest;
        }

        return parents.Keys.Select(c => Depth(c, new HashSet<string>(StringComparer.Ordinal))).DefaultIfEmpty(1).Max();
    }

    /// <summary>The marker line of the smoke check.</summary>
    public static string Line(string source, int frames, FixtureCount count, bool faulted) => System.FormattableString.Invariant(
        $"FIXTURE_OK source={source} frames={frames} generations={count.Generations} graves={count.Graves} babies={count.Babies} boats={count.Boats} settlements={count.Settlements} faulted={faulted}");
}
