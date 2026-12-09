using GlassWorld.Contracts;
using GlassWorld.Presentation.Ui;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>Inhabitants and objects of one snapshot by id, built once per screen refresh (review GW3 #146).</summary>
public sealed class SnapshotIndex
{
    /// <summary>Indexes <paramref name="snapshot"/>.</summary>
    public SnapshotIndex(WorldSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Inhabitants = snapshot.Inhabitants.ToDictionary(i => i.Id, StringComparer.Ordinal);
        Objects = snapshot.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
    }

    /// <summary>Inhabitants by id.</summary>
    public IReadOnlyDictionary<string, InhabitantSnapshot> Inhabitants { get; }

    /// <summary>Objects by id.</summary>
    public IReadOnlyDictionary<string, WorldObject> Objects { get; }
}

/// <summary>
/// What an inhabitant is doing, as the screen shows it, without Godot (Marcel W1687, W1691): what kind of
/// target its action has (the clip of a show towards another inhabitant differs from one towards a thing),
/// whom it faces while an action between two inhabitants runs, and a readable line for the inhabitant list
/// and card ("zeigt Bewohner 2: Quellwasser"), never a bare symbol. Reads snapshots only.
/// </summary>
public static class InhabitantActivity
{
    /// <summary>Text key when there is no action.</summary>
    public const string StandingKey = "ui.activity.standing";

    /// <summary>Text key when there is no action but an open question (the inhabitant waits for an idea, B2487).</summary>
    public const string ThinkingKey = "ui.activity.thinking";

    /// <summary>A1784: the activity line with what the inhabitant carries ("{activity} · trägt {thing}").</summary>
    public const string CarryingKey = "ui.activity.carrying";

    /// <summary>
    /// A1784 (Marcel W2231): the type of the thing the inhabitant holds in its hand (AK1a), or null when it holds
    /// nothing or the thing is gone. A thing it is busy with right now (its target) is already named by the line itself.
    /// </summary>
    public static string? CarriedType(InhabitantSnapshot inhabitant, SnapshotIndex index)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(index);
        return inhabitant.Held is { } held && held != inhabitant.TargetId && index.Objects.TryGetValue(held, out var thing) ? thing.TypeId : null;
    }

    /// <summary>
    /// A1784: the activity line, and what the inhabitant carries after it when <paramref name="thingName"/> is given.
    /// With <paramref name="smallThing"/> (English, review GW3 #516) the name starts small inside the sentence: 'carrying wood'.
    /// </summary>
    public static string WithCarrying(string activity, string? thingName, Func<string, string> tr, bool smallThing = false)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(tr);
        if (thingName is null)
        {
            return activity;
        }

        var thing = smallThing && thingName.Length > 0 ? char.ToLowerInvariant(thingName[0]) + thingName[1..] : thingName;
        return Ui.TextFill.Fill(tr(CarryingKey), new Dictionary<string, string>(StringComparer.Ordinal) { ["activity"] = activity, ["thing"] = thing });
    }

    /// <summary>Prefix of the activity texts: <c>ui.activity.&lt;action&gt;[.inhabitant|.inhabitant_topic|.object]</c>.</summary>
    public const string Prefix = "ui.activity.";

    /// <summary>Whether the action of <paramref name="inhabitant"/> aims at another inhabitant, a thing, or nothing.</summary>
    public static AnimationMappingTarget? TargetKind(InhabitantSnapshot inhabitant, IReadOnlyList<InhabitantSnapshot> all)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(all);
        return inhabitant.TargetId is not { } id ? null
            : all.Any(o => o.Id == id) ? AnimationMappingTarget.Inhabitant
            : AnimationMappingTarget.Object;
    }

    /// <summary>
    /// Whether the inhabitant is in a conversation (W1697): its action aims at another inhabitant, another
    /// inhabitant's action aims at it, or the core turns it to someone. Then it neither sits nor bends.
    /// </summary>
    public static bool InConversation(InhabitantSnapshot inhabitant, IReadOnlyList<InhabitantSnapshot> all)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(all);
        return inhabitant.Facing is not null
            || TargetKind(inhabitant, all) == AnimationMappingTarget.Inhabitant
            || all.Any(o => o.TargetId == inhabitant.Id);
    }

    /// <summary>
    /// Where the inhabitant turns its whole body to (B2528, W1691): the position of the inhabitant the core
    /// says it faces (<see cref="InhabitantSnapshot.Facing"/>), or null (the figure faces where it walked).
    /// </summary>
    public static Position? FacePoint(InhabitantSnapshot inhabitant, IReadOnlyList<InhabitantSnapshot> all) => FacePoint(inhabitant, all, null);

    /// <summary>
    /// As <see cref="FacePoint(InhabitantSnapshot, IReadOnlyList{InhabitantSnapshot})"/>, and (W1936, TL #23084) one that
    /// stands - no gait - with an action on a thing turns to that thing: whoever looks at, picks or eats something
    /// looks at it. Walking it faces where it walks.
    /// </summary>
    public static Position? FacePoint(InhabitantSnapshot inhabitant, IReadOnlyList<InhabitantSnapshot> all, IReadOnlyList<WorldObject>? objects)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(all);
        if (inhabitant.Facing is { } id)
        {
            return all.FirstOrDefault(o => o.Id == id)?.Position;
        }

        return inhabitant is { Gait: null, Action: not null, TargetId: { } target } && objects?.FirstOrDefault(o => o.Id == target) is { } thing
            ? thing.Position
            : null;
    }

    /// <summary>
    /// A readable line for what the inhabitant does (W1687): the most specific text the catalog has for its
    /// action and target (with the other inhabitant's name and what it is about, or the thing's name), then
    /// the action alone, then the action's name; without an action "is thinking" while a question is open,
    /// else "is standing". <paramref name="tr"/> translates a key and returns the key itself when it is unknown;
    /// <paramref name="nameOf"/> gives the shown name of an inhabitant id (the screen's own, names come with B9).
    /// </summary>
    /// <remarks>A1500: <c>thingName</c> is the name of a kind of thing (<see cref="ThingNames.Of"/>); null = the vocabulary's.</remarks>
    public static string Describe(InhabitantSnapshot inhabitant, SnapshotIndex index, Func<string, string> tr, Func<string, string> nameOf, Func<string, string>? thingName = null)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(tr);
        ArgumentNullException.ThrowIfNull(nameOf);
        if (inhabitant.Action is not { } action)
        {
            return tr(inhabitant.OpenQuestionIds.Count > 0 ? ThinkingKey : StandingKey);
        }

        string? other = null;
        string? thingType = null;
        if (inhabitant.TargetId is { } id)
        {
            if (index.Inhabitants.ContainsKey(id))
            {
                other = id;
            }
            else if (index.Objects.TryGetValue(id, out var thing))
            {
                thingType = thing.TypeId;
            }
        }

        return Line(action, other, inhabitant.Topic, thingType, tr, nameOf, thingName);
    }

    /// <summary>
    /// The readable line of an action (the list, the card and the diary share it): the most specific text the
    /// catalog has for an action towards another inhabitant (<paramref name="otherId"/>, with what it is about,
    /// <paramref name="topic"/>) or towards a thing of type <paramref name="thingType"/>, then the action alone,
    /// then the action's name, else "is standing".
    /// </summary>
    /// <remarks>A1500: <c>thingName</c> is the name of a kind of thing (<see cref="ThingNames.Of"/>); null = the vocabulary's.</remarks>
    public static string Line(string action, string? otherId, string? topic, string? thingType, Func<string, string> tr, Func<string, string> nameOf, Func<string, string>? thingName = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(tr);
        ArgumentNullException.ThrowIfNull(nameOf);
        thingName ??= type => ThingNames.Named(type, tr);
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        var keys = new List<string>();
        if (otherId is not null)
        {
            args["name"] = nameOf(otherId);
            if (topic is not null)
            {
                args["thing"] = thingName(topic);
                keys.Add(Prefix + action + ".inhabitant_topic");
            }

            keys.Add(Prefix + action + ".inhabitant");
        }
        else if (thingType is not null)
        {
            args["thing"] = thingName(thingType);
            keys.Add(Prefix + action + ".object");
        }

        keys.Add(Prefix + action);
        keys.Add(VocabKeys.Action(action));
        foreach (var key in keys)
        {
            var text = tr(key);
            if (!string.Equals(text, key, StringComparison.Ordinal))
            {
                return TextFill.Fill(text, args);
            }
        }

        return tr(StandingKey);
    }
}
