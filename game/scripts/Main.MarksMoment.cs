using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 part 6b (B9 R28, A3161): photo mode - carved and painted things (check runs only).</summary>
public partial class Main
{
    /// <summary>How far apart the marked things lie (metres): a close picture holds one of them (check runs only).</summary>
    private const double MarksApartM = 2.0;

    /// <summary>
    /// Things the core's marks can lie on (one per mark the look data name, plus one without) are laid in a row on a calm,
    /// level place near the inhabitant on the lowest ground; the core's marks are given to them; a picture of the row, then
    /// one close to each marked thing.
    /// </summary>
    private async Task<int> MarksMomentAsync(SimulationHost host, MomentShot moment)
    {
        host = _world!.Host ?? host; // an earlier moment (dying) may have started the world anew
        var marked = host.Content.Actions.Actions.SelectMany(a => host.Content.Actions.Rules(a))
            .Where(r => r.Marks is not null && r.RequiresProperty is not null)
            .DistinctBy(r => r.Marks, StringComparer.Ordinal)
            .OrderBy(r => r.Marks, StringComparer.Ordinal)
            .ToList();
        if (host.ThingMarks is not { } marks || marked.Count == 0)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_marks");
            return 0;
        }

        var near = host.Inhabitants.All.OrderBy(i => _world.GroundHeight(i.Position.X, i.Position.Z)).ThenBy(i => i.Id, StringComparer.Ordinal).First();
        // GWTL #53809: the body the dying moment left (drawn as a wrapped roll) lay across the row, and each close picture showed
        // its neighbour - the things lie MarksApartM apart (a close picture holds one), on a calm place with no body or grave of
        // the earlier moments near the row (tried from a few starts; grass and flowers may stay).
        var span = marked.Count * MarksApartM;
        var remains = (host.LifeEnd?.Remains ?? []).Select(r => host.Objects.TryGet(r.Thing, out var o) ? (Position?)o.Position : null).OfType<Position>().ToList();
        bool Clear(double cx, double cz) => !remains.Any(p => p.X > cx - MarksApartM - 4 && p.X < cx + span + 4 && Math.Abs(p.Z - cz) < 5);
        var places = Enumerable.Range(0, 8)
            .Select(n => CalmPlace(host, near.Position.X + (n * 15 * Math.Cos(n)), near.Position.Z + (n * 15 * Math.Sin(n))))
            .ToList();
        var (x, z, level) = places.FirstOrDefault(p => Clear(p.X, p.Z), places[0]);

        var surface = host.Content.Objects.TypeIds.First(t => host.Content.Objects.HasProperty(t, marked[0].RequiresProperty!));
        var plain = host.Objects.Spawn(surface, new Position(x - MarksApartM, z));
        var things = marked.Select((a, n) => (Mark: a.Marks!, Thing: host.Objects.Spawn(surface, new Position(x + (n * MarksApartM), z)))).ToList();
        marks.Restore([.. marks.Capture(), .. things.Select(t => new SavedMark(t.Thing.Id, t.Mark, near.Id, host.World.Tick))]);
        _world.Speed = 1;
        _world.CoverForShots(false);
        _world.ShowCoverForShots(1000);
        _world.LookFrom(x - MarksApartM + (span / 2), z, moment.YawDeg ?? 0, moment.DistanceM, moment.PitchDeg ?? 45);
        await WaitRealAsync(moment.WaitS ?? 3);
        string Look() => System.FormattableString.Invariant(
            $"surface={surface} plain={plain.Id} level={level?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "none"} {string.Join(' ', things.Select(t => $"{t.Mark}={t.Thing.Id}:{_world.MarksShown(t.Thing.Id)}"))}");
        var taken = await MomentPictureAsync(moment, "row", Look(), 1);
        var shot = 1;
        foreach (var (mark, thing) in things)
        {
            // A19 (GWTL #53633/#53809): one thing per picture, close enough that its mark and colour read - the eye stays 1.7 m
            // over the ground (A1499), so 1.8 m at 75 degrees keeps the thing in the middle and fills the picture.
            _world.LookFrom(thing.Position.X, thing.Position.Z, moment.YawDeg ?? 0, 1.8, 75);
            await WaitRealAsync(2);
            taken += await MomentPictureAsync(moment, mark, Look(), ++shot);
        }

        _world.CoverForShots(true);
        return taken;
    }
}
