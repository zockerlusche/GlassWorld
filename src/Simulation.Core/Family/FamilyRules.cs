using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Family;

/// <summary>
/// A1390 PR1 (B9 R7, R25): the frame of partnership and family - who may court and become partners, the protection rule for
/// children and youths, close kin, and the population cap. Rules of the frame, never an outcome: whether two inhabitants
/// court is the decider's choice; the core only says what is possible and refuses what never is.
/// </summary>
public sealed class FamilyRules
{
    /// <summary>The kin that always bars a partnership (fixed protection rule; the data may add more).</summary>
    public static readonly IReadOnlySet<string> CloseKin = new HashSet<string>(["parent", "child", "sibling"], StringComparer.Ordinal);

    /// <summary>The note a refused romantic answer is logged with.</summary>
    public const string YouthProtection = Decisions.ReplayNotes.YouthProtection;

    private readonly FamilySettings _family;
    private readonly PopulationSettings? _population;
    private readonly IFamilyView _view;
    private readonly HashSet<string> _romantic;
    private readonly HashSet<string> _stages;
    private readonly HashSet<string> _kin;
    private readonly HashSet<string> _withheld;

    /// <summary>Creates the rules from the data and the family view (who is whose kin).</summary>
    public FamilyRules(FamilySettings family, PopulationSettings? population, IFamilyView view)
    {
        _family = family ?? throw new ArgumentNullException(nameof(family));
        _population = population;
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _romantic = [.. family.RomanticActions ?? []];
        _stages = [.. family.Partnership?.Stages ?? []];
        _kin = [.. CloseKin, .. family.Partnership?.MoreKin ?? []];
        _withheld = [.. population?.CapWithholds ?? []];
    }

    /// <summary>Whether the action is one of courting or partnership (the data's romantic actions).</summary>
    public bool IsRomantic(string action) => _romantic.Contains(action);

    /// <summary>Whether an inhabitant is in a stage that may court (adults and elders by the data); children and youths never.</summary>
    public bool MayCourt(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.LifeStage is { } stage && _stages.Contains(stage);
    }

    /// <summary>
    /// The protection rule (B9 R7): a romantic action where the asker or the target may not court - refused whatever the
    /// decider answered. Non-romantic actions and inhabitants who may court pass.
    /// </summary>
    public bool Refuses(Inhabitant asker, string action, Inhabitant? target) =>
        IsRomantic(action) && (!MayCourt(asker) || (target is not null && !MayCourt(target)));

    /// <summary>Whether the asker may be offered the action at all: romantic ones only in a courting stage, withheld ones not at the cap.</summary>
    public bool MayOffer(Inhabitant asker, string action, int population) =>
        !(IsRomantic(action) && !MayCourt(asker)) && !(AtCap(population) && _withheld.Contains(action));

    /// <summary>A1390 (B9 R25): whether the population has reached the data's cap.</summary>
    public bool AtCap(int population) => _population?.Cap is { } cap && population >= cap;

    /// <summary>Whether two inhabitants are close kin (fixed parents/children/siblings, plus the data's more_kin).</summary>
    public bool AreKin(string a, string b) =>
        _view.FamilyOf(a).Any(t => string.Equals(t.Other, b, StringComparison.Ordinal) && _kin.Contains(t.Relation));

    /// <summary>
    /// A1390 (B9 R7): whether two inhabitants may become partners now - both may court, each one's affection and trust
    /// towards the other at least the thresholds, not close kin, not partners already, fewer partners than the most each.
    /// </summary>
    public bool MayPartner(Inhabitant a, Inhabitant b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (_family.Partnership is not { } rule || ReferenceEquals(a, b) || !MayCourt(a) || !MayCourt(b) || AreKin(a.Id, b.Id)
            || a.Partners.Contains(b.Id) || a.Partners.Count >= rule.MaxPartners || b.Partners.Count >= rule.MaxPartners)
        {
            return false;
        }

        return Fond(a, b, rule) && Fond(b, a, rule);
    }

    /// <summary>
    /// The core's refusal of an action towards a target (offer and answer alike): a romantic action where the asker or the
    /// target may not court - <see cref="YouthProtection"/>; towards close kin - <see cref="Decisions.ReplayNotes.CloseKin"/>;
    /// otherwise null (allowed).
    /// </summary>
    public string? RefusalOf(Inhabitant asker, string action, Inhabitant? target) =>
        Refuses(asker, action, target) ? YouthProtection
        : IsRomantic(action) && target is not null && AreKin(asker.Id, target.Id) ? Decisions.ReplayNotes.CloseKin
        : null;

    /// <summary>The partnership rule of the data, or null without one.</summary>
    public FamilyPartnership? Partnership => _family.Partnership;

    /// <summary>A1390 PR3: the rule for a wish for a child, or null without one.</summary>
    public FamilyChild? Child => _family.Child;

    /// <summary>A1390 PR4: the rule for looking after babies and small children, or null without one.</summary>
    public FamilyCare? Care => _family.Care;

    private static bool Fond(Inhabitant from, Inhabitant to, FamilyPartnership rule) =>
        from.Relationships.Get(to.Id, NoRelation) is var relation && relation.Affection >= rule.MinAffection && relation.Trust >= rule.MinTrust;

    // Nobody yet: below every threshold.
    private static readonly Relation NoRelation = new(-1, -1, -1);
}
