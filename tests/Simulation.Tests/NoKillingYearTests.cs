using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Nature;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Safety;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2807 (TH138, B2481, B2536): no killing over a whole game year on the start island, across the three animal tiers.
/// The tiers are the stock (tier 1, <see cref="AnimalStockSystem"/>), the wild single animals (tier 2) and an animal an
/// inhabitant keeps (tier 3, A2806).
/// <list type="bullet">
/// <item>No action, event or animal state of the vocabulary stands for killing, hunting, slaughtering or fishing.</item>
/// <item>No event of the year does either: an event that names an animal is an action aimed at a creature (vocabulary
/// target creature) or the data's push event, and a death event never names an animal.</item>
/// <item>No animal dies in view: every animal that leaves is beyond every inhabitant's sight. A kept animal goes only at
/// the end of its life.</item>
/// <item>Nothing is left of an animal that leaves: no thing appears in its cell at that tick, and no thing's type speaks of
/// dead animals.</item>
/// <item>The run is deterministic: the same seed gives the same animals and hash every game day.</item>
/// </list>
/// </summary>
[Trait("Category", "Acceptance")]
public sealed partial class NoKillingYearTests
{
    private const ulong Seed = 2807;
    private const string Preset = "start_island";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly ITestOutputHelper _output;

    public NoKillingYearTests(ITestOutputHelper output) => _output = output;

    // The four kinds of harm the task names, in the English of the ids; the content guard (German and English words) checks too.
    [GeneratedRegex("(^|_)(kill|hunt|slaughter|butcher|fish|trap|carcass|corpse|meat|dead|death)", RegexOptions.IgnoreCase)]
    private static partial Regex Harm();

    [Fact]
    public void NoActionEventOrAnimalStateOfTheVocabularyStandsForKilling()
    {
        var guard = Guard();
        foreach (var kind in new[] { "actions", "events", "animal_states", "conditions", "processes", "vitals", "sensations" })
        {
            foreach (var id in VocabularyIds(kind))
            {
                // "died" is the gentle end of an inhabitant's life (B2466), not an animal's - the year test below checks it names none.
                if (kind == "events" && id == "died")
                {
                    continue;
                }

                Assert.False(Harm().IsMatch(id), $"vocabulary {kind}: '{id}' stands for harm to animals");
                var verdict = guard.Check(id.Replace('_', ' '));
                Assert.True(verdict.Allowed || verdict.Reason == "too_long", $"vocabulary {kind}: '{id}' ({verdict.Category})");
            }
        }
    }

    [Fact]
    public void OverAGameYearNoAnimalIsKilledDiesInViewOrLeavesAnythingBehindAndTheRunIsDeterministic()
    {
        var first = Year(seasons: null);
        // B5YearAcceptanceTests proves the whole year's day hashes; here the animals' first season again (CI time).
        var second = Year(seasons: 1);

        Assert.True(first.Seen.Count > 0, "the year shows no animal at all");
        Assert.True(first.Left > 0, "no animal left over the year - the check of leaving unseen tested nothing");
        Assert.True(first.KeptAtEnd > 0, $"no kept animal at the end of the year (tier 3); species seen: {string.Join(", ", first.Seen.Values.Distinct(StringComparer.Ordinal))}");
        Assert.True(first.Stock.Values.Sum() > 0, "the island has no animal stock (tier 1)");
        Assert.Equal(28, first.Days.Count);
        Assert.Equal(first.Days.Take(second.Days.Count), second.Days);

        _output.WriteLine($"{first.Seen.Count} single animals over the year ({string.Join(", ", first.Seen.Values.GroupBy(s => s).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"))}), {first.Left} left unseen, {first.KeptAtEnd} kept at the end");
        _output.WriteLine($"{first.AnimalEvents} events named an animal, all of them feed, collect or a push; stock at the end: {string.Join(", ", first.Stock.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key} {s.Value}"))}");
        _output.WriteLine($"day hashes and animals equal in two runs of seed {Seed}");
    }

    private sealed record YearResult(IReadOnlyList<string> Days, IReadOnlyDictionary<string, string> Seen, int Left, int KeptAtEnd, int AnimalEvents, IReadOnlyDictionary<string, long> Stock);

    private static YearResult Year(int? seasons)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, Seed, new MockDecisionPort(), "de", Preset);
        var creatures = host.Creatures ?? throw new InvalidOperationException("the start island has no single animals");
        var stock = host.Animals ?? throw new InvalidOperationException("the start island has no animal stock");
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "nature", "creatures.json")))!;
        var species = data["species"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var tameable = data["species"]!.AsArray().Where(s => s!["tameable"]?.GetValue<bool>() == true).Select(s => s!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var pushEvents = data["species"]!.AsArray().Select(s => s!["contact"]?["event"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var creatureActions = VocabularyEntries("actions").Where(e => e["target"]?.GetValue<string>() == "creature").Select(e => e["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var spawnEvery = data["spawn_every_ticks"]!.GetValue<long>();
        var guard = Guard();
        var calendar = host.World.Calendar;
        var days = calendar.Settings.DaysPerSeason * (seasons ?? calendar.Settings.Seasons.Count);

        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var animalEvents = 0;
        host.Inhabitants.Reported += e =>
        {
            var target = e.TargetId is { } id && seen.ContainsKey(id);
            var namesSpecies = (e.TargetType is { } type && species.Contains(type)) || (e.Detail is { } detail && species.Contains(detail));
            Assert.False(Harm().IsMatch(e.Kind) && e.Kind != "died", $"event {e.Kind} at tick {e.Tick}");
            if (e.Kind == "died")
            {
                Assert.False(target || namesSpecies || seen.ContainsKey(e.InhabitantId), $"a death event at tick {e.Tick} names an animal");
                return;
            }

            if (target || namesSpecies)
            {
                animalEvents++;
                Assert.True((e.Action is { } action && creatureActions.Contains(action)) || pushEvents.Contains(e.Kind), $"event {e.Kind} ({e.Action}) at tick {e.Tick} names an animal");
            }
        };

        var left = 0;
        var fedOnce = false;

        // Tier 3: from the second day on, once an hour until it works, the first inhabitant feeds a tameable animal until it
        // keeps it (A2806, the data's tame_at).
        void Feed()
        {
            if (fedOnce || host.World.Tick < calendar.TicksPerDay || host.World.Tick % calendar.Settings.TicksPerHour != 0
                || host.Inhabitants.All.FirstOrDefault() is not { } feeder
                || creatures.All.FirstOrDefault(c => tameable.Contains(c.Species) && c.KeptBy is null) is not { } calm)
            {
                return;
            }

            // Fed to full trust: it fades by the data's decay per day and the animal goes wild again below tame_at (A2806).
            for (var feed = 0; feed < 1000 / Math.Max(1, data["taming"]!["per_feed_permille"]!.GetValue<int>()); feed++)
            {
                creatures.Fed(feeder.Id, calm.Id);
            }

            fedOnce = creatures.Find(calm.Id)?.KeptBy == feeder.Id;
        }
        var dayHashes = new List<string>();
        void Day()
        {
            if (host.World.Tick % calendar.TicksPerDay == 0)
            {
                dayHashes.Add(host.World.StateHash() + " " + string.Join(",", creatures.All.Select(c => c.Id + ":" + c.Species + "@" + c.X + "/" + c.Z)));
            }
        }

        var ticks = days * calendar.TicksPerDay;
        for (long t = 0; t < ticks; t++)
        {
            // Animals come and go only every spawn_every_ticks (CreatureSystem.Leave/Appear): between, the same ones stay.
            if (host.World.Tick % spawnEvery != 0)
            {
                var count = creatures.All.Count;
                host.World.Step();
                Assert.Equal(count, creatures.All.Count);
                Feed();
                Day();
                continue;
            }

            var before = creatures.All.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var watchers = host.Inhabitants.All.Select(i => (i.Position, Sight: host.Inhabitants.SightRadiusMAt(i.Position))).ToList();
            var objectsBefore = host.Objects.All.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
            host.World.Step();

            var after = creatures.All.ToDictionary(c => c.Id, StringComparer.Ordinal);
            foreach (var (id, animal) in before.Where(b => !after.ContainsKey(b.Key)))
            {
                left++;
                // The sight the inhabitants had in that tick: the weather (and light) of the tick may already have changed it
                // before the animals moved, so the smaller of the sight before and after the step at the place they stood.
                var at = creatures.PositionOf(animal);
                foreach (var (position, sightBefore) in watchers)
                {
                    var sight = Math.Min(sightBefore, host.Inhabitants.SightRadiusMAt(position));
                    Assert.True(Distance(at, position) > sight, $"{animal.Species} {id} left at tick {host.World.Tick} within sight ({Distance(at, position):0.0} m of {sight:0.0} m)");
                }

                // Tier 3: a kept animal goes only at the end of its life (A2806).
                if (animal.KeptBy is not null)
                {
                    Assert.True(CreatureSystem.AgeTicks(animal, host.World.Tick) >= animal.LifespanTicks, $"kept {animal.Species} {id} left before the end of its life");
                }

                // Nothing is left behind (B2536): no new thing in the cell it left.
                Assert.DoesNotContain(host.Objects.All, o => !objectsBefore.Contains(o.Id) && host.Map is { } map && map.CellOf(o.Position) == (animal.X, animal.Z));
            }

            foreach (var animal in creatures.All)
            {
                seen.TryAdd(animal.Id, animal.Species);
            }

            Feed();

            Day();
        }

        // No thing of the world speaks of dead animals (the content guard's word list, as for the animal data, A2802).
        foreach (var type in host.Objects.All.Select(o => o.TypeId).Distinct(StringComparer.Ordinal))
        {
            Assert.False(Harm().IsMatch(type), $"thing type '{type}' speaks of dead animals");
            // A changed thing's type ends in its variant mark (A1503): the guard reads it as an id.
            var verdict = guard.CheckId(type);
            Assert.True(verdict.Allowed || verdict.Reason == "too_long", $"thing type '{type}' ({verdict.Category})");
        }

        var stockAtEnd = stock.Capture().Stock.ToDictionary(s => s.Key, s => s.Value / 1000, StringComparer.Ordinal);
        return new YearResult(dayHashes, seen, left, creatures.All.Count(c => c.KeptBy is not null), animalEvents, stockAtEnd);
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private static TextGuard Guard() => TextGuard.FromJson(File.ReadAllText(Path.Combine(ContentDirectory, "safety", "rules.json")));

    private static IEnumerable<JsonNode> VocabularyEntries(string kind) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "vocabulary", kind + ".json")))!["entries"]!.AsArray().OfType<JsonNode>();

    private static IEnumerable<string> VocabularyIds(string kind) => VocabularyEntries(kind).Select(e => e["id"]!.GetValue<string>());
}
