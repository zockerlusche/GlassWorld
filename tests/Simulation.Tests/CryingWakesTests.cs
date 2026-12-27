using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3324 (GWTL #57855, D4920): a thirsty baby wakes earlier than the others and cries, and crying can wake sleepers nearby - by
/// distance, trust and their own tiredness. Found in L12841: in 76 % of the thirsty hours by night all around the child slept.
/// </summary>
public sealed class CryingWakesTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly LifeAging Aging = ContentSet.Load(ContentDirectory).Aging!;
    private static readonly string[] Needy = ["hunger", "thirst"];

    [Fact]
    public void BothAreOnInTheDataTogether()
    {
        // The child alone did not help (L13265: 83 long nights without, 77 with it, 25 with both), so never one without the other.
        Assert.True(Aging.Crying!.ChildWakes.Enabled);
        Assert.True(Aging.Crying.WakesSleepers.Enabled);
    }

    [Fact]
    public void SwitchedOffTheBabySleepsOnAndNobodyWakes()
    {
        var scene = Night(child: false, others: false);
        scene.Baby.Needs["thirst"] = 0.25;
        Assert.Empty(Woken(scene, 100));
    }

    [Theory]
    [InlineData("thirst")]
    [InlineData("hunger")]
    public void TheBabyWakesForItsNeedEarlierThanTheOthersAndThenCries(string need)
    {
        var scene = Night(child: true, others: false);
        Needs(scene, need, 0.25);
        var woken = Woken(scene, 90);
        Assert.Equal([(scene.Baby.Id, "woken_by_need/" + need)], woken);
        Assert.Contains("cries", scene.Host.Inhabitants.SignsOf(scene.Baby));
        Assert.True(scene.Host.Inhabitants.IsAsleep(scene.Mother), "the grown-up keeps the threshold of the inhabitant model");
    }

    [Fact]
    public void AnExhaustedBabySleepsAllTheSame()
    {
        var scene = Night(child: true, others: false);
        Needs(scene, "thirst", 0.25);
        scene.Baby.Needs["sleep"] = 0.01;

        // It has slept long enough to wake (wake_after_minutes) and is still worn out.
        var night = scene.Host.Content.Actions.Timing("sleep");
        scene.Baby.Activity = scene.Baby.Activity! with { RemainingTicks = night.DurationTicks - night.WakeAfterTicks - 1 };
        Assert.Empty(Woken(scene, 10));
        scene.Baby.Needs["sleep"] = 0.5;
        Assert.Equal([(scene.Baby.Id, "woken_by_need/thirst")], Woken(scene, 2));
    }

    [Fact]
    public void ItsCryingWakesAParentNearby()
    {
        var scene = Night(child: false, others: true);
        Cry(scene);
        Assert.Contains((scene.Mother.Id, InhabitantsSystem.WokenByCrying), Woken(scene, 120, crying: true));
    }

    [Fact]
    public void ABabyThatSleepsOrLacksNothingWakesNobody()
    {
        var asleep = Night(child: false, others: true);
        asleep.Baby.Needs["thirst"] = 0.25; // restless in its sleep, but silent
        Assert.Empty(Woken(asleep, 100));

        var content = Night(child: false, others: true);
        Cry(content);
        Assert.Empty(Woken(content, 120, crying: false));
    }

    [Fact]
    public void BeyondEarshotNobodyWakes()
    {
        var scene = Night(child: false, others: true);
        scene.Baby.Position = new Position(scene.Mother.Position.X + 45, scene.Mother.Position.Z + 20);
        Cry(scene);
        Assert.Empty(Woken(scene, 240, crying: true));
    }

    [Fact]
    public void TheChanceFallsWithDistanceMistrustAndTirednessAndTheExhaustedSleepsOn()
    {
        var rules = new CryingRules(With(child: true, others: true));
        var near = rules.Chance(1, 0.8, 0.8);
        Assert.True(near > rules.Chance(30, 0.8, 0.8), "distance");
        Assert.True(rules.Chance(1, 0.65, 0.8) is var some && near > some && some > rules.Chance(1, 0.5, 0.8), "trust");
        Assert.True(rules.Chance(1, 0.5, 0.8) < 0.05, "a stranger hardly ever");
        Assert.True(near > rules.Chance(1, 0.8, 0.3), "tiredness");
        Assert.Equal(0.0, rules.Chance(1, 0.8, 0.05));
    }

    [Fact]
    public void AnExhaustedParentSleepsOn()
    {
        var scene = Night(child: false, others: true);
        scene.Mother.Needs["sleep"] = 0.02;
        scene.Father.Needs["sleep"] = 0.02;
        Cry(scene);
        Assert.Empty(Woken(scene, 30, crying: true));
    }

    [Fact]
    public void TheSameSeedWakesTheSameOnesAtTheSameTime()
    {
        List<(long, string)> Run()
        {
            var scene = Night(child: false, others: true);
            Cry(scene);
            var told = new List<(long, string)>();
            scene.Host.Inhabitants.Reported += e =>
            {
                if (e.Detail == InhabitantsSystem.WokenByCrying)
                {
                    told.Add((e.Tick, e.InhabitantId));
                }
            };
            Woken(scene, 200, crying: true);
            return told;
        }

        var first = Run();
        Assert.NotEmpty(first);
        Assert.Equal(first, Run());
    }

    [Fact]
    public void WhoIsWokenAtBedtimeWeighsLookingAfterTheChildAndSleepingOn()
    {
        var scene = Night(child: false, others: true);
        Cry(scene);
        var choices = Choices(scene, 120);
        Assert.NotEmpty(choices);
        Assert.All(choices, c => Assert.True(c.AtBedtime, "the scene lies within the hours of the common bedtime"));
        Assert.All(choices, c => Assert.True(c.JustWoken, "nobody else weighs anything at bedtime (B2680)"));
        Assert.Contains(choices, c => c.Options.Any(o => o.Action == "care" && o.TargetId == scene.Baby.Id));
        Assert.All(choices, c => Assert.Contains(c.Options, o => o.Action == "sleep"));
    }

    [Fact]
    public void WhoSleepsOnLiesDownAtOnceAndMayWeighAgainWhenWokenAgain()
    {
        var scene = Night(child: false, others: true);

        // So tired that sleeping on wins against the crying (utility.json: 0.84 against at most 0.79), and every draw wakes: no luck in it.
        var always = With(child: false, others: true);
        always.WakesSleepers.Chance = 1;
        always.WakesSleepers.ByDistance = always.WakesSleepers.ByTrust = always.WakesSleepers.BySleep = [[0.0, 1.0], [1.0, 1.0]];
        scene.Host.Inhabitants.Crying = new CryingRules(always);
        void Tired() => scene.Mother.Needs["sleep"] = scene.Father.Needs["sleep"] = 0.12;
        Tired();
        Cry(scene);
        var all = Choices(scene, 60, Tired);
        var choices = all.Where(c => c.Chosen == "sleep").ToList();
        Assert.True(choices.Count > 0, "chosen: " + string.Join(", ", all.Select(c => $"{c.Tick} {c.Who} {c.Chosen}")));
        // It lies or is on its way to a place to sleep it likes better (GWTL #56021), and a cry wakes only sleepers: six in an hour, so
        // it slept again before every one of them.
        Assert.All(choices, c => Assert.True(c.After == "sleep", $"{c.Tick} {c.Who} does {c.After ?? "nothing"} after choosing to sleep on"));
        Assert.All(choices.GroupBy(c => c.Who), g => Assert.Equal(6, g.Select(c => c.Tick).Distinct().Count()));
        Assert.True(choices.GroupBy(c => c.Who).Any(g => g.Select(c => c.Tick).Distinct().Count() >= 2), "woken again it weighs again: " + string.Join(", ", all.Select(c => $"{c.Tick} {c.Who} {c.Chosen}")));
        Assert.All(choices.GroupBy(c => (c.Who, c.Tick)), g => Assert.Single(g));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhoIsWokenByCryingWeighsBeforeAnOlderAnswerRunsOnlyWithTheSwitch(bool on)
    {
        // A3366 (GWTL #59046)
        var scene = Night(child: false, others: true);
        scene.Host.Content.InhabitantModel.Togetherness!.WokenWeighsFirst = on;
        foreach (var one in new[] { scene.Mother, scene.Father })
        {
            one.Planned = new Activity("sing", null, one.Position, null, DecidedTick: scene.Host.World.Tick, RequestId: "older-answer");
        }

        Cry(scene);
        var told = new List<(string Who, string What)>();
        scene.Host.Inhabitants.Reported += e =>
        {
            if (e.InhabitantId != scene.Baby.Id && (e.Detail == InhabitantsSystem.WokenByCrying || (e.Kind == InhabitantsSystem.ActionStarted && e.Action == "sing")))
            {
                told.Add((e.InhabitantId, e.Detail == InhabitantsSystem.WokenByCrying ? "woken" : "sing"));
            }
        };
        var weighed = Choices(scene, 60);
        var woken = Assert.Single(told.Where(t => t.What == "woken").Take(1)).Who;
        if (on)
        {
            Assert.Contains(weighed, c => c.Who == woken && c.JustWoken && c.Options.Any(o => o.Action == "care" && o.TargetId == scene.Baby.Id));
        }
        else
        {
            Assert.Equal("sing", told.Where(t => t.Who == woken).ElementAt(1).What);
        }
    }

    [Fact]
    public void WakingByCryingIsNoFailureTheDeciderIsAskedAbout()
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        Assert.Contains(InhabitantsSystem.WokenByCrying, settings.Failures!.TransientReasons);
    }

    // The baby is awake and thirsty: it cries.
    private static void Cry(Scene scene)
    {
        scene.Baby.Needs["thirst"] = 0.2;
        (scene.Baby.Activity, scene.Baby.Planned) = (new Activity("idle", null, scene.Baby.Position, 100_000), null);
    }

    // The one need for all three, so only the thresholds differ.
    private static void Needs(Scene scene, string need, double value)
    {
        foreach (var one in new[] { scene.Mother, scene.Father, scene.Baby })
        {
            one.Needs[need] = value;
        }
    }

    // Who woke and why, while the needs are held; a crying baby keeps crying, one that shall not lacks nothing.
    private static List<(string Who, string Why)> Woken(Scene scene, int minutes, bool? crying = null)
    {
        var told = new List<(string, string)>();
        void Note(WorldEvent e)
        {
            if (e.Kind == InhabitantsSystem.ActionCancelled && e.Action == "sleep" && e.Detail is { } why)
            {
                told.Add((e.InhabitantId, why));
            }
        }

        scene.Host.Inhabitants.Reported += Note;
        for (var tick = 0; tick < minutes; tick++)
        {
            if (crying is { } loud)
            {
                foreach (var need in Needy)
                {
                    scene.Baby.Needs[need] = loud ? 0.2 : 1.0;
                }

                scene.Baby.Needs["company"] = 1.0;
            }

            scene.Host.World.Step();
        }

        scene.Host.Inhabitants.Reported -= Note;
        return told;
    }

    // What the grown-ups weigh while the baby keeps crying: the options, the choice, and whether crying woke them in that minute.
    private static List<Weighed> Choices(Scene scene, int minutes, Action? hold = null)
    {
        var told = new List<Weighed>();
        var wokenAt = new Dictionary<string, long>(StringComparer.Ordinal);
        var inhabitants = scene.Host.Inhabitants;
        inhabitants.Reported += e =>
        {
            if (e.Detail == InhabitantsSystem.WokenByCrying)
            {
                wokenAt[e.InhabitantId] = e.Tick;
            }
        };
        inhabitants.ChoiceSeen = (who, options, chosen) =>
        {
            if (who.Id != scene.Baby.Id)
            {
                var tick = scene.Host.World.Tick;
                told.Add(new Weighed(who.Id, tick, [.. options], chosen < 0 ? null : options[chosen].Action, inhabitants.AtBedtime(scene.Host.World), wokenAt.GetValueOrDefault(who.Id, -1) == tick));
            }
        };
        for (var minute = 0; minute < minutes; minute++)
        {
            foreach (var need in Needy)
            {
                scene.Baby.Needs[need] = 0.2;
            }

            hold?.Invoke();
            var before = told.Count;
            scene.Host.World.Step();
            for (var i = before; i < told.Count; i++)
            {
                told[i] = told[i] with { After = (told[i].Who == scene.Mother.Id ? scene.Mother : scene.Father).Activity?.Action };
            }
        }

        return told;
    }

    private sealed record Weighed(string Who, long Tick, IReadOnlyList<Candidate> Options, string? Chosen, bool AtBedtime, bool JustWoken, string? After = null);

    private static Crying With(bool child, bool others)
    {
        var data = JsonSerializer.Deserialize<Crying>(JsonSerializer.Serialize(Aging.Crying!))!;
        data.ChildWakes.Enabled = child;
        data.WakesSleepers.Enabled = others;
        return data;
    }

    // Night: the parents and their baby lie asleep near each other, rested enough to wake and with nothing missing.
    private static Scene Night(bool child, bool others)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var (a, b) = (host.Inhabitants.All.First(), host.Inhabitants.All.Last());
        a.LifeStage = b.LifeStage = "adult";
        TestData.Acquaint(a, b);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        var state = host.Family!.Capture();
        host.Family.Restore(state with { Expecting = [new SavedExpecting(a.Id, b.Id, host.World.Tick, host.World.Tick + 1)] });
        for (var t = 0; t < 2 * host.World.Calendar.TicksPerDay && host.Inhabitants.All.Count() < 3; t++)
        {
            host.World.Step();
        }

        host.World.Step(); // its life phase follows from the clock, a tick after the birth
        var baby = host.Inhabitants.All.Last();
        Assert.Equal("baby", baby.LifeStage);
        for (var t = 0; t < 2 * host.World.Calendar.TicksPerDay && host.World.Calendar.MinutesSinceNightfall(host.World.Tick) is not (> 150 and < 200); t++)
        {
            host.World.Step();
        }

        host.Inhabitants.Crying = new CryingRules(With(child, others));
        var x = 0;
        foreach (var one in new[] { a, b, baby })
        {
            foreach (var need in one.Needs.Keys.ToList())
            {
                one.Needs[need] = need == "sleep" ? 0.6 : 1.0;
            }

            one.Position = new Position(2 * x++, 0);
            (one.Activity, one.Planned) = (new Activity("sleep", null, one.Position, host.Content.Actions.Timing("sleep").DurationTicks), null);
        }

        return new Scene(host, a, b, baby);
    }

    private sealed record Scene(SimulationHost Host, Inhabitant Mother, Inhabitant Father, Inhabitant Baby);

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
