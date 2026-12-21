using GlassWorld.Presentation.World;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 part 8 (Spec 34 A13): the smoke run loads a family fixture and runs it (marker FIXTURE_OK).</summary>
public partial class Main
{
    /// <summary>Frames the fixture world runs in the smoke check (Spec 34 A13).</summary>
    private const int FixtureFrames = 600;

    /// <summary>
    /// Smoke run only, last of the screen checks: the fixture (three generations, a grave, a baby, a boat, two settlements -
    /// built by the core, GWTL #53221) is saved, loaded into a second presenter in the tree and run for 600 frames; the marker
    /// line counts what it holds and whether it stayed whole. Until the core's fixture is there the running world stands in
    /// (source=stand_in). The main world's camera is current again afterwards.
    /// </summary>
    private async Task<string> CheckFixtureAsync(string content)
    {
        var folder = ProjectSettings.GlobalizePath("user://smoke");
        System.IO.Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, "fixture.sqlite");
        var (state, source) = FixtureState();
        Simulation.Data.SaveGameStore.Save(path, state);
        var camera = GetViewport().GetCamera3D();
        var presenter = new WorldPresenter { Name = "FixtureCheck", QuietFaults = true, Visible = false };
        var faulted = false;
        try
        {
            AddChild(presenter);
            presenter.Load(content, path, new Simulation.Decisions.MockDecisionPort());
            presenter.Faulted += (_, _) => faulted = true;
            presenter.Speed = 1;
            for (var frame = 0; frame < FixtureFrames; frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            var host = presenter.Host!;
            var births = host.Family?.Births.Select(b => (b.Child, b.A, b.B)) ?? [];
            var graveType = host.Content.Death?.GraveType;
            var baby = host.Content.Aging?.Phases.OrderBy(p => p.FromYears).FirstOrDefault()?.Id;
            var craft = host.Content.Crossing?.CraftProperties.ToList() ?? [];
            var count = new FixtureCount(
                FixtureCensus.Generations(births),
                host.LifeEnd?.Remains.Count(r => host.Objects.TryGet(r.Thing, out var thing) && thing.TypeId == graveType) ?? 0,
                baby is null ? 0 : host.Snapshot().Inhabitants.Count(i => i.LifeStage == baby),
                craft.Count == 0 ? 0 : host.Objects.All.Count(o => craft.All(p => host.Objects.Catalog.HasProperty(o.TypeId, p))),
                host.Settlements?.Capture().Count ?? 0);
            faulted |= presenter.IsFaulted;
            GD.Print(FixtureCensus.Line(source, FixtureFrames, count, faulted));
            return faulted ? "the fixture world faulted" : string.Empty;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
        finally
        {
            RemoveChild(presenter);
            presenter.QueueFree();
            camera?.MakeCurrent();
        }
    }

    /// <summary>
    /// The fixture's state and where it came from. Stand-in until the core's fixture builder is there (GW1, GWTL #53221):
    /// the running world as it is (fewer generations, no grave or boat) - the marker line says source=stand_in.
    /// </summary>
    private (Simulation.State.SaveState State, string Source) FixtureState() =>
        (Simulation.State.StateCodec.Capture(_world!.Host!), "stand_in");
}
