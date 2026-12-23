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

    /// <summary>A3239: the height the mourning picture aims at - between the face and the tear above it.</summary>
    private const double MournAimM = 2.0;

    /// <summary>A3239: what the mourning picture holds around its aim - up to the risen tear above, the ground below.</summary>
    private const double MournHalfHighM = 2.4;

    /// <summary>A3239: how far aside of the mourner's face the camera stands when it follows it (degrees).</summary>
    private const double MournAsideDeg = 25;

    /// <summary>A3239 (GWTL #55085 (6)): the directions tried around the first one for a free view of the face (degrees).</summary>
    private static readonly double[] MournAround = [0, -30, 30, -60, 60];

    /// <summary>A3239 (GWTL #55085 (6)): the least share of the picture between the tear or face and its edge.</summary>
    private const double MournFrameMargin = 0.04;

    /// <summary>A3239 (L11974, GWTL #55314): no tree or bush this near the mourning grave (metres), so the camera finds a free side.</summary>
    private const double MournOpenM = 8;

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
        // L11462/L11904 (GWTL #55085 (5)): the body the dying moment left and the grave moment's grave lay on the same calm
        // place (two mounds in one, the body beside them) - the grave goes where no body and no grave lies within 10 m.
        // L11974 (GWTL #55314): a conifer 2.9 m from the grave stood in front from every side - the mourning grave lies in the open.
        var (x, z, level) = CalmPlace(host, near.Position.X, near.Position.Z, BodiesAndGraves(host), MournOpenM);
        var grave = host.Objects.Spawn(graveType, new Position(x, z));
        GD.Print($"MOMENT_GRAVE_PLACE {moment.Id} grave={grave.Id} dead={dead.Id} {GraveNeighbours(host, grave)}");
        var mourner = host.Inhabitants.AddNewcomer(host.World, "inh-009921", "female", near.Group, new Position(x + 1.2, z + 0.5));
        var strength = grief.ByRelation.Count > 0 ? grief.ByRelation.Values.Max() : 0.9;
        // L11937 (GWTL #55089): the dead's body the dying moment left stayed in the core beside its new grave (obj-001487 of
        // inh-000001, 64 m off) - as the core's burial does, the grave takes the body's place: the body goes, its entry becomes the grave's.
        var bodies = (saved.Remains ?? []).Where(r => r.Who == dead.Id && host.Objects.TryGet(r.Thing, out var t) && t.TypeId == host.Content.Death?.BodyType).ToList();
        foreach (var gone in bodies)
        {
            host.Objects.Remove(gone.Thing);
        }

        GD.Print($"MOMENT_BODY_BURIED {moment.Id} dead={dead.Id} bodies_taken={string.Join(';', bodies.Select(r => r.Thing))}");
        lifeEnd.Restore(saved with
        {
            Remains = [.. (saved.Remains ?? []).Except(bodies), new SavedRemains(grave.Id, dead.Id, dead.Name, null, Covered: true, Stones: 3)],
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
        string? blockedBy = null;
        // L11470: aimed at the grave, the mourner stood at the picture's edge or out of it - grave and mourner together.
        async Task FrameBothAsync(bool settle = true)
        {
            var apart = Math.Sqrt(Math.Pow(mourner.Position.X - grave.Position.X, 2) + Math.Pow(mourner.Position.Z - grave.Position.Z, 2));
            // L11629: the mourner had walked 16 m away - framed with the grave, the tear was a dot. For the tear's picture the
            // camera then stays near the mourner (the log says how far the grave is: apart=).
            // GWTL #55055 (3): walked away, the camera follows the mourner (the grave is in the first picture, its own check).
            var alone = apart > MournerNearM;
            var (cx, cz) = alone ? (mourner.Position.X, mourner.Position.Z) : ((mourner.Position.X + grave.Position.X) / 2, (mourner.Position.Z + grave.Position.Z) / 2);
            // A3239 (GWTL #54940 (2)): from the side and lower (the data's pitch), not from above and behind - across the line
            // from the mourner to the grave, on the side nearer the data's yaw, so face, grave and tear are in the picture.
            var (up, across) = _world.HalfViewDeg();
            var pitch = moment.PitchDeg ?? 18;
            var halfWide = alone ? 1.5 : (apart / 2) + 2.5;
            var flat = Math.Max(moment.DistanceM, Math.Max(halfWide / Math.Tan(across * Math.PI / 180), MournHalfHighM / Math.Tan(up * Math.PI / 180)));
            var yaw = moment.YawDeg ?? 0;
            if (alone && _world.FacingForShots(mourner.Id) is { } facing)
            {
                // L11904 (GWTL #55084 (2)): walked away, its back was to the camera behind a tree - in front of its face, a little aside.
                yaw = facing + MournAsideDeg;
            }
            else if (apart > 0.3)
            {
                var (px, pz) = ((grave.Position.Z - mourner.Position.Z) / apart, -(grave.Position.X - mourner.Position.X) / apart);
                var side = Math.Atan2(px, pz) * 180 / Math.PI;
                yaw = Math.Abs(Math.IEEERemainder(side - yaw, 360)) <= 90 ? side : side + 180;
            }

            // GWTL #55085 (6): no crown in front of the face (also not a see-through one) - the first free of a few directions
            // around it; none free = the scene is missed.
            // L11944: checked from the picture's middle out to where the camera stands (a crown 11 m off, beyond the 9 m looked at,
            // hid the first picture).
            blockedBy = null;
            var view = (alone ? MournAround : MournAround.Concat(MournAround.Select(d => d + 180))).Select(d => yaw + d)
                .Select(y => (Yaw: y, Blocker: Blocker(host, new Position(cx, cz), y, flat / Math.Cos(pitch * Math.PI / 180), pitch))).ToList();
            if (view.FirstOrDefault(v => v.Blocker is null) is { Blocker: null } free && view.Any(v => v.Blocker is null))
            {
                yaw = free.Yaw;
            }
            else
            {
                blockedBy = string.Join(';', view.Select(v => System.FormattableString.Invariant($"{v.Yaw % 360:0}:{v.Blocker}")));
            }

            // L11894: the camera aims at the ground, its opening is 25 degrees - from low down the tear lay above the picture and,
            // in the square headless picture, the far mourner beside it. It aims at the head's height (its target lies behind
            // on the ground, on the line through the head) and stands back as far as the picture's width and height need.
            var back = MournAimM / Math.Tan(pitch * Math.PI / 180);
            var (bx, bz) = (-Math.Sin(yaw * Math.PI / 180), -Math.Cos(yaw * Math.PI / 180));
            _world.LookFrom(cx + (bx * back), cz + (bz * back), yaw, (flat + back) / Math.Cos(pitch * Math.PI / 180), pitch);
            if (settle)
            {
                await WaitRealAsync(0.5);
            }
        }

        await FrameBothAsync();
        // A3239 (GWTL #54985 (3)): the first picture holds the grave too - else the scene is missed, the run red.
        // GWTL #55313 (3): without a free view no first picture - a log line, not red (the second picture shows what is needed).
        var taken = 0;
        if (blockedBy is not null)
        {
            GD.Print($"MOMENT_SKIPPED {moment.Id} picture=arrives reason=no_free_view blocked={blockedBy} {Look()}");
        }
        else if (!_world.GroundOnScreen(grave.Position.X, grave.Position.Z))
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=grave_not_in_picture {Look()}");
        }
        else
        {
            taken += await MomentPictureAsync(moment, "arrives", Look(), 1, mourner.Id);
        }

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
        // L11872 (GWTL #54940 (1a)): the symbol list marks one outside the picture with "(out)" - only the tear in the picture
        // counts (it read green with the tear off screen).
        // GWTL #55085 (6): and the tear and the face a few percent inside the picture's edge.
        bool TearShows() => (_symbols?.ShownForShots() ?? string.Empty).Split(',').Any(t => t == $"{MourningTear}@{mourner.Id}")
            && _symbols?.PositionForShots(MourningTear, mourner.Id) is { } tearAt && _world.InsideFrame(tearAt, MournFrameMargin)
            && _world.HeadForShots(mourner.Id) is { } headAt && _world.InsideFrame(headAt, MournFrameMargin);
        while (mourner.Moods.GetValueOrDefault(grief.Mood) < (lifeEnd.GriefOf(mourner.Id, dead.Id) * grief.SadnessFloor) - 0.01 && !late())
        {
            var beatNear = perHour - (host.World.Tick % perHour) <= perHour / 20;
            _world.Speed = beatNear ? 1 : fast;
            if (beatNear)
            {
                await FrameBothAsync(settle: false);
            }

            await Frames(1);
        }

        _world.Speed = 1;
        var risen = Time.GetTicksMsec();
        while (!TearShows() && Time.GetTicksMsec() - risen < 5000)
        {
            await FrameBothAsync(settle: false);
            await Frames(1);
        }

        await FrameBothAsync();
        if (blockedBy is not null)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_free_view blocked={blockedBy} {Look()}");
        }
        else if (!TearShows())
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=tear_not_in_picture {Look()}");
        }

        taken += await MomentPictureAsync(moment, "mourns", $"{Look()} tear_shows={TearShows()}", 2, mourner.Id);
        // GWTL #55206 (4): the later picture is struck - the mourner may walk away, the two pictures say what they should.
        _world.CoverForShots(true);
        return taken;
    }
}
