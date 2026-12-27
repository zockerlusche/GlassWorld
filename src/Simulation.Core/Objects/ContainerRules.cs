using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Objects;

/// <summary>
/// A3146: what a held container can do, read from the data (content/world/containers.json) - which thing is a container, how many
/// things fit, how heavy one may be, which container scoops and what portion a source gives. It names no thing and no action of its
/// own; the inhabitants system asks it when its holding action meets a thing while the hand already holds a container.
/// </summary>
public sealed class ContainerRules
{
    private readonly ContainerSettings _data;
    private readonly ITypeTruth _catalog;
    private readonly Func<string, double?> _weightOf;
    private readonly Dictionary<string, string> _portions;

    /// <summary>Creates the rules for the data, the type truth and the weight of a type (null = none known).</summary>
    public ContainerRules(ContainerSettings data, ITypeTruth catalog, Func<string, double?> weightOf)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        _catalog = catalog;
        _weightOf = weightOf;
        ContentsStay = data.ContentsStay == true;
        _portions = data.Scoop.Portions.ToDictionary(p => p.Source, p => p.Portion, StringComparer.Ordinal);
    }

    /// <summary>A3232: what the hollow of a container type holds, in millilitres; null = not known (it counts by number as before).</summary>
    public Func<string, int?>? HoldMlOf { get; init; }

    /// <summary>A3232: how much one whole portion of a type is, in millilitres; null = the type comes only whole.</summary>
    public Func<string, int?>? PortionMlOf { get; init; }

    /// <summary>A3232: the room a thing of a type takes, in millilitres; null = not known.</summary>
    public Func<string, int?>? VolumeMlOf { get; init; }

    /// <summary>A3232: how much one use of a portion takes at most, in millilitres; null without amounts (a use takes it whole).</summary>
    public int? SipMl => _data.Amounts is { } amounts ? Ml(amounts.SipL) : null;

    // The hollow that counts for a container, or null when it counts by number.
    private int? Hold(string containerTypeId) => _data.Amounts is null ? null : HoldMlOf?.Invoke(containerTypeId);

    private int? Portion(string typeId) => _data.Amounts is null ? null : PortionMlOf?.Invoke(typeId);

    /// <summary>A3315: whether a container that is put down keeps what is in it; false = everything in it is put down beside it, as before.</summary>
    public bool ContentsStay { get; init; }

    /// <summary>A3315: whether a thing of this type is a portion of something that flows - without a container it seeps away.</summary>
    public bool Flows(string typeId) => _data.Scoop.Portions.Any(p => p.Portion == typeId);

    /// <summary>A3232: how much of a portion there is, in millilitres (a whole one when nothing else is written on it); null for a thing that is no portion.</summary>
    public int? AmountMl(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return Portion(thing.TypeId) is { } whole ? thing.Ml ?? whole : null;
    }

    /// <summary>A3232: how much of a whole portion there is (1 for a thing that is no portion) - what scales its weight.</summary>
    public double ShareOf(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return Portion(thing.TypeId) is { } whole && thing.Ml is { } ml ? (double)ml / whole : 1;
    }

    /// <summary>A3232: how much of a whole portion one use of this thing takes (1 for a thing that is no portion) - what scales the effects.</summary>
    public double ShareOfUse(WorldObject thing) =>
        AmountMl(thing) is { } ml && SipMl is { } sip && Portion(thing.TypeId) is { } whole ? (double)Math.Min(ml, sip) / whole : 1;

    private int RoomTaken(WorldObject thing) => AmountMl(thing) ?? VolumeMlOf?.Invoke(thing.TypeId) ?? Ml(_data.Amounts!.UnknownItemL);

    /// <summary>
    /// Whether the thing goes into a container of this type with these things in it. A3232 (GWTL #54711): by the room in its hollow, which
    /// things and water share, and a liquid only to the same one; without a known hollow by number and weight.
    /// </summary>
    public bool Fits(string containerTypeId, IReadOnlyCollection<WorldObject> inside, WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(inside);
        ArgumentNullException.ThrowIfNull(thing);
        if (Hold(containerTypeId) is not { } hold)
        {
            return inside.Count < _data.CapacityItems && Small(thing.TypeId);
        }

        var liquid = Portion(thing.TypeId) is not null;
        return (!liquid || OnlyLiquid(inside, thing.TypeId))
            && inside.Sum(RoomTaken) + RoomTaken(thing) <= (int)(hold * (liquid ? _data.Amounts!.FillShare : _data.Amounts!.ItemFillShare));
    }

    /// <summary>
    /// How much of a portion type a container of this type scoops with these things in it: its millilitres, 0 when nothing goes in,
    /// null for one whole portion without an amount (a container that counts by number).
    /// </summary>
    public int? ScoopMl(string containerTypeId, IReadOnlyCollection<WorldObject> inside, string portion)
    {
        ArgumentNullException.ThrowIfNull(inside);
        if (Hold(containerTypeId) is not { } hold || Portion(portion) is null)
        {
            return inside.Count < _data.CapacityItems ? null : 0;
        }

        return OnlyLiquid(inside, portion) ? Math.Max(0, (int)(hold * _data.Amounts!.FillShare) - inside.Sum(RoomTaken)) : 0;
    }

    // A3232 (3): water is poured only to the same water or into a container without any.
    private bool OnlyLiquid(IEnumerable<WorldObject> inside, string typeId) => inside.All(t => t.TypeId == typeId || Portion(t.TypeId) is null);

    private static int Ml(double litres) => (int)Math.Round(litres * 1000, MidpointRounding.AwayFromZero);

    /// <summary>The data's property that makes a thing a container - what one believes of it decides what one tries (A3269).</summary>
    public string Property => _data.Property;

    /// <summary>A3354: the data's property a container needs to scoop - one without it lets the water through.</summary>
    public string ScoopProperty => _data.Scoop.NeedsProperty;

    /// <summary>Whether a thing of this type is a container (the data's property, true of the type).</summary>
    public bool IsContainer(string typeId) => _catalog.Contains(typeId) && _catalog.HasProperty(typeId, _data.Property);

    /// <summary>Whether a thing of this type is small enough to go in (no weight known counts as small).</summary>
    public bool Small(string typeId) => _weightOf(typeId) is not { } kg || kg <= _data.MaxItemKg + 1e-9;

    /// <summary>Whether a thing of this type is a source to scoop at (it stays where it is).</summary>
    public bool IsSource(string typeId) => _portions.ContainsKey(typeId);

    /// <summary>The portion a source of this type gives to whatever scoops there, or null (no source).</summary>
    public string? PortionOf(string sourceTypeId) => _portions.GetValueOrDefault(sourceTypeId);

    /// <summary>The portion a container of <paramref name="containerTypeId"/> scoops at a source of <paramref name="sourceTypeId"/>, or null.</summary>
    public string? PortionFrom(string sourceTypeId, string containerTypeId) =>
        _portions.TryGetValue(sourceTypeId, out var portion) && _catalog.HasProperty(containerTypeId, _data.Scoop.NeedsProperty) ? portion : null;
}
