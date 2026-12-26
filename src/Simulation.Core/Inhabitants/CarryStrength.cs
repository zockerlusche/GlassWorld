using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// What an inhabitant can carry and what it has with it, in kilograms (A3232, taken out of the body's stores): the carrying strength of
/// the life phase and the weights of the catalog. It keeps no state, so it holds also in a world whose stores are switched off - who scoops
/// water never takes more than it can carry (GWTL #54711 (2)).
/// </summary>
public sealed class CarryStrength
{
    private readonly BodyStores _data;
    private readonly WorldObjects _objects;
    private readonly ObjectCatalog _catalog;

    /// <summary>Creates it for the body data, the things of the world and the catalog with their weights.</summary>
    public CarryStrength(BodyStores data, WorldObjects objects, ObjectCatalog catalog)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>The content type a runtime type comes from (a process variant: its root), or null.</summary>
    public Func<string, string?>? RootOf { get; init; }

    /// <summary>How much of a whole portion a thing is; null = every thing is whole.</summary>
    public Func<WorldObject, double>? ShareOf { get; init; }

    /// <summary>The carrying strength of an inhabitant in kg: the data's value for its life phase, else the default.</summary>
    public double CarryKg(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.LifeStage is { } stage && _data.CarryKg.TryGetValue(stage, out var kg) ? kg : _data.DefaultCarryKg;
    }

    /// <summary>What the inhabitant has with it in kg - in the hand, in the held container and on the body (things without a weight count nothing).</summary>
    public double LoadKg(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var kg = 0.0;
        foreach (var id in inhabitant.Carried.Append(inhabitant.Held).Append(inhabitant.Worn))
        {
            kg += id is not null && _objects.TryGet(id, out var thing) ? WeightOf(thing) ?? 0 : 0;
        }

        return kg;
    }

    /// <summary>How many millilitres of a portion the inhabitant can still take on, by its strength and what it has with it; null for a portion without a weight.</summary>
    /// <param name="inhabitant">Who carries.</param>
    /// <param name="portion">The portion's type.</param>
    /// <param name="portionMl">How much a whole portion of it is.</param>
    public int? CarriesMl(Inhabitant inhabitant, string portion, int portionMl) =>
        WeightOf(portion) is > 0 and var kg
            ? (int)Math.Clamp(((CarryKg(inhabitant) * (_data.LiftMaxShare ?? 1)) - LoadKg(inhabitant)) / kg * portionMl, 0, int.MaxValue)
            : null;

    /// <summary>
    /// A3315: whether the inhabitant can lift this thing with what is in it, by its strength and what it has with it - the same
    /// limit as when it scoops (<see cref="CarriesMl"/>), so nobody lifts by setting down first what it could not have filled.
    /// </summary>
    public bool Lifts(Inhabitant inhabitant, WorldObject container)
    {
        ArgumentNullException.ThrowIfNull(container);
        var kg = WeightOf(container) ?? 0;
        foreach (var id in _objects.InsideOf(container.Id))
        {
            kg += _objects.TryGet(id, out var inside) ? WeightOf(inside) ?? 0 : 0;
        }

        return kg + LoadKg(inhabitant) <= (CarryKg(inhabitant) * (_data.LiftMaxShare ?? 1)) + 1e-9;
    }

    /// <summary>The weight of a thing in kg: that of its type, for a portion by how much of it there is; null = none known.</summary>
    public double? WeightOf(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return WeightOf(thing.TypeId) is { } kg ? kg * (ShareOf?.Invoke(thing) ?? 1) : null;
    }

    // The weight of a type in kg: its catalog value, for a process variant the value of its root; null = none known.
    private double? WeightOf(string typeId)
    {
        var source = _catalog.Contains(typeId) ? typeId : RootOf?.Invoke(typeId);
        return source is not null && _catalog.Contains(source) ? _catalog.Params(source).WeightKg : null;
    }
}
