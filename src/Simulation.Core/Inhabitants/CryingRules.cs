using GlassWorld.Contracts;
using GlassWorld.Simulation.Behaviour;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// A3324 (GWTL #57855, D4920): need in the sleep of the small ones (<c>content/life/aging.json</c>: crying). Who wakes for a need
/// earlier than the inhabitant model says, and how likely a sleeper wakes by somebody it hears. The code names no phase and no need.
/// </summary>
public sealed class CryingRules
{
    private readonly ChildWakes _child;
    private readonly WakesSleepers _sleepers;
    private readonly Curve _byDistance;
    private readonly Curve _byTrust;
    private readonly Curve _bySleep;

    /// <summary>Creates the rules from the aging data.</summary>
    public CryingRules(Crying data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _child = data.ChildWakes;
        _sleepers = data.WakesSleepers;
        _byDistance = new Curve(_sleepers.ByDistance);
        _byTrust = new Curve(_sleepers.ByTrust);
        _bySleep = new Curve(_sleepers.BySleep);
    }

    /// <summary>Whether hearing somebody can wake a sleeper at all.</summary>
    public bool WakesSleepers => _sleepers.Enabled;

    /// <summary>Game minutes between two draws.</summary>
    public int EveryMinutes => _sleepers.EveryMinutes;

    /// <summary>Whether this need ends the inhabitant's sleep by the data of its life phase.</summary>
    public bool WakesFor(Inhabitant inhabitant, string need)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return _child.Enabled && inhabitant.LifeStage is { } stage && _child.Stages.Contains(stage, StringComparer.Ordinal)
            && _child.Needs.Contains(need, StringComparer.Ordinal) && inhabitant.Needs.GetValueOrDefault(need, 1.0) < _child.Below;
    }

    /// <summary>The chance (0..1) of one draw that a sleeper wakes, by the distance, its trust in the one it hears and its own need for sleep.</summary>
    public double Chance(double distanceM, double trust, double sleep) =>
        _sleepers.Chance * _byDistance.At(distanceM) * _byTrust.At(trust) * _bySleep.At(sleep);
}
