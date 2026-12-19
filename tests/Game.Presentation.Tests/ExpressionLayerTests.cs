using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1732 (B2716 (2)): feelings and moments show on the body from look/expressions.json.</summary>
public sealed class ExpressionLayerTests
{
    private static readonly Dictionary<string, double> Calm = new(StringComparer.Ordinal) { ["joy"] = 0.5, ["sadness"] = 0.1, ["fear"] = 0.1 };
    private static readonly Dictionary<string, double> Rested = new(StringComparer.Ordinal) { ["sleep"] = 0.9 };
    private static readonly string[] NearAndAwake = ["b", "c"];

    private static T Read<T>(params string[] path)
        where T : class =>
        ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([TestPaths.Root, "content", .. path])));

    private static ExpressionLayer Layer() => new(Read<LookExpressions>("look", "expressions.json"), Read<LookFigures>("look", "figures.json").Gestures);

    [Fact]
    public void AChildWhoseQuestionAFamiliarOneAnsweredListensCalmly()
    {
        // A3130: the core reports the answer as knowledge_gained with outcome answered_child (A1391); only that outcome
        // shows - knowledge gained by looking or trying stays without a gesture.
        var layer = Layer();
        Assert.Null(layer.Event("knowledge_gained", "edible/experienced"));
        var shown = layer.Event("knowledge_gained", "edible/heard", "answered_child");
        Assert.Equal(("listen", "smile", "hands_together"), (shown?.Id, shown?.Face, shown?.Gesture?.Id));
        Assert.InRange(shown!.Seconds ?? 0, 2, 4);
    }

    [Fact]
    public void AnInventionIsCheeredForAMomentThenACalmPauseFollows()
    {
        var data = Read<LookExpressions>("look", "expressions.json");
        var layer = Layer();
        layer.Event("invented");
        var shown = layer.Update(0.1, Calm, Rested);
        Assert.Equal(("cheer", "smile", "arms_up"), (shown?.Id, shown?.Face, shown?.Gesture?.Id));

        var seconds = data.Expressions.Single(e => e.Id == "cheer").Seconds!.Value;
        Assert.Null(layer.Update(seconds, Calm, Rested)); // over, nothing else to show

        layer.Event("built"); // within the calm pause: no second cheer yet
        Assert.Null(layer.Update(0.1, Calm, Rested));

        layer.Update(data.CooldownS, Calm, Rested);
        layer.Event("built");
        Assert.Equal("cheer", layer.Update(0.1, Calm, Rested)?.Id);
    }

    [Fact]
    public void AMoodOrANeedShowsWhileItLastsAndAnEventComesFirst()
    {
        var layer = Layer();
        var sad = new Dictionary<string, double>(Calm) { ["sadness"] = 0.9 };
        Assert.Equal("sad", layer.Update(0.1, sad, Rested)?.Face);

        layer.Event("praised");
        Assert.Equal("glad", layer.Update(0.1, sad, Rested)?.Id); // the moment first, then the mood again

        var tired = new Dictionary<string, double>(StringComparer.Ordinal) { ["sleep"] = 0.1 };
        Assert.Equal("yawn", Layer().Update(0.1, Calm, tired)?.Gesture?.Id);
        Assert.Null(Layer().Update(0.1, Calm, Rested));

        var plain = Layer();
        plain.Event("action_started"); // an event without an expression in the data shows nothing
        Assert.Null(plain.Update(0.1, Calm, Rested));
    }

    [Fact]
    public void EveryTriggerAndEveryReferenceExists()
    {
        var data = Read<LookExpressions>("look", "expressions.json");
        var gestures = Read<LookFigures>("look", "figures.json").Gestures!.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var events = Read<Vocabulary>("vocabulary", "events.json").Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var model = Read<InhabitantModel>("inhabitants", "model.json");
        var ids = data.Expressions.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);

        Assert.All(data.Expressions, e => Assert.True(e.Gesture is null || gestures.Contains(e.Gesture), e.Gesture));
        Assert.All(data.Events!, e => Assert.True(events.Contains(e.Event) && ids.Contains(e.Expression), e.Event));
        Assert.All(data.Moods!, m => Assert.True(model.Moods.Any(x => x.Id == m.Mood) && ids.Contains(m.Expression), m.Mood));
        Assert.All(data.Needs!, n => Assert.True(model.Needs.Any(x => x.Id == n.Need) && ids.Contains(n.Expression), n.Need));
        Assert.All(data.JoinIn!.Notice, id => Assert.Contains(id, ids));
        var kinds = Read<MessageKinds>("player", "message_kinds.json").Kinds.Select(k => k.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(data.Events!, e => Assert.True(e.Detail is null || kinds.Contains(e.Detail), e.Detail));
        Assert.True(data.JoinIn.Expression is null || ids.Contains(data.JoinIn.Expression), data.JoinIn.Expression);
    }

    [Fact]
    public void AKnockTurnsToThePlayerAndKnocksEvenWithinTheCalmPause()
    {
        // A1542 (B8 R17, B2792): a knock is a call to the player - the figure looks to the camera and knocks at the glass.
        var layer = Layer();
        Assert.Equal("cheer", layer.Event("invented")?.Id); // a moment just showed: the calm pause runs
        Assert.Null(layer.Event("mail_arrived", "thanks")); // other mail shows nothing
        var knock = layer.Event("mail_arrived", "knock");
        Assert.Equal(("knock", "knock_glass"), (knock?.Id, knock?.Gesture?.Id));
        Assert.True(knock!.LookS > 0);
        Assert.Equal("knock", layer.Update(0.1, Calm, Rested)?.Id);
        Assert.Equal("knock", Layer().Event("mail_repeated", "knock")?.Id);
    }

    [Fact]
    public void AwakeOthersNearbyLookOverAtACheerAndJoinInAfterTheirOwnCalmPause()
    {
        // A1733 (B2716 (3)): who is near and awake notices the cheer, nearest first; a sleeper or someone far off does not.
        var join = Read<LookExpressions>("look", "expressions.json").JoinIn!;
        var near = join.RadiusM / 2;
        Onlooker[] around = [new("a", 0, 0, true), new("c", 0, -near * 1.5, true), new("b", near, 0, true), new("d", 0, near, false), new("e", join.RadiusM * 2, 0, true)];
        Assert.Equal(NearAndAwake, JoinIn.Who(join, "cheer", "a", 0, 0, around));
        Assert.Empty(JoinIn.Who(join, "sad", "a", 0, 0, around));
        Assert.Empty(JoinIn.Who(null, "cheer", "a", 0, 0, around));

        // Joining in shows the data's expression; then its own calm pause holds as after its own moments.
        var layer = Layer();
        Assert.Equal(join.Expression, layer.Show(join.Expression!)?.Id);
        Assert.Equal(join.Expression, layer.Update(0.1, Calm, Rested)?.Id);
        Assert.Null(layer.Show(join.Expression!));
        Assert.Null(layer.Event("invented"));
    }

    [Fact]
    public void AnExpressionShowsByAgeAChildHopsAnElderClapsAnAdultAsBefore()
    {
        // A2784 (B2541 point 2): the same moment, by age - children spin for joy (a hop clip comes with D958 D7), elders clap calmly, adults raise their arms.
        var data = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<LookExpressions>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "expressions.json")));
        var figures = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<LookFigures>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")));
        ExpressionShown? Cheer(string? stage) => new ExpressionLayer(data, figures.Gestures) { LifeStage = stage }.Event("invented");
        var adult = Cheer("adult")!;
        Assert.Equal(("arms_up", null), (adult.Gesture?.Id, adult.Clip));
        Assert.Equal(adult, Cheer(null));
        var child = Cheer("child")!;
        Assert.Equal(("spin", null, "smile"), (child.Clip, child.Gesture?.Id, child.Face));
        var elder = Cheer("elder")!;
        Assert.Equal(("hands_together", null), (elder.Gesture?.Id, elder.Clip));
    }

    [Fact]
    public void EveryAgeVariantNamesKnownStagesGesturesAndClips()
    {
        // A2784: the data stay whole - life stages of the vocabulary, gestures of the figures, clips of the animation library.
        var data = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<LookExpressions>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "expressions.json")));
        var figures = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<LookFigures>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")));
        var library = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<AnimationLibrary>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "animation", "library.json")));
        var stages = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "vocabulary", "life_stages.json")))!["entries"]!.AsArray().Select(e => (string)e!["id"]!).ToHashSet(StringComparer.Ordinal);
        var ages = data.Expressions.SelectMany(e => e.Ages ?? []).ToList();
        Assert.NotEmpty(ages);
        Assert.All(ages, a =>
        {
            Assert.All(a.Stages, s => Assert.Contains(s, stages));
            Assert.True(a.Gesture is null || (figures.Gestures ?? []).Any(g => g.Id == a.Gesture), a.Gesture);
            Assert.True(a.Clip is null || library.Clips.Any(c => c.Id == a.Clip), a.Clip);
        });
    }
}
