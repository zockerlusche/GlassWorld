using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>A3222 (GWTL #54551): saves a world with a job out, loads it with a fresh job port and sends what was out again.</summary>
internal static class JobsAfterLoad
{
    /// <summary>
    /// Saves <paramref name="host"/> into a save game, loads it with <paramref name="jobs"/> and calls the one resend every
    /// loader calls; the loaded world's state equals the saved one and its job log stays as it was.
    /// </summary>
    public static SimulationHost Reload(SimulationHost host, string contentDirectory, ScriptedJobPort jobs, IDecisionPort decisions)
    {
        var directory = Path.Combine(Path.GetTempPath(), "gw-a3222-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        SaveState state;
        try
        {
            var path = Path.Combine(directory, "saved.db");
            SaveGameStore.Save(path, StateCodec.Capture(host));
            state = SaveGameStore.Load(path);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(contentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(contentDirectory), settings, decisions, "de", jobs), state);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        var logged = loaded.Inventions.Log.Entries.Count;
        loaded.ResendPendingAfterLoad();
        Assert.Equal(logged, loaded.Inventions.Log.Entries.Count);
        return loaded;
    }

    /// <summary>The job went out once more after loading, with the same id and the same line.</summary>
    public static void SentOnceAsBefore(ScriptedJobPort before, ScriptedJobPort after, string requestId)
    {
        Assert.Equal(1, after.SubmittedIds.Count(id => id == requestId));
        Assert.Equal(before.Json[requestId], after.Json[requestId]);
    }
}
