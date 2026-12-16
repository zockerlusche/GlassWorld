using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// GWTL #50680 (D3723 B10 equation b): a question out with the decider when the world is saved goes out again after
/// loading as it was sent - the same request id and line - so the loaded world goes on like one never saved.
/// </summary>
public sealed class ResendAfterLoadTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-resend-" + Guid.NewGuid().ToString("N"));

    public ResendAfterLoadTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ASaveWithAQuestionOutGoesOnLikeAWorldNeverSaved()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 9, new MockDecisionPort(), "de");
        for (var i = 0; i < 2000 && !host.Decisions.Open.Any(q => q.RequestId.Length > 0 && q.RetryAtTick is null); i++)
        {
            host.World.Step();
        }

        var open = host.Decisions.Open.First(q => q.RequestId.Length > 0 && q.RetryAtTick is null);
        Assert.NotNull(open.Json);
        var path = Path.Combine(_directory, "asking.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));

        var loaded = Load(SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        var logged = loaded.Decisions.Log.Entries.Count;
        loaded.ResendPendingAfterLoad();
        Assert.Equal(logged, loaded.Decisions.Log.Entries.Count);
        Assert.Equal(open.RequestId, loaded.Decisions.Open.Single(q => q.Id == open.Id).RequestId);

        for (var t = 0; t < 120; t++)
        {
            host.World.Step();
            loaded.World.Step();
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
    }

    [Fact]
    public void ASaveFromBeforeTheLineAsksAnewAtTheNextTick()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 9, new MockDecisionPort(), "de");
        for (var i = 0; i < 2000 && !host.Decisions.Open.Any(q => q.RequestId.Length > 0 && q.RetryAtTick is null); i++)
        {
            host.World.Step();
        }

        var state = StateCodec.Capture(host);
        var older = state with { Questions = [.. state.Questions.Select(q => q with { Json = null })] };
        var loaded = Load(older);
        loaded.ResendPendingAfterLoad();
        Assert.All(loaded.Decisions.Open.Where(q => q.RequestId.Length > 0), q => Assert.Equal(loaded.World.Tick, q.RetryAtTick));
        loaded.World.Run(60);
    }

    private static SimulationHost Load(SaveState state)
    {
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), state);
    }
}
