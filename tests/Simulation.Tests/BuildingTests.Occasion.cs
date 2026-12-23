using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3206 builder v5 (GWTL #55957): the plan job tells the planner why the inventor made the thing and the inventor's own
/// thought about it - the thought only as the player saw it, after the content guard (B2466) - and every later plan job of
/// the same thing tells the same, also after a save.
/// </summary>
public sealed partial class BuildingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePlanJobTellsWhyTheInventorMadeItAndItsThoughtOnlyAsThePlayerSawIt(bool blocked)
    {
        var text = blocked ? $"Dafür ein {BlockedWord()} bauen." : "Eine Schale, damit trage ich Wasser.";
        Assert.Equal(!blocked, Content.Value.Inventions.Guard.Check(text).Allowed);
        var (host, port, _) = Invented(31, thought: new Thought { Locale = Locale.De, Text = text });
        var invention = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention).Payload.Invention!;
        var planJob = Assert.Single(port.Submitted, j => j.Kind == JobKind.Build_plan);
        var plan = planJob.Payload.BuildPlan!;

        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[planJob.RequestId]));
        var occasion = Assert.IsType<BuildOccasion>(plan.Occasion);
        Assert.Equal(BuildOccasionTrigger.Need, occasion.Trigger);
        Assert.Equal(InventionPayloadTrigger.Need, invention.Trigger);
        Assert.Equal(invention.Want, occasion.Want);
        Assert.Null(occasion.Idea);
        Assert.Equal(blocked, host.Inhabitants.EventsSince(0).All(e => e.Event.Kind != "thought" || e.Event.Text != text));
        if (blocked)
        {
            Assert.Null(plan.Thought);
            Assert.DoesNotContain("\"thought\"", port.Json[planJob.RequestId], StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(text, plan.Thought!.Text);
            Assert.Equal(Locale.De, plan.Thought.Locale);
        }
    }

    [Fact]
    public void ALaterPlanJobAndOneAfterLoadingTellTheSameOccasion()
    {
        var (host, port, _) = Invented(32);
        var first = Assert.Single(port.Submitted, j => j.Kind == JobKind.Build_plan);
        var told = Told(port.Json[first.RequestId]);
        Assert.Contains("\"trigger\":\"need\"", told, StringComparison.Ordinal);

        var refused = Plan();
        refused.Parts.First().Material = NearbyTypes[1];
        AnswerPlan(port, refused);
        host.World.Step();
        RunUntil(host, () => port.Submitted.Count(j => j.Kind == JobKind.Build_plan) == 2, 2000);
        var second = port.Submitted.Last(j => j.Kind == JobKind.Build_plan);
        Assert.NotEqual(first.RequestId, second.RequestId);
        Assert.Equal(told, Told(port.Json[second.RequestId]));

        var again = new ScriptedJobPort();
        var loaded = JobsAfterLoad.Reload(host, EagerContent.Value, again, new MockDecisionPort());
        Assert.Equal(host.Inventions.Builds.Single().Occasion, loaded.Inventions.Builds.Single().Occasion);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    /// <summary>The occasion and thought of a plan job as JSON, for comparing two jobs.</summary>
    private static string Told(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var plan = doc.RootElement.GetProperty("payload").GetProperty("build_plan");
        return plan.GetProperty("occasion").GetRawText() + (plan.TryGetProperty("thought", out var thought) ? thought.GetRawText() : string.Empty);
    }

    private static string BlockedWord()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(EagerContent.Value, "safety", "rules.json")));
        return doc.RootElement.GetProperty("categories")[0].GetProperty("terms_en")[0].GetString()!;
    }
}
