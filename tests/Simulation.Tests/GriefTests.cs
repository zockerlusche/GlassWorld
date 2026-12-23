using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1392 PR3 (B9 R17, GWTL #51595): grief is a state of its own for each one left behind who knew the dead - as strong as the
/// relationship was, slower than a mood; it begins by seeing the death, the body or the grave; it keeps sadness up and lowers
/// the will to live for a while but never into the range that ends a life (no death from grief); visiting the grave eases it.
/// The first farewell is kept as it happened. A3251 (GWTL #56240): grief and knowing of the death come from the one check
/// (awake, in sight); the request says a death only as far as one knows of it.
/// </summary>
public sealed class GriefTests : IDisposable
{
    private const string Body = "test_body";
    private const string Grave = "test_grave";
    private static readonly Lazy<string> Content = new(CopyContentWithRemains);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-grief-" + Guid.NewGuid().ToString("N"));

    public GriefTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void APartnerWhoSawItGrievesAsTheRelationSaysAndNeverDiesOfIt()
    {
        var (host, dead, partner, _) = Died(partners: true, far: false);
        var grief = host.Content.Death!.Grief!;
        Assert.Equal(grief.ByRelation["partner"], host.LifeEnd!.GriefOf(partner.Id, dead), 2);
        var floor = host.Content.InhabitantModel.WillToLive.FadingBelow + grief.WillMargin;

        // Long grief, needs kept met: sadness stays up, the will sinks to the line and no further; the partner lives on.
        for (var day = 0; day < 20; day++)
        {
            Assert.True(partner.Moods["sadness"] >= (host.LifeEnd.GriefOf(partner.Id, dead) * grief.SadnessFloor) - 0.02 || host.LifeEnd.GriefOf(partner.Id, dead) == 0);
            Live(host, partner, host.World.Calendar.TicksPerDay);
            Assert.True(partner.WillToLive >= floor - 1e-9, $"day {day}: will {partner.WillToLive} below {floor}");
        }

        Assert.True(host.Inhabitants.TryGet(partner.Id, out _), "nobody dies of grief alone");
        Assert.False(host.Inhabitants.IsFading(partner));
    }

    [Fact]
    public void AGrievingOldOneDiesNoSoonerThanAnOldOneOfTheSameAgeWhoDoesNotGrieve()
    {
        // Review GWTL #51852 (B2472, F5767 = B): on the age way grief lowers no will to live - old age alone does; the mood stays.
        var (host, dead, partner, _) = Died(partners: true, far: false);
        var stranger = host.Inhabitants.All.Single(i => i.Id == "inh-000003");
        var born = host.World.Tick - (long)Math.Round((host.Content.Death!.Age!.FromYears + 2.5) * host.Aging!.TicksPerYear);
        partner.BornTick = stranger.BornTick = born;
        partner.WillToLive = stranger.WillToLive = 1.0;
        Assert.True(host.LifeEnd!.IsOld(partner, host.World.Tick));
        Assert.True(host.LifeEnd.GriefOf(partner.Id, dead) > 0);
        Assert.DoesNotContain(host.LifeEnd.Grief, g => g.Who == stranger.Id);

        for (var t = 0; t < 5 * host.World.Calendar.TicksPerDay; t++)
        {
            foreach (var who in new[] { partner, stranger })
            {
                foreach (var need in who.Needs.Keys.ToList())
                {
                    who.Needs[need] = 1.0;
                }
            }

            host.World.Step();
        }

        Assert.True(host.LifeEnd.GriefOf(partner.Id, dead) > 0, "still grieving");
        Assert.True(partner.Moods[host.Content.Death.Grief!.Mood] >= host.LifeEnd.GriefOf(partner.Id, dead) * host.Content.Death.Grief.SadnessFloor - 0.02, "the mood stays");
        Assert.True(stranger.WillToLive < 1.0, "old age lowers the will to live");
        Assert.Equal(stranger.WillToLive, partner.WillToLive, 9);
    }

    [Fact]
    public void OneFarAwayGrievesOnlyWhenItSeesTheBodyAndAStrangerNever()
    {
        var (host, dead, far, body) = Died(partners: false, far: true);
        var stranger = host.Inhabitants.All.Single(i => i.Id == "inh-000003");
        Assert.Equal(0, host.LifeEnd!.GriefOf(far.Id, dead));
        Assert.Contains(host.LifeEnd.Grief, g => g.Who == far.Id && g.Since is null);

        far.Position = new Position(body.Position.X + 1, body.Position.Z);
        stranger.Position = new Position(body.Position.X - 1, body.Position.Z);
        Awake(host, far, host.World.Calendar.Settings.TicksPerHour + 1);
        Assert.True(host.LifeEnd.GriefOf(far.Id, dead) > 0, "seeing the body brings the grief");
        Assert.DoesNotContain(host.LifeEnd.Grief, g => g.Who == stranger.Id);
    }

    [Fact]
    public void GriefEasesByTheDayAndAVisitToTheGraveEasesItMore()
    {
        var (host, dead, partner, body) = Died(partners: true, far: false);
        var grief = host.Content.Death!.Grief!;
        var eased = new List<WorldEvent>();
        host.Inhabitants.Reported += e => eased.AddRange(e.Kind == LifeEndSystem.GriefEased ? [e] : []);
        var start = host.LifeEnd!.GriefOf(partner.Id, dead);
        Live(host, partner, host.World.Calendar.TicksPerDay);
        var dayLater = host.LifeEnd.GriefOf(partner.Id, dead);
        Assert.Equal(start - grief.DecayPerDay, dayLater, 3);

        host.Objects.Spawn(host.Content.Death.BuryNeeds!, new Position(body.Position.X + 1, body.Position.Z));
        Do(host, partner, "bury", body);
        var grave = Assert.Single(host.Objects.All, o => o.TypeId == Grave);
        var before = host.LifeEnd.GriefOf(partner.Id, dead);
        Do(host, partner, "visit_grave", grave);
        Assert.True(host.LifeEnd.GriefOf(partner.Id, dead) <= before - grief.VisitRelief + 1e-6);

        // The first farewell as it happened.
        Assert.Equal(["bury", "visit_grave"], host.LifeEnd.FirstFarewell.Select(f => f.Action));
        Assert.All(host.LifeEnd.FirstFarewell, f => Assert.Equal(partner.Id, f.Actor));

        Live(host, partner, (long)Math.Ceiling(1.0 / grief.DecayPerDay) * host.World.Calendar.TicksPerDay);
        Assert.Equal(0, host.LifeEnd.GriefOf(partner.Id, dead));
        Assert.Contains(eased, e => e.InhabitantId == partner.Id && e.Detail == dead);

        // Saved and hashed with the rest.
        var path = Path.Combine(_directory, "grief.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content.Value, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(2, loaded.LifeEnd!.FirstFarewell.Count);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("nickname")]
    [InlineData("none")]
    public void WhoKnewTheDeadOnesNameKeepsCallingItSoAlsoAfterLoading(string known)
    {
        // A3223 PR A2 (GWTL #55133): out of the register after death, but who knew the name (or gave a nickname) keeps it.
        var (host, dead, partner, _) = Died(partners: true, far: false, name: "Mara");
        host.Decisions.KnowsDeath = (_, _) => false; // A3251: remembered as seen there only while it does not know of the death
        // Over the years it may have learned her name or called the old one 'elder' itself (CI #881): start from nothing.
        partner.KnownNames.Remove(dead);
        partner.Nicknames.Remove(dead);
        if (known == "name")
        {
            partner.KnownNames.Add(dead);
        }
        else if (known == "nickname")
        {
            partner.Nicknames[dead] = new HeldNickname("top_blue", false, 0);
        }

        var death = Assert.Single(host.LifeEnd!.Dead);
        Assert.Equal(("Mara", "female"), (death.Name, death.Sex));
        var called = Assert.Single(host.Decisions.Remembered(host.World, partner, [])!, r => r.Id == dead).Called;
        Check(known, called);

        // Saved and loaded: the same, the same hash.
        var path = Path.Combine(_directory, "dead.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content.Value, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        loaded.Decisions.KnowsDeath = (_, _) => false;
        Assert.Equal("female", Assert.Single(loaded.LifeEnd!.Dead).Sex);
        Check(known, Assert.Single(loaded.Decisions.Remembered(loaded.World, loaded.Inhabitants.Get(partner.Id), [])!, r => r.Id == dead).Called);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        static void Check(string known, CalledAs? called)
        {
            switch (known)
            {
                case "name":
                    Assert.Equal("Mara", called?.Name);
                    break;
                case "nickname":
                    Assert.Equal(("top_blue", "female"), (called?.Label, called?.Sex));
                    Assert.Null(called?.Name);
                    break;
                default:
                    Assert.Null(called); // never a name it does not know (B2462)
                    break;
            }
        }
    }

    [Fact]
    public void ADeathFromAnOldSaveWithoutSexKeepsTheNameButNoNickname()
    {
        // A3223 PR A2: saves from before have no sex in SavedDeath - the nickname is left out, never guessed.
        var (host, dead, partner, _) = Died(partners: true, far: false, name: "Mara");
        partner.Nicknames[dead] = new HeldNickname("top_blue", false, 0);
        host.Decisions.DeathOf = id => new SavedDeath(id, "Mara", 0, LifeEndSystem.Age);
        host.Decisions.KnowsDeath = (_, _) => false; // A3251: still remembered as seen there
        Assert.Null(Assert.Single(host.Decisions.Remembered(host.World, partner, [])!, r => r.Id == dead).Called);
        partner.KnownNames.Add(dead);
        Assert.Equal("Mara", Assert.Single(host.Decisions.Remembered(host.World, partner, [])!, r => r.Id == dead).Called?.Name);
    }

    [Fact]
    public void WhoSawItDieKnowsItTheRequestSaysItAndItIsNoLongerRememberedAsSeenThere()
    {
        // A3251 (GWTL #56240, D4791): seeing the death is the one check for grief and knowing; the partner who died stays a tie
        // in the request ("has died") though the world ended the partnership.
        var (host, dead, partner, _) = Died(partners: true, far: false);
        Assert.True(host.LifeEnd!.KnowsDeath(partner.Id, dead));
        Assert.Equal(LifeEndSystem.SawDeath, Assert.Single(host.LifeEnd.Known, k => k.Who == partner.Id).How);
        Assert.DoesNotContain(dead, partner.Partners);
        var tie = Assert.Single(host.Decisions.FamilyFor(partner.Id)!, t => t.Other == dead);
        Assert.Equal(("partner", true), (tie.Relation, tie.Deceased));
        Assert.DoesNotContain(host.Decisions.Remembered(host.World, partner, []) ?? [], r => r.Id == dead);
        AssertGriefAndKnowingAgree(host);
    }

    [Fact]
    public void OneFarAwayKeepsItsPartnerAliveInTheRequestUntilItSeesTheBodyAlsoAfterLoading()
    {
        // A3251: far away it does not know - the request names the partner as living, the remembered one stays; a new world
        // with a death nobody knows of yet stays so when loaded (it is no save from before).
        var (host, dead, far, body) = Died(partners: true, far: true);
        Assert.False(host.LifeEnd!.KnowsDeath(far.Id, dead));
        var tie = Assert.Single(host.Decisions.FamilyFor(far.Id)!, t => t.Other == dead);
        Assert.Equal(("partner", false), (tie.Relation, tie.Deceased));
        AssertGriefAndKnowingAgree(host);
        var loaded = Reload(host, "far.db");
        Assert.False(loaded.LifeEnd!.KnowsDeath(far.Id, dead));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        far.Position = new Position(body.Position.X + 1, body.Position.Z);
        Awake(host, far, host.World.Calendar.Settings.TicksPerHour + 1);
        Assert.True(host.LifeEnd.KnowsDeath(far.Id, dead));
        Assert.Equal(LifeEndSystem.SawRemains, Assert.Single(host.LifeEnd.Known, k => k.Who == far.Id).How);
        Assert.True(Assert.Single(host.Decisions.FamilyFor(far.Id)!, t => t.Other == dead).Deceased);
        Assert.True(host.LifeEnd.GriefOf(far.Id, dead) > 0, "it grieves once it knows");
        AssertGriefAndKnowingAgree(host);
        Assert.Equal(host.World.StateHash(), Reload(host, "far-known.db").World.StateHash());
    }

    [Fact]
    public void AStrangerAtTheBodyLearnsNothingAndOneAsleepThereLearnsOnlyAfterWaking()
    {
        // A3251 (GWTL #56240 point 1): asleep it notices nothing - neither grief nor knowing; awake at the body it learns both.
        var (host, dead, far, body) = Died(partners: false, far: true);
        var stranger = host.Inhabitants.All.Single(i => i.Id == "inh-000003");
        var sleep = host.Content.InhabitantModel.Togetherness!.SleepAction;
        var hour = host.World.Calendar.Settings.TicksPerHour;
        stranger.Position = new Position(body.Position.X - 1, body.Position.Z);
        far.Position = new Position(body.Position.X + 1, body.Position.Z);
        for (var t = 0; t < hour + 1; t++)
        {
            far.Activity = new Activity(sleep, null, far.Position, 10 * hour);
            Live(host, far, 1);
        }

        Assert.False(host.LifeEnd!.KnowsDeath(far.Id, dead));
        Assert.Contains(host.LifeEnd.Grief, g => g.Who == far.Id && g.Since is null);
        AssertGriefAndKnowingAgree(host);

        Awake(host, far, hour + 1);
        Assert.True(host.LifeEnd.KnowsDeath(far.Id, dead));
        Assert.True(host.LifeEnd.GriefOf(far.Id, dead) > 0);
        Assert.False(host.LifeEnd.KnowsDeath(stranger.Id, dead), "only who knew the dead learns it from the body");
        AssertGriefAndKnowingAgree(host);
    }

    [Fact]
    public void APartnerAsleepBesideItLearnsOfTheDeathAndBeginsToGrieveOnlyWhenItWakes()
    {
        // A3251 (GWTL #56240 point 1): on the age way a life ends asleep (A3159) - the partner asleep beside it notices
        // nothing; awake, the body in sight, it learns of the death and its grief begins in the same hour.
        var (host, dead, partner, _) = Died(partners: true, far: false, asleep: true);
        Assert.False(host.LifeEnd!.KnowsDeath(partner.Id, dead));
        Assert.Equal(0, host.LifeEnd.GriefOf(partner.Id, dead));
        Assert.False(Assert.Single(host.Decisions.FamilyFor(partner.Id)!, t => t.Other == dead).Deceased);
        AssertGriefAndKnowingAgree(host);

        Awake(host, partner, host.World.Calendar.Settings.TicksPerHour + 1);
        Assert.True(host.LifeEnd.KnowsDeath(partner.Id, dead));
        Assert.Equal(LifeEndSystem.SawRemains, Assert.Single(host.LifeEnd.Known, k => k.Who == partner.Id).How);
        Assert.True(host.LifeEnd.GriefOf(partner.Id, dead) > 0);
        AssertGriefAndKnowingAgree(host);
    }

    [Fact]
    public void AChildBornAfterItsFatherDiedHearsThatHeHasDiedWithoutGriefAndOneBornBeforeAndFarAwayDoesNot()
    {
        // GWTL #56312: a death before one's own birth counts as known (one grows up with it) - no entry, no grief, also after
        // loading; a child already born and far away does not know, as everyone else.
        var (host, dead, mother, _) = Died(partners: true, far: true);
        var deathTick = Assert.Single(host.LifeEnd!.Dead).Tick;
        var after = Child(host, "inh-000004", mother.Position, host.World.Tick);
        var before = Child(host, "inh-000005", new Position(-500, 0), deathTick - 1);
        host.Family!.Restore(new GlassWorld.Simulation.Family.FamilyState([], [], Births:
            [new GlassWorld.Simulation.Family.SavedBirth(before.Id, dead, mother.Id, deathTick - 1), new GlassWorld.Simulation.Family.SavedBirth(after.Id, dead, mother.Id, host.World.Tick)]));

        var tie = Assert.Single(host.Decisions.FamilyFor(after.Id)!, t => t.Other == dead);
        Assert.Equal(("parent", true), (tie.Relation, tie.Deceased));
        Assert.DoesNotContain(host.LifeEnd.Grief, g => g.Who == after.Id);
        Assert.DoesNotContain(host.LifeEnd.Known, k => k.Who == after.Id);
        Assert.False(Assert.Single(host.Decisions.FamilyFor(before.Id)!, t => t.Other == dead).Deceased);
        Assert.False(host.LifeEnd.KnowsDeath(mother.Id, dead)); // the mother far away does not know yet either

        var loaded = Reload(host, "born-after.db");
        Assert.True(Assert.Single(loaded.Decisions.FamilyFor(after.Id)!, t => t.Other == dead).Deceased);
        Assert.False(Assert.Single(loaded.Decisions.FamilyFor(before.Id)!, t => t.Other == dead).Deceased);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static Inhabitant Child(SimulationHost host, string id, Position at, long born)
    {
        var model = host.Content.InhabitantModel;
        var child = new Inhabitant(id, "female", 0, at, model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "baby",
            BornTick = born,
        };
        host.Inhabitants.Add(child);
        return child;
    }

    [Fact]
    public void WhoTendsTheBodyOfOneItKnewKnowsOfTheDeath()
    {
        var (host, dead, far, body) = Died(partners: false, far: true);
        Do(host, far, "cover", body);
        Assert.True(host.LifeEnd!.KnowsDeath(far.Id, dead));
        Assert.Contains(Assert.Single(host.LifeEnd.Known, k => k.Who == far.Id).How, new[] { LifeEndSystem.HandledRemains, LifeEndSystem.SawRemains });
        AssertGriefAndKnowingAgree(host);
    }

    [Fact]
    public void ADeathFromASaveBeforeA3251CountsAsKnownUnlessItsGriefHadNotBegun()
    {
        // A3251 (D4791 point 5): old saves are not rewritten - what the request said before (has died) stays; only who had
        // not begun to grieve had not learned of it then.
        var (host, dead, partner, _) = Died(partners: true, far: false);
        var (farHost, farDead, far, _) = Died(partners: true, far: true);
        host.LifeEnd!.Restore(host.LifeEnd.Capture() with { Known = null, KnownBefore = null });
        farHost.LifeEnd!.Restore(farHost.LifeEnd.Capture() with { Known = null, KnownBefore = null });
        Assert.Empty(host.LifeEnd.Known);
        Assert.True(host.LifeEnd.KnowsDeath(partner.Id, dead));
        Assert.False(farHost.LifeEnd.KnowsDeath(far.Id, farDead));
        AssertGriefAndKnowingAgree(host);
        AssertGriefAndKnowingAgree(farHost);
        var loaded = Reload(host, "old.db");
        Assert.True(loaded.LifeEnd!.KnowsDeath(partner.Id, dead));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    [Fact]
    public void AFriendWhoSawItDieNamesTheDeadAmongTheDepartedAndNeverOneItDoesNotKnowOfOrFamily()
    {
        // A3251 (GWTL #56240 point 2, #56244): a known dead one who was no family stays in the request - as it called it.
        var (host, dead, friend, _) = Died(partners: false, far: false, name: "Mara");
        friend.KnownNames.Add(dead);
        var departed = Assert.Single(host.Decisions.DepartedFor(friend, host.Decisions.FamilyFor(friend.Id))!);
        Assert.Equal((dead, "Mara"), (departed.Id, departed.Called?.Name));
        friend.KnownNames.Remove(dead);
        friend.Nicknames.Remove(dead);
        Assert.Null(Assert.Single(host.Decisions.DepartedFor(friend, null)!).Called); // never the id as a name

        var (partnerHost, partnerDead, partner, _) = Died(partners: true, far: false);
        Assert.Null(partnerHost.Decisions.DepartedFor(partner, partnerHost.Decisions.FamilyFor(partner.Id))); // in the family
        Assert.Contains(partnerHost.Decisions.FamilyFor(partner.Id)!, t => t.Other == partnerDead);

        var (farHost, _, far, _) = Died(partners: false, far: true);
        Assert.Null(farHost.Decisions.DepartedFor(far, null)); // it does not know of the death
    }

    [Fact]
    public void TheDepartedAreTheClosestFirstUpToTheDataValueAndOnlyAboveTheGriefThreshold()
    {
        var (host, _, friend, _) = Died(partners: false, far: false);
        var grief = host.Content.Death!.Grief!;
        var max = grief.DepartedMax!.Value;
        var dead = Enumerable.Range(1, max + 3).Select(n => $"inh-0009{n:00}").ToList();
        host.LifeEnd!.Restore(host.LifeEnd.Capture() with
        {
            Dead = [.. dead.Select(d => new SavedDeath(d, null, 1, LifeEndSystem.Age))],
            Known = [.. dead.Select(d => new SavedKnownDeath(friend.Id, d, 2, LifeEndSystem.SawDeath))],
        });
        foreach (var (d, n) in dead.Select((d, n) => (d, n)))
        {
            // Two share the same bond (ties by id), the last is below the grief threshold.
            var affection = n == dead.Count - 1 ? (grief.EndsBelow / grief.ByAffection) * 0.5 : 0.9 - (Math.Max(n, 1) * 0.05);
            friend.Relationships.Set(d, new Relation(affection, 0.5, 0.5));
        }

        var names = host.LifeEnd.Departed(friend, new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal(max, names.Count);
        Assert.Equal(dead.Take(max).ToList(), names.ToList()); // closest first; the first two have the same bond, then by id
        Assert.DoesNotContain(dead[^1], names);
        Assert.Empty(host.LifeEnd.Departed(friend, new HashSet<string>(dead, StringComparer.Ordinal)));
    }

    // A3251 (GWTL #56240 point 1): grief and knowing never part - a begun grief only with knowing, a waiting one only without.
    private static void AssertGriefAndKnowingAgree(SimulationHost host)
    {
        foreach (var g in host.LifeEnd!.Grief)
        {
            Assert.True(host.LifeEnd.KnowsDeath(g.Who, g.For) == g.Since is not null, $"{g.Who} for {g.For}: grief since {g.Since}, knows {host.LifeEnd.KnowsDeath(g.Who, g.For)}");
        }
    }

    private SimulationHost Reload(SimulationHost host, string file)
    {
        var path = Path.Combine(_directory, file);
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content.Value, "decider", "settings.json")));
        return StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
    }

    // A3251: runs on with one kept awake (a running activity, so bedtime does not lay it down) - it notices what is in sight.
    private static void Awake(SimulationHost host, Inhabitant who, long ticks)
    {
        for (var t = 0; t < ticks; t++)
        {
            who.Activity = new Activity("idle", null, who.Position, 10);
            Live(host, who, 1);
        }
    }

    // Runs on with the one left behind kept fed and rested (its needs met): only grief acts on its will.
    private static void Live(SimulationHost host, Inhabitant who, long ticks)
    {
        for (var t = 0; t < ticks; t++)
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            host.World.Step();
        }
    }

    private static void Do(SimulationHost host, Inhabitant who, string action, WorldObject thing)
    {
        who.Position = new Position(thing.Position.X + 0.5, thing.Position.Z);
        who.Activity = new Activity(action, thing.Id, who.Position, 1);
        host.World.Step();
        host.World.Step();
    }

    // Three adults: the first, old, fades until it dies of age (F5767 = B: the shipped data end no life by neglect); the second
    // knew it (as partner, or as a friend far away); the third is a stranger.
    // A3251: the others are kept awake while it dies (a running activity; else bedtime would lay them down and they would
    // learn of the death only when they wake) - or, with asleep, kept asleep.
    private static (SimulationHost Host, string DeadId, Inhabitant Left, WorldObject Body) Died(bool partners, bool far, string? name = null, bool asleep = false)
    {
        var host = SimulationHost.CreateEmpty(Content.Value, 5, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 3; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i == 2 && far ? 500 : i * 3, i == 3 ? 400 : 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Single(i => i.Id == "inh-000002");
        a.Name = name;
        foreach (var who in host.Inhabitants.All)
        {
            who.LifeStage = "adult";
        }

        a.BornTick = host.World.Tick - (long)Math.Round((host.Content.Death!.Age!.FromYears + 5.5) * host.Aging!.TicksPerYear);
        b.Relationships.Set(a.Id, new Relation(0.6, 0.6, 0.5));
        a.Relationships.Set(b.Id, new Relation(0.6, 0.6, 0.5));
        if (partners)
        {
            a.Partners.Add(b.Id);
            b.Partners.Add(a.Id);
        }

        var ticks = (long)Math.Ceiling((host.LifeEnd!.DaysUntilDeath(a, host.World.Tick) * host.World.Calendar.TicksPerDay) + (((host.Content.Death.Age.AsleepWithinHours ?? 0) + 2) * host.World.Calendar.Settings.TicksPerHour)); // A3159: and the wait for its sleep
        for (var t = 0; t < ticks && host.Inhabitants.TryGet(a.Id, out _); t++)
        {
            a.WillToLive = 0.05;
            foreach (var other in host.Inhabitants.All.Where(i => i.Id != a.Id))
            {
                other.WillToLive = 1.0;
                other.Activity = asleep
                    ? new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, other.Position, 10)
                    : new Activity("idle", null, other.Position, 10);
                foreach (var need in other.Needs.Keys.ToList())
                {
                    other.Needs[need] = 1.0;
                }
            }

            host.World.Step();
        }

        Assert.False(host.Inhabitants.TryGet(a.Id, out _));
        Assert.Equal(LifeEndSystem.Age, Assert.Single(host.LifeEnd.Dead).Cause);
        return (host, a.Id, b, Assert.Single(host.Objects.All, o => o.TypeId == Body));
    }

    // The shipped content with a body and a grave type of the test (no properties) named in the death data.
    private static string CopyContentWithRemains()
    {
        var source = Path.Combine(TestData.Root, "content");
        var target = Path.Combine(Path.GetTempPath(), "glassworld-grief-content-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var catalogPath = Path.Combine(target, "objects", "start-catalog.json");
        var catalog = JsonNode.Parse(File.ReadAllText(catalogPath))!.AsObject();
        foreach (var id in new[] { Body, Grave })
        {
            catalog["types"]!.AsArray().Add(new JsonObject { ["id"] = id, ["description"] = "A test type (A1392).", ["properties"] = new JsonArray(), ["params"] = new JsonObject { ["weight_kg"] = 60 } });
        }

        File.WriteAllText(catalogPath, catalog.ToJsonString());
        var deathPath = Path.Combine(target, "life", "death.json");
        var death = JsonNode.Parse(File.ReadAllText(deathPath))!.AsObject();
        death["body_type"] = Body;
        death["grave_type"] = Grave;
        File.WriteAllText(deathPath, death.ToJsonString());
        return target;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
