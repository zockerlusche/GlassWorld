using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2806 PR1 (TH138, B2536, GWTL #51775): the target kind creature and the action feed - an inhabitant may hold out
/// something edible to an animal. Which actions may aim at an animal is the vocabulary's; never eating, picking up,
/// combining or using (no hunting, B2481/B2542).
/// </summary>
public sealed class FeedTests : IDisposable
{
    private static readonly string ShippedDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Shipped = new(() => ContentSet.Load(ShippedDirectory));
    private static readonly string[] NeverAtAnAnimal = ["eat", "pick_up", "combine", "use"];

    private readonly string _offered = Path.Combine(Path.GetTempPath(), "glassworld-feed-" + Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_offered))
        {
            Directory.Delete(_offered, recursive: true);
        }
    }

    private static IReadOnlyList<VocabularyEntry> AnimalActions =>
        [.. Shipped.Value.Vocabularies[VocabularyKind.Action].Entries.Where(e => e.Target == VocabularyEntryTarget.Creature)];

    // ------------------------------------------------------------------ the data: no killing

    [Fact]
    public void NoActionThatTakesOrHarmsCanEverAimAtAnAnimal()
    {
        var actions = Shipped.Value.Vocabularies[VocabularyKind.Action].Entries.ToDictionary(e => e.Id, e => e.Target, StringComparer.Ordinal);
        foreach (var id in NeverAtAnAnimal.Where(actions.ContainsKey))
        {
            Assert.NotEqual(VocabularyEntryTarget.Creature, actions[id]);
        }

        // Nothing aimed at an animal may be named like the block list (A2790): not by id, meaning or shown word.
        var forbidden = Shipped.Value.Inventions.Settings.ForbiddenTerms!;
        var de = Texts("de");
        var en = Texts("en");
        Assert.NotEmpty(AnimalActions);
        foreach (var action in AnimalActions)
        {
            var key = $"vocab.action.{action.Id}";
            Assert.False(InventionCheck.Holds(action.Id.Replace('_', ' '), forbidden.En), action.Id);
            Assert.False(InventionCheck.Holds(action.Description, forbidden.En), action.Description);
            Assert.False(InventionCheck.Holds(de[key], forbidden.De), de[key]);
            Assert.False(InventionCheck.Holds(en[key], forbidden.En), en[key]);

            // An animal is no thing: no hand, no wearing, and no effect rule reading thing properties of it.
            var timing = Shipped.Value.Actions.Timing(action.Id);
            Assert.False(timing.Holds || timing.Releases || timing.Wears || timing.Unwears, action.Id);
            Assert.Empty(Shipped.Value.Actions.Rules(action.Id));
        }
    }

    [Fact]
    public void TheShippedFeedNeedsSomethingEdibleInTheHandAndWaitsForTheAiSideBeforeItIsOffered()
    {
        // A2806 PR3: feeding and collecting (what a trusting animal gives) are the actions aimed at an animal.
        Assert.Equal(["collect", "feed"], AnimalActions.Select(a => a.Id).Order(StringComparer.Ordinal));
        Assert.False(Shipped.Value.Actions.Timing("collect").Offered);
        Assert.Null(Shipped.Value.Actions.Timing("collect").HeldProperty); // the container stays in the hand
        var timing = Shipped.Value.Actions.Timing("feed");
        Assert.Equal("edible", timing.HeldProperty);
        // B3095: the decider gets it only once GW2's prompt side is measured - until then it is not offered.
        Assert.False(timing.Offered);
        Assert.DoesNotContain("feed", Shipped.Value.Actions.OfferedActions);
    }

    [Fact]
    public void AnActionAtAnAnimalThatWouldHoldItOrHaveThingEffectsIsRefusedAtLoad()
    {
        var path = Path.Combine(ShippedDirectory, "effects", "basic-actions.json");
        var file = ContractSerializer.Deserialize<ActionEffects>(File.ReadAllText(path));
        file.Actions.Single(a => a.Action == "feed").Holds = true;
        var holding = Assert.Throws<InvalidDataException>(() => Rules(file));
        Assert.Contains("takes an animal as its target", holding.Message, StringComparison.Ordinal);

        file = ContractSerializer.Deserialize<ActionEffects>(File.ReadAllText(path));
        var eat = file.Rules.First(r => r.Action == "eat");
        file.Rules = [.. file.Rules, new EffectRule { Action = "feed", RequiresProperty = eat.RequiresProperty, ConsumesTarget = true, Effects = eat.Effects }];
        var effects = Assert.Throws<InvalidDataException>(() => Rules(file));
        Assert.Contains("takes an animal as its target", effects.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ offered towards calm animals in sight

    [Fact]
    public void WithSomethingEdibleInTheHandFeedIsOfferedTowardsTheCalmAnimalsInSightOnly()
    {
        var (host, who) = Offering();
        var at = who.Position;
        host.Decisions.AnimalsWithin = (_, _) =>
            [("cre-000002", "boar", new Position(at.X + 4, at.Z), true), ("cre-000001", "deer", new Position(at.X, at.Z - 3), false)];
        var berry = host.Objects.Spawn("blue_berry", at);
        host.Objects.SetHeld(berry.Id, who.Id);
        who.Held = berry.Id;

        var feeding = FeedTargets(host);
        Assert.Equal(["cre-000001"], feeding); // the boar moving away is never offered: nobody chases an animal
    }

    [Fact]
    public void WithoutSomethingEdibleInTheHandNoAnimalIsOffered()
    {
        var (host, who) = Offering();
        var at = who.Position;
        host.Decisions.AnimalsWithin = (_, _) => [("cre-000001", "deer", new Position(at.X, at.Z - 3), false)];
        Assert.Empty(FeedTargets(host)); // empty hand

        var stone = host.Objects.Spawn(Shipped.Value.Objects.TypeIds.First(t => !Shipped.Value.Objects.HasProperty(t, "edible") && Shipped.Value.Objects.HasProperty(t, "portable")), at);
        host.Objects.SetHeld(stone.Id, who.Id);
        who.Held = stone.Id;
        Assert.Empty(FeedTargets(host)); // something that is not edible
    }

    // ------------------------------------------------------------------ doing it

    [Fact]
    public void FeedingWalksToTheAnimalAndWhatWasHeldOutIsGoneAtTheEnd()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ShippedDirectory, 7, new MockDecisionPort(), "de");
        var who = host.Inhabitants.All.First();
        var deer = new Position(who.Position.X + 3, who.Position.Z);
        host.Inhabitants.CreatureAt = id => id == "cre-000001" ? (deer, "deer", false) : null;
        var berry = host.Objects.Spawn("blue_berry", who.Position);
        host.Objects.SetHeld(berry.Id, who.Id);
        who.Held = berry.Id;
        var events = Record(host);
        var fed = new List<(string Who, string Animal)>();
        var acted = host.Inhabitants.AnimalActed;
        host.Inhabitants.AnimalActed = (action, inhabitant, animal, holds) =>
        {
            fed.Add((inhabitant, animal)); // A2806: reaches the animal (trust, products)
            return acted?.Invoke(action, inhabitant, animal, holds);
        };
        Position? whereDone = null;
        host.Inhabitants.Reported += e => whereDone = e.Kind == InhabitantsSystem.ActionFinished && e.Action == "feed" ? who.Position : whereDone;
        who.Activity = new Activity("feed", "cre-000001", deer, null);

        host.World.Run(host.World.Calendar.Settings.TicksPerHour);

        var done = Assert.Single(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == "feed");
        Assert.Equal(("cre-000001", "deer"), (done.TargetId, done.TargetType));
        Assert.False(host.Objects.TryGet(berry.Id, out _), "the berry was taken");
        Assert.Null(who.Held);
        Assert.Equal([(who.Id, "cre-000001")], fed);
        Assert.True(Distance(whereDone!.Value, deer) <= Shipped.Value.Actions.Timing("feed").ReachM + 0.5, "it went over to the animal");
    }

    [Theory]
    [InlineData(true, false)] // the animal moves away
    [InlineData(false, true)] // the animal is gone
    public void AnAnimalThatMovesAwayOrIsGoneIsNotFollowed(bool fleeing, bool gone)
    {
        var host = SimulationHost.CreatePlaceholderWorld(ShippedDirectory, 7, new MockDecisionPort(), "de");
        var who = host.Inhabitants.All.First();
        var deer = new Position(who.Position.X + 6, who.Position.Z);
        host.Inhabitants.CreatureAt = id => gone ? null : (deer, "deer", fleeing);
        var berry = host.Objects.Spawn("blue_berry", who.Position);
        host.Objects.SetHeld(berry.Id, who.Id);
        who.Held = berry.Id;
        var events = Record(host);
        who.Activity = new Activity("feed", "cre-000001", deer, null);

        host.World.Run(4);

        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == "feed");
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == "feed");
        Assert.True(host.Objects.TryGet(berry.Id, out _), "nothing was used up");
    }

    [Fact]
    public void WhoNoLongerHoldsSomethingEdibleGivesFeedingUp()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ShippedDirectory, 7, new MockDecisionPort(), "de");
        var who = host.Inhabitants.All.First();
        var deer = new Position(who.Position.X + 6, who.Position.Z);
        host.Inhabitants.CreatureAt = _ => (deer, "deer", false);
        var events = Record(host);
        who.Held = null;
        who.Activity = new Activity("feed", "cre-000001", deer, null);

        host.World.Run(4);

        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == "feed");
    }

    // ------------------------------------------------------------------ helpers

    private (SimulationHost Host, Inhabitant Who) Offering()
    {
        // The shipped content with feed offered (as it will be once the AI side is measured, B3095).
        foreach (var file in Directory.EnumerateFiles(ShippedDirectory, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_offered, Path.GetRelativePath(ShippedDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(_offered, "effects", "basic-actions.json");
        var effects = ContractSerializer.Deserialize<ActionEffects>(File.ReadAllText(path));
        effects.Actions.Single(a => a.Action == "feed").DeciderOption = null;
        File.WriteAllText(path, ContractSerializer.Serialize(effects));
        var host = SimulationHost.CreatePlaceholderWorld(_offered, 7, new SilentPort(), "de");
        return (host, host.Inhabitants.All.First());
    }

    private static List<string> FeedTargets(SimulationHost host)
    {
        host.World.Run(host.World.Calendar.Settings.TicksPerHour / 4);
        return [.. host.Decisions.Log.Entries.Where(e => e.Kind == DecisionLogKind.Request)
            .Select(e => ContractSerializer.Deserialize<DecisionRequest>(e.Json))
            .SelectMany(r => r.Options).Where(o => o.Action == "feed").Select(o => o.Target!).Distinct(StringComparer.Ordinal)];
    }

    private static ActionRules Rules(ActionEffects file)
    {
        var content = Shipped.Value;
        return ActionRules.Create(
            [file],
            content.Objects,
            content.Vocabularies[VocabularyKind.Action],
            content.Vocabularies[VocabularyKind.Need].Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
            content.Vocabularies[VocabularyKind.Mood].Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
            60);
    }

    private static Dictionary<string, string> Texts(string language)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ShippedDirectory, "i18n", $"{language}.json")));
        return doc.RootElement.GetProperty("entries").EnumerateArray()
            .ToDictionary(e => e.GetProperty("key").GetString()!, e => e.GetProperty("text").GetString()!, StringComparer.Ordinal);
    }

    private static List<WorldEvent> Record(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
