using System.Globalization;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Objects;

/// <summary>Position on the island in metres (x east, z south).</summary>
/// <param name="X">East coordinate.</param>
/// <param name="Z">South coordinate.</param>
public readonly record struct Position(double X, double Z);

/// <summary>An object instance in the world. Its truth is its type in the <see cref="ObjectCatalog"/>.</summary>
/// <param name="Id">Entity id, e.g. <c>obj-000042</c>; assigned once, never reused.</param>
/// <param name="TypeId">Object type id.</param>
/// <param name="Position">Where it lies.</param>
public sealed record WorldObject(string Id, string TypeId, Position Position)
{
    /// <summary>A3232: how much of a portion there is, in millilitres; null = a whole one, and for every thing that is no portion.</summary>
    public int? Ml { get; init; }

    /// <summary>
    /// A3315: the container standing in the world this thing lies in; null = in none. What is in a HELD container is known by its
    /// holder (Inhabitant.Carried). A container that is not there (gone, or <see cref="WorldObjects.PouredOut"/>) = it lost its place.
    /// </summary>
    public string? In { get; init; }
}

/// <summary>The objects of one type that are in the world right now, in id order.</summary>
/// <param name="TypeId">Object type id.</param>
/// <param name="Objects">Its objects in id order; empty once all of them are gone.</param>
public sealed record ObjectsOfType(string TypeId, IReadOnlyList<WorldObject> Objects);

/// <summary>
/// All object instances of the world (a world system). Ids come from a counter that is part of the state,
/// so the same history always yields the same ids.
/// </summary>
public sealed class WorldObjects : IWorldSystem
{
    // The objects by id for the look-up and in id order for every pass, hash and save.
    private readonly Dictionary<string, WorldObject> _objects = new(StringComparer.Ordinal);
    private readonly List<WorldObject> _ordered = [];

    // Index, not state (it follows from the objects): the objects of each type in id order, the types in
    // ordinal order. Whoever asks about a kind of thing (the nearest thing of a type nobody knows) walks
    // the objects of that type instead of every object of the world.
    private readonly List<ObjectsOfType> _byType = [];

    // Index, not state (it follows from the inhabitants' Held, AK1a): which inhabitant holds a thing.
    private readonly Dictionary<string, string> _heldBy = new(StringComparer.Ordinal);
    private readonly List<List<WorldObject>> _lists = [];

    // Index, not state (it follows from WorldObject.In, A3315): what lies in a container, in id order, and what lies in one that is not there.
    private readonly Dictionary<string, List<string>> _inside = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _outOfPlace = new(StringComparer.Ordinal);

    /// <summary>A3315: the place of a thing that was in a container which holds nothing any more (put on, changed).</summary>
    public const string PouredOut = "";

    /// <summary>Creates the registry for a type truth (the world's catalog, or a content catalog in tests).</summary>
    public WorldObjects(ITypeTruth catalog) => Catalog = catalog;

    /// <summary>The truth about types.</summary>
    public ITypeTruth Catalog { get; }

    /// <summary>Next number for an object id.</summary>
    public long NextNumber { get; private set; } = 1;

    /// <inheritdoc/>
    public string Name => "objects";

    /// <summary>All objects in id order.</summary>
    public IEnumerable<WorldObject> All => _ordered;

    /// <summary>All objects in id order, for a pass by index (no enumerator).</summary>
    internal IReadOnlyList<WorldObject> Ordered => _ordered;

    /// <summary>Number of objects.</summary>
    public int Count => _ordered.Count;

    /// <summary>
    /// Adds the objects that lie within <paramref name="radius"/> metres of a position (the border counts)
    /// to <paramref name="into"/>, in id order.
    /// </summary>
    public void Within(Position centre, double radius, List<WorldObject> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        var limit = radius * radius;
        foreach (var obj in _ordered)
        {
            // A held thing is in a hand, not on the ground (AK1a, D1046 v2): fire, shade, rain and perception skip it.
            if (_heldBy.ContainsKey(obj.Id))
            {
                continue;
            }

            var dx = centre.X - obj.Position.X;
            var dz = centre.Z - obj.Position.Z;
            if ((dx * dx) + (dz * dz) <= limit)
            {
                into.Add(obj);
            }
        }
    }

    /// <summary>
    /// The objects by type: every type that has had an object in this world, in ordinal order of the type
    /// ids, each with its objects of now in id order.
    /// </summary>
    public IReadOnlyList<ObjectsOfType> ByType => _byType;

    /// <summary>Told when a new object comes into the world (not when a save game restores one).</summary>
    public event Action<WorldObject>? Spawned;

    /// <summary>Told when an object leaves the world (used up, eaten, spoiled).</summary>
    public event Action<WorldObject>? Removed;

    /// <summary>Told when an object gets another type (processed, B2687 K2): before and after; it never left the world.</summary>
    public event Action<WorldObject, WorldObject>? TypeChanged;

    /// <summary>Creates an object of a known type.</summary>
    public WorldObject Spawn(string typeId, Position position)
    {
        if (!Catalog.Contains(typeId))
        {
            throw new ArgumentException($"Unknown object type '{typeId}'.", nameof(typeId));
        }

        var obj = new WorldObject(string.Create(CultureInfo.InvariantCulture, $"obj-{NextNumber:000000}"), typeId, position);
        NextNumber++;
        _objects.Add(obj.Id, obj);
        Index(obj);
        Spawned?.Invoke(obj);
        return obj;
    }

    /// <summary>Looks up an object.</summary>
    public bool TryGet(string id, out WorldObject obj) => _objects.TryGetValue(id, out obj!);

    /// <summary>Who holds a thing (AK1a), or null when it lies in the world.</summary>
    public string? HeldBy(string id) => _heldBy.TryGetValue(id, out var who) ? who : null;

    /// <summary>Marks a thing as held by an inhabitant, or as lying again (null). Not state: it follows the inhabitants.</summary>
    public void SetHeld(string id, string? inhabitantId)
    {
        if (inhabitantId is null)
        {
            _heldBy.Remove(id);
        }
        else
        {
            _heldBy[id] = inhabitantId;
            PutIn(id, null); // A3315: taken out of the container it stood in
        }
    }

    /// <summary>
    /// Moves an object to another place, keeping its id, type and everything that knows it (a carried thing follows
    /// its carrier, AK1a). No removal and no spawn is reported. False when it is not there.
    /// </summary>
    public bool Move(string id, Position to)
    {
        if (!_objects.TryGetValue(id, out var obj))
        {
            return false;
        }

        if (obj.Position == to)
        {
            return true;
        }

        Replace(obj with { Position = to });

        // A3315: what is in it goes along, whoever moves it (a raft, the player's hand).
        foreach (var inside in InsideOf(id))
        {
            Move(inside, to);
        }

        return true;
    }

    /// <summary>A3315: what lies in a container standing in the world, in id order (empty for every other thing).</summary>
    public IReadOnlyList<string> InsideOf(string containerId) => _inside.TryGetValue(containerId, out var inside) ? inside : [];

    /// <summary>A3315: the things whose container is not there any more, in id order - whoever looks after them gives them a place.</summary>
    public IReadOnlyCollection<string> OutOfPlace => _outOfPlace;

    /// <summary>A3315: says in which container a thing lies (null = in none). Its place is the caller's. False when it is not there.</summary>
    public bool PutIn(string id, string? containerId)
    {
        if (!_objects.TryGetValue(id, out var obj))
        {
            return false;
        }

        if (obj.In != containerId)
        {
            NotInside(obj);
            var changed = obj with { In = containerId };
            Replace(changed);
            NoteInside(changed);
        }

        return true;
    }

    private void NoteInside(WorldObject obj)
    {
        if (obj.In is not { } container)
        {
            return;
        }

        if (!_inside.TryGetValue(container, out var inside))
        {
            _inside[container] = inside = [];
        }

        inside.Insert(~inside.BinarySearch(obj.Id, StringComparer.Ordinal), obj.Id);
        if (!_objects.ContainsKey(container))
        {
            _outOfPlace.Add(obj.Id);
        }
    }

    private void NotInside(WorldObject obj)
    {
        if (obj.In is not { } container)
        {
            return;
        }

        _outOfPlace.Remove(obj.Id);
        if (_inside.TryGetValue(container, out var inside) && inside.Remove(obj.Id) && inside.Count == 0)
        {
            _inside.Remove(container);
        }
    }

    // The same thing with something else written on it: id, type and order stay.
    private void Replace(WorldObject changed)
    {
        _objects[changed.Id] = changed;
        var ofType = OfType(changed.TypeId);
        ofType[Place(ofType, changed.Id)] = changed;
        _ordered[Place(_ordered, changed.Id)] = changed;
    }

    /// <summary>A3232: writes how much of a portion there is (more than nothing). False when it is not there.</summary>
    public bool SetAmount(string id, int ml)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ml);
        if (!_objects.TryGetValue(id, out var obj))
        {
            return false;
        }

        Replace(obj with { Ml = ml });
        return true;
    }

    /// <summary>A3232: what is left of a thing after one use, in millilitres (set by the host); null = one use takes it whole.</summary>
    public Func<WorldObject, int?>? LeftAfterUse { get; set; }

    /// <summary>A3232: uses a thing up once - a larger portion loses one use's worth and stays, everything else leaves the world. False when it is not there.</summary>
    public bool UseUp(string id) => _objects.TryGetValue(id, out var obj) && (LeftAfterUse?.Invoke(obj) is > 0 and var left ? SetAmount(id, left) : Remove(id));

    /// <summary>Removes an object (used up, eaten …). Its id is never given out again.</summary>
    public bool Remove(string id)
    {
        if (!_objects.TryGetValue(id, out var obj))
        {
            return false;
        }

        Removed?.Invoke(obj);

        // Read again: a listener may have written on it.
        NotInside(_objects[id]);
        _objects.Remove(id);
        _heldBy.Remove(id);
        _outOfPlace.UnionWith(InsideOf(id)); // A3315: the container is gone, what was in it is not

        var ofType = OfType(obj.TypeId);
        ofType.RemoveAt(Place(ofType, id));
        _ordered.RemoveAt(Place(_ordered, id));
        return true;
    }

    /// <summary>
    /// Gives an object another type of the truth, keeping its id and place: a thing that was changed
    /// (processed, B2687 K2) stays the same thing for everyone who knows it. False when it is not there.
    /// </summary>
    public bool ChangeType(string id, string typeId)
    {
        if (!Catalog.Contains(typeId))
        {
            throw new ArgumentException($"Unknown object type '{typeId}'.", nameof(typeId));
        }

        if (!_objects.TryGetValue(id, out var obj))
        {
            return false;
        }

        // The same thing with another type: sorted among its new type, never removed - whoever holds or wears it keeps it, and
        // what follows a thing over time (its age) goes on (GW2 #492: before, it left and came back, and a loaded world differed).
        var ofType = OfType(obj.TypeId);
        ofType.RemoveAt(Place(ofType, id));
        _ordered.RemoveAt(Place(_ordered, id));
        var changed = obj with { TypeId = typeId };
        _objects[id] = changed;
        Index(changed);
        TypeChanged?.Invoke(obj, changed);
        return true;
    }

    /// <summary>Restores an object with its original id (save games).</summary>
    public void Restore(WorldObject obj, long nextNumber)
    {
        ArgumentNullException.ThrowIfNull(obj);
        _objects.Add(obj.Id, obj);
        Index(obj);
        NoteInside(obj);
        _outOfPlace.ExceptWith(InsideOf(obj.Id)); // A3315: the container itself may come after what is in it
        NextNumber = Math.Max(NextNumber, nextNumber);
    }

    private void Index(WorldObject obj)
    {
        var ofType = OfType(obj.TypeId);
        ofType.Insert(~Place(ofType, obj.Id), obj);
        _ordered.Insert(~Place(_ordered, obj.Id), obj);
    }

    /// <summary>The list of a type's objects, added in its place among the types when the type is new.</summary>
    private List<WorldObject> OfType(string typeId)
    {
        var (low, high) = (0, _byType.Count - 1);
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var order = string.CompareOrdinal(_byType[mid].TypeId, typeId);
            if (order == 0)
            {
                return _lists[mid];
            }

            (low, high) = order < 0 ? (mid + 1, high) : (low, mid - 1);
        }

        var objects = new List<WorldObject>();
        _byType.Insert(low, new ObjectsOfType(typeId, objects));
        _lists.Insert(low, objects);
        return objects;
    }

    /// <summary>Index of an id in a list in id order, or the complement of where it belongs.</summary>
    private static int Place(List<WorldObject> objects, string id)
    {
        var (low, high) = (0, objects.Count - 1);
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var order = string.CompareOrdinal(objects[mid].Id, id);
            if (order == 0)
            {
                return mid;
            }

            (low, high) = order < 0 ? (mid + 1, high) : (low, mid - 1);
        }

        return ~low;
    }

    /// <summary>Restores the id counter (save games; also when no object exists any more).</summary>
    public void Restore(long nextNumber) => NextNumber = Math.Max(NextNumber, nextNumber);

    /// <inheritdoc/>
    public void Advance(World world)
    {
        // Objects are passive in B1; growth and decay follow in B5.
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(NextNumber).Write(_ordered.Count);
        foreach (var obj in _ordered)
        {
            hasher.Write(obj.Id).Write(obj.TypeId).Write(obj.Position.X).Write(obj.Position.Z);
            if (obj.Ml is { } ml)
            {
                hasher.Write("ml").Write(ml); // A3232: only for a portion with an amount
            }

            if (obj.In is { } container)
            {
                hasher.Write("in").Write(container); // A3315: only for a thing in a standing container
            }
        }
    }
}
