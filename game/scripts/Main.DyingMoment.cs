using GlassWorld.Contracts;
using GlassWorld.Simulation;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 part 4 (B9 R28, A3159, B2466): photo mode - falling asleep for the last time, the soft light (check runs only).</summary>
public partial class Main
{
    /// <summary>
    /// One asleep (else the first) is made old and fading in a save game of the running world - its will to live below the
    /// fading threshold, born long ago - and the world is loaded from it; its fading is dated so that the core's own rule ends
    /// its life within about an hour (asleep, A3159). Pictures: the light while it fades, just after the death (still lying, the
    /// light fading out) and after the light is gone (still lying, no bundle while the body is uncovered).
    /// </summary>
    private async Task<int> DyingMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        if (host.LifeEnd is null || host.Content.Death?.Age is not { } age || host.Aging is not { } aging)
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_life_end_or_age");
            return 0;
        }

        var who = host.Inhabitants.All.Where(i => _world!.LiesNow(i.Id)).OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault()
            ?? host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First();
        var below = host.Content.InhabitantModel.WillToLive.FadingBelow;
        var tick = host.World.Tick;
        var state = Simulation.State.StateCodec.Capture(host);
        // GWTL #53160: death of old age comes to the old - grey hair (the oldest stage); a calm place, on level dry ground away
        // from the water, in sight of the camera (yaw 0: from the +z side).
        var looks = host.Content.Appearance;
        var oldest = looks?.AgeStages.OrderBy(s => s.FromAgeDays).Last().Id;
        var (atX, atZ, flat) = CalmPlace(host, who.Position.X, who.Position.Z);
        GD.Print(System.FormattableString.Invariant($"MOMENT_PLACE {moment.Id} who={who.Id} at=({atX:0.0},{atZ:0.0}) level={flat?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}"));
        var inhabitants = state.Inhabitants
            .Select(s => s.Id != who.Id ? s : s with
            {
                WillToLive = below * 0.5,
                BornTick = tick - (long)((age.FromYears + 10) * aging.TicksPerYear),
                Position = new Simulation.Objects.Position(atX, atZ),
                Appearance = looks is not null && oldest is not null
                    ? s.Appearance?.AtStage(looks, oldest, new Simulation.Random.RandomStreams(host.World.Seed).Get($"moment/dying/{s.Id}"), s.Sex)
                    : s.Appearance,
            })
            .ToList();
        var path = System.IO.Path.Combine(_shotsFolder!, "dying_moment.sqlite");
        Simulation.Data.SaveGameStore.Save(path, state with { Inhabitants = inhabitants });
        // L11243: a presenter shows one world - the world is closed and started anew from that save game, as the menu does.
        CloseWorld();
        // A19 (lime night, GWTL #53633): the old world leaves the tree at the end of the frame and puts the scene's light back
        // then - started in the same frame, the new world's night would be lit by the menu's sun and sky. One frame first.
        await Frames(1);
        StartWorld(presenter => presenter.Load(_contentDirectory, path, new Simulation.Decisions.MockDecisionPort()), null);
        _screen!.Visible = false;
        host = _world!.Host!;
        if (host.Objects.All.Any(o => o.TypeId == VoyageCraft))
        {
            RegisterMomentCraft(host);
        }

        await Frames(30);

        // Its fading is dated so that the days the core counts end within the hour (asleep - the age way, A3159).
        var lifeEnd = host.LifeEnd!;
        if (!host.Inhabitants.TryGet(who.Id, out var old))
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=not_loaded who={who.Id}");
            return 0;
        }

        var ticksPerDay = host.World.Calendar.TicksPerDay;
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        var since = tick - (long)(lifeEnd.DaysUntilDeath(old, tick) * ticksPerDay) + ticksPerHour;
        var saved = lifeEnd.Capture();
        lifeEnd.Restore(saved with { FadingSince = new SortedDictionary<string, long>(saved.FadingSince.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal) { [who.Id] = since } });

        _world.Speed = 1;
        _world.CoverForShots(false); // the calm place may lie under the cloud cover over unexplored land (D4608 v2)
        _world.ShowCoverForShots(1000); // L11255: unexplored land drew neither ground nor things - all of it as seen
        _world.LookFrom(old.Position.X, old.Position.Z, moment.YawDeg ?? 0, moment.DistanceM, moment.PitchDeg ?? 35);
        await WaitRealAsync(moment.WaitS ?? 3);
        string Look() => System.FormattableString.Invariant(
            $"who={who.Id} old={lifeEnd.IsOld(old, host.World.Tick)} will={old.WillToLive:0.000} below={below:0.00} lies={_world.LiesNow(who.Id)} dead={lifeEnd.IsDead(who.Id)} light={_world.RestLook(who.Id).Light:0.00} departed={_world.RestLook(who.Id).Departed} eyes={_world.EyesForShots(who.Id)} bodies={lifeEnd.Remains.Count(r => r.Who == who.Id && !r.Covered)}");
        var taken = await MomentPictureAsync(moment, "fading", Look(), 1);

        while (!lifeEnd.IsDead(who.Id) && !late())
        {
            _world.Speed = fast;
            await Frames(1);
        }

        _world.Speed = 1;
        if (!lifeEnd.IsDead(who.Id))
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=no_death {Look()}");
            return taken;
        }

        await WaitRealAsync(1.5);
        taken += await MomentPictureAsync(moment, "died", Look(), 2);
        await WaitRealAsync((_world.RestLightFadeS ?? 8) + 1.5);
        // A3239: one who died lies with closed eyes - open ones are a miss.
        if (_world.RestLook(who.Id).Departed && _world.EyesForShots(who.Id) != "closed")
        {
            Missed($"MOMENT_MISSED {moment.Id} reason=departed_eyes_open {Look()}");
        }

        taken += await MomentPictureAsync(moment, "after", Look(), 3);
        _world.CoverForShots(true);
        return taken;
    }

    /// <summary>A3239 (GWTL #55085 (5)): how far a grave of the picture run lies from any body and any other grave (metres).</summary>
    private const double GraveApartM = 10;

    /// <summary>A3239 (GWTL #55085 (5)): where bodies and graves lie now - a new grave of the picture run keeps away from them.</summary>
    private static List<Simulation.Objects.Position> BodiesAndGraves(SimulationHost host) =>
        [.. host.Objects.All.Where(o => o.TypeId == host.Content.Death?.GraveType || o.TypeId == host.Content.Death?.BodyType).Select(o => o.Position)];

    /// <summary>A3239: the log of a grave's place - the nearest body and other grave, whose and how far.</summary>
    private static string GraveNeighbours(SimulationHost host, Simulation.Objects.WorldObject grave)
    {
        string Nearest(string? type) => host.Objects.All.Where(o => o.TypeId == type && o.Id != grave.Id)
            .Select(o => (o.Id, M: Math.Sqrt(Math.Pow(o.Position.X - grave.Position.X, 2) + Math.Pow(o.Position.Z - grave.Position.Z, 2))))
            .OrderBy(t => t.M).Select(t => System.FormattableString.Invariant($"{t.Id}@{t.M:0.0}m")).FirstOrDefault() ?? "none";
        var whose = host.LifeEnd?.Capture().Remains?.Where(r => host.Objects.TryGet(r.Thing, out var t) && t.TypeId == host.Content.Death?.BodyType)
            .Select(r => $"{r.Thing}:{r.Who}:covered={r.Covered}") ?? [];
        return $"nearest_body={Nearest(host.Content.Death?.BodyType)} nearest_grave={Nearest(host.Content.Death?.GraveType)} bodies={string.Join(';', whose)}";
    }

    /// <summary>
    /// GWTL #53160: a level, dry place near (x, z) for the last sleep - no water within 5 m, the ground within 2 m varying
    /// least (the third value, metres; null: none found, then (x, z)), no tree or bush within 3 m, and the ground towards the
    /// camera (+z, 8 m) below a line rising at 20 degrees. Searched in rings of 3 m out to 120 m; the levellest of the
    /// first ring with one within 0.25 m wins (near the inhabitants, not on a snowy height). A3239 (GWTL #55085 (5)): no spot
    /// within <see cref="GraveApartM"/> of the places to avoid (bodies, graves); no tree or bush nearer than the open metres asked
    /// (3 by default).
    /// </summary>
    private static (double X, double Z, double? Level) CalmPlace(SimulationHost host, double x, double z, IReadOnlyList<Simulation.Objects.Position>? avoid = null, double openM = 3)
    {
        if (host.Map is not { } map)
        {
            return (x, z, null);
        }

        var unitM = host.Content.WorldGen.Presets[map.Island.PresetId].Grid.HeightUnitMm / 1000.0;
        (double Height, bool Wet)? Ground(double atX, double atZ) =>
            map.CellOf(new Simulation.Objects.Position(atX, atZ)) is { } c
                ? (map.Map.Cell(c.X, c.Z).Height * unitM, map.Map.Cell(c.X, c.Z).Water != Simulation.Map.WaterKind.None)
                : null;
        var tall = host.Objects.All
            .Where(o => o.TypeId.Contains("tree", StringComparison.Ordinal) || o.TypeId.Contains("bush", StringComparison.Ordinal))
            .Select(o => o.Position)
            .ToList();
        var rise = Math.Tan(20 * Math.PI / 180);
        (double X, double Z, double Level)? best = null;
        // L11255: the levellest place far off lay on a snowy height - the first ring with a level enough place wins.
        for (var ring = 0.0; ring <= 120 && best is not { Level: <= 0.25 }; ring += 3)
        {
            var steps = ring == 0 ? 1 : (int)Math.Ceiling(2 * Math.PI * ring / 3);
            for (var n = 0; n < steps; n++)
            {
                var (cx, cz) = (x + (ring * Math.Cos(2 * Math.PI * n / steps)), z + (ring * Math.Sin(2 * Math.PI * n / steps)));
                if (Ground(cx, cz) is not { Wet: false } here || tall.Any(o => Math.Abs(o.X - cx) < openM && Math.Abs(o.Z - cz) < openM)
                    || (avoid?.Any(o => Math.Sqrt(Math.Pow(o.X - cx, 2) + Math.Pow(o.Z - cz, 2)) < GraveApartM) ?? false))
                {
                    continue;
                }

                var (low, high, fit) = (here.Height, here.Height, true);
                for (var dx = -5.0; dx <= 5 && fit; dx += 1)
                {
                    for (var dz = -5.0; dz <= 5 && fit; dz += 1)
                    {
                        if (Ground(cx + dx, cz + dz) is not { Wet: false } g)
                        {
                            fit = false;
                        }
                        else if (Math.Abs(dx) <= 2 && Math.Abs(dz) <= 2)
                        {
                            (low, high) = (Math.Min(low, g.Height), Math.Max(high, g.Height));
                        }
                    }
                }

                for (var away = 1.0; away <= 8 && fit; away += 1)
                {
                    fit = Ground(cx, cz + away) is { } g && g.Height <= here.Height + 0.5 + (away * rise);
                }

                if (fit && (best is null || high - low < best.Value.Level))
                {
                    best = (cx, cz, high - low);
                }
            }
        }

        return best is { } found ? (found.X, found.Z, found.Level) : (x, z, null);
    }
}
