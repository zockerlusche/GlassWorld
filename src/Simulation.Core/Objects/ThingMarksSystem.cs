using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Objects;

/// <summary>A3161 (B9 R28): a mark on a thing - which (mark vocabulary, e.g. carved), by whom, since when.</summary>
public sealed record SavedMark(string Thing, string Mark, string By, long Tick);

/// <summary>
/// A3161 (B9 R28, GWTL #53116/#53118): marks that actions leave on a thing (the effect rule's <c>marks</c>, e.g. carve - carved,
/// paint - painted). A thing's truth stays its type; the marks are a small state of their own beside it, one of a kind per thing,
/// gone with the thing. The event marked names who, the thing and the mark. What a mark means is for the inhabitants - their
/// perception of marks is a step of its own (A3103); here only the frame.
/// </summary>
public sealed class ThingMarksSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: an action left a mark on a thing (inhabitant = who, target = the thing, detail = the mark).</summary>
    public const string Marked = "marked";

    private readonly IReadOnlyDictionary<string, string> _markOf;
    private readonly WorldObjects _objects;
    private readonly InhabitantsSystem _inhabitants;
    private readonly List<SavedMark> _marks = [];

    /// <summary>Creates the system from the marks of the effect rules (action - mark) - only when some rule names one.</summary>
    public ThingMarksSystem(IReadOnlyDictionary<string, string> markOf, WorldObjects objects, InhabitantsSystem inhabitants)
    {
        _markOf = markOf ?? throw new ArgumentNullException(nameof(markOf));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
    }

    /// <inheritdoc/>
    public string Name => "thing_marks";

    /// <inheritdoc/>
    public bool HasState => _marks.Count > 0;

    /// <summary>The marks on the things of the world, in the order they were made.</summary>
    public IReadOnlyList<SavedMark> Marks => _marks;

    /// <summary>A finished action with a mark on a thing that is still there leaves the mark - once of a kind per thing.</summary>
    public void Observe(WorldEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Kind != InhabitantsSystem.ActionFinished || e.Action is not { } action || !_markOf.TryGetValue(action, out var mark)
            || e.TargetId is not { } id || !_objects.TryGet(id, out _) || _marks.Exists(m => m.Thing == id && m.Mark == mark))
        {
            return;
        }

        _marks.Add(new SavedMark(id, mark, e.InhabitantId, e.Tick));
        _inhabitants.Report(new WorldEvent(Marked, e.Tick, e.InhabitantId, null, id) { Detail = mark, TargetType = e.TargetType });
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        // A mark goes with its thing.
        for (var i = _marks.Count - 1; i >= 0; i--)
        {
            if (!_objects.TryGet(_marks[i].Thing, out _))
            {
                _marks.RemoveAt(i);
            }
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write("marks").Write(_marks.Count);
        foreach (var m in _marks)
        {
            hasher.Write(m.Thing).Write(m.Mark).Write(m.By).Write(m.Tick);
        }
    }

    /// <summary>The marks for a save.</summary>
    public IReadOnlyList<SavedMark> Capture() => [.. _marks];

    /// <summary>Takes the marks of a save (null: none).</summary>
    public void Restore(IReadOnlyList<SavedMark>? marks)
    {
        _marks.Clear();
        _marks.AddRange(marks ?? []);
    }
}
