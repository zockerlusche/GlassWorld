using System.Collections.Frozen;
using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// A3220 (B2543, GWTL #55393/#55405): what others can see or hear of an inhabitant that lacks something - signs per life
/// phase, from the aging data (<c>content/life/aging.json</c>: signs). Per group of needs at most one sign, the one of the
/// lowest level the group's lowest need is below; never the cause, never a number. The code names no phase, need or sign.
/// </summary>
public sealed class SignRules
{
    private readonly FrozenDictionary<string, List<NeedSigns>> _byStage;

    /// <summary>Creates the rules from the aging data.</summary>
    public SignRules(LifeAging data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _byStage = data.Phases.Where(p => p.Signs is { Count: > 0 }).ToFrozenDictionary(p => p.Id, p => p.Signs!.ToList(), StringComparer.Ordinal);
    }

    /// <summary>Whether any phase shows signs.</summary>
    public bool Any => _byStage.Count > 0;

    /// <summary>Whether the inhabitant's life phase shows signs - then others go by them, not by its true needs.</summary>
    public bool Shows(Inhabitant other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other.LifeStage is { } stage && _byStage.ContainsKey(stage);
    }

    /// <summary>The signs the inhabitant shows now, in ordinal order; empty when there is nothing to see.</summary>
    public IReadOnlyList<string> Shown(Inhabitant other, bool asleep) =>
        !Shows(other) ? [] : [.. Levels(other, asleep).Select(l => l.Sign).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// What whoever sees the inhabitant takes for one of its needs: the shown level's reads_as, 1 (nothing lacking) when nothing
    /// shows or the need has no sign. Null when its phase shows no signs at all (then the caller keeps the need itself).
    /// </summary>
    public double? Reading(Inhabitant other, string need, bool asleep)
    {
        if (!Shows(other))
        {
            return null;
        }

        foreach (var group in _byStage[other.LifeStage!])
        {
            if (group.Needs.Contains(need, StringComparer.Ordinal))
            {
                return LevelOf(group, other, asleep)?.ReadsAs ?? 1.0;
            }
        }

        return 1.0;
    }

    /// <summary>The sign heard farthest from the inhabitant now and how far; null when it makes no sound.</summary>
    public (string Sign, double RangeM)? Heard(Inhabitant other, bool asleep)
    {
        if (!Shows(other))
        {
            return null;
        }

        (string Sign, double RangeM)? loudest = null;
        foreach (var level in Levels(other, asleep))
        {
            if (level.HeardM is { } range && (loudest is not { } so || range > so.RangeM))
            {
                loudest = (level.Sign, range);
            }
        }

        return loudest;
    }

    private IEnumerable<SignLevel> Levels(Inhabitant other, bool asleep) =>
        _byStage[other.LifeStage!].Select(g => LevelOf(g, other, asleep)).OfType<SignLevel>();

    private static SignLevel? LevelOf(NeedSigns group, Inhabitant other, bool asleep)
    {
        var lowest = group.Needs.Min(n => other.Needs.GetValueOrDefault(n, 1.0));
        return group.Levels.Where(l => (l.Asleep ?? false) == asleep && lowest < l.Below).MinBy(l => l.Below);
    }
}
