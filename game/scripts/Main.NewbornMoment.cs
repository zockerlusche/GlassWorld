using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 part 5, A3213 (F5829 = A, GWTL #54248): photo mode - a birth on open ground, no cradle (check runs only).</summary>
public partial class Main
{
    /// <summary>How far from any shelter (metres) the place of the newborn moment lies, so the two do not retreat into one.</summary>
    private const double NewbornNoShelterM = 40;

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
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_family_map_or_biome");
            return 0;
        }

        string? BiomeOf(Position p) => map.GridAt(p) is { } cell ? cell.Grid.BiomeAt(cell.X, cell.Z) : null;
        var shelters = host.Inhabitants.ShelterProperty is { } shelter ? host.Objects.All.Where(o => host.Objects.Catalog.HasProperty(o.TypeId, shelter)).Select(o => o.Position).ToList() : [];
        Position? place = null;
        for (var r = 4; r <= 400 && place is null; r += 4)
        {
            var steps = 8 * (r / 4);
            for (var k = 0; k < steps && place is null; k++)
            {
                var angle = 2 * Math.PI * k / steps;
                var p = new Position(first.Position.X + (r * Math.Cos(angle)), first.Position.Z + (r * Math.Sin(angle)));
                var beside = new Position(p.X + 0.8, p.Z);
                if (BiomeOf(p) == biome && BiomeOf(beside) == biome && host.Inhabitants.FreeToLie(p, p) && host.Inhabitants.FreeToLie(p, beside)
                    && shelters.All(s => Apart(s, p) > NewbornNoShelterM))
                {
                    place = p;
                }
            }
        }

        if (place is not { } at)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_place biome={biome}");
            return 0;
        }

        var a = host.Inhabitants.AddNewcomer(host.World, "inh-009931", "female", first.Group, at);
        var b = host.Inhabitants.AddNewcomer(host.World, "inh-009932", "male", first.Group, new Position(at.X + 0.6, at.Z + 0.3));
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
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_birth biome={biome}");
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
        var yaw = moment.YawDeg ?? 20;
        _world.LookFrom(ChildAt().X, ChildAt().Z, yaw, moment.DistanceM, moment.PitchDeg ?? 35);
        await WaitRealAsync(moment.WaitS ?? 3);
        var taken = await MomentPictureAsync(moment, "born", Look(), 1);
        _world.LookFrom(ChildAt().X, ChildAt().Z, yaw, 2.2, 50);
        await WaitRealAsync(1.5);
        taken += await MomentPictureAsync(moment, "close_day", Look(), 2);
        if (moment.NightHour is { } night)
        {
            while (host.World.Calendar.At(host.World.Tick).Hour != night && !late())
            {
                _world.Speed = fast;
                await Frames(1);
            }

            _world.Speed = 1;
            _world.LookFrom(ChildAt().X, ChildAt().Z, yaw, 2.2, 50);
            await WaitRealAsync(2);
            taken += await MomentPictureAsync(moment, "close_night", Look(), 3);
        }

        return taken;
    }
}
