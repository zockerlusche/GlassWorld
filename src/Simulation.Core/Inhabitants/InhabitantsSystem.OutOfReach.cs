using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// A3318 (GWTL #57772): what an inhabitant could not get at - it hangs too high, or no way leads there - it remembers for that one
/// thing (data: repetition.out_of_reach). In winter grown-ups went back to the same high apples and eggs for days while other food
/// lay about. Its own experience and what it sees, a weight and no ban: with nothing else to do it may try again.
/// </summary>
public sealed partial class InhabitantsSystem
{
    // From the first vain try on; a later one on the same thing replaces it.
    private void RememberUnreached(World world, Inhabitant inhabitant, WorldObject thing, int? aboveCm, Position? from)
    {
        if (_brain.Weights.Repetition?.OutOfReach is not { Enabled: true } memory)
        {
            return;
        }

        inhabitant.Unreached.RemoveAll(u => u.TargetId == thing.Id);
        inhabitant.Unreached.Add(new UnreachedThing(thing.Id, world.Tick + Math.Max(1, (long)Math.Round(memory.ForgetHours * _ticksPerHour)), thing.Position, aboveCm, from));
    }

    // It stands before the thing and its hands get there: whatever kept it from that thing no longer does.
    private void GotAt(Inhabitant inhabitant, string action, WorldObject? target)
    {
        if (target is not null && inhabitant.Unreached.Count > 0)
        {
            inhabitant.Unreached.RemoveAll(u => u.TargetId == target.Id && (u.AboveCm is null || NeedsReach(action)));
        }
    }

    // Forgotten after its time, and as soon as it sees that the thing hangs or lies otherwise than when it could not get at it.
    private void SeeUnreached(World world, Inhabitant inhabitant, List<WorldObject> perceived)
    {
        if (inhabitant.Unreached.Count == 0)
        {
            return;
        }

        inhabitant.Unreached.RemoveAll(u => u.Until <= world.Tick);
        var sight = Sight.MetresAt(_brain.Weights.PerceptionRadiusM, inhabitant.Position);
        for (var i = 0; i < perceived.Count && inhabitant.Unreached.Count > 0; i++)
        {
            // What it aims at is also what it only remembers in bad sight (AddInAim): that it does not see.
            var seen = perceived[i];
            if (DistanceSquared(inhabitant.Position, seen.Position) > sight * sight)
            {
                continue;
            }

            inhabitant.Unreached.RemoveAll(u => u.TargetId == seen.Id
                && (u.At != seen.Position || (u.AboveCm is { } above && above != (AboveCm?.Invoke(seen.Id) ?? 0))));
        }
    }

    private void WeighUnreached(Inhabitant inhabitant, List<Candidate> options)
    {
        if (inhabitant.Unreached.Count == 0 || _scoring.UnreachedWeight is not { } weigh)
        {
            return;
        }

        for (var i = 0; i < options.Count; i++)
        {
            if (options[i].TargetId is { } targetId && weigh(inhabitant, options[i].Action, targetId) is var factor and < 1)
            {
                options[i] = options[i] with { Score = options[i].Score * factor };
            }
        }
    }

    // How much an action on a thing still weighs for the inhabitant: 1 unless it remembers that it could not get at it that way and
    // nothing it knows of itself has changed since - it reaches no higher now (with a thing in the hand: as far as it knows, A3321), and stands about where it found no way.
    internal double UnreachedWeight(Inhabitant inhabitant, string action, string targetId)
    {
        if (inhabitant.Unreached.Find(u => u.TargetId == targetId) is not { } vain || _brain.Weights.Repetition?.OutOfReach is not { } memory)
        {
            return 1;
        }

        var still = vain.AboveCm is { } above
            ? NeedsReach(action) && above > HandReachCm(inhabitant) + (_objects.TryGet(targetId, out var thing) ? UpCm?.Invoke(inhabitant, thing) ?? 0 : 0) + KnownHeldReachCm(inhabitant)
            : vain.From is { } from && Distance(from, inhabitant.Position) <= memory.ElsewhereM;
        return still ? memory.Weight : 1;
    }

    private bool NeedsReach(string action) => _model.Reach?.Actions.Contains(action, StringComparer.Ordinal) == true;
}
