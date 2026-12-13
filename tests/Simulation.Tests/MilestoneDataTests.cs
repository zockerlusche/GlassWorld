using System.Text.Json.Nodes;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inventions;

namespace GlassWorld.Simulation.Tests;

/// <summary>B3057 (A2818): an event milestone is checked on load - a known event, never the milestone event, one kind only.</summary>
public sealed class MilestoneDataTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-milestone-data-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void EveryEventMilestoneOfTheShippedDataNamesAKnownEvent()
    {
        var content = ContentSet.Load(ContentDirectory);
        var events = content.Milestones!.Milestones.Where(m => m.Event is not null).ToList();
        Assert.NotEmpty(events);
        Assert.All(events, m => Assert.True(content.EventKinds.Contains(m.Event!), m.Event));
    }

    [Theory]
    [InlineData("danced_in_the_rain", "names unknown or own event 'danced_in_the_rain'")]
    [InlineData(MilestoneSystem.MilestoneReached, "names unknown or own event 'milestone_reached'")]
    [InlineData(InventionSystem.Built, "names unknown or own event 'built'")]
    [InlineData(Inhabitants.InhabitantsSystem.Combined, "names unknown or own event 'combined'")]
    public void AnEventMilestoneForAnUnknownOrItsOwnEventIsRefusedOnLoad(string kind, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => ContentSet.Load(WithFirstMilestone(m => { m.Remove("made_with"); m.Remove("process"); m["event"] = kind; })));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMilestoneWithAnEventAndAProcessIsRefusedOnLoad()
    {
        var error = Assert.Throws<InvalidDataException>(() => ContentSet.Load(WithFirstMilestone(m => { m.Remove("made_with"); m["process"] = "melt"; m["event"] = "said"; })));
        Assert.Contains("needs exactly one of made_with, process and event", error.Message, StringComparison.Ordinal);
    }

    private string WithFirstMilestone(Action<JsonObject> change)
    {
        var target = Path.Combine(_directory, "content");
        foreach (var file in Directory.GetFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        var catalog = Path.Combine(target, "milestones", "catalog.json");
        var json = JsonNode.Parse(File.ReadAllText(catalog))!.AsObject();
        change(json["milestones"]![0]!.AsObject());
        File.WriteAllText(catalog, json.ToJsonString());
        return target;
    }
}
