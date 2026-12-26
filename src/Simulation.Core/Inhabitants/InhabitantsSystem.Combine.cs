using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// B2687 (A1451 part 1, plan D932): using things together. What comes of it is the world's truth: the
/// combination rules of the data, matched by the TRUE properties of the things (never by their names),
/// so found and invented things take part without code. The core checks only what the spec asks (R39):
/// the things are there and within reach; it never judges whether a try makes sense.
/// </summary>
public sealed partial class InhabitantsSystem
{
    /// <summary>
    /// Combination rules judged against the world's type truth (set by the host); null = using things
    /// together has no result (the action still takes its time and is remembered as without effect).
    /// </summary>
    public CombinationRuleSet? Combinations { get; set; }

    /// <summary>
    /// A1533: the actor's level of a skill (inhabitant id, skill id; set by the host to the skill levels), for a rule whose
    /// success depends on it (fire by friction); null = such a rule always works.
    /// </summary>
    public Func<string, string, double>? SkillLevel { get; set; }

    /// <summary>
    /// A1384 (GWTL #48395): practice by a rule's try (inhabitant, skill, gain, tick) - set by the host to the skill levels;
    /// null = rules practise nothing of their own.
    /// </summary>
    public Action<string, string, double, long>? Practise { get; set; }

    /// <summary>
    /// What comes of things put together that no combination rule fits (B2687 K2: processing rules,
    /// the world's judged rules, a job for an unknown try); set by the host. Returns whether anything
    /// came of it. Null = nothing.
    /// </summary>
    public Func<World, Inhabitant, string, IReadOnlyList<WorldObject>, bool>? Processing { get; set; }

    /// <summary>
    /// B5 R45: whether a thing lacks one of its true properties right now (wet fuel does not burn); set by the
    /// host from the fire data. Null = things always have their true properties.
    /// </summary>
    public Func<World, WorldObject, string, bool>? Lacks { get; set; }

    /// <summary>
    /// Feeding a fire (A1379): the target, the fuel; returns whether it burns longer now. Set by the host
    /// from the fires; null = feeding does nothing.
    /// </summary>
    public Func<World, Inhabitant, string, string, bool>? Feeding { get; set; }

    /// <summary>A3272: the key of the kinds of a try - its target and the partners that are still there.</summary>
    private string KindsOfTry(WorldObject target, IReadOnlyList<string> partners)
    {
        var kinds = new List<string>(partners.Count + 1) { target.TypeId };
        foreach (var id in partners)
        {
            if (_objects.TryGet(id, out var partner))
            {
                kinds.Add(partner.TypeId);
            }
        }

        return TriedInVain.KindsOf(kinds);
    }

    /// <summary>
    /// A3272 (GWTL #56186, D4787): a try that was carried out to its end keeps, for the inhabitant, whether these kinds brought
    /// nothing - until forgotten (data: repetition.fruitless.forget_hours) or until they bring something; then it is gone. A try
    /// cancelled on the way (the partner gone, out of reach) never gets here and counts for nothing. Its own experience only:
    /// the offer puts such kinds behind the untried ones, it never takes them away.
    /// </summary>
    private void RememberTry(World world, Inhabitant inhabitant, string action, string kinds, bool made)
    {
        if (inhabitant.TriedInVain.Count > 0)
        {
            inhabitant.TriedInVain.RemoveAll(t => t.Until <= world.Tick || (t.Action == action && t.Kinds == kinds));
        }

        if (!made && _brain.Weights.Repetition?.Fruitless is { } fruitless)
        {
            inhabitant.TriedInVain.Add(new TriedInVain(action, kinds, world.Tick + Math.Max(1, (long)Math.Round(fruitless.ForgetHours * _ticksPerHour))));
        }
    }

    /// <summary>
    /// Whether every partner thing of the activity is still there, is not the target itself, appears once
    /// and lies within the action's partner reach of the target - or is in the actor's hand or held container: what it holds
    /// comes along (B2578, A3272). Its place follows the actor only after the walk step of the tick, so on arrival it would
    /// still lie where the actor was a minute ago. True for activities without partners.
    /// </summary>
    private bool PartnersReady(Inhabitant actor, Activity activity, WorldObject? target)
    {
        if (activity.Partners is not { Count: > 0 } partners)
        {
            return true;
        }

        if (target is null || partners.Distinct(StringComparer.Ordinal).Count() != partners.Count)
        {
            return false;
        }

        var reach = _actions.HasTiming(activity.Action) ? _actions.Timing(activity.Action).PartnerReachM : 0;
        foreach (var id in partners)
        {
            if (id == target.Id || !_objects.TryGet(id, out var partner))
            {
                return false;
            }

            if (actor.Held != id && !actor.Carried.Contains(id) && Distance(target.Position, partner.Position) > reach)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Applies the first combination rule (rule-id order) that fits the action and the things - the target
    /// and its partners in entity-id order, so the same things give the same assignment in every run and in
    /// replays. The new things lie at the target's place (beside the actor, GW3 D990); the rule's consumed inputs are used up. The actor
    /// experiences the true properties of what came of it, and the world reports it (memory, chronicle).
    /// Returns whether anything came of it; nothing fitting is an outcome too (without effect, so the
    /// repetition guard lets the same try rest, W1696).
    /// </summary>
    private bool Combine(World world, Inhabitant inhabitant, Activity activity, WorldObject target)
    {
        if (Combinations is not { } rules)
        {
            return false;
        }

        var things = new List<WorldObject>(activity.Partners!.Count + 1) { target };
        foreach (var id in activity.Partners!)
        {
            if (_objects.TryGet(id, out var partner))
            {
                things.Add(partner);
            }
        }

        things.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        var types = things.Select(t => t.TypeId).ToList();
        var matches = Lacks is { } lacks ? rules.Match(activity.Action, types, (i, p) => lacks(world, things[i], p)) : rules.Match(activity.Action, types);
        if (matches.Count == 0 && Lacks is not null && rules.Match(activity.Action, types).Count > 0)
        {
            // A known rule that needs what the things lack right now (wet grass and a spark): nothing comes of it,
            // and it is no unknown try for the judge either.
            return false;
        }

        if (matches.Count == 0)
        {
            // No combination: maybe a processing (the target first, as the inhabitant chose it).
            var tried = things.OrderBy(t => t.Id == target.Id ? 0 : 1).ToList();
            return Processing?.Invoke(world, inhabitant, activity.Action, tried) ?? false;
        }

        var (rule, assignment) = matches[0];

        // A1384: the try practises the rule's skill, whether it works or not.
        if (rule.Practises is { } practises)
        {
            Practise?.Invoke(inhabitant.Id, practises.Skill, practises.Gain, world.Tick);
        }

        if (rule.SuccessBySkill is { } success && SkillLevel is { } levelOf)
        {
            // A1533 (D711: fire by friction - long, dependent on skill): only a share of the tries works, by the actor's
            // level; a failed try changes nothing. A roll of the seed, actor, things and tick: the same in a replay.
            var chance = new Behaviour.Curve(success.PermilleByLevel).At(levelOf(inhabitant.Id, success.Skill)) / 1000.0;
            if (TryRoll(world.Seed, inhabitant.Id + "|" + rule.Id + "|" + string.Join(",", things.Select(t => t.Id)), world.Tick) >= chance)
            {
                return false;
            }
        }

        foreach (var slot in rule.Consumes.Distinct().Order())
        {
            _objects.UseUp(things[assignment[slot]].Id); // A3232: of a jug of water one use, not all of it
        }

        foreach (var typeId in rule.Creates)
        {
            // Where the things were put together (the target's place), not under the actor's feet (GW3 D990).
            var made = _objects.Spawn(typeId, target.Position);
            ExperienceMade(world.Tick, inhabitant, activity.Action, made.TypeId, _objects.Catalog.TrueProperties(made.TypeId));
            Report(new WorldEvent(Combined, world.Tick, inhabitant.Id, activity.Action, made.Id) { TargetType = made.TypeId, Detail = rule.Id });
        }

        return true;
    }

    /// <summary>A1533: a deterministic roll in [0, 1) from the seed, a key and the tick (FNV-1a, no random stream).</summary>
    private static double TryRoll(ulong seed, string key, long tick)
    {
        var hash = 14695981039346656037UL ^ seed;
        foreach (var c in key)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        hash = (hash ^ (ulong)tick) * 1099511628211UL;
        hash ^= hash >> 29;
        return (hash % 1_000_000UL) / 1_000_000.0;
    }
}
