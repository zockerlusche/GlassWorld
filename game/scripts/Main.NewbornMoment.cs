using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 part 5, A3213 (F5829 = A, GWTL #54248): photo mode - a birth on open ground, no cradle (check runs only).</summary>
public partial class Main
{
    /// <summary>How far from any shelter (metres) the place of the newborn moment should lie, so the two do not retreat into one
    /// in their five minutes before the birth - a rank (GWTL #54759 (1)): a place nearer comes only when there is no other.</summary>
    private const double NewbornNoShelterM = 40;

    /// <summary>L11670: how far round (metres) the place is ranked by its rise and its biome, so the close camera is not inside a
    /// slope (GWTL #54759 (1): a rank, no longer a must).</summary>
    private const double NewbornPlaceRoundM = 5;

    /// <summary>GWTL #54759 (1): how many of the best ranked places are tried for a clear view before the moment is missed.</summary>
    private const int NewbornPlaceCandidates = 40;

    /// <summary>L11670: the game minutes before the birth hour at which the two arrive, so they do not walk off before it.</summary>
    private const int NewbornArriveMinutesBefore = 5;

    /// <summary>GWTL #54340: how near (metres) to the line from the camera to the baby a rooted thing (tree; its crown) and any
    /// other thing that is not carried about (bush, rock) may stand - nearer, and it would stand in front of the baby.</summary>
    private const double NewbornViewRootedM = 3.0;

    /// <inheritdoc cref="NewbornViewRootedM"/>
    private const double NewbornViewOtherM = 1.2;

    /// <summary>
    /// GWTL #54340: the first of eight directions (from the moment's yaw on, in steps of 45 degrees) in which no tree, bush or rock
    /// stands between the camera and <paramref name="at"/>; null if there is none. The camera stands where the camera model puts
    /// it: <c>distance * cos(pitch)</c> from the spot towards the yaw.
    /// </summary>
    private double? ClearYaw(SimulationHost host, Position at, double yawDeg, double distanceM, double pitchDeg)
    {
        var flat = distanceM * Math.Cos(pitchDeg * Math.PI / 180);
        var things = host.Objects.All
            .Where(o => !host.Objects.Catalog.HasProperty(o.TypeId, "portable"))
            .Select(o => (o.Position, Reach: host.Objects.Catalog.HasProperty(o.TypeId, "rooted") ? NewbornViewRootedM : NewbornViewOtherM))
            .Where(t => Apart(t.Position, at) <= flat + NewbornViewRootedM)
            .ToList();
        for (var k = 0; k < 8; k++)
        {
            var yaw = yawDeg + (45 * k);
            var (dx, dz) = (Math.Sin(yaw * Math.PI / 180), Math.Cos(yaw * Math.PI / 180));
            bool InFront((Position Position, double Reach) t)
            {
                var along = Math.Clamp(((t.Position.X - at.X) * dx) + ((t.Position.Z - at.Z) * dz), 0, flat + 0.5);
                return Apart(t.Position, new Position(at.X + (dx * along), at.Z + (dz * along))) < t.Reach;
            }

            if (!things.Any(InFront))
            {
                return yaw;
            }
        }

        return null;
    }

    /// <summary>
    /// Two grown-up newcomers stand on an open place of the moment's biome nearest to the first inhabitant (no shelter near) and
    /// expect a child due now - the entry the core writes. The world runs to the data's birth hour and the core lays the newborn
    /// beside a parent on the ground, nothing made for it (B2741): a picture of both when the light of the birth is back, one of
    /// the baby close; with night_hour the world runs on to that hour and a last picture shows the baby close by night.
    /// </summary>
    private async Task<int> NewbornMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        if (host.Family is not { } family || host.Map is not { } map || moment.Biome is not { } biome
            || host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault() is not { } first)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_family_map_or_biome");
            return 0;
        }

        string? BiomeOf(Position p) => map.GridAt(p) is { } cell ? cell.Grid.BiomeAt(cell.X, cell.Z) : null;
        var shelters = host.Inhabitants.ShelterProperty is { } shelter ? host.Objects.All.Where(o => host.Objects.Catalog.HasProperty(o.TypeId, shelter)).Select(o => o.Position).ToList() : [];
        // GWTL #54759 (1): only the ground where the newborn will lie (the core lays it up to newborn_search_m beside a parent) must
        // be the moment's biome and free to lie on; the rest ranks the places - away from a shelter, the whole round of the
        // biome, flattest, nearest - and of the best the first with a clear view is taken.
        var lieM = host.Content.Family?.Child?.NewbornSearchM ?? 3.0;
        List<Position> Ring(Position p, double radius) =>
            [.. Enumerable.Range(0, 16).Select(j => new Position(p.X + (radius * Math.Cos(Math.PI * j / 8)), p.Z + (radius * Math.Sin(Math.PI * j / 8)))), p];
        int tried = 0, notBiome = 0, notFree = 0;
        var eligible = new List<(Position P, bool NearShelter, int OffBiome, double Rise, int R)>();
        for (var r = 4; r <= 400; r += 4)
        {
            var steps = 8 * (r / 4);
            for (var k = 0; k < steps; k++)
            {
                var angle = 2 * Math.PI * k / steps;
                var p = new Position(first.Position.X + (r * Math.Cos(angle)), first.Position.Z + (r * Math.Sin(angle)));
                tried++;
                if (!Ring(p, lieM).All(q => BiomeOf(q) == biome))
                {
                    notBiome++;
                    continue;
                }

                if (!host.Inhabitants.FreeToLie(p, p) || !host.Inhabitants.FreeToLie(p, new Position(p.X + 0.8, p.Z)))
                {
                    notFree++;
                    continue;
                }

                var round = Ring(p, NewbornPlaceRoundM).Concat(Ring(p, NewbornPlaceRoundM / 2)).ToList();
                var heights = round.Select(q => (double)_world!.GroundHeight(q.X, q.Z)).ToList();
                eligible.Add((p, shelters.Any(sp => Apart(sp, p) <= NewbornNoShelterM), round.Count(q => BiomeOf(q) != biome), heights.Max() - heights.Min(), r));
            }
        }

        var ranked = eligible.OrderBy(e => e.NearShelter).ThenBy(e => e.OffBiome).ThenBy(e => Math.Round(e.Rise / 0.25)).ThenBy(e => e.R).Take(NewbornPlaceCandidates).ToList();
        var pick = ranked.Select(e => (Found: e, Yaw: ClearYaw(host, e.P, moment.YawDeg ?? 20, moment.DistanceM, moment.PitchDeg ?? 35)))
            .FirstOrDefault(c => c.Yaw is not null);
        if (pick.Yaw is null)
        {
            Missed(System.FormattableString.Invariant($"MOMENT_MISSED {moment.Id} reason=no_place biome={biome} tried={tried} not_biome_where_it_lies={notBiome} not_free={notFree} eligible={eligible.Count} ranked_without_clear_view={ranked.Count} from=({first.Position.X:0},{first.Position.Z:0})"));
            return 0;
        }

        var at = pick.Found.P;
        GD.Print(System.FormattableString.Invariant($"MOMENT_PLACE_RANK {moment.Id} tried={tried} not_biome_where_it_lies={notBiome} not_free={notFree} eligible={eligible.Count} near_shelter={pick.Found.NearShelter} off_biome_round={pick.Found.OffBiome} rise_m={pick.Found.Rise:0.00} r={pick.Found.R} yaw={pick.Yaw:0}"));

        // The two arrive shortly before the data's birth hour (the core lets children be born at its first minute), so they are
        // still on the place when it comes; every moment takes ids not yet given (L11670: two newborn moments in one run).
        if (host.Content.Family?.Child is not { } rule)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_child_rule");
            return 0;
        }

        while (!(host.World.Now.Hour == (rule.BirthHour + 23) % 24 && host.World.Now.Minute >= 60 - NewbornArriveMinutesBefore) && !late())
        {
            _world!.Speed = fast;
            await Frames(1);
        }

        _world!.Speed = 1;
        string FreeId(int from) => Enumerable.Range(from, 500).Select(n => $"inh-{n:000000}").First(id => !host.Inhabitants.TryGet(id, out _));
        var a = host.Inhabitants.AddNewcomer(host.World, FreeId(9931), "female", first.Group, at);
        var b = host.Inhabitants.AddNewcomer(host.World, FreeId(9931), "male", first.Group, new Position(at.X + 0.6, at.Z + 0.3));
        GD.Print(System.FormattableString.Invariant($"MOMENT_PLACE {moment.Id} at=({at.X:0.0},{at.Z:0.0}) biome={BiomeOf(at)} parents={a.Id},{b.Id} hour={host.World.Now.Hour}:{host.World.Now.Minute:00}"));
        var state = family.Capture();
        family.Restore(state with { Expecting = [.. state.Expecting ?? [], new SavedExpecting(a.Id, b.Id, host.World.Tick, host.World.Tick, [])] });
        var births = family.Births.Count;
        while (family.Births.Count == births && !late())
        {
            _world!.Speed = fast;
            await Frames(1);
        }

        _world!.Speed = 1;
        if (family.Births.Count == births)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_birth biome={biome}");
            return 0;
        }

        var child = family.Births[^1].Child;
        // The soft night of a birth (A1394 part 5) passes first, so the day pictures are not dark.
        var since = Time.GetTicksMsec();
        while (_world.BirthLook.Night > 0 && Time.GetTicksMsec() - since < 60_000)
        {
            await Frames(1);
        }

        string Look()
        {
            var c = host.Snapshot().Inhabitants.FirstOrDefault(i => i.Id == child);
            if (c is null)
            {
                return $"child={child} gone";
            }

            var near = Math.Min(Apart(c.Position, a.Position), Apart(c.Position, b.Position));
            return System.FormattableString.Invariant($"child={child} biome={BiomeOf(c.Position) ?? "-"} wanted={biome} stage={c.LifeStage} cradle={c.Cradle ?? "none"} carried_by={c.CarriedBy ?? "none"} parent_m={near:0.0} cradles={host.Objects.All.Count(o => o.TypeId == "cradle")} lies={_world.LiesNow(child)} {_world.FigureAt(child)}");
        }

        Position ChildAt() => host.Inhabitants.TryGet(child, out var c) ? c.Position : at;

        // GWTL #54340: born on another ground than the moment wants (the two walked off), the scene is missed, not ok.
        if (BiomeOf(ChildAt()) != biome)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=wrong_biome {Look()}");
            return 0;
        }

        if (ClearYaw(host, ChildAt(), moment.YawDeg ?? 20, moment.DistanceM, moment.PitchDeg ?? 35) is not { } yaw)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_clear_view {Look()}");
            return 0;
        }

        // GWTL #54822 (4): afloat alone is not enough - the ground where the child lies must be above the sea.
        var ground = _world.GroundHeight(ChildAt().X, ChildAt().Z);
        if (ground <= _world.SeaLevelM)
        {
            Missed(System.FormattableString.Invariant($"MOMENT_MISSED {moment.Id} reason=below_sea ground={ground:0.00} sea={_world.SeaLevelM:0.00} {Look()}"));
            return 0;
        }

        GD.Print(System.FormattableString.Invariant($"MOMENT_VIEW {moment.Id} yaw={yaw:0}"));
        _world.LookFrom(ChildAt().X, ChildAt().Z, yaw, moment.DistanceM, moment.PitchDeg ?? 35);
        await WaitRealAsync(moment.WaitS ?? 3);
        var taken = await MomentPictureAsync(moment, "born", Look(), 1, child);
        _world.LookFrom(ChildAt().X, ChildAt().Z, yaw, 3, 60);
        await WaitRealAsync(1.5);
        taken += await MomentPictureAsync(moment, "close_day", Look(), 2, child);
        if (moment.NightHour is { } night)
        {
            // GWTL #54822 (2): if the child is moved before the night picture, who moved it and where.
            var lies = ChildAt();
            while (host.World.Calendar.At(host.World.Tick).Hour != night && !late())
            {
                _world.Speed = fast;
                await Frames(1);
                if (Apart(ChildAt(), lies) > 0.05)
                {
                    var byChild = host.Inhabitants.All.Where(i => i.Id != child && Apart(i.Position, ChildAt()) < 3).Select(i => $"{i.Id}:{i.Activity?.Action ?? "-"}:{i.Activity?.TargetId ?? "-"}");
                    GD.Print(System.FormattableString.Invariant($"MOMENT_CHILD_MOVED {moment.Id} tick={host.World.Tick} from=({lies.X:0.0},{lies.Z:0.0}) to=({ChildAt().X:0.0},{ChildAt().Z:0.0}) child_action={(host.Inhabitants.TryGet(child, out var c) ? c.Activity?.Action : "-") ?? "-"} near={string.Join(';', byChild)}"));
                    lies = ChildAt();
                }
            }

            _world.Speed = 1;
            if (_world.GroundHeight(ChildAt().X, ChildAt().Z) <= _world.SeaLevelM)
            {
                Missed(System.FormattableString.Invariant($"MOMENT_MISSED {moment.Id} reason=below_sea_at_night ground={_world.GroundHeight(ChildAt().X, ChildAt().Z):0.00} sea={_world.SeaLevelM:0.00} {Look()}"));
                return taken;
            }

            _world.LookFrom(ChildAt().X, ChildAt().Z, yaw, 3, 60);
            await WaitRealAsync(2);
            taken += await MomentPictureAsync(moment, "close_night", Look(), 3, child);
        }

        return taken;
    }
}
