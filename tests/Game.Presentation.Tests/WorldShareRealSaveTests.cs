using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;
using Microsoft.Data.Sqlite;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A1427 (B10 R7, GWTL #53216/#53270): a shared world with a real save game - it travels from one world list to another and
/// opens there as the same world; a save from a newer build and a seed that is not the save's are refused before import;
/// the file carries no folder paths and no AI token.
/// </summary>
public sealed partial class WorldShareRealSaveTests : IDisposable
{
    private const ulong Seed = 11;
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");
    private static readonly WorldSharing Settings = ContractSerializer.Deserialize<WorldSharing>(File.ReadAllText(Path.Combine(Content, "player", "sharing.json")));
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    private static readonly WorldShareOptions Options = new(
        new HashSet<string>(["small", "medium"], StringComparer.Ordinal),
        new HashSet<string>(["temperate"], StringComparer.Ordinal),
        new HashSet<int>([25, 50]),
        SaveGameStore.Inspect,
        SaveGameStore.SchemaVersion);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-share-real-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void AWorldFromAnotherWorldListOpensThereAsTheSameWorld()
    {
        var (mine, world, host) = SavedWorld("Insel von A", Seed);
        var file = WorldShare.Export(mine, world, "<html>Chronik</html>", Path.Combine(_directory, "shared"), Settings, Now);

        var theirs = new WorldLibrary(Path.Combine(_directory, "b", "worlds"));
        var arrived = WorldShare.Import(theirs, file, Settings, Options, Now);
        Assert.Equal((world.Name, world.Seed), (arrived.Name, arrived.Seed));

        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(theirs.SavePath(arrived.Id)));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.World.Tick, loaded.World.Tick);
    }

    [Fact]
    public void ASaveFromANewerBuildOrWithAnotherSeedIsRefusedBeforeItBecomesAWorld()
    {
        var (mine, world, _) = SavedWorld("Insel", Seed);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = mine.SavePath(world.Id), Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA user_version = {SaveGameStore.SchemaVersion + 1};";
            command.ExecuteNonQuery();
        }

        var newer = WorldShare.Export(mine, world, "<html></html>", Path.Combine(_directory, "shared"), Settings, Now);
        var theirs = new WorldLibrary(Path.Combine(_directory, "b", "worlds"));
        Assert.Equal("msg.share.reason.newer", Assert.Throws<WorldShareRefusedException>(() => WorldShare.Import(theirs, newer, Settings, Options, Now)).ReasonKey);

        // The manifest names another seed than the one the save keeps (the island itself may grow; the seed may not differ).
        var (other, otherWorld, _) = SavedWorld("Andere", Seed, librarySeed: Seed + 1, folder: "c");
        var lying = WorldShare.Export(other, otherWorld, "<html></html>", Path.Combine(_directory, "shared-c"), Settings, Now);
        Assert.Equal("msg.share.reason.seed", Assert.Throws<WorldShareRefusedException>(() => WorldShare.Import(theirs, lying, Settings, Options, Now)).ReasonKey);
        Assert.Empty(theirs.List()); // nothing half-imported
    }

    [Fact]
    public void TheSharedFileCarriesNoFolderPathsAndNoAiToken()
    {
        const string Token = "gw-token-7f3c2a9e5b1d4c8a";
        var before = Environment.GetEnvironmentVariable("GW_AI_TOKEN");
        Environment.SetEnvironmentVariable("GW_AI_TOKEN", Token);
        try
        {
            var (mine, world, _) = SavedWorld("Insel", Seed, ticks: 1500);
            var file = WorldShare.Export(mine, world, "<html>Chronik</html>", Path.Combine(_directory, "shared"), Settings, Now);
            using var zip = ZipFile.OpenRead(file);
            var forbidden = new List<string> { Token, _directory, Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), Content, TestPaths.Root };
            if (Environment.UserName is { Length: >= 4 } user)
            {
                forbidden.Add(user);
            }

            foreach (var entry in zip.Entries)
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var text = Encoding.Latin1.GetString(buffer.ToArray());
                Assert.All(forbidden, f => Assert.DoesNotContain(f, text, StringComparison.OrdinalIgnoreCase));
                Assert.False(DrivePath().IsMatch(text), $"{entry.FullName} holds a drive path: {DrivePath().Match(text).Value}");
                Assert.DoesNotContain("/Users/", text, StringComparison.Ordinal);
                Assert.DoesNotContain("/home/", text, StringComparison.Ordinal);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GW_AI_TOKEN", before);
        }
    }

    // A world of the placeholder start, run a while with the mock decider and saved where the world list keeps it.
    private (WorldLibrary Library, WorldMeta World, SimulationHost Host) SavedWorld(string name, ulong seed, ulong? librarySeed = null, string folder = "a", int ticks = 200)
    {
        var library = new WorldLibrary(Path.Combine(_directory, folder, "worlds"));
        var world = library.Create(new NewWorldChoice(name, librarySeed ?? seed, "small", "temperate", 50), Now) with { Day = 1 };
        library.Write(world);
        var host = SimulationHost.CreatePlaceholderWorld(Content, seed, MockDecisionPort.FromContent(Content), "de");
        for (var i = 0; i < ticks; i++)
        {
            host.World.Step();
        }

        SaveGameStore.Save(library.SavePath(world.Id), StateCodec.Capture(host));
        return (library, world, host);
    }

    [GeneratedRegex(@"[A-Za-z]:\\[A-Za-z0-9_]", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePath();
}
