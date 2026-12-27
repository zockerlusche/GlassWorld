using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2405 (D1077 G3, TH171): what an inhabitant does is counted per activity field and day; the day's top fields go into the
/// life record; a field that holds the data's threshold over the window becomes a calling (at most the data's number).
/// Without any AI, in the small: events of finished actions, day after day.
/// </summary>
public sealed class ActivitiesTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void ThirtyDaysOfMostlyGatheringWithJoyMakeItACallingAndTheLifeRecordShowsTheDays()
    {
        var (world, inhabitants, activities, events) = Bare();
        var who = inhabitants.Get("inh-000001");
        var career = Content.Value.ActivityFields!.Career!;
        who.Moods[career.Calling.Mood!] = 0.8;
        var dig = FieldAction("gathering");
        var look = FieldAction("exploring");
        world.Run(1); // the doings of each day fall inside it, before its end

        for (var day = 0; day < career.Calling.WindowDays; day++)
        {
            for (var i = 0; i < 5; i++)
            {
                Finished(inhabitants, world, who, dig, ActionOutcomes.Done);
            }

            Finished(inhabitants, world, who, look, ActionOutcomes.Done);
            Finished(inhabitants, world, who, look, ActionOutcomes.Nothing);
            world.Run(world.Calendar.TicksPerDay);
        }

        var life = activities.LifeOf(who.Id);
        Assert.Equal(career.Calling.WindowDays, life.Count);
        Assert.All(life, d => Assert.Equal(["gathering", "exploring"], d.Fields));
        Assert.Equal(["gathering"], activities.CallingsOf(who.Id));
        Assert.Single(events, e => e.Kind == ActivitiesSystem.CallingFound && e.Detail == "gathering");
        Assert.Equal(career.Calling.WindowDays, events.Count(e => e.Kind == ActivitiesSystem.DayActivities && e.InhabitantId == who.Id));
        Assert.True(activities.GlidingOf(who.Id, "gathering") > activities.GlidingOf(who.Id, "exploring"));

        // Everyday doings are counted in the gliding value but never ranked or a calling.
        Assert.DoesNotContain(life, d => d.Fields.Contains("everyday"));
    }

    [Fact]
    public void WithoutTheMoodOrWithTooFewDaysNoCallingIsFound()
    {
        var (world, inhabitants, activities, _) = Bare();
        var glum = inhabitants.Get("inh-000001");
        var brief = inhabitants.Get("inh-000002");
        var career = Content.Value.ActivityFields!.Career!;
        glum.Moods[career.Calling.Mood!] = 0;
        brief.Moods[career.Calling.Mood!] = 0.8;
        var dig = FieldAction("gathering");
        world.Run(1);

        for (var day = 0; day < career.Calling.WindowDays; day++)
        {
            for (var i = 0; i < 5; i++)
            {
                Finished(inhabitants, world, glum, dig, ActionOutcomes.Done);
                if (day < career.Calling.MinDaysInTop - 1)
                {
                    Finished(inhabitants, world, brief, dig, ActionOutcomes.Done);
                }
            }

            world.Run(world.Calendar.TicksPerDay);
        }

        Assert.Empty(activities.CallingsOf(glum.Id));
        Assert.Empty(activities.CallingsOf(brief.Id));
    }

    [Fact]
    public void CountingSurvivesSavingAndLoading()
    {
        var content = Content.Value;
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var host = SimulationHost.Assemble(content, settings, new World(5, content.Calendar), new SilentPort(), "de");
        host.Inhabitants.SpawnStartInhabitants(host.World, [new(0, 0), new(30, 0), new(60, 60), new(-60, -60)]);
        var who = host.Inhabitants.All.First();
        var dig = FieldAction("gathering");
        Finished(host.Inhabitants, host.World, who, dig, ActionOutcomes.Done);
        host.World.Run(host.World.Calendar.TicksPerDay - host.World.Tick + 1);
        Finished(host.Inhabitants, host.World, who, dig, ActionOutcomes.Done);
        Assert.Single(host.Activities!.LifeOf(who.Id));

        Assert.Equal(host.Activities.CallingsOf(who.Id), host.Decisions.CallingsOf!(who.Id));
        Assert.Contains("gathering", host.Activities.LifeOf(who.Id).Single().Fields.Concat(host.Inhabitants.All.SelectMany(i => host.Activities.LifeOf(i.Id)).SelectMany(d => d.Fields)));

        var path = Path.Combine(Path.GetTempPath(), "gw-activities-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(new SimulationHostFactory(content, settings, new SilentPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(host.Activities.LifeOf(who.Id), loaded.Activities!.LifeOf(who.Id), new LifeDayComparer());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheLastDaysGoWithTheLookBackAndNotWithADecision()
    {
        // A3317: they stood in every request (1662 of 1662), and only the look back reads them - in its own job (NightReviewTests).
        var content = Content.Value;
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var host = SimulationHost.Assemble(content, settings, new World(5, content.Calendar), new MockDecisionPort(), "de");
        host.Inhabitants.SpawnStartInhabitants(host.World, [new(0, 0), new(30, 0), new(60, 60), new(-60, -60)]);
        foreach (var who in host.Inhabitants.All.ToList())
        {
            Finished(host.Inhabitants, host.World, who, FieldAction("gathering"), ActionOutcomes.Done);
        }

        host.World.Run(host.World.Calendar.TicksPerDay + 1); // the first step of the next day closes the day
        Assert.All(host.Inhabitants.All, who => Assert.NotEmpty(host.Activities!.LifeOf(who.Id)));
        var before = host.Decisions.Log.Entries.Count;
        foreach (var who in host.Inhabitants.All.ToList())
        {
            host.Objects.Spawn("red_berry", new Position(who.Position.X + 1, who.Position.Z)); // unknown: it asks about it
        }

        DecisionLogEntry? asked = null;
        for (var i = 0; i < host.World.Calendar.TicksPerDay && asked is null; i++)
        {
            host.World.Step();
            asked = host.Decisions.Log.Entries.Skip(before).FirstOrDefault(e => e.Kind == DecisionLogKind.Request);
        }

        Assert.NotNull(asked);
        Assert.Contains("\"inhabitant\"", asked.Json, StringComparison.Ordinal); // the whole request, not its fingerprint
        Assert.DoesNotContain("recent_days", asked.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void TheJoyForACallingIsTheMeanWhilePractisingNotTheMoodAtTheDaysEnd()
    {
        // A2410 (review #617): glad while gathering, asleep and flat at the day's end - the calling is found anyway.
        var (world, inhabitants, activities, _) = Bare();
        var who = inhabitants.Get("inh-000001");
        var career = Content.Value.ActivityFields!.Career!;
        var mood = career.Calling.Mood!;
        var dig = FieldAction("gathering");
        world.Run(1);
        for (var day = 0; day < career.Calling.WindowDays; day++)
        {
            who.Moods[mood] = 0.8;
            for (var i = 0; i < 5; i++)
            {
                Finished(inhabitants, world, who, dig, ActionOutcomes.Done);
            }

            who.Moods[mood] = 0;
            world.Run(world.Calendar.TicksPerDay);
        }

        Assert.Equal(0.8, activities.MoodOf(who.Id), 9);
        Assert.Equal(["gathering"], activities.CallingsOf(who.Id));
    }

    [Fact]
    public void ACallingRaisesTheBaseLevelAndLearningInItsSkillAndAMasterNearLetsOthersLearnFaster()
    {
        // A2410 (B2707): only how well and how fast - in the skill the calling's field names.
        var content = Content.Value;
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var host = SimulationHost.Assemble(content, settings, new World(5, content.Calendar), new SilentPort(), "de");
        host.Inhabitants.SpawnStartInhabitants(host.World, [new(0, 0), new(30, 0), new(60, 60), new(-60, -60)]);
        var (master, plain, apprentice) = (host.Inhabitants.Get("inh-000001"), host.Inhabitants.Get("inh-000003"), host.Inhabitants.Get("inh-000004"));
        var skills = host.SkillLevels;
        var effect = content.ActivityFields!.Career!.Effect!;
        var field = content.ActivityFields.Fields.First(f => f.Skill is not null && f.Calling != false);
        var skill = field.Skill!;
        var action = content.SkillPractice.Practice.First(p => p.Skill == skill).Action;

        // The calling as the activities would have found it; the master stands next to the apprentice.
        skills.HasCalling = (id, s) => id == master.Id && s == skill;
        skills.MasterNear = (id, s, radius) => id == apprentice.Id && s == skill;
        Assert.True(skills.Level(master.Id, skill) >= effect.Floor);

        // The practised gain itself (the level of the master is held up by the base, so it is not the measure here).
        double Gain(Inhabitant who) => skills.Capture().FirstOrDefault(g => g.InhabitantId == who.Id && g.SkillId == skill)?.Gain ?? 0;
        double Learned(Inhabitant who)
        {
            var before = Gain(who);
            host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, who.Id, action, null) { Outcome = ActionOutcomes.Done });
            return (Gain(who) - before) / skills.Talent(who.Id, skill);
        }

        var plainStep = Learned(plain);
        Assert.True(plainStep > 0);
        Assert.Equal(plainStep * effect.LearnFactor, Learned(master), 9);
        Assert.Equal(plainStep * effect.TeachFactor, Learned(apprentice), 9);
    }

    /// <summary>The first action of a field in the data.</summary>
    private static string FieldAction(string field) => Content.Value.ActivityFields!.Fields.Single(f => f.Field == field).Actions.First();

    private static void Finished(InhabitantsSystem inhabitants, World world, Inhabitant who, string action, string outcome) =>
        inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, world.Tick, who.Id, action, null) { Outcome = outcome });

    /// <summary>Four inhabitants that do nothing by themselves; only the counting runs.</summary>
    private static (World World, InhabitantsSystem Inhabitants, ActivitiesSystem Activities, List<WorldEvent> Events) Bare()
    {
        var content = Content.Value;
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour);
        var activities = new ActivitiesSystem(content.ActivityFields!, inhabitants, world.Calendar.TicksPerDay);
        world.Add(objects).Add(activities);
        inhabitants.SpawnStartInhabitants(world, [new(0, 0), new(1, 0), new(60, 60), new(-60, -60)]);
        var events = new List<WorldEvent>();
        inhabitants.Reported += events.Add;
        return (world, inhabitants, activities, events);
    }

    private sealed class LifeDayComparer : IEqualityComparer<LifeDay>
    {
        public bool Equals(LifeDay? x, LifeDay? y) => x is not null && y is not null && x.Day == y.Day && x.Fields.SequenceEqual(y.Fields);

        public int GetHashCode(LifeDay obj) => obj.Day.GetHashCode();
    }

    /// <summary>A decider that never answers: nothing is in flight when the world is saved.</summary>
    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
