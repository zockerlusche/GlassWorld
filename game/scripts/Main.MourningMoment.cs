using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 A19 (B9 R28, GWTL #53633): photo mode - one mourning at a grave (check runs only).</summary>
public partial class Main
{
    /// <summary>Up to how far from the grave (metres) the tear's picture shows the mourner with the grave; farther, near the mourner.</summary>
    private const double MournerNearM = 8;

    /// <summary>The feeling symbol of the tear (content/look/feeling_symbols.json) the tear's picture waits for.</summary>
    private const string MourningTear = "tear";

    /// <summary>
    /// A grave on a calm, level place near the inhabitant on the lowest ground holds one who died in this world (the core's
    /// dead), with three stones; a grown-up newcomer stands beside it, close to the dead as the data's closest relation is -
    /// its grief not yet begun. The core begins it when the mourner sees the grave (event grief_began) and lets the sadness
    /// rise; nothing is set as a mood here. A picture as it arrives, one when the grief has begun and one a little later.
    /// </summary>
    private async Task<int> MourningMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        host = _world!.Host ?? host; // an earlier moment (dying) may have started the world anew
        if (host.LifeEnd is not { } lifeEnd || host.Content.Death is not { GraveType: { } graveType, Grief: { } grief })
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_life_end_or_grief");
            return 0;
        }

        var saved = lifeEnd.Capture();
        if (saved.Dead.OrderBy(d => d.Id, StringComparer.Ordinal).FirstOrDefault() is not { } dead)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_dead");
            return 0;
        }

        var near = host.Inhabitants.All.OrderBy(i => _world.GroundHeight(i.Position.X, i.Position.Z)).ThenBy(i => i.Id, StringComparer.Ordinal).First();
        var (x, z, level) = CalmPlace(host, near.Position.X, near.Position.Z);
        // L11462: the body the dying moment left lay on the same calm place - the grave goes to another one, away from it.
        var body = (saved.Remains ?? []).Where(r => r.Who == dead.Id && !r.Covered && host.Objects.TryGet(r.Thing, out _))
            .Select(r => { host.Objects.TryGet(r.Thing, out var thing); return (Position?)thing.Position; }).FirstOrDefault();
        if (body is { } lies && Math.Abs(lies.X - x) < 10 && Math.Abs(lies.Z - z) < 10)
        {
            (x, z, level) = CalmPlace(host, x + 20, z);
        }

        var grave = host.Objects.Spawn(graveType, new Position(x, z));
        var mourner = host.Inhabitants.AddNewcomer(host.World, "inh-009921", "female", near.Group, new Position(x + 1.2, z + 0.5));
        var strength = grief.ByRelation.Count > 0 ? grief.ByRelation.Values.Max() : 0.9;
        lifeEnd.Restore(saved with
        {
            Remains = [.. saved.Remains ?? [], new SavedRemains(grave.Id, dead.Id, dead.Name, null, Covered: true, Stones: 3)],
            Grief = [.. saved.Grief ?? [], new SavedGrief(mourner.Id, dead.Id, strength, null)],
        });
        _world.Speed = 1;
        _world.CoverForShots(false);
        _world.ShowCoverForShots(1000);
        _world.LookFrom(x + 0.6, z + 0.25, moment.YawDeg ?? 0, moment.DistanceM, moment.PitchDeg ?? 30);
        await WaitRealAsync(moment.WaitS ?? 3);
        string Look() => System.FormattableString.Invariant(
            $"grave={grave.Id} dead={dead.Id} mourner={mourner.Id} grief={lifeEnd.GriefOf(mourner.Id, dead.Id):0.00} {grief.Mood}={mourner.Moods.GetValueOrDefault(grief.Mood):0.00} at=({mourner.Position.X:0.0},{mourner.Position.Z:0.0}) action={mourner.Activity?.Action ?? "-"} symbols={_symbols?.ShownForShots() ?? "-"} near={Near()} apart={Math.Sqrt(Math.Pow(mourner.Position.X - grave.Position.X, 2) + Math.Pow(mourner.Position.Z - grave.Position.Z, 2)):0.0}");
        // GWTL #54091: who else is at the grave and what they do (in L11480 two lay on it) - the picture run puts only the mourner there.
        bool AtGrave(Inhabitant i) => Math.Abs(i.Position.X - grave.Position.X) < 3 && Math.Abs(i.Position.Z - grave.Position.Z) < 3;
        string Near() => string.Join(',', host.Inhabitants.All
            .Where(i => i.Id != mourner.Id && AtGrave(i))
            .OrderBy(i => i.Id, StringComparer.Ordinal)
            .Select(i => $"{i.Id}:{i.Activity?.Action ?? "-"}:{lifeEnd.GriefOf(i.Id, dead.Id):0.00}"));
        // L11470: aimed at the grave, the mourner stood at the picture's edge or out of it - grave and mourner together.
        async Task FrameBothAsync(bool tear = false, bool settle = true)
        {
            var apart = Math.Sqrt(Math.Pow(mourner.Position.X - grave.Position.X, 2) + Math.Pow(mourner.Position.Z - grave.Position.Z, 2));
            // A little behind the two and from higher up (L11480: aimed at the ground, the mourner's head and its tear were cut).
            var behind = (moment.YawDeg ?? 0) * Math.PI / 180;
            // L11629: the mourner had walked 16 m away - framed with the grave, the tear was a dot. For the tear's picture the
            // camera then stays near the mourner (the log says how far the grave is: apart=).
            var alone = tear && apart > MournerNearM;
            var (cx, cz) = alone ? (mourner.Position.X, mourner.Position.Z) : ((mourner.Position.X + grave.Position.X) / 2, (mourner.Position.Z + grave.Position.Z) / 2);
            _world.LookFrom(cx - (HeartAboveM * Math.Sin(behind)), cz - (HeartAboveM * Math.Cos(behind)), moment.YawDeg ?? 0, alone ? moment.DistanceM + 3 : Math.Max(moment.DistanceM + 3, (apart * 2) + 5), 40);
            if (settle)
            {
                await WaitRealAsync(0.5);
            }
        }

        await FrameBothAsync();
        var taken = await MomentPictureAsync(moment, "arrives", Look(), 1, mourner.Id);

        while (lifeEnd.GriefOf(mourner.Id, dead.Id) <= 0 && !late())
        {
            _world.Speed = fast;
            await Frames(1);
        }

        _world.Speed = 1;
        if (lifeEnd.GriefOf(mourner.Id, dead.Id) <= 0)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_grief {Look()}");
            _world.CoverForShots(true);
            return taken;
        }

        // The core lifts the sadness to the grief's floor once per game hour (L11452: still 0.10 within the first hour); the world
        // runs on until it has - then the tear rises (GWTL #53809: floor 0.7, 0.9 x 0.7 > the tear's 0.6). Both pictures hold the
        // mourner and the grave (GWTL #53809: 01 and 02 were alike, 03 lost the grave).
        // Fast only until shortly before the beat, then normal speed with the picture already aimed: risen at speed x16 the tear
        // had faded before the picture (L11482) - it rises in real time where the picture looks.
        // GWTL #54759 (3): the camera follows the mourner (L11765: aimed once, it had walked 30 m on and the tear was out of the
        // picture) and the picture is taken as soon as its tear shows.
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        bool TearShows() => (_symbols?.ShownForShots() ?? string.Empty).Split(',').Any(t => t.StartsWith($"{MourningTear}@{mourner.Id}", StringComparison.Ordinal));
        while (mourner.Moods.GetValueOrDefault(grief.Mood) < (lifeEnd.GriefOf(mourner.Id, dead.Id) * grief.SadnessFloor) - 0.01 && !late())
        {
            var beatNear = perHour - (host.World.Tick % perHour) <= perHour / 20;
            _world.Speed = beatNear ? 1 : fast;
            if (beatNear)
            {
                await FrameBothAsync(tear: true, settle: false);
            }

            await Frames(1);
        }

        _world.Speed = 1;
        var risen = Time.GetTicksMsec();
        while (!TearShows() && Time.GetTicksMsec() - risen < 5000)
        {
            await FrameBothAsync(tear: true, settle: false);
            await Frames(1);
        }

        await FrameBothAsync(tear: true);
        taken += await MomentPictureAsync(moment, "mourns", $"{Look()} tear_shows={TearShows()}", 2, mourner.Id);
        await WaitRealAsync(4);
        // GWTL #54091/#54111: one who sleeps lies where it is, also on a grave (a finding for the core, its own package) - the later
        // picture waits until nobody sleeps at the grave, so nothing there reads like more dead.
        while (host.Inhabitants.All.Any(i => AtGrave(i) && _world.LiesNow(i.Id)) && !late())
        {
            _world.Speed = fast;
            await Frames(1);
        }

        _world.Speed = 1;
        await FrameBothAsync();
        taken += await MomentPictureAsync(moment, "later", Look(), 3, mourner.Id);
        _world.CoverForShots(true);
        return taken;
    }
}
