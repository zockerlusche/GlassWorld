using System.Text.Json.Nodes;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1384 (B5 R18: "Stufe -> Erfolgschance und Dauer von Handlungen als Tabelle je Aktion"): an action's timing may name a
/// skill with duration_by_level and chance_by_level - the skilled are quicker, and only a share of tries works.
/// </summary>
public sealed class SkilledActionTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-skilled-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void TheSkilledDigQuickerByTheDataTable()
    {
        var host = World(ContentDirectory);
        var who = host.Inhabitants.All.Single();
        var skilled = host.Content.Actions.Skilled("dig")!;
        var baseTicks = host.Content.Actions.Timing("dig").DurationTicks;

        long Started(double level)
        {
            host.Inhabitants.SkillLevel = (_, _) => level;
            who.Activity = new Activity("dig", null, who.Position, null);
            for (var i = 0; i < 20 && who.Activity is { RemainingTicks: null }; i++)
            {
                host.World.Step();
            }

            var remaining = who.Activity!.RemainingTicks!.Value;
            who.Activity = null;
            return remaining;
        }

        var novice = Started(0);
        var master = Started(1);
        Assert.True(master < novice, $"the skilled dig quicker ({master} < {novice} ticks)");
        Assert.InRange(novice, (long)(baseTicks * skilled.Duration!.At(0) / 1000) - 2, (long)(baseTicks * skilled.Duration.At(0) / 1000) + 1);
        Assert.Equal("gathering", skilled.Skill);
    }

    [Fact]
    public void OnlyAShareOfTriesWorksByTheLevelAndAFailedTryBringsNothing()
    {
        // A content copy in which looking at a thing works by the inventing skill: never at level 0, always at level 1.
        var copy = Copy(text => text.Replace(
            "\"action\": \"inspect\", \"destination\"",
            "\"action\": \"inspect\", \"skill\": \"inventing\", \"chance_by_level\": [[0, 0], [1, 1000]], \"destination\"",
            StringComparison.Ordinal));
        var host = World(copy);
        var who = host.Inhabitants.All.Single();
        var thing = host.Objects.Spawn("fieldstone", new Position(who.Position.X + 0.5, who.Position.Z));
        Assert.NotNull(host.Content.Actions.Skilled("inspect")?.Chance);

        double Fun(double level)
        {
            host.Inhabitants.SkillLevel = (_, _) => level;
            who.Needs["fun"] = 0.2;
            who.Resting.Clear();
            who.Repeat = null;
            who.Activity = new Activity("inspect", thing.Id, thing.Position, null);
            for (var i = 0; i < 200 && who.Activity is { Action: "inspect" }; i++)
            {
                host.World.Step();
            }

            return who.Needs["fun"] - 0.2;
        }

        Assert.True(Fun(0) <= 1e-9, "at level 0 no try works: no fun from looking");
        Assert.True(Fun(1) > 0, "at level 1 every try works");
    }

    private static SimulationHost World(string content)
    {
        var host = SimulationHost.CreateEmpty(content, 5, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        host.Inhabitants.Add(new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs,
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        return host;
    }

    private string Copy(Func<string, string> effects)
    {
        foreach (var file in Directory.GetFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_directory, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(_directory, "effects", "basic-actions.json");
        var text = File.ReadAllText(path);
        var changed = effects(text);
        Assert.NotEqual(text, changed);
        _ = JsonNode.Parse(changed);
        File.WriteAllText(path, changed);
        return _directory;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
