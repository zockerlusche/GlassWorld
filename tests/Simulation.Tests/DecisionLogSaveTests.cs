using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;
using Microsoft.Data.Sqlite;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2412 (B2982, report D2860): the save keeps the decision log in compressed blocks - lossless, so the replay from the
/// seed, the hash and the answers stay the same; saves from before (rows in decision_log) still load.
/// </summary>
public sealed class DecisionLogSaveTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    // Two game days of the start island, computed once: the tests only read the world.
    private static readonly Lazy<SimulationHost> TwoDays = new(Day);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-decision-log-" + Guid.NewGuid().ToString("N"));

    public DecisionLogSaveTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ABlockGivesBackEveryEntryAsItWas()
    {
        DecisionLogEntry[] entries =
        [
            new(DecisionLogKind.Request, "r-1", 0, "{\"a\":1}", null),
            new(DecisionLogKind.Response, "r-1", 3, "{\"text\":\"Grüße – \\\"zitiert\\\"\"}", "late"),
            new(DecisionLogKind.Command, string.Empty, long.MaxValue, DecisionLog.Compacted(new string('x', 5000)), string.Empty),
        ];

        Assert.Equal(entries, DecisionLogBlocks.Unpack(DecisionLogBlocks.Pack(entries)));
        Assert.Empty(DecisionLogBlocks.Unpack(DecisionLogBlocks.Pack([])));
    }

    [Fact]
    public void ABrokenBlockIsRefused() =>
        Assert.Throws<InvalidDataException>(() => DecisionLogBlocks.Unpack([1, 2, 3, 4]));

    [Fact]
    public void TheLogIsSavedInBlocksMuchSmallerAndLoadsAlike()
    {
        var host = TwoDays.Value;
        var path = Path.Combine(_directory, "world.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));

        var loaded = Restore(SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Decisions.Log.Entries, loaded.Decisions.Log.Entries);

        using var connection = Open(path);
        Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM decision_log"));
        var packed = Scalar(connection, "SELECT SUM(LENGTH(data)) FROM decision_log_packed");
        var plain = host.Decisions.Log.Entries.Sum(e => (long)(e.Json.Length + e.RequestId.Length + (e.Note?.Length ?? 0) + 20));
        Assert.True(packed * 3 < plain, $"packed {packed} bytes vs about {plain} as rows");
        Assert.True(host.Decisions.Log.Entries.Count > DecisionLogBlocks.EntriesPerBlock, "two days should fill more than one block");
    }

    [Fact]
    public void ASaveFromBeforeWithTheLogAsRowsStillLoads()
    {
        var host = TwoDays.Value;
        var path = Path.Combine(_directory, "old.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        File.Delete(path + ".sha256"); // edited like a save from before B2712: such saves have no checksum

        // As a save of schema 12: the log as rows, no blocks table.
        using (var connection = Open(path))
        {
            using var tx = connection.BeginTransaction();
            var seq = 0;
            foreach (var e in host.Decisions.Log.Entries)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = "INSERT INTO decision_log VALUES($a,$b,$c,$d,$e,$f)";
                insert.Parameters.AddWithValue("$a", seq++);
                insert.Parameters.AddWithValue("$b", e.Kind.ToString());
                insert.Parameters.AddWithValue("$c", e.RequestId);
                insert.Parameters.AddWithValue("$d", e.Tick);
                insert.Parameters.AddWithValue("$e", e.Json);
                insert.Parameters.AddWithValue("$f", (object?)e.Note ?? DBNull.Value);
                insert.ExecuteNonQuery();
            }

            using var drop = connection.CreateCommand();
            drop.Transaction = tx;
            drop.CommandText = "DROP TABLE decision_log_packed; PRAGMA user_version = 12;";
            drop.ExecuteNonQuery();
            tx.Commit();
        }

        var loaded = Restore(SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Decisions.Log.Entries, loaded.Decisions.Log.Entries);

        // Saved again, it is lifted to blocks and still the same.
        SaveGameStore.Save(path, StateCodec.Capture(loaded));
        Assert.Equal(SaveGameStore.SchemaVersion, SaveGameStore.VersionOf(path));
        Assert.Equal(host.Decisions.Log.Entries, Restore(SaveGameStore.Load(path)).Decisions.Log.Entries);
    }

    /// <summary>The start island with the mock decider after two game days: a log of several blocks.</summary>
    private static SimulationHost Day()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, MockDecisionPort.FromContent(ContentDirectory), "de", "start_island");
        host.World.Run(2 * host.World.Calendar.TicksPerDay);
        return host;
    }

    private static SimulationHost Restore(SaveState state)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, MockDecisionPort.FromContent(ContentDirectory), "de"), state);
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        return connection;
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
