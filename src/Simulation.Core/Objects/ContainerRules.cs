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
        _portions = data.Scoop.Portions.ToDictionary(p => p.Source, p => p.Portion, StringComparer.Ordinal);
    }

    /// <summary>How many things fit in one container at a time.</summary>
    public int Capacity => _data.CapacityItems;

    /// <summary>The data's property that makes a thing a container - what one believes of it decides what one tries (A3269).</summary>
    public string Property => _data.Property;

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
