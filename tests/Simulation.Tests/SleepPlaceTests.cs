using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3231 (GWTL #55389): between nightfall and bedtime an inhabitant may go to a place to sleep there - beside an own child, beside a
/// familiar one, by a thing it believes shelters or warms, at a place it remembers having slept well. Only what it knows counts, the
/// walk must end before bedtime (B2680), the place is fixed when it sets off; whoever is still on the way at bedtime lies down where
/// it is. A possibility weighed like any other - nothing makes anyone go (B2460).
/// </summary>
public sealed class SleepPlaceTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly ContentSet Content = ContentSet.Load(ContentDirectory);
    private static readonly double Bedtime = Content.InhabitantModel.Togetherness!.BedtimeAfterNightfallHours!.Value;

    // GWTL #55954: a few minutes before bedtime it is time to set off for a place a few metres away (way x factor + minutes).
    private static readonly int Evening = (int)(Bedtime * 60) - 10;

    [Fact]
    public void WhoIsNotTiredIsOfferedAPlaceOnlyBetweenNightfallAndBedtimeTheDeciderAtAnyHour()
    {
        // GWTL #56023: only setting off by its own way time (not tired yet) is bound to the evening; the decider sees the places
        // wherever sleep is offered, at any hour.
        static bool Walks(Candidate o) => o.Action == "sleep" && o.Destination is not null;
        var (host, a, b) = Pair();
        At(host, -30, a, b);
        Assert.DoesNotContain(Choice(host, a).Options, Walks);
        Assert.Contains(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == b.Id);

        At(host, Evening, a, b);
        Assert.Contains(Choice(host, a).Options, Walks);

        At(host, (int)(Bedtime * 60), a, b);
        Assert.DoesNotContain(Choice(host, a).Options, Walks);
    }

    [Fact]
    public void WhoIsTiredBeforeNightfallChoosesWhereToo()
    {
        // GWTL #56023: the second step WHERE holds whenever the plain sleep won - also before nightfall.
        var (host, a, b) = Pair(apartM: 6);
        At(host, -30, a, b);
        a.Needs["sleep"] = 0.1;
        var (_, chosen) = Choice(host, a);
        Assert.Equal("sleep", chosen?.Action);
        Assert.NotNull(a.Activity);
        Assert.True(Distance(a.Activity!.Destination, b.Position) <= 2.0, $"it lies down at {a.Activity.Destination}, not beside B at {b.Position}");
    }

    [Fact]
    public void WhoIsNearSetsOffLateWhoIsFarEarlier()
    {
        // GWTL #55954: one who is not tired is offered a place by the routine only when it is time to set off - time left <= way time
        // x leave_ahead_factor + leave_ahead_minutes. 20 minutes before bedtime: 15 m away (9 min on foot x 1.5 + 10) it is time to
        // go, 6 m away (3 min) not yet; 10 min before, it is (15 m and not farther: the other must be in sight in any weather).
        var (far, a, b) = Pair(apartM: 15);
        At(far, (int)(Bedtime * 60) - 20, a, b);
        Assert.Contains(Choice(far, b).Options, o => o.Action == "sleep" && o.Destination is not null);

        var (near, c, d) = Pair(apartM: 6);
        At(near, (int)(Bedtime * 60) - 20, c, d);
        Assert.DoesNotContain(Choice(near, d).Options, o => o.Action == "sleep" && o.Destination is not null);
        At(near, Evening, c, d);
        Assert.Contains(Choice(near, d).Options, o => o.Action == "sleep" && o.Destination is not null);
    }

    [Fact]
    public void WhoIsTiredBeforeItsTimeChoosesWhereAndTheDeciderSeesThePlace()
    {
        // GWTL #56021: half an hour after nightfall, long before its time to set off. Only a little tired: no place in the routine,
        // but the decider is offered it. Tired enough that the plain sleep wins: it chooses where - beside the other 6 m away.
        var (host, a, b) = Pair(apartM: 6);
        At(host, 30, a, b);
        Assert.DoesNotContain(Choice(host, a).Options, o => o.Action == "sleep" && o.Destination is not null);
        Assert.Contains(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == b.Id);

        a.Needs["sleep"] = 0.1;
        var (_, chosen) = Choice(host, a);
        Assert.Equal("sleep", chosen?.Action);
        Assert.Null(chosen?.Destination); // the plain sleep won the first step ...
        Assert.NotNull(a.Activity);
        Assert.True(Distance(a.Activity!.Destination, b.Position) <= 2.0, $"it lies down at {a.Activity.Destination}, not beside B at {b.Position}");
    }

    [Fact]
    public void ThePlaceIsBesideTheOtherFixedWhenItSetsOffAndTheOtherIsNotFollowed()
    {
        var (host, a, b) = Pair();
        At(host, Evening, a, b);
        var (options, chosen) = Choice(host, a);
        var bed = Assert.Single(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == b.Id);
        Assert.InRange(Distance(bed.Spot, b.Position), 0, 1.5 + 1e-6);
        Assert.Contains(options, o => o.Action == "sleep" && o.TargetId is null && o.Destination == bed.Spot);

        // Chosen or not is its own matter; once on the way, the place stays where it was when it set off.
        a.Activity = new Activity("sleep", null, bed.Spot, null);
        b.Position = new Position(b.Position.X, b.Position.Z + 8);
        b.Activity = new Activity("idle", null, b.Position, 1000);
        host.World.Step();
        Assert.Equal(bed.Spot, a.Activity!.Destination);
        Assert.Null(a.Activity.TargetId);
        _ = chosen;
    }

    [Fact]
    public void TwoWhoChooseEachOtherDoNotSwapPlaces()
    {
        var (host, a, b) = Pair();
        At(host, Evening, a, b);
        var toB = Assert.Single(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == b.Id);
        Assert.Contains(host.Inhabitants.SleepPlaceTargets(host.World, b), p => p.TargetId == a.Id);

        // A sets off to B: for B, A is on its own way to sleep now - no place to go to (nobody walks after the other).
        a.Activity = new Activity("sleep", null, toB.Spot, null);
        Assert.DoesNotContain(host.Inhabitants.SleepPlaceTargets(host.World, b), p => p.TargetId == a.Id);
    }

    [Fact]
    public void AWayThatWouldEndAfterBedtimeIsNoPlace()
    {
        // The same evening (the world only runs forward): 20 minutes before bedtime B is a place, three minutes before it is none.
        var (host, a, b) = Pair(apartM: 12);
        At(host, (int)(Bedtime * 60) - 20, a, b);
        Assert.Contains(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == b.Id);

        At(host, (int)(Bedtime * 60) - 3, a, b);
        Assert.DoesNotContain(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == b.Id);
    }

    [Fact]
    public void WhoIsStillOnTheWayAtBedtimeLiesDownWhereItIs()
    {
        var (host, a, b) = Pair();
        At(host, (int)(Bedtime * 60) - 1, a, b);
        var far = new Position(a.Position.X + 40, a.Position.Z);
        a.Activity = new Activity("sleep", null, far, null);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        host.World.Run(30);

        Assert.True(Distance(a.Position, far) > 10, "it did not walk on to the place after bedtime");
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionStarted && e.Action == "sleep" && e.InhabitantId == a.Id);
        Assert.True(host.Inhabitants.IsAsleep(a));

        // Only who was on the way when bedtime came: B, sent to a place well after it began (a direction), walks there.
        var there = new Position(b.Position.X + 6, b.Position.Z);
        b.Activity = new Activity("sleep", null, there, null);
        host.World.Run(30);
        Assert.True(Distance(b.Position, there) < 1.5, $"B lies {Distance(b.Position, there):0.0} m from where it was sent");
    }

    [Fact]
    public void AFireIsAPlaceToSleepOnlyForOneWhoKnowsItWarmsAndNeverInIt()
    {
        var (host, a, b) = Pair();
        At(host, Evening, a, b);
        var fire = host.Objects.Spawn("fire", new Position(a.Position.X - 8, a.Position.Z));

        // Never felt a fire's warmth: the core knows it is hot, the inhabitant does not - no place to sleep.
        Assert.DoesNotContain(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == fire.Id);

        a.Beliefs.Set("fire", "hot", true, 0.9);
        var bed = Assert.Single(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == fire.Id);
        var keep = Content.Brain.Weights.Considerations.Single(c => c.SleepPlace?.KeepFromHeatM is not null).SleepPlace!.KeepFromHeatM!.Value;
        Assert.True(Distance(bed.Spot, fire.Position) >= keep - 1e-6, "never in the fire or at the edge of pain");
        Assert.True(keep > 2.5, "farther than the fire's spread radius");

        // Gone out: no warmth, no place.
        Assert.True(host.Objects.Remove(fire.Id));
        Assert.DoesNotContain(host.Inhabitants.SleepPlaceTargets(host.World, a), p => p.TargetId == fire.Id);
    }

    [Fact]
    public void APlaceItSleptWellAtIsAPlaceToSleepFromItsOwnExperience()
    {
        var (host, a, b) = Pair();
        At(host, Evening, a, b);
        b.Position = new Position(a.Position.X - 200, a.Position.Z); // nobody beside: the routine takes only its best place (GWTL #55717)
        var middle = new Position(a.Position.X + 12, a.Position.Z + 4);
        var (before, _) = Choice(host, a);
        Assert.DoesNotContain(before, o => o.Action == "sleep" && o.Destination is { } d && Distance(d, middle) <= 2.0 + 1e-6);

        // The body's place memory (BodySystem.FeltPlacesNear, a map world) as the host wires it: one place it slept well at.
        host.Inhabitants.FeltPlacesOf = who => ReferenceEquals(who, a) ? [("slept_well", middle, host.World.Tick)] : [];
        var (after, _) = Choice(host, a);
        Assert.Contains(after, o => o.Action == "sleep" && o.TargetId is null && o.Destination is { } d && Distance(d, middle) <= 2.0 + 1e-6);
    }

    [Fact]
    public void AParentMayGoToSleepBesideItsChild()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        var (mother, father, baby) = Family(host);
        At(host, Evening, mother, father);
        baby.Position = new Position(mother.Position.X + 6, mother.Position.Z);
        var bed = Assert.Single(host.Inhabitants.SleepPlaceTargets(host.World, mother), p => p.TargetId == baby.Id);
        Assert.InRange(Distance(bed.Spot, baby.Position), 0, 1.5 + 1e-6);
    }

    [Fact]
    public void WithoutTheLinesNobodyIsOfferedAPlaceToSleep()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-sleep-place-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(ContentDirectory, copy);
            var path = Path.Combine(copy, "behaviour", "utility.json");
            var lines = File.ReadAllLines(path).Where(l => !l.Contains("\"sleep_place\"", StringComparison.Ordinal)).ToList();
            var close = lines.FindIndex(l => l.TrimStart().StartsWith(']'));
            lines[close - 1] = lines[close - 1].TrimEnd().TrimEnd(','); // the line before the sleep place lines ends the list now
            Assert.True(File.ReadAllLines(path).Length - lines.Count >= 4, "the shipped data has the sleep place lines");
            File.WriteAllLines(path, lines);
            var (host, a, b) = Pair(directory: copy);
            At(host, Evening, a, b);
            Assert.Empty(host.Inhabitants.SleepPlaceTargets(host.World, a));
            var (options, _) = Choice(host, a);
            Assert.DoesNotContain(options, o => o.Action == "sleep" && o.Destination is not null);

            // GWTL #56021: tired enough to sleep anyway, without a place it lies down where it stands.
            var at = a.Position;
            a.Needs["sleep"] = 0.1;
            Choice(host, a);
            Assert.Equal("sleep", a.Activity?.Action);
            Assert.True(Distance(a.Activity!.Destination, at) < 0.5, "it walked off to sleep without a place");
        }
        finally
        {
            if (Directory.Exists(copy))
            {
                Directory.Delete(copy, recursive: true);
            }
        }
    }

    [Fact]
    public void OnlyTheBestPlacesCountTheRoutineOneAndTheDeciderAtMostTheDatasNumber()
    {
        // GWTL #55717: rated by the air line first, the way looked for only until enough fit - five familiar ones in sight.
        var (host, a, b) = Pair(apartM: 3);
        var others = new List<Inhabitant> { b };
        for (var i = 3; i <= 6; i++)
        {
            var other = Person(host, $"inh-00000{i}", new Position(3 + (2 * i), 0));
            host.Inhabitants.Add(other);
            TestData.Acquaint(a, other);
            others.Add(other);
        }

        var where = others.ToDictionary(o => o.Id, o => o.Position);
        At(host, Evening, a, b);
        foreach (var other in others.Skip(1))
        {
            other.Position = where[other.Id]; // the world ran to the evening: everyone back, awake and busy where they stood
            other.Activity = new Activity("idle", null, other.Position, 1000);
        }

        var most = (int)host.Content.InhabitantModel.Togetherness!.SleepPlaceOptions!.Value;
        Assert.True(most < others.Count, "the data offer fewer than there are here");
        var offered = host.Inhabitants.SleepPlaceTargets(host.World, a);
        Assert.Equal(most, offered.Count);
        Assert.Equal(offered.Count, offered.Select(p => p.TargetId).Distinct().Count());
        Assert.Contains(offered, p => p.TargetId == b.Id); // the nearest is among them

        var (options, _) = Choice(host, a);
        Assert.Single(options, o => o.Action == "sleep" && o.Destination is not null);
    }

    [Fact]
    public void TheDeciderIsOfferedTheSamePlacesWithTheirTarget()
    {
        var (host, a, b) = Pair();
        Assert.NotNull(host.Decisions.SleepPlacesFor);
        At(host, Evening, a, b);
        Assert.Equal(
            host.Inhabitants.SleepPlaceTargets(host.World, a).Select(p => p.TargetId),
            host.Decisions.SleepPlacesFor!(a).Select(p => p.TargetId));
    }

    private static (SimulationHost Host, Inhabitant A, Inhabitant B) Pair(double apartM = 6, string? directory = null)
    {
        var host = SimulationHost.CreateEmpty(directory ?? ContentDirectory, 9, new SilentPort(), "de");
        var a = Person(host, "inh-000001", new Position(0, 0));
        var b = Person(host, "inh-000002", new Position(apartM, 0));
        host.Inhabitants.Add(a);
        host.Inhabitants.Add(b);
        TestData.Acquaint(a, b);
        return (host, a, b);
    }

    private static (Inhabitant Mother, Inhabitant Father, Inhabitant Baby) Family(SimulationHost host)
    {
        var a = Person(host, "inh-000001", new Position(0, 0));
        var b = Person(host, "inh-000002", new Position(3, 0));
        host.Inhabitants.Add(a);
        host.Inhabitants.Add(b);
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
                return (a, b, host.Inhabitants.All.Last());
            }
        }

        throw new InvalidOperationException("no child was born");
    }

    private static Inhabitant Person(SimulationHost host, string id, Position at)
    {
        var model = host.Content.InhabitantModel;
        return new Inhabitant(id, "female", 25, at, model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "adult",
        };
    }

    // Runs the world to the given minutes after the first nightfall in it (or as far as it already is) and sets the two back:
    // where they stood, rested but a little tired, nothing to do - so only the time of night differs between the probes.
    private static void At(SimulationHost host, int minutesFromNightfall, Inhabitant a, Inhabitant b)
    {
        var calendar = host.World.Calendar;
        var nightfall = FirstNightTick(calendar);
        var tick = nightfall + (minutesFromNightfall * calendar.Settings.TicksPerHour / 60);
        var start = new[] { (a, a.Position), (b, b.Position) };
        if (tick > host.World.Tick)
        {
            host.World.Run(tick - host.World.Tick);
        }

        foreach (var (who, at) in start)
        {
            who.Position = at;
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            who.Needs["sleep"] = 0.5;
            who.Activity = null;
            who.Planned = null;
        }
    }

    private static (IReadOnlyList<Candidate> Options, Candidate? Chosen) Choice(SimulationHost host, Inhabitant who)
    {
        who.Activity = null;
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
        foreach (var other in host.Inhabitants.All.Where(i => !ReferenceEquals(i, who)))
        {
            other.Activity = new Activity("idle", null, other.Position, 1000); // busy: only this one chooses
        }

        host.World.Step();
        host.Inhabitants.ChoiceSeen = null;
        return (options, chosen);
    }

    private static long FirstNightTick(GlassWorld.Simulation.Time.WorldCalendar calendar)
    {
        for (long t = 1; t < calendar.TicksPerDay * 2; t++)
        {
            if (calendar.MinutesSinceNightfall(t) == 0)
            {
                return t;
            }
        }

        throw new InvalidOperationException("no nightfall in two days");
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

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

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
