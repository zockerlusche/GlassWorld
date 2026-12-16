using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2843 (D3723 B10): data switches for one world - only the keys of content/headless/switches.json, kept in the
/// world's specification, so a save, a load and a replay build the same world; a save without them has none set.
/// </summary>
public sealed class ContentSwitchesTests
{
    private const string Stores = "body.stores.enabled";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheShippedSwitchesNameValuesOfTheContentAndTheStoresAreOff()
    {
        var content = ContentSet.Load(ContentDirectory);
        Assert.Equal([Stores], ContentSwitches.Allowed(content));
        Assert.Empty(ContentSwitches.Problems(content));
        Assert.False(content.Body!.Stores!.Enabled);
    }

    [Fact]
    public void ASwitchSetsItsValueOnACopyAndNothingElseCanBeSet()
    {
        var content = ContentSet.Load(ContentDirectory);
        var switched = ContentSwitches.With(content, new Dictionary<string, string> { [Stores] = "true" });
        Assert.True(switched.Body!.Stores!.Enabled);
        Assert.False(content.Body!.Stores!.Enabled);
        Assert.NotSame(content.Body, switched.Body);
        Assert.Same(content.Objects, switched.Objects); // only the switched part is copied
        Assert.Same(content, ContentSwitches.With(content, new Dictionary<string, string>()));

        Assert.Throws<ArgumentException>(() => ContentSwitches.With(content, new Dictionary<string, string> { ["body.stores.conditions"] = "x" }));
        Assert.Throws<ArgumentException>(() => ContentSwitches.With(content, new Dictionary<string, string> { [Stores] = "yes" }));
    }

    [Fact]
    public void AWorldWithASwitchLeavesTheSharedContentAsItWasForTheNextWorld()
    {
        // Review GWTL #50594: one loaded content for several worlds - a world with the stores on, then one without.
        var content = ContentSet.Load(ContentDirectory);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var a = SimulationHost.Assemble(content, settings, new World(3, content.Calendar), new MockDecisionPort(), "de", null, null, null, On());
        var b = SimulationHost.Assemble(content, settings, new World(3, content.Calendar), new MockDecisionPort(), "de");

        Assert.NotNull(a.Stores);
        Assert.Contains("stores", a.World.SystemNames);
        Assert.True(a.Content.Body!.Stores!.Enabled);
        Assert.Null(b.Stores);
        Assert.DoesNotContain("stores", b.World.SystemNames);
        Assert.False(content.Body!.Stores!.Enabled);
    }

    [Fact]
    public void AWorldWithTheStoresOnKeepsThemThroughSavingAndLoading()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 9, new MockDecisionPort(), "de", null, On());
        Assert.NotNull(host.Stores);
        host.World.Run(90);

        var path = Path.Combine(Path.GetTempPath(), "gw-switches-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(), SaveGameStore.Load(path));
            Assert.NotNull(loaded.Stores);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            loaded.ResendPendingAfterLoad(); // every loader does (GWTL #50680): what was out goes out again as it was
            host.World.Run(60);
            loaded.World.Run(60);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    [Fact]
    public void ASaveWithoutSwitchesLoadsWithTheDataAsShipped()
    {
        // A save from before A2843 has a specification without switches (or none at all): nothing is set.
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 9, new MockDecisionPort(), "de", null, new SimulationHostOptions { Spec = new WorldSpec(Size: "small") });
        host.World.Run(30);
        var path = Path.Combine(Path.GetTempPath(), "gw-switches-old-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            File.Delete(path + ".sha256");
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE meta SET value = '{\"Size\":\"small\"}' WHERE key = 'world_spec';";
                Assert.Equal(1, command.ExecuteNonQuery());
            }

            var loaded = StateCodec.Restore(Factory(), SaveGameStore.Load(path));
            Assert.Null(loaded.Stores);
            Assert.Null(loaded.Options.Spec!.Switches);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    private static SimulationHostOptions On() => new() { Spec = new WorldSpec(Switches: new Dictionary<string, string> { [Stores] = "true" }) };

    private static SimulationHostFactory Factory()
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de");
    }
}
