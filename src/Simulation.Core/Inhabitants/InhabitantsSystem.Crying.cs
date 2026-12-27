using GlassWorld.Simulation.Random;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// A3324 (GWTL #57855): in three of four hours in which a small child was thirsty by night somebody lay near it and slept (D4919).
/// Whoever hears it cry may wake now - by nearness, trust and its own tiredness, with some chance. No more than that: whether it
/// looks after the child or goes back to sleep is its own choice, at bedtime too (L13126: 307 of 705 woken were laid down unasked).
/// </summary>
public sealed partial class InhabitantsSystem
{
    /// <summary>Detail of the action_cancelled event when a sleeper wakes because it hears somebody cry (A3324).</summary>
    public const string WokenByCrying = "woken_by_crying";

    /// <summary>A3324: need in the sleep of the small ones (aging data: crying); null = as without it.</summary>
    public CryingRules? Crying { get; set; }

    // A3324 (GWTL #58645): who was woken by crying in this tick. It weighs what to do now, once, although bedtime would lie it down
    // again unasked (B2680: the common bedtime stays for everybody else and for its next choice). Read in the same tick, never saved.
    private readonly HashSet<string> _wokenNow = new(StringComparer.Ordinal);

    private void WakeByCrying(World world)
    {
        _wokenNow.Clear();
        if (Crying is not { WakesSleepers: true } rules || Signs is not { } signs
            || world.Tick % Math.Max(1, (long)Math.Round(rules.EveryMinutes * _ticksPerHour / 60.0)) != 0)
        {
            return;
        }

        foreach (var crying in _ordered)
        {
            if (signs.Heard(crying, IsAsleep(crying)) is not { } heard)
            {
                continue;
            }

            foreach (var sleeper in _ordered)
            {
                var far = Distance(sleeper.Position, crying.Position);
                if (ReferenceEquals(sleeper, crying) || far > heard.RangeM || !IsAsleep(sleeper))
                {
                    continue;
                }

                // A stream of its own for every draw, a pure function of who, whom and when: switched off no hash changes.
                var chance = rules.Chance(far, sleeper.Relationships.Get(crying.Id, _brain.Familiarity?.Start ?? default).Trust, sleeper.Needs.GetValueOrDefault(SleepNeed, 1.0));
                if (chance > 0 && RandomStreams.Create(world.Seed, $"crying/{crying.Id}/{sleeper.Id}/{world.Tick}").NextDouble() < chance)
                {
                    Report(new WorldEvent(ActionCancelled, world.Tick, sleeper.Id, sleeper.Activity!.Action, null) { Detail = WokenByCrying });
                    sleeper.Activity = null;
                    NoteWoken(world, sleeper);
                    _wokenNow.Add(sleeper.Id);
                }
            }
        }
    }

    // The need the sleep of the data fills (togetherness.wake_rested); without it nobody counts as tired.
    private string SleepNeed => _model.Togetherness?.WakeRested?.Need ?? string.Empty;
}
