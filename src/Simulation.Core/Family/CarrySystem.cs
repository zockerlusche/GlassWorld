using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Family;

/// <summary>A3219: who carries a small child in the arms, and since which tick (kept with the world).</summary>
/// <param name="Carrier">The one who carries.</param>
/// <param name="Child">The child in its arms.</param>
/// <param name="Since">The tick it was taken up.</param>
public sealed record CarriedChild(string Carrier, string Child, long Since);

/// <summary>
/// A3219 (D4866, GWTL #57198): small children in the arms of others. Whoever is strong enough may take one up and set it down -
/// nobody must (B2460). This system knows who carries whom, moves the child along and lays it down on dry, free ground; whether
/// somebody does it is the routine's and the decider's. The core's rule is asked for the routine, the options and at the doing.
/// One who sets a child down where there is no place keeps it, with a reason. Runs after the inhabitants.
/// </summary>
public sealed class CarrySystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: a child was taken up (inhabitant = who carries it, target = the child).</summary>
    public const string TakenUp = "child_taken_up";

    /// <summary>Event: a child was set down (inhabitant = who carried it, target = the child; detail = why, null: its own choice).</summary>
    public const string SetDown = "child_set_down";

    /// <summary>Refusal: only a child of the data's stages is carried.</summary>
    public const string NotCarried = "not_a_small_child";

    /// <summary>Refusal: somebody carries it already.</summary>
    public const string CarriedAlready = "carried_already";

    /// <summary>Refusal: both arms are needed, and another child is in them or something it cannot put down now is in the hand.</summary>
    public const string ArmsFull = "arms_full";

    /// <summary>Refusal: the child is heavier than what it can carry, together with all else it carries.</summary>
    public const string TooHeavy = "too_heavy";

    /// <summary>Refusal: it carries no child.</summary>
    public const string CarriesNone = "carries_no_child";

    /// <summary>Refusal: no dry, free place to lay the child down; it keeps it.</summary>
    public const string NoPlace = "no_place_to_set_down";

    /// <summary>Detail of <see cref="SetDown"/>: the one who carried it has died.</summary>
    public const string CarrierGone = "carrier_gone";

    /// <summary>Detail of <see cref="SetDown"/>: what its carrier began needs both arms.</summary>
    public const string ArmsNeeded = "arms_needed";

    /// <summary>Detail of <see cref="SetDown"/>: the child has outgrown the data's stages.</summary>
    public const string Outgrown = "outgrown";

    private readonly CarrySettings _data;
    private readonly InhabitantsSystem _inhabitants;
    private readonly List<CarriedChild> _carried = [];
    private readonly List<(string Who, string Action, string? Target)> _pending = [];

    /// <summary>Creates the system; without the data's enabled nobody carries anybody.</summary>
    public CarrySystem(CarrySettings data, InhabitantsSystem inhabitants)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
    }

    /// <summary>What an inhabitant can carry in kg (its life phase); set by the host, null: no limit (without the body's stores).</summary>
    public Func<Inhabitant, double>? StrengthKg { get; init; }

    /// <summary>What an inhabitant carries besides a child in kg (hand, container, clothes); set by the host, null: nothing.</summary>
    public Func<Inhabitant, double>? LoadKg { get; init; }

    /// <summary>Whether an inhabitant is on a craft (the crossing moves it and says who holds the child there); set by the host.</summary>
    public Func<string, bool>? Aboard { get; init; }

    /// <summary>
    /// Where a child is laid down beside somebody standing at a place - dry, free, sheltered where it can be (the rule for a
    /// newborn, A3213) - or null when there is no such place; set by the host.
    /// </summary>
    public Func<Position, Position?>? PlaceBeside { get; init; }

    /// <summary>The action one falls asleep with; without a place for the child it stays in the sleeper's arms. Set by the host.</summary>
    public string? SleepAction { get; init; }

    /// <inheritdoc />
    public string Name => "carry";

    /// <inheritdoc />
    public bool HasState => _carried.Count > 0;

    /// <summary>Who carries whom, in the order of the carriers' ids.</summary>
    public IReadOnlyList<CarriedChild> Carried => _carried;

    /// <summary>Who carries a child in the arms, or null.</summary>
    public string? CarrierOf(string childId) => Of(childId)?.Carrier;

    /// <summary>The child somebody carries in the arms, or null.</summary>
    public string? ChildOf(string carrierId) => By(carrierId)?.Child;

    /// <summary>The child somebody carries in the arms and since which tick, or null.</summary>
    public (string Child, long Since)? HeldBy(string carrierId) => By(carrierId) is { } held ? (held.Child, held.Since) : null;

    /// <summary>How a small child gets about on its own feet (data own_walk), or null for everybody else.</summary>
    public OwnWalk? OwnWalkOf(Inhabitant who)
    {
        ArgumentNullException.ThrowIfNull(who);
        return who.LifeStage is { } stage && _data.OwnWalk is { } walks && walks.TryGetValue(stage, out var walk) ? walk : null;
    }

    /// <summary>Puts down what an inhabitant has in the hand, as putting down always does; null: a full hand takes nobody up. Set by the host.</summary>
    public Action<World, Inhabitant, string>? EmptyHand { get; init; }

    /// <summary>Whether an inhabitant keeps what it holds for itself now (a pressing need of its own); null: never. Set by the host.</summary>
    public Func<Inhabitant, bool>? KeepsHeld { get; init; }

    /// <summary>
    /// The core's rule for taking up and setting down (other actions: null): why the inhabitant may not do it with that other, or
    /// null when it may.
    /// </summary>
    public string? Refusal(Inhabitant who, string action, string? targetId)
    {
        ArgumentNullException.ThrowIfNull(who);
        if (string.Equals(action, _data.TakeAction, StringComparison.Ordinal))
        {
            return TakeRefusal(who, targetId);
        }

        return string.Equals(action, _data.SetDownAction, StringComparison.Ordinal) ? SetDownRefusal(who, targetId) : null;
    }

    /// <summary>
    /// A3219: somebody is about to begin an action - to take a child up it puts down what is in its hand (GWTL #57723); one that needs the arms (not in the data's allowed_actions) lays the child
    /// down first. Without a place for it the child stays in the arms: a sleeper sleeps on with it, any other action is refused
    /// with the reason.
    /// </summary>
    public string? FreeArms(World world, Inhabitant who, string action)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(who);
        if (who.Held is not null && string.Equals(action, _data.TakeAction, StringComparison.Ordinal))
        {
            EmptyHand?.Invoke(world, who, action);
            return null;
        }

        if (By(who.Id) is not { } held || _data.AllowedActions.Contains(action, StringComparer.Ordinal)
            || string.Equals(action, _data.TakeAction, StringComparison.Ordinal) || string.Equals(action, _data.SetDownAction, StringComparison.Ordinal))
        {
            return null;
        }

        if (PlaceBeside?.Invoke(who.Position) is { } place)
        {
            Lay(world, held, place, ArmsNeeded);
            return null;
        }

        return string.Equals(action, SleepAction, StringComparison.Ordinal) ? null : NoPlace;
    }

    /// <summary>Notes who finished taking up or setting down; who carries whom changes in this system's own step.</summary>
    public void Observe(WorldEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Kind == InhabitantsSystem.ActionFinished
            && (string.Equals(e.Action, _data.TakeAction, StringComparison.Ordinal) || string.Equals(e.Action, _data.SetDownAction, StringComparison.Ordinal)))
        {
            _pending.Add((e.InhabitantId, e.Action!, e.TargetId));
        }
    }

    /// <inheritdoc />
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        LetGo(world);

        // Two who finish in the same tick: the first in the order of the inhabitants gets the child, the other a reason.
        foreach (var (whoId, action, target) in _pending)
        {
            if (!_inhabitants.TryGet(whoId, out var who))
            {
                continue;
            }

            // Somebody may have put a thing into its hand meanwhile: then the arms are not free after all.
            var given = who.Held is not null && string.Equals(action, _data.TakeAction, StringComparison.Ordinal) ? ArmsFull : null;
            if ((given ?? Refusal(who, action, target)) is { } why)
            {
                _inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionCancelled, world.Tick, whoId, action, target) { Detail = why });
                continue;
            }

            if (string.Equals(action, _data.TakeAction, StringComparison.Ordinal))
            {
                _carried.Add(new CarriedChild(whoId, target!, world.Tick));
                _carried.Sort((a, b) => string.CompareOrdinal(a.Carrier, b.Carrier));
                _inhabitants.Report(new WorldEvent(TakenUp, world.Tick, whoId, action, target));
            }
            else if (By(whoId) is { } held && PlaceBeside?.Invoke(who.Position) is { } place)
            {
                Lay(world, held, place, null);
            }
        }

        _pending.Clear();
        foreach (var c in _carried)
        {
            // On the water the crossing moves both; in the arms the child is where its carrier is.
            if (Aboard?.Invoke(c.Carrier) != true && _inhabitants.TryGet(c.Carrier, out var carrier) && _inhabitants.TryGet(c.Child, out var child))
            {
                child.Position = carrier.Position;
            }
        }
    }

    /// <inheritdoc />
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_carried.Count);
        foreach (var c in _carried)
        {
            hasher.Write(c.Carrier).Write(c.Child).Write(c.Since);
        }
    }

    /// <summary>Who carries whom, for a save game (null while nobody does).</summary>
    public IReadOnlyList<CarriedChild>? ToSave() => _carried.Count > 0 ? [.. _carried] : null;

    /// <summary>
    /// Puts back who carried whom from a save game. Pairs that cannot be (somebody unknown, a child of another stage, one
    /// carried twice, two in the same arms) are refused.
    /// </summary>
    public void Restore(IReadOnlyList<CarriedChild>? saved)
    {
        _carried.Clear();
        _pending.Clear();
        foreach (var c in (saved ?? []).OrderBy(c => c.Carrier, StringComparer.Ordinal))
        {
            if (c.Carrier == c.Child || !_inhabitants.TryGet(c.Carrier, out _) || !_inhabitants.TryGet(c.Child, out var child)
                || KgOf(child) is null || Of(c.Child) is not null || By(c.Carrier) is not null)
            {
                throw new InvalidDataException($"the save lets {c.Carrier} carry {c.Child}, which cannot be");
            }

            _carried.Add(c);
        }
    }

    // A carrier who died lays nothing down itself: the child ends beside where it lay. An outgrown child stands beside its carrier
    // as soon as there is room.
    private void LetGo(World world)
    {
        foreach (var c in _carried.ToList())
        {
            if (!_inhabitants.TryGet(c.Child, out var child))
            {
                _carried.Remove(c);
                continue;
            }

            if (!_inhabitants.TryGet(c.Carrier, out _))
            {
                Lay(world, c, PlaceBeside?.Invoke(child.Position) ?? child.Position, CarrierGone);
            }
            else if (KgOf(child) is null && PlaceBeside?.Invoke(child.Position) is { } room)
            {
                Lay(world, c, room, Outgrown);
            }
        }
    }

    private void Lay(World world, CarriedChild c, Position place, string? why)
    {
        _carried.Remove(c);
        if (_inhabitants.TryGet(c.Child, out var child))
        {
            child.Position = place;
        }

        // Step 2: no to and fro - who set it down does not take it up again at once, unless the child shows a new sign.
        if (_data.RestAfterSetDownMinutes is { } minutes && _inhabitants.TryGet(c.Carrier, out var carrier))
        {
            _inhabitants.RestFrom(carrier, _data.TakeAction, c.Child, world.Tick + Math.Max(1, minutes * (long)world.Calendar.Settings.TicksPerHour / 60));
        }

        _inhabitants.Report(new WorldEvent(SetDown, world.Tick, c.Carrier, _data.SetDownAction, c.Child) { Detail = why });
    }

    private string? TakeRefusal(Inhabitant who, string? targetId)
    {
        if (!_data.Enabled || targetId is null || targetId == who.Id || !_inhabitants.TryGet(targetId, out var child) || KgOf(child) is not { } kg)
        {
            return NotCarried;
        }

        if (Of(child.Id) is not null)
        {
            return CarriedAlready;
        }

        // What is in the hand is put down first, unless its own need is pressing: then it keeps what it holds and sees to itself.
        // A child that is carried itself, or on a craft, takes nobody up; nobody takes one off a craft.
        if ((who.Held is not null && (EmptyHand is null || KeepsHeld?.Invoke(who) == true)) || By(who.Id) is not null || Of(who.Id) is not null || Aboard?.Invoke(who.Id) == true || Aboard?.Invoke(child.Id) == true)
        {
            return ArmsFull;
        }

        // Who is carried itself in the data's stages carries nobody (the body data give it no strength of its own).
        return KgOf(who) is not null || (StrengthKg is { } strength && kg + (LoadKg?.Invoke(who) ?? 0) > strength(who)) ? TooHeavy : null;
    }

    private string? SetDownRefusal(Inhabitant who, string? targetId)
    {
        if (By(who.Id) is not { } held || (targetId is not null && targetId != held.Child))
        {
            return CarriesNone;
        }

        return PlaceBeside?.Invoke(who.Position) is null ? NoPlace : null;
    }

    private double? KgOf(Inhabitant child) => child.LifeStage is { } stage && _data.KgByStage.TryGetValue(stage, out var kg) ? kg : null;

    private CarriedChild? Of(string childId) => _carried.Find(c => c.Child == childId);

    private CarriedChild? By(string carrierId) => _carried.Find(c => c.Carrier == carrierId);
}
