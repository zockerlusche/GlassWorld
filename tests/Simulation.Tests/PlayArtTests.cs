using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1391 PR1 (B9-5 R13): play and art - playing, singing, dancing, carving and painting are actions of the world with no
/// use but joy (fun and joy, by the data). How readily depends on the life phase, the character and the state of mind -
/// factors of the data on a consideration, never what to do.
/// </summary>
public sealed class PlayArtTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<Content.ContentSet> Content = new(() => Simulation.Content.ContentSet.Load(ContentDirectory));
    private static readonly string[] Arts = ["play", "sing", "dance", "carve", "paint"];

    [Fact]
    public void TheFiveAreActionsOfTheWorldWithJoyAsTheirOnlyUse()
    {
        var content = Content.Value;
        foreach (var art in Arts)
        {
            var entry = content.Vocabularies[VocabularyKind.Action].Entries.Single(e => e.Id == art);
            Assert.NotEqual(true, entry.Reserved);
            Assert.True(content.Actions.HasTiming(art), art);
            Assert.Contains(art, content.Actions.OfferedActions);
            Assert.DoesNotContain(art, (IEnumerable<string>)content.Inventions.Actions);

            // Only fun and joy, nothing that feeds, warms or rests.
            var effects = content.Actions.Applying(art, null).Concat(content.Actions.Applying(art, "sandstone")).SelectMany(r => r.Effects).ToList();
            Assert.All(effects, e => Assert.True(e.Id is "fun" or "joy", $"{art} moves {e.Id}"));
        }
    }

    [Fact]
    public void AChildPlaysMoreReadilyThanAnAdultASadOneLessACreativeOneSingsMore()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var one = Inhabitant(host);
        one.Needs["fun"] = 0.2;
        var none = new HashSet<string>(StringComparer.Ordinal);
        double Score(string action) => host.Content.Brain.Score(one, [], none, null, []).Where(o => o.Action == action).Select(o => o.Score).DefaultIfEmpty(0).Max();

        one.LifeStage = "adult";
        var adult = Score("play");
        one.LifeStage = "child";
        var child = Score("play");
        Assert.True(adult > 0 && child > adult, $"child {child:0.000} > adult {adult:0.000}");

        one.Moods["sadness"] = 1.0;
        Assert.True(Score("play") < child, "sadness makes play less ready");
        one.Moods["sadness"] = 0.0;

        one.Traits["creativity"] = 0.0;
        var dull = Score("sing");
        one.Traits["creativity"] = 1.0;
        Assert.True(Score("sing") > dull, "a creative one sings more readily");

        // Nothing makes fun when fun is full.
        one.Needs["fun"] = 1.0;
        Assert.True(Score("play") <= 1e-9, "nothing to play for at full fun");
    }

    [Fact]
    public void CarvingIsWeighedOnlyOnAThingItKnowsCanBeScratched()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var one = Inhabitant(host);
        one.LifeStage = "adult";
        one.Needs["fun"] = 0.2;
        const string type = "sandstone"; // a soft stone that is scratchable (start catalog)
        Assert.True(host.Types.HasProperty(type, "scratchable"));
        var thing = host.Objects.Spawn(type, new Position(one.Position.X + 1, one.Position.Z));
        var none = new HashSet<string>(StringComparer.Ordinal);
        double Carve() => host.Content.Brain.Score(one, [thing], none, null, []).Where(o => o.Action == "carve" && o.TargetId == thing.Id).Select(o => o.Score).DefaultIfEmpty(0).Max();

        Assert.Equal(0, Carve());
        one.Beliefs.Set(type, "scratchable", true, 0.9);
        Assert.True(Carve() > 0);
    }

    private static Inhabitant Inhabitant(SimulationHost host)
    {
        var model = host.Content.InhabitantModel;
        var one = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0);
        host.Inhabitants.Add(one);
        return one;
    }
}
