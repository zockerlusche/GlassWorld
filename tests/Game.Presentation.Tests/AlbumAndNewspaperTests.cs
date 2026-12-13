using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Time;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// B3057 (A2818): the discovery album is a view over the core's milestones (each once, with its day); the island
/// newspaper is the chronicle's day page with a limit per issue from the data.
/// </summary>
public sealed class AlbumAndNewspaperTests
{
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");

    private static readonly ChronicleKinds Kinds =
        ContractSerializer.Deserialize<ChronicleKinds>(File.ReadAllText(Path.Combine(Content, "chronicle", "kinds.json")));

    private static readonly MilestoneCatalog Catalog =
        ContractSerializer.Deserialize<MilestoneCatalog>(File.ReadAllText(Path.Combine(Content, "milestones", "catalog.json")));

    private static readonly WorldCalendar Calendar = WorldCalendar.FromJson(File.ReadAllText(Path.Combine(Content, "world", "time.json")));

    [Fact]
    public void TheAlbumListsEachReachedMilestoneOnceOldestFirstWithItsDayAndName()
    {
        var perDay = Calendar.TicksPerDay;
        var word = Catalog.Milestones.First(m => m.Event is not null);
        var made = Catalog.Milestones.First(m => m.MadeWith is { Count: > 0 });
        var reached = new[]
        {
            new ReachedMilestone(word.Id, (3 * perDay) + 7, "inh-000002", null),
            new ReachedMilestone(made.Id, 12, "inh-000001", "stone"),
            new ReachedMilestone("gone_from_the_data", 20, "inh-000001", null),
        };

        var album = Album.Entries(reached, Catalog, perDay);

        Assert.Equal([made.Id, word.Id], album.Select(a => a.MilestoneId));
        Assert.Equal((made.TextKey, 0L, "inh-000001"), (album[0].TextKey, album[0].Day, album[0].InhabitantId));
        Assert.Equal((word.TextKey, 3L), (album[1].TextKey, album[1].Day));
        Assert.Empty(Album.Entries(reached, null, perDay));
    }

    [Fact]
    public void AnIssueKeepsTheLimitLeadsWithMilestonesAndShowsEveryKindBeforeMoreOfOne()
    {
        var max = Kinds.Newspaper!.MaxItems;
        var core = new ChronicleSystem(Kinds);
        var day = 2L;
        var start = day * Calendar.TicksPerDay;
        for (var i = 0; i < max + 4; i++)
        {
            core.Observe(new WorldEvent("first_use", start + i, "inh-000001", "use", "obj-00000" + (i % 9)));
        }

        core.Observe(new WorldEvent("invented", start + max + 10, "inh-000002", null, "obj-000007"));
        core.Observe(new WorldEvent("built", start + max + 11, "inh-000002", null, "obj-000008"));
        core.Observe(new WorldEvent("invented", start - 3, "inh-000002", null, "obj-000006"));
        var book = new ChronicleBook(Kinds, Calendar);
        book.Sync(core);
        var word = Catalog.Milestones.First(m => m.Event is not null);
        var album = Album.Entries([new ReachedMilestone(word.Id, start + 1, "inh-000002", null)], Catalog, Calendar.TicksPerDay);

        var issue = IslandNewspaper.Issue(book, Kinds, album, day);

        Assert.NotNull(issue);
        Assert.Equal(day, issue.Day);
        Assert.Equal(word.Id, Assert.Single(issue.Milestones).MilestoneId);
        Assert.Equal(max, issue.Milestones.Count + issue.Entries.Count);
        Assert.Equal(["built", "first_use", "invented"], issue.Entries.Select(e => e.Kind.Id).Distinct().Order(StringComparer.Ordinal));
        Assert.All(issue.Entries, e => Assert.Equal(day, book.DayOf(e)));
        Assert.Equal(issue.Entries.Select(e => e.Tick).Order(), issue.Entries.Select(e => e.Tick));
    }

    [Fact]
    public void AnEmptyDayOrDataWithoutANewspaperHasNoIssue()
    {
        var core = new ChronicleSystem(Kinds);
        core.Observe(new WorldEvent("invented", 5, "inh-000001", null, "obj-000007"));
        var book = new ChronicleBook(Kinds, Calendar);
        book.Sync(core);

        Assert.NotNull(IslandNewspaper.Issue(book, Kinds, [], 0));
        Assert.Null(IslandNewspaper.Issue(book, Kinds, [], 1));
        var without = new ChronicleKinds { ContractVersion = Kinds.ContractVersion, Kinds = Kinds.Kinds, Narrative = Kinds.Narrative };
        Assert.Null(IslandNewspaper.Issue(book, without, [], 0));
    }
}
