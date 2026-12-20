using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Simulation.Family;

/// <summary>One person in a family tree (B9 R29, D1049 v2): enough for the look's small portrait and the chronicle.</summary>
/// <param name="Id">The inhabitant id.</param>
/// <param name="Name">Its name, or null.</param>
/// <param name="LifeStage">Its life phase (vocabulary life_stage), or null.</param>
/// <param name="BornDay">Game day of birth (negative for the start inhabitants), or null.</param>
/// <param name="DiedDay">Game day of death, or null while it lives.</param>
/// <param name="Parents">Ids of its parents in the tree.</param>
public sealed record FamilyNode(string Id, string? Name, string? LifeStage, long? BornDay, long? DiedDay, IReadOnlyList<string> Parents);

/// <summary>
/// The read-only family view of the core (B9 R29, D1049 v2) for the game (tree, card) and the prompts: kinship, the tree,
/// reputation, settlement and the culture an inhabitant knows. Without Godot. Until B9-4/B9-6/B9-7 fill it the answers are
/// empty - the game and the prompts can build against it now.
/// </summary>
public interface IFamilyView
{
    /// <summary>The kinship of an inhabitant as it knows it (living and deceased).</summary>
    IReadOnlyList<FamilyTie> FamilyOf(string inhabitantId);

    /// <summary>The family tree around an inhabitant, up to <paramref name="generations"/> back and forth.</summary>
    IReadOnlyList<FamilyNode> Tree(string inhabitantId, int generations);

    /// <summary>Its reputation 0..1, or null while there is none.</summary>
    double? ReputationOf(string inhabitantId);

    /// <summary>The settlement it belongs to, or null.</summary>
    string? SettlementOf(string inhabitantId);

    /// <summary>The culture entries it knows.</summary>
    IReadOnlyList<CultureEntry> CultureKnownBy(string inhabitantId);
}

/// <summary>
/// A1390 PR3b (B9 R4/R8): the family view once children are born - partners from the inhabitants, parents, children and
/// siblings (sharing a parent) from the births the family system keeps. Nobody deceased yet (that comes with death, B9-2).
/// </summary>
public sealed class FamilyTreeView(InhabitantsSystem inhabitants, long ticksPerDay, Func<IReadOnlyList<SavedBirth>> births, Func<string, bool>? isDead = null, Func<string, string?>? settlementOf = null) : IFamilyView
{
    /// <summary>The relations of the vocabulary kinship this view gives.</summary>
    public const string Partner = "partner";

    /// <summary>A parent of the inhabitant.</summary>
    public const string Parent = "parent";

    /// <summary>A child of the inhabitant.</summary>
    public const string Child = "child";

    /// <summary>Another child of one of its parents.</summary>
    public const string Sibling = "sibling";

    /// <inheritdoc/>
    public IReadOnlyList<FamilyTie> FamilyOf(string inhabitantId)
    {
        ArgumentNullException.ThrowIfNull(inhabitantId);
        var ties = new List<FamilyTie>();
        if (inhabitants.TryGet(inhabitantId, out var who))
        {
            ties.AddRange(who.Partners.Select(p => new FamilyTie { Other = p, Relation = Partner, Deceased = false }));
        }

        var all = births();
        var own = all.FirstOrDefault(b => b.Child == inhabitantId);
        if (own is not null)
        {
            ties.Add(new FamilyTie { Other = own.A, Relation = Parent, Deceased = Dead(own.A) });
            ties.Add(new FamilyTie { Other = own.B, Relation = Parent, Deceased = Dead(own.B) });
            ties.AddRange(all.Where(b => b.Child != inhabitantId && (b.A == own.A || b.B == own.B || b.A == own.B || b.B == own.A))
                .Select(b => new FamilyTie { Other = b.Child, Relation = Sibling, Deceased = Dead(b.Child) }));
        }

        ties.AddRange(all.Where(b => b.A == inhabitantId || b.B == inhabitantId).Select(b => new FamilyTie { Other = b.Child, Relation = Child, Deceased = Dead(b.Child) }));
        return ties;
    }

    // A1392 PR1: a relative who died (the life end system knows).
    private bool Dead(string id) => isDead?.Invoke(id) == true;

    /// <inheritdoc/>
    public IReadOnlyList<FamilyNode> Tree(string inhabitantId, int generations)
    {
        ArgumentNullException.ThrowIfNull(inhabitantId);
        if (!inhabitants.TryGet(inhabitantId, out var who))
        {
            return [];
        }

        var day = who.BornTick is { } born ? (long?)Math.Floor(born / (double)Math.Max(1, ticksPerDay)) : null;
        var parents = births().FirstOrDefault(b => b.Child == inhabitantId) is { } own ? new[] { own.A, own.B } : [];
        return [new FamilyNode(who.Id, who.Name, who.LifeStage, day, null, parents)];
    }

    /// <inheritdoc/>
    public double? ReputationOf(string inhabitantId) => null;

    /// <inheritdoc/>
    public string? SettlementOf(string inhabitantId) => settlementOf?.Invoke(inhabitantId); // A1393 PR4 (B9 R21)

    /// <inheritdoc/>
    public IReadOnlyList<CultureEntry> CultureKnownBy(string inhabitantId) => [];
}

/// <summary>
/// The family view before families exist (B9-1b): everyone is alone in its tree with its own node, nobody has kin,
/// reputation, settlement or culture yet.
/// </summary>
public sealed class FirstGenerationView(InhabitantsSystem inhabitants, long ticksPerDay, Func<string, string?>? settlementOf = null) : IFamilyView
{
    /// <inheritdoc/>
    public IReadOnlyList<FamilyTie> FamilyOf(string inhabitantId) => [];

    /// <inheritdoc/>
    public IReadOnlyList<FamilyNode> Tree(string inhabitantId, int generations)
    {
        ArgumentNullException.ThrowIfNull(inhabitantId);
        if (!inhabitants.TryGet(inhabitantId, out var who))
        {
            return [];
        }

        var day = who.BornTick is { } born ? (long?)Math.Floor(born / (double)Math.Max(1, ticksPerDay)) : null;
        return [new FamilyNode(who.Id, who.Name, who.LifeStage, day, null, [])];
    }

    /// <inheritdoc/>
    public double? ReputationOf(string inhabitantId) => null;

    /// <inheritdoc/>
    public string? SettlementOf(string inhabitantId) => settlementOf?.Invoke(inhabitantId); // A1393 PR4 (B9 R21)

    /// <inheritdoc/>
    public IReadOnlyList<CultureEntry> CultureKnownBy(string inhabitantId) => [];
}
