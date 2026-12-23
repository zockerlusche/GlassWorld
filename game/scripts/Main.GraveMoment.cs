using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Game;

/// <summary>A1394 part 6a (B9 R28, A3160): photo mode - the stones set at a grave (check runs only).</summary>
public partial class Main
{
    /// <summary>
    /// A grave is laid on a calm, level place near the inhabitant on the lowest ground and the core's death data are given its remains;
    /// then the core's stone count grows - one, four, nine - and a picture is taken of each: the stones around the mound.
    /// </summary>
    private async Task<int> GraveMomentAsync(SimulationHost host, MomentShot moment)
    {
        host = _world!.Host ?? host; // L11254: an earlier moment (dying) may have started the world anew
        if (host.LifeEnd is not { } lifeEnd || host.Content.Death?.GraveType is not { } graveType)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_life_end_or_grave");
            return 0;
        }

        // L11256: near the one on the lowest ground - the levellest place near another lay on a snowy height.
        var near = host.Inhabitants.All.OrderBy(i => _world!.GroundHeight(i.Position.X, i.Position.Z)).ThenBy(i => i.Id, StringComparer.Ordinal).First();
        // L11904 (GWTL #55085 (5)): it lay 2.4 m from the body the dying moment left - away from bodies and graves now.
        var (x, z, level) = CalmPlace(host, near.Position.X, near.Position.Z, BodiesAndGraves(host));
        var grave = host.Objects.Spawn(graveType, new Simulation.Objects.Position(x, z));
        Godot.GD.Print($"MOMENT_GRAVE_PLACE {moment.Id} grave={grave.Id} {GraveNeighbours(host, grave)}");
        _world!.Speed = 1;
        _world.CoverForShots(false); // L11253: the calm place may lie under the cloud cover over unexplored land
        _world.ShowCoverForShots(1000); // L11255: unexplored land drew neither ground nor things - all of it as seen
        _world.LookFrom(x, z, moment.YawDeg ?? 0, moment.DistanceM, moment.PitchDeg ?? 40);
        var taken = 0;
        var shot = 0;
        foreach (var stones in new[] { 1, 4, 9 })
        {
            var saved = lifeEnd.Capture();
            var others = (saved.Remains ?? []).Where(r => r.Thing != grave.Id);
            lifeEnd.Restore(saved with { Remains = [.. others, new SavedRemains(grave.Id, "inh-009905", null, null, Covered: true, Stones: stones)] });
            await WaitRealAsync(shot == 0 ? moment.WaitS ?? 3 : 2);
            shot++;
            var look = System.FormattableString.Invariant($"grave={grave.Id} at=({x:0.0},{z:0.0}) level={level?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "none"} stones={stones} shown={_world.GraveStonesShown(grave.Id)}");
            taken += await MomentPictureAsync(moment, $"stones_{stones}", look, shot);
        }

        _world.CoverForShots(true);
        return taken;
    }
}
