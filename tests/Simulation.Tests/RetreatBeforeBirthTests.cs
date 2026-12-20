using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3158 (B9 R28, GWTL #53046/#53047): before a birth the two expecting it may retreat to a shelter - a routine line offered only
/// to them (they were told: child_expected) within the family data's retreat_hours, for a shelter they know, giving way to pressing
/// needs; the event retreated once per expectation and parent when one ends an action at a shelter. A possibility, never a script.
/// </summary>
public sealed class RetreatBeforeBirthTests(ITestOutputHelper output)
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void OnlyTheTwoExpectingItKnowWithinTheHoursBeforeTheBirth()
    {
        var (host, a, b, other) = Island(ContentDirectory, 7);
        var hours = host.Content.Family!.Child!.RetreatHours!.Value;
        var tph = host.World.Calendar.Settings.TicksPerHour;
        var birth = Expect(host, a, b, hoursAhead: hours + 6);
        var family = host.Family!;

        Assert.False(family.ExpectsSoon(a.Id, host.World.Tick)); // six hours too early
        Assert.True(family.ExpectsSoon(a.Id, birth - (hours * tph)));
        Assert.True(family.ExpectsSoon(b.Id, birth - 1));
        Assert.False(family.ExpectsSoon(other.Id, birth - 1)); // a third one does not know
        Assert.False(family.ExpectsSoon(a.Id, birth + 1));
    }

    [Fact]
    public void TheLineOffersAKnownShelterToTheExpectingOnlyAndGivesWayToPressingNeeds()
    {
        var (host, a, b, other) = Island(ContentDirectory, 7);
        var hours = host.Content.Family!.Child!.RetreatHours!.Value;
        var birth = Expect(host, a, b, hoursAhead: hours - 2);
        var tph = host.World.Calendar.Settings.TicksPerHour;
        var niche = host.Objects.Spawn("rock_niche", new Position(a.Position.X + 4, a.Position.Z));
        var brain = host.Content.Brain;
        var line = Assert.Single(brain.Weights.Considerations, c => c.WhenExpecting == true);
        Assert.Equal("use", line.Action);
        var scratch = new UtilityBrain.Scratch { ExpectsSoon = who => host.Family!.ExpectsSoon(who.Id, birth - tph) }; // an hour before

        double Offered(Inhabitant who) => brain.Candidates(who, [niche], new HashSet<string>(StringComparer.Ordinal), null, null, scratch)
            .Where(o => o.Action == "use" && o.TargetId == niche.Id).Select(o => o.Score).DefaultIfEmpty(0).Max();

        // Only for a shelter it knows to be one (known_only) ...
        foreach (var who in new[] { a, other })
        {
            who.Beliefs.Set("rock_niche", "sheltering", false, 0.9);
        }

        Assert.Equal(0, Offered(a));
        foreach (var who in new[] { a, other })
        {
            who.Beliefs.Set("rock_niche", "sheltering", true, 0.9);
        }

        // ... only to one expecting a child soon, and less while a need presses.
        var calm = Offered(a);
        Assert.True(calm > 0);
        Assert.Equal(0, Offered(other));
        a.Needs["thirst"] = 0.1;
        Assert.True(Offered(a) < calm);
    }

    [Fact]
    public void RetreatedOnceForEachParentWithinTheHoursAndItIsSaved()
    {
        var (host, a, b, _) = Island(ContentDirectory, 7);
        var hours = host.Content.Family!.Child!.RetreatHours!.Value;
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += e => events.AddRange(e.Kind == FamilySystem.Retreated ? [e] : []);
        var niche = host.Objects.Spawn("rock_niche", new Position(a.Position.X + 1, a.Position.Z));

        // Too early: no retreat.
        Expect(host, a, b, hoursAhead: hours + 30);
        Use(host, a, niche);
        Assert.Empty(events);

        var state = host.Family!.Capture();
        host.Family.Restore(state with { Expecting = [] });
        Expect(host, a, b, hoursAhead: hours - 2);
        for (var i = 0; i < host.World.Calendar.TicksPerDay && !host.Family.ExpectsSoon(a.Id, host.World.Tick); i++)
        {
            host.World.Step(); // into the hours before the birth
        }

        niche = host.Objects.Spawn("rock_niche", new Position(a.Position.X + 1, a.Position.Z));
        Use(host, a, niche);
        Use(host, a, niche);
        var e = Assert.Single(events);
        Assert.Equal((a.Id, niche.Id), (e.InhabitantId, e.TargetId));
        Assert.Equal([a.Id], Assert.Single(host.Family.Expecting).Retreated!);

        // Saved and hashed: the same state again after a round trip.
        var hash = host.World.StateHash();
        var saved = host.Family.Capture();
        host.Family.Restore(saved with { Expecting = [.. saved.Expecting!.Select(x => x with { Retreated = null })] });
        Assert.NotEqual(hash, host.World.StateHash());
        host.Family.Restore(saved);
        Assert.Equal(hash, host.World.StateHash());
    }

    [Fact]
    public void HowOftenTheTwoAreUnderAShelterTheEveningBeforeABirth()
    {
        // GWTL #53047: a measurement, slow, with GW_MEASURE_RETREAT=1 - before (the line taken out) and after, and how often no shelter
        // the two know is in reach.
        if (Environment.GetEnvironmentVariable("GW_MEASURE_RETREAT") != "1")
        {
            return;
        }

        var before = Path.Combine(Path.GetTempPath(), "gw-retreat-" + Guid.NewGuid().ToString("N"));
        var heavier = before + "-heavier";
        try
        {
            CopyTree(ContentDirectory, before);
            var utility = Path.Combine(before, "behaviour", "utility.json");
            var lines = File.ReadAllLines(utility).Where(l => !l.Contains("\"when_expecting\": true", StringComparison.Ordinal)).ToArray();
            File.WriteAllLines(utility, lines);
            CopyTree(ContentDirectory, heavier);
            var heavy = Path.Combine(heavier, "behaviour", "utility.json");
            File.WriteAllLines(heavy, File.ReadAllLines(heavy).Select(l => l.Contains("\"when_expecting\": true", StringComparison.Ordinal) ? l.Replace("\"weight\": 0.6", "\"weight\": 1.0", StringComparison.Ordinal) : l));
            // After 20 days of life (the start knows little); and once more with a niche the two know, 15 m away (what the line does
            // when it can).
            foreach (var (label, content, niche) in new[] { ("before", before, false), ("after", ContentDirectory, false), ("before, a known niche near", before, true), ("after, a known niche near", ContentDirectory, true), ("weight 1.0, a known niche near", heavier, true) })
            {
                foreach (var seed in new ulong[] { 7, 8, 9, 10 })
                {
                    var (host, a, b, _) = Island(content, seed);
                    host.World.Run(20 * host.World.Calendar.TicksPerDay);
                    var hours = host.Content.Family!.Child!.RetreatHours!.Value;
                    var retreated = 0;
                    host.Inhabitants.Reported += e => retreated += e.Kind == FamilySystem.Retreated ? 1 : 0;
                    var birth = Expect(host, a, b, hoursAhead: hours + 12);
                    if (niche)
                    {
                        host.Objects.Spawn("rock_niche", new Position(a.Position.X + 15, a.Position.Z));
                        foreach (var who in new[] { a, b })
                        {
                            who.Beliefs.Set("rock_niche", "sheltering", true, 0.9);
                        }
                    }

                    var onIsland = host.Objects.All.Count(o => host.Objects.Catalog.HasProperty(o.TypeId, "sheltering"));

                    // Which line wins the routine choices of the two within the hours, beside the retreat line's value (0: not offered).
                    var (choices, lineWon, lineOffered, decider, asleep, keptOut, resting) = (0, 0, 0, 0, 0, 0, 0);
                    var winners = new Dictionary<string, int>(StringComparer.Ordinal);
                    host.Inhabitants.ChoiceSeen = (who, options, chosen) =>
                    {
                        if ((who.Id != a.Id && who.Id != b.Id) || !host.Family!.ExpectsSoon(who.Id, host.World.Tick))
                        {
                            return;
                        }

                        choices++;
                        var won = chosen < 0 ? "nothing" : options[chosen].Action + (options[chosen].Action == "use" && options[chosen].TargetId is { } id && host.Objects.TryGet(id, out var thing) ? ":" + thing.TypeId : "");
                        winners[won] = winners.GetValueOrDefault(won) + 1;
                        lineWon += won == "use:rock_niche" ? 1 : 0;
                        var niches = options.Select((o, i) => (o, i)).Where(x => x.o.Action == "use" && x.o.TargetId is { } t && host.Objects.TryGet(t, out var n) && n.TypeId == "rock_niche").ToList();
                        lineOffered += niches.Count > 0 ? 1 : 0;
                        if (niches.Exists(x => chosen < 0 || UtilityBrain.Compare(x.o, x.i, options[chosen], chosen) < 0))
                        {
                            keptOut++; // better than the chosen one: kept out by a rule
                            resting += niches.Exists(x => who.Resting.Exists(r => r.Action == "use" && r.TargetId == x.o.TargetId && r.Until > host.World.Tick)) ? 1 : 0;
                        }
                    };
                    var tph = host.World.Calendar.Settings.TicksPerHour;
                    var (samples, sheltered, knowsOne, inReach) = (0, 0, 0, 0);
                    while (host.World.Tick < birth)
                    {
                        host.World.Step();
                        if (host.World.Tick < birth - (hours * tph) || host.World.Tick % 10 != 0)
                        {
                            continue;
                        }

                        foreach (var who in new[] { a, b })
                        {
                            samples++;
                            sheltered += host.Inhabitants.Sheltered?.Invoke(who) == true ? 1 : 0;
                            decider += who.Activity is { RequestId: not null } ? 1 : 0;
                            asleep += host.Inhabitants.IsAsleep(who) ? 1 : 0;
                            var shelters = host.Objects.All.Where(o => host.Objects.Catalog.HasProperty(o.TypeId, "sheltering")).ToList();
                            var known = shelters.Where(o => who.Beliefs.TryGet(o.TypeId, "sheltering", out var belief) && belief.Value).ToList();
                            knowsOne += known.Count > 0 ? 1 : 0;
                            inReach += known.Exists(o => Math.Abs(o.Position.X - who.Position.X) + Math.Abs(o.Position.Z - who.Position.Z) <= host.Content.Brain.Weights.PerceptionRadiusM) ? 1 : 0;
                        }
                    }

                    output.WriteLine($"{label} seed {seed}: shelters on the island {onIsland}; last {hours} h before the birth, samples {samples}; under a shelter {sheltered}; knows a shelter {knowsOne}, one within sight {inReach}; retreated {retreated}; busy with the decider's choice {decider}, asleep {asleep}; routine choices {choices}, a niche offered {lineOffered}, won by use:rock_niche {lineWon}, kept out by a rule {keptOut} (the use resting after repeats {resting}); winners [{string.Join(", ", winners.OrderByDescending(w => w.Value).Take(5).Select(w => $"{w.Key} {w.Value}"))}]");
                }
            }
        }
        finally
        {
            Directory.Delete(before, recursive: true);
            Directory.Delete(heavier, recursive: true);
        }
    }

    private static void Use(SimulationHost host, Inhabitant who, WorldObject target)
    {
        who.Activity = new Activity("use", target.Id, target.Position, null);
        for (var i = 0; i < 400 && who.Activity is { Action: "use" }; i++)
        {
            host.World.Step();
        }

        who.Activity = new Activity("idle", null, who.Position, 100_000_000);
    }

    // The birth tick for an expectation whose birth comes about hoursAhead from now (at the data's birth hour).
    private static long Expect(SimulationHost host, Inhabitant a, Inhabitant b, int hoursAhead)
    {
        var tpd = host.World.Calendar.TicksPerDay;
        var tph = host.World.Calendar.Settings.TicksPerHour;
        var hour = host.Content.Family!.Child!.BirthHour;
        var want = host.World.Tick + ((long)hoursAhead * tph);
        var birth = want - (want % tpd) + ((long)hour * tph);
        birth = birth < want ? birth + tpd : birth;
        var state = host.Family!.Capture();
        var (x, y) = string.CompareOrdinal(a.Id, b.Id) <= 0 ? (a.Id, b.Id) : (b.Id, a.Id);
        host.Family.Restore(state with { Expecting = [.. state.Expecting ?? [], new SavedExpecting(x, y, host.World.Tick, birth)] });
        return birth;
    }

    // A start island with four; the first two are partners.
    private static (SimulationHost Host, Inhabitant A, Inhabitant B, Inhabitant Other) Island(string content, ulong seed)
    {
        var host = SimulationHost.CreateGeneratedWorld(content, seed, new MockDecisionPort(), "de", "start_island", inhabitants: 4);
        var people = host.Inhabitants.All.ToList();
        var (a, b) = (people[0], people[1]);
        a.LifeStage = b.LifeStage = "adult";
        TestData.Acquaint(a, b);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        return (host, a, b, people[2]);
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
