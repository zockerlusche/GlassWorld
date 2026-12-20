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
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_life_end_or_age");
            return 0;
        }

        var who = host.Inhabitants.All.Where(i => _world!.LiesNow(i.Id)).OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault()
            ?? host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First();
        var below = host.Content.InhabitantModel.WillToLive.FadingBelow;
        var tick = host.World.Tick;
        var state = Simulation.State.StateCodec.Capture(host);
        var inhabitants = state.Inhabitants
            .Select(s => s.Id == who.Id ? s with { WillToLive = below * 0.5, BornTick = tick - (long)((age.FromYears + 10) * aging.TicksPerYear) } : s)
            .ToList();
        var path = System.IO.Path.Combine(_shotsFolder!, "dying_moment.sqlite");
        Simulation.Data.SaveGameStore.Save(path, state with { Inhabitants = inhabitants });
        // L11243: a presenter shows one world - the world is closed and started anew from that save game, as the menu does.
        CloseWorld();
        StartWorld(presenter => presenter.Load(_contentDirectory, path, new Simulation.Decisions.MockDecisionPort()), null);
        _screen!.Visible = false;
        host = _world!.Host!;
        await Frames(30);

        // Its fading is dated so that the days the core counts end within the hour (asleep - the age way, A3159).
        var lifeEnd = host.LifeEnd!;
        if (!host.Inhabitants.TryGet(who.Id, out var old))
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=not_loaded who={who.Id}");
            return 0;
        }

        var ticksPerDay = host.World.Calendar.TicksPerDay;
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        var since = tick - (long)(lifeEnd.DaysUntilDeath(old, tick) * ticksPerDay) + ticksPerHour;
        var saved = lifeEnd.Capture();
        lifeEnd.Restore(saved with { FadingSince = new SortedDictionary<string, long>(saved.FadingSince.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal) { [who.Id] = since } });

        _world.Speed = 1;
        _world.LookFrom(old.Position.X, old.Position.Z, moment.YawDeg ?? 30, moment.DistanceM, moment.PitchDeg ?? 35);
        await WaitRealAsync(moment.WaitS ?? 3);
        string Look() => System.FormattableString.Invariant(
            $"who={who.Id} old={lifeEnd.IsOld(old, host.World.Tick)} will={old.WillToLive:0.000} below={below:0.00} lies={_world.LiesNow(who.Id)} dead={lifeEnd.IsDead(who.Id)} light={_world.RestLook(who.Id).Light:0.00} departed={_world.RestLook(who.Id).Departed} bodies={lifeEnd.Remains.Count(r => r.Who == who.Id && !r.Covered)}");
        var taken = await MomentPictureAsync(moment, "fading", Look(), 1);

        while (!lifeEnd.IsDead(who.Id) && !late())
        {
            _world.Speed = fast;
            await Frames(1);
        }

        _world.Speed = 1;
        if (!lifeEnd.IsDead(who.Id))
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_death {Look()}");
            return taken;
        }

        await WaitRealAsync(1.5);
        taken += await MomentPictureAsync(moment, "died", Look(), 2);
        await WaitRealAsync((_world.RestLightFadeS ?? 8) + 1.5);
        taken += await MomentPictureAsync(moment, "after", Look(), 3);
        return taken;
    }
}
