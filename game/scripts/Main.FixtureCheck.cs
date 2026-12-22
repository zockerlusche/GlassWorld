using GlassWorld.Presentation.World;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 part 8 (Spec 34 A13): the smoke run loads a family fixture and runs it (marker FIXTURE_OK).</summary>
public partial class Main
{
    /// <summary>Frames the fixture world runs in the smoke check (Spec 34 A13).</summary>
    private const int FixtureFrames = 600;

    /// <summary>The save the core's fixture command wrote (tools/godot-smoke.sh makes it, it is never checked in).</summary>
    private const string FixtureArgument = "--smoke-fixture=";

    private string? _fixturePath;

    /// <summary>
    /// Smoke run only, last of the screen checks: the core's fixture (three generations, a cradle with the baby, a grave with
    /// stones, an invented boat, settlements - <c>Simulation.Headless fixture</c>, A3175, passed as <c>--smoke-fixture=</c>) is
    /// copied, loaded into a second presenter in the tree and run for 600 frames; the marker line counts what it holds and
    /// whether it stayed whole (source=core). Without the argument the check is skipped and says so (FIXTURE_SKIPPED, A3201: the
    /// export's start check and the release build start the game without a fixture); a named file that is missing stays an
    /// error. tools/godot-smoke.sh always names one and asks for FIXTURE_OK. The main world's camera is current again afterwards.
    /// </summary>
    private async Task<string> CheckFixtureAsync(string content)
    {
        if (_fixturePath is null)
        {
            GD.Print($"FIXTURE_SKIPPED no {FixtureArgument}");
            return string.Empty;
        }

        if (!System.IO.File.Exists(_fixturePath))
        {
            return $"no fixture save ({FixtureArgument}{_fixturePath}): tools/godot-smoke.sh makes it with Simulation.Headless fixture";
        }

        // A copy: the presenter saves into the file it loaded, the core's file stays as it was made. The save's side files
        // (checksum, last good state) go along and stale ones from an earlier run go away - a checksum left from another
        // save would call the copy damaged (B2712).
        var folder = ProjectSettings.GlobalizePath("user://smoke");
        System.IO.Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, "fixture.sqlite");
        foreach (var stale in System.IO.Directory.GetFiles(folder, "fixture.sqlite*"))
        {
            System.IO.File.Delete(stale);
        }

        var made = System.IO.Path.GetFileName(_fixturePath);
        foreach (var file in System.IO.Directory.GetFiles(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_fixturePath))!, made + "*"))
        {
            System.IO.File.Copy(file, path + System.IO.Path.GetFileName(file)[made.Length..]);
        }
        const string source = "core";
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
}
