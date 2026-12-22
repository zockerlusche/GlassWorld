using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Game;

/// <summary>A1394 part 5 (A3158, B2466 12+): photo mode - a birth in a shelter (the camera outside), the light of the birth (check runs only).</summary>
public partial class Main
{
    /// <summary>
    /// Two newcomers stand before the shelter nearest to the first inhabitant (a rock niche if one is drawn), expecting a child
    /// due now and both retreated there - the same entry the core writes (A3158). A picture of the two before the opening (A19), one of the shelter with both inside; then the world
    /// runs to the data's birth hour and the core lets the child be born; a picture while the light of the birth is dark and
    /// one after it came back (both out again, the cradle there).
    /// </summary>
    private async Task<int> BirthMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        if (host.Family is not { } family || host.Inhabitants.ShelterProperty is not { } shelter
            || host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault() is not { } first)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_family_or_shelter");
            return 0;
        }

        var shelters = host.Objects.All.Where(o => host.Objects.Catalog.HasProperty(o.TypeId, shelter)).ToList();
        var place = shelters.Where(o => _world!.OpeningOf(o.Id) is not null).OrderBy(o => Apart(o.Position, first.Position)).ThenBy(o => o.Id, StringComparer.Ordinal).FirstOrDefault()
            ?? shelters.OrderBy(o => Apart(o.Position, first.Position)).ThenBy(o => o.Id, StringComparer.Ordinal).FirstOrDefault();
        if (place is null)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_shelter");
            return 0;
        }

        var (ox, oz) = _world!.OpeningOf(place.Id) ?? (0, 1);
        var front = new Position(place.Position.X + (ox * 1.4), place.Position.Z + (oz * 1.4));
        var a = host.Inhabitants.AddNewcomer(host.World, "inh-009903", "female", first.Group, front);
        var b = host.Inhabitants.AddNewcomer(host.World, "inh-009904", "male", first.Group, new Position(front.X + (oz * 0.5), front.Z - (ox * 0.5)));
        var yaw = (Math.Atan2(ox, oz) * 180 / Math.PI) + (moment.YawDeg ?? 20);
        _world.Speed = 1;
        // L11214: aimed at the opening (not into the rock), and time for the camera to settle before the first picture.
        var (lookX, lookZ) = (place.Position.X + (ox * 0.8), place.Position.Z + (oz * 0.8));
        _world.LookFrom(lookX, lookZ, yaw, moment.DistanceM, moment.PitchDeg ?? 30);
        await WaitRealAsync((moment.WaitS ?? 3) + 3);
        _world.LookFrom(lookX, lookZ, yaw, moment.DistanceM, moment.PitchDeg ?? 30);
        await WaitRealAsync(1);
        string Look() => System.FormattableString.Invariant($"shelter={place.Id} type={place.TypeId} niche={_world.OpeningOf(place.Id) is not null} night={_world.BirthLook.Night:0.00} shelters={_world.BirthLook.Shelters} inside={_world.BirthLook.Inside} expecting={family.Expecting.Count} births={family.Births.Count} symbols={_symbols?.ShownForShots() ?? "-"}");

        // A19 (GWTL #53633/#53660): first the two before the opening, so it is seen who goes in; then they have retreated.
        var taken = await MomentPictureAsync(moment, "before", Look(), 1, a.Id);
        var state = family.Capture();
        family.Restore(state with { Expecting = [.. state.Expecting ?? [], new SavedExpecting(a.Id, b.Id, host.World.Tick, host.World.Tick, [a.Id, b.Id])] });
        await WaitRealAsync(3);
        taken += await MomentPictureAsync(moment, "inside", Look(), 2);

        // The core lets the child be born at the data's birth hour; the world runs there fast.
        var births = family.Births.Count;
        while (family.Births.Count == births && !late())
        {
            _world.Speed = fast;
            await Frames(1);
        }

        _world.Speed = 1;
        if (family.Births.Count == births)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_birth {Look()}");
            return taken;
        }

        var child = family.Births[^1].Child;
        // GWTL #54759 (3): the two may have left the shelter before the birth hour, and the core lays the child beside a parent -
        // the camera goes where the child lies (L11765: aimed at the niche, the baby was 24 m away).
        Position ChildAt() => host.Inhabitants.TryGet(child, out var c) ? c.Position : place.Position;
        void AimAtChild()
        {
            var view = ClearYaw(host, ChildAt(), yaw, moment.DistanceM, moment.PitchDeg ?? 30) ?? yaw;
            _world.LookFrom(ChildAt().X, ChildAt().Z, view, moment.DistanceM, moment.PitchDeg ?? 30);
        }

        AimAtChild();
        await WaitRealAsync(3);
        taken += await MomentPictureAsync(moment, "birth_night", System.FormattableString.Invariant($"child={child} child_from_shelter_m={Apart(ChildAt(), place.Position):0.0} {Look()}"), 3, child);
        await WaitRealAsync(6);
        AimAtChild();
        await WaitRealAsync(1);
        taken += await MomentPictureAsync(moment, "after", $"child={child} {Look()} child_at={_world.FigureAt(child)}", 4, child);
        return taken;
    }
}
