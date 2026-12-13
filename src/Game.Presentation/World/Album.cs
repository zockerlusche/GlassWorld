using GlassWorld.Contracts;
using GlassWorld.Simulation.Inventions;

namespace GlassWorld.Presentation.World;

/// <summary>One page of the discovery album: a reached milestone, its name key and the game day.</summary>
/// <param name="MilestoneId">Milestone id (content/milestones/catalog.json).</param>
/// <param name="TextKey">Text key of the milestone's name (DE/EN).</param>
/// <param name="Day">Absolute game day it was reached (tick / ticks per day, as the chronicle pages count).</param>
/// <param name="Tick">Tick it was reached.</param>
/// <param name="InhabitantId">Who reached it.</param>
public sealed record AlbumEntry(string MilestoneId, string TextKey, long Day, long Tick, string InhabitantId);

/// <summary>
/// B3057 (A2818): the discovery album is a view over the milestones the core recognised (first fire, first
/// word, first hut, first child - all of the data). The core reaches each milestone once per world and keeps
/// its tick in the save game, so each page is given once, with its day; nothing is decided here.
/// </summary>
public static class Album
{
    /// <summary>The album pages, oldest first; milestones the data no longer names are left out.</summary>
    /// <param name="reached">The core's reached milestones (<see cref="MilestoneSystem.Reached"/>).</param>
    /// <param name="catalog">The milestones of the data, or null for none.</param>
    /// <param name="ticksPerDay">Ticks of a game day.</param>
    public static IReadOnlyList<AlbumEntry> Entries(IEnumerable<ReachedMilestone> reached, MilestoneCatalog? catalog, long ticksPerDay)
    {
        ArgumentNullException.ThrowIfNull(reached);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerDay);
        var keys = (catalog?.Milestones ?? []).ToDictionary(m => m.Id, m => m.TextKey, StringComparer.Ordinal);
        return
        [
            .. reached
                .Where(r => keys.ContainsKey(r.Id))
                .GroupBy(r => r.Id, StringComparer.Ordinal)
                .Select(g => g.MinBy(r => r.Tick)!)
                .OrderBy(r => r.Tick)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => new AlbumEntry(r.Id, keys[r.Id], r.Tick / ticksPerDay, r.Tick, r.InhabitantId)),
        ];
    }
}

/// <summary>One issue of the island newspaper: the day, its milestones and the chosen chronicle entries.</summary>
/// <param name="Day">Absolute game day of the issue.</param>
/// <param name="Milestones">The day's album pages (they lead the issue).</param>
/// <param name="Entries">The chosen chronicle entries, in the order they happened.</param>
public sealed record NewspaperIssue(long Day, IReadOnlyList<AlbumEntry> Milestones, IReadOnlyList<ChronicleEntry> Entries);

/// <summary>
/// B3057 (A2818): the island newspaper is the chronicle's day page with a limit per issue (data
/// <c>newspaper.max_items</c> in content/chronicle/kinds.json). The day's milestones lead; then one entry of each
/// kind in the order of the kinds data, then the rest by time, until the limit. Lines and names come from the
/// chronicle as everywhere (DE/EN keys, no AI). Without the setting there is no newspaper.
/// </summary>
public static class IslandNewspaper
{
    /// <summary>The issue of a day, or null if the data has no newspaper or the day holds nothing.</summary>
    /// <param name="book">The chronicle.</param>
    /// <param name="kinds">The chronicle kinds (their order and the newspaper setting).</param>
    /// <param name="album">The album pages (<see cref="Album.Entries"/>).</param>
    /// <param name="day">Absolute game day.</param>
    public static NewspaperIssue? Issue(ChronicleBook book, ChronicleKinds kinds, IReadOnlyList<AlbumEntry> album, long day)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(album);
        if (kinds.Newspaper is not { } settings)
        {
            return null;
        }

        var max = settings.MaxItems;
        var milestones = album.Where(a => a.Day == day).OrderBy(a => a.Tick).Take(max).ToList();
        var room = max - milestones.Count;
        var order = kinds.Kinds.Select((k, i) => (k.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        var all = book.On(day);
        var first = Enumerable.Range(0, all.Count)
            .GroupBy(i => all[i].Kind.Id, StringComparer.Ordinal)
            .OrderBy(g => order.GetValueOrDefault(g.Key, int.MaxValue))
            .Select(g => g.First());
        // Positions, not entries: two entries alike in every field are still two (records compare by value).
        var picked = first.Concat(Enumerable.Range(0, all.Count)).Distinct().Take(Math.Max(0, room)).ToHashSet();
        var chosen = Enumerable.Range(0, all.Count).Where(picked.Contains).Select(i => all[i]).ToList();
        return milestones.Count == 0 && chosen.Count == 0 ? null : new NewspaperIssue(day, milestones, chosen);
    }
}
