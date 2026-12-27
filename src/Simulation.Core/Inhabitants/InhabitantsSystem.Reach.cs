using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// A3321 (GWTL #57785/#58373): how high an inhabitant gets - by its own body, and with a long stiff thing in its hand. What only the
/// held thing gets at falls to the ground. The core lets it happen and tells nobody (B2460, B2543): a thing that hung too high stays
/// so for the routine and the decider until the inhabitant found out itself, or was told, that this kind of thing reaches further.
/// </summary>
public sealed partial class InhabitantsSystem
{
    /// <summary>Event of a thing hanging above the hands that fell because the inhabitant got at it with what it held; also the detail of the ended try.</summary>
    public const string KnockedDown = "knocked_down";

    /// <summary>The length of a type of thing in centimetres (catalogue, invention or what it was made from); null = unknown.</summary>
    public Func<string, int?>? LengthCmOf { get; set; }

    /// <summary>Lets a thing that hangs on its plant fall to the ground (the map); false when it does not hang.</summary>
    public Func<string, bool>? Fell { get; set; }

    /// <summary>How high its hands get standing, in centimetres: by its body (data: reach.by_body), else the same for everybody.</summary>
    public int HandReachCm(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (_model.Reach is not { } reach)
        {
            return 0;
        }

        if (reach.ByBody is { Enabled: true } body && inhabitant.Appearance is { } looks && Looks is { } data)
        {
            foreach (var stage in data.AgeStages)
            {
                if (string.Equals(stage.Id, looks.AgeStage, StringComparison.Ordinal))
                {
                    return (int)(looks.HeightCm * stage.Scale * body.PermilleOfHeight / 1000);
                }
            }
        }

        return reach.HeightCm;
    }

    // How much further what it holds gets in the world's truth: a thing with the data's property, a part of its length.
    private int HeldReachCm(Inhabitant inhabitant, out string? heldType)
    {
        heldType = null;
        if (_model.Reach?.WithHeld is not { Enabled: true } held || inhabitant.Held is not { } id || !_objects.TryGet(id, out var thing)
            || !_objects.Catalog.HasProperty(thing.TypeId, held.Property) || LengthCmOf?.Invoke(thing.TypeId) is not { } length)
        {
            return 0;
        }

        heldType = thing.TypeId;
        return length * held.LengthPermille / 1000;
    }

    // The same as far as it knows: nothing until it found out or was told that this kind of thing reaches further; a mere guess is not enough.
    private int KnownHeldReachCm(Inhabitant inhabitant) =>
        HeldReachCm(inhabitant, out var type) is > 0 and var further && inhabitant.Beliefs.TryGet(type!, _model.Reach!.WithHeld!.Property, out var belief)
            && belief.Value && belief.Source != KnowledgeSources.Guessed ? further : 0;

    // Above the hands for an action that needs them; up in a crown the reach grows by the height climbed.
    private bool AboveHands(Inhabitant inhabitant, string action, WorldObject thing, out int missingCm)
    {
        missingCm = 0;
        if (AboveCm?.Invoke(thing.Id) is not { } above || above <= 0 || !NeedsReach(action))
        {
            return false;
        }

        missingCm = above - HandReachCm(inhabitant) - (UpCm?.Invoke(inhabitant, thing) ?? 0);
        return missingCm > 0;
    }

    // As far as the inhabitant knows (what it is offered): too high for its hands and for what it knows the held thing can do.
    private bool HangsTooHigh(Inhabitant inhabitant, string action, WorldObject thing) =>
        AboveHands(inhabitant, action, thing, out var missing) && missing > KnownHeldReachCm(inhabitant);

    // It stands below and tries: what it holds gets there, the thing falls, and it has seen what this kind of thing is good for.
    private bool KnocksDown(World world, Inhabitant inhabitant, Activity activity, WorldObject target, int missingCm)
    {
        if (HeldReachCm(inhabitant, out var type) < missingCm || type is null || Fell?.Invoke(target.Id) != true)
        {
            return false;
        }

        Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, target.Id) { Detail = KnockedDown });
        Report(new WorldEvent(KnockedDown, world.Tick, inhabitant.Id, activity.Action, target.Id) { TargetType = target.TypeId, Detail = type });
        Experience(world.Tick, inhabitant, activity.Action, type, [_model.Reach!.WithHeld!.Property]);
        CountRepeat(world, inhabitant, activity, changed: true);
        inhabitant.Unreached.RemoveAll(u => u.TargetId == target.Id);
        inhabitant.Activity = null;
        return true;
    }
}
