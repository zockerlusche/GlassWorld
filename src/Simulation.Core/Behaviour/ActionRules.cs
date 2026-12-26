using System.Collections.Frozen;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Behaviour;

/// <summary>Timing of an action in ticks.</summary>
/// <param name="DurationTicks">How long the action takes once started.</param>
/// <param name="ReachM">Distance to the target at which it can start.</param>
/// <param name="RandomNearby">True if an action without a target happens at a random spot nearby.</param>
/// <param name="Offered">False for actions the decider may not offer (the core plans them itself).</param>
/// <param name="Frontier">True if an action without a target happens where the land the inhabitant has not seen yet begins (B2-6 R14).</param>
/// <param name="Gradual">True if the effects work while the action lasts, a share every tick (B2681), instead of at its end.</param>
/// <param name="WakeAfterTicks">Ticks the action has run before a pressing need can cut it short (B2681).</param>
/// <param name="PartnerReachM">Greatest distance of a partner thing from the target (combine, B2687); 0 = no partners.</param>
/// <param name="PartnerOptions">At most this many options with a partner per question; 0 = the action uses its target alone.</param>
/// <param name="Feeds">The partner is fuel for a burning target (A1379), not a thing to combine with.</param>
/// <param name="KnownOnly">Offered only with things the asker already believes something about (R39, GW2 D979).</param>
/// <param name="Holds">When it ends, the inhabitant holds its target (AK1a, D1046 v2).</param>
/// <param name="Releases">When it ends, the inhabitant puts down what it holds (AK1a).</param>
/// <param name="Wears">When it ends, the inhabitant wears its target on the body (K4, B2752).</param>
/// <param name="Unwears">When it ends, the inhabitant takes off what it wears (K4).</param>
/// <param name="HeldProperty">A2806: offered and done only while the inhabitant holds a thing with this TRUE property, used up at the end; null = none.</param>
/// <param name="GiveStages"></param>
/// <param name="FetchWith">A3273: the action (one that holds) that fetches a partner beyond <paramref name="PartnerReachM"/> before the try; null = only partners within reach.</param>
/// <param name="AsleepBelow">A3218: the action may go to a sleeping inhabitant while one of the needs it raises in it is below this; null = never.</param>
public readonly record struct ActionTimingInfo(long DurationTicks, double ReachM, bool RandomNearby, bool Offered = true, bool Frontier = false, bool Gradual = false, long WakeAfterTicks = 0, double PartnerReachM = 0, int PartnerOptions = 0, bool Feeds = false, bool KnownOnly = false, bool Holds = false, bool Releases = false, bool Wears = false, bool Unwears = false, string? HeldProperty = null, IReadOnlyList<string>? GiveStages = null, double? AsleepBelow = null, string? FetchWith = null)
{
    /// <summary>A3148: whether the action hands the thing its option names to the inhabitant it aims at (timing gives).</summary>
    public bool Gives => GiveStages is not null;
}

/// <summary>
/// What actions do (content/effects/*.json). The effect of an action on a target is decided only by the
/// target's TRUE properties in the <see cref="ObjectCatalog"/> (the world knows the truth); the code knows
/// no action, food or poison by name.
/// </summary>
public sealed class ActionRules
{
    private readonly FrozenDictionary<string, ActionTimingInfo> _timing;
    private readonly FrozenDictionary<string, EffectRule[]> _rules;
    private readonly FrozenDictionary<string, EventEffect[]> _eventEffects;
    private readonly ITypeTruth _catalog;
    private readonly FrozenDictionary<string, SkilledAction> _skilled;

    private ActionRules(FrozenDictionary<string, ActionTimingInfo> timing, FrozenDictionary<string, EffectRule[]> rules, FrozenDictionary<string, EventEffect[]> eventEffects, ITypeTruth catalog, FrozenDictionary<string, SkilledAction>? skilled = null)
    {
        _timing = timing;
        _rules = rules;
        _eventEffects = eventEffects;
        _catalog = catalog;
        _skilled = skilled ?? FrozenDictionary<string, SkilledAction>.Empty;
    }

    /// <summary>A1384 (R18): how the actor's skill level shapes an action - duration and share of tries that work.</summary>
    /// <param name="Skill">The skill.</param>
    /// <param name="Duration">Permille of the duration by level, or null.</param>
    /// <param name="Chance">Permille of tries that work by level, or null.</param>
    public sealed record SkilledAction(string Skill, Curve? Duration, Curve? Chance);

    /// <summary>A1384 (R18): the skill table of an action, or null when the level does not matter for it.</summary>
    public SkilledAction? Skilled(string action) => _skilled.TryGetValue(action, out var skilled) ? skilled : null;

    /// <summary>Actions that have timing data.</summary>
    public IEnumerable<string> Actions => _timing.Keys.Order(StringComparer.Ordinal);

    /// <summary>Actions the decider may offer as options (all with timing except those the core plans itself).</summary>
    public IEnumerable<string> OfferedActions => _timing.Where(t => t.Value.Offered).Select(t => t.Key).Order(StringComparer.Ordinal);

    /// <summary>Builds the rules and checks every id against the vocabularies.</summary>
    /// <param name="files">The effect files (content/effects).</param>
    /// <param name="catalog">Object types and the property vocabulary.</param>
    /// <param name="actions">Action vocabulary.</param>
    /// <param name="needs">Need ids.</param>
    /// <param name="moods">Mood ids.</param>
    /// <param name="ticksPerHour">Ticks per game hour.</param>
    /// <param name="events">Event kinds for <c>event_effects</c>; null = the kinds are not checked (rules built without the event vocabulary).</param>
    /// <param name="traits">Trait ids an inhabitant has (effects of kind trait, D1086); null = not checked.</param>
    /// <param name="marks">A3161: mark ids (vocabulary mark) a rule's <c>marks</c> may name; null = the marks are not checked (rules built without the mark vocabulary, like events).</param>
    public static ActionRules Create(IEnumerable<ActionEffects> files, ObjectCatalog catalog, Vocabulary actions, IReadOnlySet<string> needs, IReadOnlySet<string> moods, int ticksPerHour, IReadOnlySet<string>? events = null, IReadOnlySet<string>? traits = null, IReadOnlySet<string>? marks = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(actions);
        var actionIds = actions.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var all = files.ToList();
        var timing = new Dictionary<string, ActionTimingInfo>(StringComparer.Ordinal);
        var skilled = new Dictionary<string, SkilledAction>(StringComparer.Ordinal);
        foreach (var t in all.SelectMany(f => f.Actions))
        {
            Require(t.Skill is not null || (t.DurationByLevel is null && t.ChanceByLevel is null), $"action '{t.Action}' has a table by level but no skill");
            if (t.Skill is { } skill && (t.DurationByLevel is not null || t.ChanceByLevel is not null))
            {
                skilled[t.Action] = new SkilledAction(skill, t.DurationByLevel is { } d ? new Curve(d) : null, t.ChanceByLevel is { } c ? new Curve(c) : null);
            }

            Require(actionIds.Contains(t.Action), $"timing for unknown action '{t.Action}'");
            Require(
                t.Destination != ActionTimingDestination.Frontier || actions.Entries.First(e => e.Id == t.Action).Target is null or VocabularyEntryTarget.None,
                $"action '{t.Action}' has a target, so it cannot happen at the frontier");
            Require(
                t.Partners is null || actions.Entries.First(e => e.Id == t.Action).Target == VocabularyEntryTarget.Object,
                $"action '{t.Action}' has partners, so it needs an object target");
            // A2806 (B2481): an animal is never taken into the hand, worn or put down - it is no thing.
            Require(
                actions.Entries.First(e => e.Id == t.Action).Target != VocabularyEntryTarget.Creature || (t.Holds != true && t.Releases != true && t.Wears != true && t.Unwears != true),
                $"action '{t.Action}' takes an animal as its target, so it cannot hold, put down, wear or take off its target");
            Require(t.Gives is null || actions.Entries.First(e => e.Id == t.Action).Target == VocabularyEntryTarget.Inhabitant,
                $"action '{t.Action}' gives, so its target is an inhabitant (the receiver)");
            Require(t.HeldProperty is null || catalog.PropertyVocabulary.Contains(t.HeldProperty), $"action '{t.Action}': held_property '{t.HeldProperty}' is no property of the catalog");
            Require(timing.TryAdd(t.Action, new ActionTimingInfo(Math.Max(1, (long)t.DurationMinutes * ticksPerHour / 60), t.ReachM, t.Destination == ActionTimingDestination.Random_nearby, t.DeciderOption ?? true, t.Destination == ActionTimingDestination.Frontier, t.Gradual ?? false, (long)(t.WakeAfterMinutes ?? 0) * ticksPerHour / 60, t.Partners?.ReachM ?? 0, t.Partners?.MaxOptions ?? 0, t.Partners?.Feeds ?? false, t.Partners?.KnownOnly ?? false, t.Holds ?? false, t.Releases ?? false, t.Wears ?? false, t.Unwears ?? false, t.HeldProperty, t.Gives is { } gives ? [.. gives.ReceiveStages] : null, t.AsleepBelow, t.Partners?.FetchWith)), $"timing for '{t.Action}' defined twice");
        }

        // A3273: a partner is fetched with an action that takes its target into the hand.
        foreach (var (action, info) in timing)
        {
            Require(info.FetchWith is null || (timing.TryGetValue(info.FetchWith, out var fetch) && fetch.Holds && !info.Feeds),
                $"action '{action}': partners.fetch_with '{info.FetchWith}' needs an action with timing that holds its target (and no feeds)");
        }

        foreach (var rule in all.SelectMany(f => f.Rules))
        {
            Require(timing.ContainsKey(rule.Action), $"effect rule for action '{rule.Action}' without timing");
            // A2806: effect rules read the target's thing properties; an animal has none (its own effects come with A2806 PR2).
            Require(actions.Entries.First(e => e.Id == rule.Action).Target != VocabularyEntryTarget.Creature, $"effect rule for action '{rule.Action}', which takes an animal as its target");
            Require(rule.RequiresProperty is null || catalog.PropertyVocabulary.Contains(rule.RequiresProperty), $"effect rule uses unknown property '{rule.RequiresProperty}'");
            Require(rule.RequiresAlso is null || (rule.RequiresProperty is not null && catalog.PropertyVocabulary.Contains(rule.RequiresAlso)), $"effect rule for '{rule.Action}': requires_also '{rule.RequiresAlso}' needs a requires_property and a known property");
            // A3265: one of several properties (portable or building_material), on a rule without requires_property.
            Require(rule.RequiresAny is null || (rule.RequiresProperty is null && rule.RequiresAny.All(catalog.PropertyVocabulary.Contains)), $"effect rule for '{rule.Action}': requires_any needs known properties and no requires_property");
            Require(rule.ExcludesAny is null || rule.ExcludesAny.All(catalog.PropertyVocabulary.Contains), $"effect rule for '{rule.Action}': excludes_any needs known properties");
            // A3161: a mark is of the mark vocabulary (never a property of the type), left on a thing - so the action takes an object.
            Require(rule.Marks is null || (marks?.Contains(rule.Marks) != false && actions.Entries.First(e => e.Id == rule.Action).Target == VocabularyEntryTarget.Object),
                $"effect rule for '{rule.Action}': marks '{rule.Marks}' needs a known mark (vocabulary mark) and an action with an object target");
            foreach (var effect in rule.Effects)
            {
                Require(Known(effect), $"effect on unknown {effect.Kind} '{effect.Id}'");
            }
        }

        foreach (var onEvent in all.SelectMany(f => f.EventEffects ?? []))
        {
            Require(events is null || events.Contains(onEvent.Event), $"event effect for unknown event '{onEvent.Event}'");
            foreach (var effect in onEvent.Effects)
            {
                Require(Known(effect), $"event effect on unknown {effect.Kind} '{effect.Id}'");
                Require(effect.ListenerShare is null && effect.ListenerOnly != true, $"event effect of '{onEvent.Event}' has a listener_share or listener_only (an event has no listener)");
            }
        }

        bool Known(Effect effect) => effect.Kind switch
        {
            EffectKind.Need => needs.Contains(effect.Id),
            EffectKind.Mood => moods.Contains(effect.Id),
            EffectKind.Trait => traits is null || traits.Contains(effect.Id),
            _ => true,
        };

        var rules = all.SelectMany(f => f.Rules)
            .GroupBy(r => r.Action, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.OrderBy(r => r.RequiresProperty ?? string.Empty, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var eventEffects = all.SelectMany(f => f.EventEffects ?? [])
            .GroupBy(e => e.Event, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        return new ActionRules(timing.ToFrozenDictionary(StringComparer.Ordinal), rules, eventEffects, catalog, skilled.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>
    /// The same rules judged against another type truth (the world's catalog with runtime types). Cheap:
    /// the rule tables are shared.
    /// </summary>
    public ActionRules WithTruth(ITypeTruth truth)
    {
        ArgumentNullException.ThrowIfNull(truth);
        return new ActionRules(_timing, _rules, _eventEffects, truth, _skilled);
    }

    /// <summary>
    /// A3273: the properties a thing must truly have for one of the action's rules to apply (requires_property and requires_any)
    /// - what an inhabitant has to believe false of all of them to think the action can do nothing with that thing.
    /// </summary>
    public IReadOnlyList<string> RequiredProperties(string action) =>
        [.. Rules(action).SelectMany(r => r.RequiresProperty is { } p ? new[] { p } : r.RequiresAny?.ToArray() ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Timing of an action.</summary>
    public ActionTimingInfo Timing(string action) =>
        _timing.TryGetValue(action, out var timing) ? timing : throw new KeyNotFoundException($"No timing for action '{action}'.");

    /// <summary>True if the action has timing data (it can be done).</summary>
    public bool HasTiming(string action) => _timing.ContainsKey(action);

    /// <summary>
    /// A3218 (GWTL #54382): whether the action may go to (and be done on) a listener with these needs (<paramref name="listenerNeeds"/>) while it sleeps - one of
    /// the needs the action raises in a listener (need effects with listener_only or a listener_share) is below the action's
    /// asleep_below. Without asleep_below never (B2466: nobody addresses a sleeper). A3220: <paramref name="asSeen"/> gives what one
    /// sees of a need (its sign) in place of the need itself; null for a listener that shows no signs.
    /// </summary>
    public bool ToSleeper(string action, IReadOnlyDictionary<string, double> listenerNeeds, Func<string, double?>? asSeen = null)
    {
        ArgumentNullException.ThrowIfNull(listenerNeeds);
        return Timing(action).AsleepBelow is { } below
            && Rules(action).SelectMany(r => r.Effects).Any(e => e.Kind == EffectKind.Need && (e.ListenerOnly == true || e.ListenerShare is > 0)
                && listenerNeeds.TryGetValue(e.Id, out var value) && (asSeen?.Invoke(e.Id) ?? value) < below);
    }

    /// <summary>True if the action has rules that need a target.</summary>
    public bool NeedsTarget(string action) => Rules(action).Any(r => r.RequiresProperty is not null);

    /// <summary>All rules of an action (target property rules in property order).</summary>
    public IReadOnlyList<EffectRule> Rules(string action) => _rules.TryGetValue(action, out var rules) ? rules : [];

    /// <summary>
    /// The rules that apply to <paramref name="action"/> on an object of <paramref name="targetTypeId"/>:
    /// rules without a required property always, the others only if the target truly has the property (and the
    /// second one, requires_also, B2668: e.g. only a made thing), and never to a target with a property of excludes_any (A3279:
    /// a rooted tree is no building part).
    /// </summary>
    public IReadOnlyList<EffectRule> Applying(string action, string? targetTypeId) =>
        [.. Rules(action).Where(r => (r.RequiresProperty is null
            || (targetTypeId is not null && _catalog.HasProperty(targetTypeId, r.RequiresProperty)))
            && (r.RequiresAlso is null || (targetTypeId is not null && _catalog.HasProperty(targetTypeId, r.RequiresAlso)))
            && (r.RequiresAny is not { Count: > 0 } any || (targetTypeId is not null && any.Any(p => _catalog.HasProperty(targetTypeId, p))))
            && (r.ExcludesAny is not { Count: > 0 } excluded || targetTypeId is null || !excluded.Any(p => _catalog.HasProperty(targetTypeId, p))))];

    /// <summary>
    /// The effects a reported core event has on the inhabitant it is about (data: <c>event_effects</c>, W1744),
    /// in data order: every entry of the kind whose <c>detail_ends_with</c> is absent or ends the event's detail.
    /// </summary>
    public IEnumerable<Effect> EventEffects(string kind, string? detail)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return _eventEffects.TryGetValue(kind, out var entries)
            ? entries.Where(e => e.DetailEndsWith is null || (detail is not null && detail.EndsWith(e.DetailEndsWith, StringComparison.Ordinal))).SelectMany(e => e.Effects)
            : [];
    }

    private static void Require(bool condition, string problem)
    {
        if (!condition)
        {
            throw new InvalidDataException("Action effects: " + problem + ".");
        }
    }
}
