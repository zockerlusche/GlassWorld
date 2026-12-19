using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Game.World;
using Godot;

namespace GlassWorld.Game;

/// <summary>A3134 (B6 R18, GWTL #52304): the start of the FPS benchmark in the game scene.</summary>
public partial class Main
{
    /// <summary>
    /// Starts the benchmark's fixed world (seed of its data) on the island with the mock AI, as an unsaved game, hands the
    /// crowd to the presenter as drawn bystanders before the game screen is built, and lets <see cref="GameBenchmark"/>
    /// run the passes. The only place that sets bystanders (condition a of GWTL #52304).
    /// </summary>
    private void StartGameBenchmark()
    {
        var args = OS.GetCmdlineUserArgs();
        var data = GameBenchmark.Read(_contentDirectory);
        var look = ContractSerializer.Deserialize<LookWorld>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "look", "world.json")));
        if (!string.Equals(look.IslandPreset, data.Preset, StringComparison.Ordinal) || _style is null)
        {
            GD.PushError($"BENCH_FAIL the game scene starts preset '{look.IslandPreset}', the benchmark wants '{data.Preset}' (content/look), or the UI style did not load");
            GetTree().Quit(1);
            return;
        }

        // The island and the mock AI for this process only: the measurement must not depend on world.json's look or a model.
        System.Environment.SetEnvironmentVariable(GlassWorld.Presentation.World.WorldLookChoice.EnvironmentVariable, "island");
        System.Environment.SetEnvironmentVariable("GLASSWORLD_AI", "mock");
        if (args.FirstOrDefault(a => a.StartsWith("--quality=", StringComparison.Ordinal)) is { } quality)
        {
            WorldPresenter.QualityChoice = quality["--quality=".Length..];
        }

        GameBenchmark? driver = null;
        StartWorld(
            presenter =>
            {
                presenter.Start(_contentDirectory, (ulong)data.Seed);
                driver = new GameBenchmark { Name = "GameBenchmark", Crowd = GameBenchmark.Bystanders(data, presenter, _contentDirectory) };
                presenter.Bystanders = driver.Now;
            },
            null);
        if (_world is null || _screen is null || driver is null)
        {
            GD.PushError("BENCH_FAIL the world or the game screen did not start");
            GetTree().Quit(1);
            return;
        }

        AddChild(driver);
        driver.Setup(data, _world, _screen, args, WorldPresenter.QualityChoice ?? "default");
    }

}
