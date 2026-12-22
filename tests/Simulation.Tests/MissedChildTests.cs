using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;
using Microsoft.Data.Sqlite;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3218 (GWTL #54360/#54374/#54382): parents do not forget their little child. Out of sight, the hours since a parent last saw
/// its child (its own memory, A1691) become a reason to go back to where it saw it - never where the child is or what it needs.
/// There without seeing it, the parent looks round. Grandparents and older siblings look after a child whose parents both no
/// longer live. A sleeping child counts only in great need (the action's asleep_below), and care does not wake it.
/// GWTL #54626: the data's line counts the hours since the parent was last NEAR the child (missed_since near), also while it sees
/// it lying far off - then it goes to the child itself; the memory of where it saw it stays the place to go to out of sight.
/// </summary>
public sealed class MissedChildTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void AParentWhoHasNotSeenItsBabyForHoursGoesBackToWhereItSawItNotToWhereItIs()
    {
        var (host, mother, _, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        var remembered = new Position(baby.Position.X + 4, baby.Position.Z + 2); // not where it lies now
        var (options, chosen) = Choice(host, mother, at: new Position(baby.Position.X + 200, baby.Position.Z), seen: new SeenAt(remembered, host.World.Tick - (8 * perHour)));

        var care = Assert.Single(options, o => o.Action == FamilySystem.Care && o.TargetId == baby.Id);
        Assert.Equal(remembered, care.Destination);
        Assert.True(care.Score > 0.1, $"eight hours without the baby weigh ({care.Score:0.000})");
        Assert.Equal(care, chosen);
        Assert.Equal(remembered, mother.Activity!.Destination);

        // Later the memory weighs more (the data's curve over missed_full_hours), seen just now it does not count.
        var (later, _) = Choice(host, mother, at: new Position(baby.Position.X + 200, baby.Position.Z), seen: new SeenAt(remembered, host.World.Tick - (12 * perHour)));
        Assert.True(later.Single(o => o.Action == FamilySystem.Care).Score > care.Score);
        var (now, _) = Choice(host, mother, at: new Position(baby.Position.X + 200, baby.Position.Z), seen: new SeenAt(remembered, host.World.Tick));
        Assert.DoesNotContain(now, o => o.Action == FamilySystem.Care);
    }

    [Fact]
    public void BackThereTheParentCaresForTheBabyItFindsWhereItLeftIt()
    {
        var (host, mother, father, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        baby.Needs["thirst"] = 0.2;
        var cared = 0;
        host.Inhabitants.Reported += e => cared += e.Kind == InhabitantsSystem.ActionFinished && e.InhabitantId == mother.Id && e.Action == FamilySystem.Care && e.TargetId == baby.Id ? 1 : 0;
        _ = Choice(host, mother, at: new Position(baby.Position.X + 100, baby.Position.Z), seen: new SeenAt(baby.Position, host.World.Tick - (10 * perHour)));
        father.Position = new Position(-900, -900); // only the mother comes
        for (var t = 0; t < 6 * perHour && cared == 0; t++)
        {
            host.World.Step();
        }

        Assert.True(cared > 0, "the mother came back and looked after her baby");
        Assert.True(baby.Needs["thirst"] > 0.2, "the baby had something to drink");
    }

    [Fact]
    public void ThereWithoutSeeingItTheParentLooksRoundAndDoesNotWalkBackToTheSameSpotAgain()
    {
        var (host, mother, _, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        var remembered = new Position(baby.Position.X + 300, baby.Position.Z); // it is not there (taken along, A3219)
        var (options, _) = Choice(host, mother, at: new Position(remembered.X + 1, remembered.Z), seen: new SeenAt(remembered, host.World.Tick - (8 * perHour)));

        Assert.DoesNotContain(options, o => o.Action == FamilySystem.Care);
        var search = Assert.Single(options, o => o.SearchFor is { } key && key.EndsWith(baby.Id, StringComparison.Ordinal));
        Assert.Equal("wander", search.Action);

        // Still looking round further away: no walk back to the empty spot while the search lasts.
        mother.SearchSince[search.SearchFor!] = host.World.Tick;
        var (away, _) = Choice(host, mother, at: new Position(remembered.X + 40, remembered.Z), seen: new SeenAt(remembered, host.World.Tick - (8 * perHour)));
        Assert.DoesNotContain(away, o => o.Action == FamilySystem.Care);
        Assert.Contains(away, o => o.SearchFor == search.SearchFor);
    }

    [Fact]
    public void SeenFarOffTheBabyIsStillMissedUntilTheParentIsNearItAndNobodyElseMissesIt()
    {
        var (host, mother, father, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        foreach (var need in baby.Needs.Keys.ToList())
        {
            baby.Needs[need] = 1.0;
        }

        // In sight 30 m off, not near it for eight hours: it goes to the child itself (no remembered place), one option.
        var (far, _) = Choice(host, mother, at: new Position(baby.Position.X + 30, baby.Position.Z), seen: new SeenAt(baby.Position, host.World.Tick - (8 * perHour)));
        var toBaby = Assert.Single(far, o => o.Action == FamilySystem.Care && o.TargetId == baby.Id);
        Assert.Null(toBaby.Destination);
        Assert.True(toBaby.Score > 0.1, $"eight hours away from it weigh, though it sees it ({toBaby.Score:0.000})");

        // Near it (within arrived_m) the time away starts again: nothing to miss, and nothing it needs.
        var (near, _) = Choice(host, mother, at: new Position(baby.Position.X + 2, baby.Position.Z), seen: new SeenAt(baby.Position, host.World.Tick - (20 * perHour)));
        Assert.DoesNotContain(near, o => o.Action == FamilySystem.Care);

        // A grown-up who is not its parent (both parents live) does not miss it.
        var model = host.Content.InhabitantModel;
        var neighbour = new Inhabitant("inh-000009", "female", 9, new Position(baby.Position.X + 200, baby.Position.Z), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        { LifeStage = "adult" };
        host.Inhabitants.Add(neighbour);
        TestData.Acquaint(neighbour, baby);
        var (theirs, _) = Choice(host, neighbour, at: neighbour.Position, seen: new SeenAt(baby.Position, host.World.Tick - (20 * perHour)));
        Assert.DoesNotContain(theirs, o => o.Action == FamilySystem.Care);
        Assert.Contains((baby.Id, true), host.Inhabitants.KinToLookAfter(father));
        Assert.Empty(host.Inhabitants.KinToLookAfter(neighbour));
    }

    [Fact]
    public void ItsOwnPressingNeedComesFirst()
    {
        var (host, mother, _, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        mother.Needs["sleep"] = 0.0;
        var (options, chosen) = Choice(host, mother, at: new Position(baby.Position.X + 200, baby.Position.Z), seen: new SeenAt(baby.Position, host.World.Tick - (8 * perHour)));
        Assert.Contains(options, o => o.Action == FamilySystem.Care);
        Assert.NotEqual(FamilySystem.Care, chosen?.Action);
    }

    [Fact]
    public void TheDeciderIsOfferedTheMissedChildToo()
    {
        var port = new RecordingPort();
        var (host, mother, father, baby) = Family(port);
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        Assert.Contains(baby.Id, MissedAfter(host, mother, baby, perHour));

        // A request of the mother far away names care for the baby she does not see (the family rules still decide).
        var remembered = new Position(baby.Position.X + 3, baby.Position.Z);
        father.Position = new Position(-900, -900);
        string? offered = null;
        for (var t = 0; t < 3 * perHour && offered is null; t++)
        {
            mother.Position = new Position(baby.Position.X + 200, baby.Position.Z);
            mother.LastSeen[baby.Id] = new SeenAt(remembered, host.World.Tick - (8 * perHour));
            mother.LastNear[baby.Id] = host.World.Tick - (8 * perHour);
            host.World.Step();
            offered = port.Requests.FirstOrDefault(r => OffersCare(r, mother.Id, baby.Id));
        }

        Assert.NotNull(offered);
    }

    [Fact]
    public void APlaceThatCannotBeWalkedToIsNoOption()
    {
        var (host, mother, _, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        mother.Position = new Position(baby.Position.X + 200, baby.Position.Z);
        mother.LastSeen[baby.Id] = new SeenAt(baby.Position, host.World.Tick - (8 * perHour));
        mother.LastNear[baby.Id] = host.World.Tick - (8 * perHour);
        var scratch = new UtilityBrain.Scratch
        {
            KinToLookAfter = _ => [(baby.Id, true)],
            InhabitantById = id => host.Inhabitants.TryGet(id, out var who) ? who : null,
            Clock = (host.World.Tick, perHour),
        };
        var none = new HashSet<string>(StringComparer.Ordinal);
        Assert.Contains(host.Content.Brain.Candidates(mother, [], none, null, [], scratch), o => o.Action == FamilySystem.Care);
        scratch.Walkable = (_, _) => false; // across water, an island (GWTL #54382 point 5)
        Assert.DoesNotContain(host.Content.Brain.Candidates(mother, [], none, null, [], scratch), o => o.Action == FamilySystem.Care);
    }

    [Fact]
    public void ASleepingChildCountsOnlyInGreatNeedAndCareDoesNotWakeIt()
    {
        var (host, mother, _, baby) = Family();
        var none = new HashSet<string>(StringComparer.Ordinal);
        var below = host.Content.Actions.Timing(FamilySystem.Care).AsleepBelow!.Value;
        baby.Activity = new Activity("sleep", null, baby.Position, 10 * host.World.Calendar.Settings.TicksPerHour);
        foreach (var need in baby.Needs.Keys.ToList())
        {
            baby.Needs[need] = 1.0;
        }

        double Care() => host.Content.Brain.Score(mother, [], none, null, [baby]).Where(o => o.Action == FamilySystem.Care).Select(o => o.Score).DefaultIfEmpty(0).Max();
        baby.Needs["hunger"] = below + 0.2; // hungry, but not so badly: let it sleep
        Assert.Equal(0, Care());
        baby.Needs["hunger"] = below - 0.1;
        Assert.True(Care() > 0, "a sleeping baby in great need is looked after");

        // Carried out on the sleeper: fed, still asleep.
        mother.Position = new Position(baby.Position.X + 1, baby.Position.Z);
        mother.Activity = new Activity(FamilySystem.Care, baby.Id, baby.Position, null);
        for (var t = 0; t < 60 && mother.Activity?.Action == FamilySystem.Care; t++)
        {
            host.World.Step();
        }

        Assert.True(baby.Needs["hunger"] > below, $"fed ({baby.Needs["hunger"]:0.00})");
        Assert.Equal("sleep", baby.Activity?.Action);
    }

    [Fact]
    public void WhenBothParentsAreGoneGrandparentsAndOlderSiblingsLookAfterTheChild()
    {
        var (host, mother, father, baby) = Family();
        FamilyTie T(string other, string relation, bool deceased = false) => new() { Other = other, Relation = relation, Deceased = deceased };
        var dead = new HashSet<string>(StringComparer.Ordinal);
        var ties = new Dictionary<string, List<FamilyTie>>(StringComparer.Ordinal)
        {
            ["gran"] = [T(mother.Id, FamilyTreeView.Child)],
            [mother.Id] = [T(baby.Id, FamilyTreeView.Child), T("gran", FamilyTreeView.Parent)],
            ["sister"] = [T(baby.Id, FamilyTreeView.Sibling), T(mother.Id, FamilyTreeView.Parent), T(father.Id, FamilyTreeView.Parent)],
        };
        host.Inhabitants.FamilyOf = id =>
        {
            var own = id == baby.Id ? [T(mother.Id, FamilyTreeView.Parent), T(father.Id, FamilyTreeView.Parent)] : ties.GetValueOrDefault(id, []);
            return [.. own.Select(t => T(t.Other, t.Relation, dead.Contains(t.Other)))];
        };
        var gran = new Inhabitant("gran", "female", 70, baby.Position, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 1.0);
        var sister = new Inhabitant("sister", "female", 14, baby.Position, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 1.0);

        // While a parent lives, the parents look after it.
        dead.Add(mother.Id);
        Assert.Empty(host.Inhabitants.KinToLookAfter(gran));
        Assert.Empty(host.Inhabitants.KinToLookAfter(sister));

        // Both gone: the grandmother and the older sister (if the data's kin_stages let their stage).
        dead.Add(father.Id);
        Assert.Contains((baby.Id, false), host.Inhabitants.KinToLookAfter(gran));
        Assert.Contains((baby.Id, false), host.Inhabitants.KinToLookAfter(sister));
        var line = host.Content.Brain.Weights.Considerations.Single(c => c.TargetInhabitant?.OutOfSight == true).TargetInhabitant!;
        Assert.Contains("elder", line.KinStages!);
        Assert.DoesNotContain("child", line.KinStages!);
    }

    [Fact]
    public void AnOlderSiblingWhoIsAYouthLooksAfterTheOrphanOneWhoIsStillAChildDoesNot()
    {
        var (host, _, _, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        var model = host.Content.InhabitantModel;
        var sibling = new Inhabitant("inh-000008", "female", 12, new Position(baby.Position.X + 200, baby.Position.Z), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0);
        sibling.LastSeen[baby.Id] = new SeenAt(baby.Position, host.World.Tick - (8 * perHour));
        var scratch = new UtilityBrain.Scratch
        {
            KinToLookAfter = _ => [(baby.Id, false)], // an orphan's older sibling
            InhabitantById = id => host.Inhabitants.TryGet(id, out var who) ? who : null,
            Clock = (host.World.Tick, perHour),
        };
        var none = new HashSet<string>(StringComparer.Ordinal);
        bool Goes() => host.Content.Brain.Candidates(sibling, [], none, null, [], scratch).Any(o => o.Action == FamilySystem.Care && o.Destination is not null);
        sibling.LifeStage = "youth";
        Assert.True(Goes(), "a youth goes back to the orphan");
        sibling.LifeStage = "child";
        Assert.False(Goes(), "a child does not");
    }

    [Fact]
    public void TwoWhoMissTheChildStopGoingOnceTheySeeIt()
    {
        var (host, mother, father, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        foreach (var need in baby.Needs.Keys.ToList())
        {
            baby.Needs[need] = 1.0;
        }

        // Both far away, both last saw it eight hours ago: both go back.
        foreach (var (who, dx) in new[] { (mother, 150.0), (father, -150.0) })
        {
            who.Position = new Position(baby.Position.X + dx, baby.Position.Z);
            who.LastSeen[baby.Id] = new SeenAt(baby.Position, host.World.Tick - (8 * perHour));
            who.LastNear[baby.Id] = host.World.Tick - (8 * perHour);
            Assert.Contains(baby.Id, host.Inhabitants.MissedFor(who, FamilySystem.Care, host.World.Tick));
            who.Activity = new Activity(FamilySystem.Care, baby.Id, baby.Position, null);
        }

        // Whoever sees it, its reason is gone at once - the other's only once it sees it too (each by its own eyes).
        var since = host.World.Tick;
        var saw = new HashSet<string>(StringComparer.Ordinal);
        for (var t = 0; t < 3 * perHour && saw.Count < 2; t++)
        {
            host.World.Step();
            foreach (var who in new[] { mother, father })
            {
                if (who.LastSeen[baby.Id].Tick > since && saw.Add(who.Id))
                {
                    Assert.Empty(host.Inhabitants.MissedFor(who, FamilySystem.Care, host.World.Tick));
                    Assert.False(who.Activity is { Action: FamilySystem.Care, RemainingTicks: null } walk && walk.Destination != baby.Position && Distance(walk.Destination, baby.Position) > 1.5,
                        "nobody walks on to the old place once it sees the child");
                }
            }
        }

        Assert.Equal(2, saw.Count);
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    [Fact]
    public void WhereANeedOfTheChildOffersTheSameCareTheStrongerCounts()
    {
        var (host, mother, _, baby) = Family();
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        var at = new Position(baby.Position.X + 30, baby.Position.Z);
        baby.Needs["thirst"] = 0.0; // thirsty: the need's own care line offers care for it

        // Away from it for an hour only: the weak missing gives way to the need - the same options as when just near it.
        var (needOnly, _) = Choice(host, mother, at, seen: new SeenAt(baby.Position, host.World.Tick));
        var (hourAway, _) = Choice(host, mother, at, seen: new SeenAt(baby.Position, host.World.Tick - perHour));
        Assert.Equal(needOnly.Count(o => o.Action == FamilySystem.Care), hourAway.Count(o => o.Action == FamilySystem.Care));
        Assert.Equal(needOnly.Where(o => o.Action == FamilySystem.Care).Max(o => o.Score), hourAway.Where(o => o.Action == FamilySystem.Care).Max(o => o.Score), 6);

        // Nothing it needs and long away: the missing alone, once.
        foreach (var need in baby.Needs.Keys.ToList())
        {
            baby.Needs[need] = 1.0;
        }

        var (longAway, _) = Choice(host, mother, at, seen: new SeenAt(baby.Position, host.World.Tick - (12 * perHour)));
        Assert.Single(longAway, o => o.Action == FamilySystem.Care && o.TargetId == baby.Id);
    }

    [Fact]
    public void WithMissedSinceSeenTheLineIsOnlyForAChildOutOfSight()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-missed-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(ContentDirectory, copy);
            var path = Path.Combine(copy, "behaviour", "utility.json");
            const string Find = "\"missed_since\": \"near\"";
            var text = File.ReadAllText(path);
            Assert.Contains(Find, text, StringComparison.Ordinal);
            File.WriteAllText(path, text.Replace(Find, "\"missed_since\": \"seen\"", StringComparison.Ordinal));
            var (host, mother, _, baby) = Family(directory: copy);
            var perHour = host.World.Calendar.Settings.TicksPerHour;
            foreach (var need in baby.Needs.Keys.ToList())
            {
                baby.Needs[need] = 1.0;
            }

            Assert.Null(host.Content.Brain.NearM);
            var longAgo = host.World.Tick - (20 * perHour);
            var (far, _) = Choice(host, mother, at: new Position(baby.Position.X + 30, baby.Position.Z), seen: new SeenAt(baby.Position, longAgo));
            Assert.DoesNotContain(far, o => o.Action == FamilySystem.Care);
            mother.LastNear.Clear();
            host.World.Step();
            Assert.Empty(mother.LastNear); // nobody keeps the near time while no line counts from it
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(copy, true);
        }
    }

    [Fact]
    public void AChildWhoGrowsOutOfTheLinesStagesHasNoNearTimeAnyMore()
    {
        // GWTL #54861 (2): the near time is kept only for children of the near lines' stages - the save and the hash do not grow
        // with every grown child; one of those stages again counts from now.
        var (host, mother, father, baby) = Family();
        AStage(host, baby);
        Assert.True(mother.LastNear.ContainsKey(baby.Id) && father.LastNear.ContainsKey(baby.Id));
        // It grows up by its tick of birth (the aging system's own way), not by a stage set by hand that a step could undo.
        var aging = host.Aging!;
        baby.BornTick = host.World.Tick - (long)Math.Round(4 * aging.TicksPerYear);
        aging.Refresh(host.World.Tick);
        host.World.Step();
        Assert.Equal("child", baby.LifeStage);
        Assert.Empty(mother.LastNear);
        Assert.Empty(father.LastNear);
        baby.BornTick = host.World.Tick - (long)Math.Round(2 * aging.TicksPerYear);
        aging.Refresh(host.World.Tick);
        host.World.Step();
        Assert.Equal("toddler", baby.LifeStage);
        Assert.Equal(host.World.Tick - 1, mother.LastNear[baby.Id]); // noted in the step that just ran (the tick counts on after it)
    }

    [Fact]
    public void WhenAParentWasLastNearItsChildIsSavedHashedAndAnOlderSaveCountsFromTheLoad()
    {
        var (host, mother, _, baby) = Family();
        AStage(host, baby);
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        Assert.True(mother.LastNear.ContainsKey(baby.Id), "the parents note when they were near their newborn");
        mother.LastNear[baby.Id] = host.World.Tick - (5 * perHour);
        var directory = Path.Combine(Path.GetTempPath(), "gw-missed-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "world.sqlite");
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new SilentPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.True(loaded.Inhabitants.TryGet(mother.Id, out var again));
            Assert.Equal(host.World.Tick - (5 * perHour), again.LastNear[baby.Id]);

            // Another time changes the hash; a save without it (older) counts from the load on.
            again.LastNear[baby.Id] = host.World.Tick - perHour;
            Assert.NotEqual(host.World.StateHash(), loaded.World.StateHash());
            again.LastNear.Clear();
            again.Position = new Position(baby.Position.X + 200, baby.Position.Z);
            var from = loaded.World.Tick;
            loaded.World.Step();
            Assert.InRange(again.LastNear[baby.Id], from, loaded.World.Tick);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void TheOwnChildLineIsOneShapeInTheData()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-missed-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(ContentDirectory, copy);
            var path = Path.Combine(copy, "behaviour", "utility.json");
            var text = File.ReadAllText(path);
            const string Find = "\"out_of_sight\": true, ";
            Assert.Contains(Find, text, StringComparison.Ordinal);
            File.WriteAllText(path, text.Replace(Find, string.Empty, StringComparison.Ordinal));
            var error = Assert.Throws<InvalidDataException>(() => ContentSet.Load(copy));
            Assert.Contains("own_child goes with out_of_sight", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(copy, true);
        }
    }

    // The routine's choice for one inhabitant now: where it stands, when and where it last saw the baby; the options as weighed
    // and the chosen one (null: none), from the core's own choice (ChoiceSeen, measurement only).
    private static (IReadOnlyList<Candidate> Options, Candidate? Chosen) Choice(SimulationHost host, Inhabitant who, Position at, SeenAt seen)
    {
        var baby = host.Inhabitants.All.Single(i => i.LifeStage == "baby");
        who.Position = at;
        who.Activity = null;
        who.LastSeen[baby.Id] = seen;
        who.LastNear[baby.Id] = seen.Tick;
        IReadOnlyList<Candidate> options = [];
        Candidate? chosen = null;
        host.Inhabitants.ChoiceSeen = (inhabitant, all, index) =>
        {
            if (ReferenceEquals(inhabitant, who))
            {
                options = [.. all];
                chosen = index >= 0 ? all[index] : null;
            }
        };
        foreach (var other in host.Inhabitants.All.Where(i => !ReferenceEquals(i, who) && i.LifeStage != "baby"))
        {
            other.Activity = new Activity("idle", null, other.Position, 1000); // busy: only this one chooses
        }

        host.World.Step();
        who.LastSeen[baby.Id] = seen; // the step may have seen it (in sight); keep the memory of the test
        who.LastNear[baby.Id] = seen.Tick;
        host.Inhabitants.ChoiceSeen = null;
        return (options, chosen);
    }

    private static IReadOnlyList<string> MissedAfter(SimulationHost host, Inhabitant mother, Inhabitant baby, long perHour)
    {
        mother.Position = new Position(baby.Position.X + 200, baby.Position.Z);
        mother.LastSeen[baby.Id] = new SeenAt(baby.Position, host.World.Tick - (8 * perHour));
        mother.LastNear[baby.Id] = host.World.Tick - (8 * perHour);
        return host.Inhabitants.MissedFor(mother, FamilySystem.Care, host.World.Tick);
    }

    private static bool OffersCare(string requestJson, string askerId, string childId)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(requestJson);
        var root = doc.RootElement;
        return root.GetProperty("inhabitant").GetProperty("id").GetString() == askerId
            && root.GetProperty("options").EnumerateArray().Any(o => o.GetProperty("action").GetString() == FamilySystem.Care
                && o.TryGetProperty("target", out var target) && target.ValueKind == System.Text.Json.JsonValueKind.String && target.GetString() == childId);
    }

    // Two adult partners and their newborn (born from an expectation due now), as CareTests.
    private static (SimulationHost Host, Inhabitant Mother, Inhabitant Father, Inhabitant Baby) Family(IDecisionPort? port = null, string? directory = null)
    {
        var host = SimulationHost.CreateEmpty(directory ?? ContentDirectory, 5, port ?? new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Last();
        a.LifeStage = b.LifeStage = "adult";
        TestData.Acquaint(a, b);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        var state = host.Family!.Capture();
        host.Family.Restore(state with { Expecting = [new SavedExpecting(a.Id, b.Id, host.World.Tick, host.World.Tick + 1)] });
        for (var t = 0; t < 2 * host.World.Calendar.TicksPerDay; t++)
        {
            host.World.Step();
            if (host.Inhabitants.All.Count() == 3)
            {
                host.World.Step();
                return (host, a, b, host.Inhabitants.All.Last());
            }
        }

        throw new InvalidOperationException("no child was born");
    }

    // A newborn has its life stage from the next aging pass on; only a child of the near line's stages has a near time.
    private static void AStage(SimulationHost host, Inhabitant baby)
    {
        for (var t = 0; t < 3 && (baby.LifeStage is null || !host.Inhabitants.All.Any(i => i.LastNear.ContainsKey(baby.Id))); t++)
        {
            host.World.Step();
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(dir.Replace(from, to, StringComparison.Ordinal));
        }

        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, file.Replace(from, to, StringComparison.Ordinal));
        }
    }

    private sealed class RecordingPort : IDecisionPort
    {
        private readonly MockDecisionPort _mock = new();

        public List<string> Requests { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            Requests.Add(requestJson);
            _mock.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => _mock.Receive(tick);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
