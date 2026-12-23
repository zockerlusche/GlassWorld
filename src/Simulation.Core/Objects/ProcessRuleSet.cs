using System.Collections.Frozen;
using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Objects;

/// <summary>
/// A processing rule that fits a try: <see cref="Inputs"/> = for each input of the rule the index of the
/// thing in the try, <see cref="Tool"/> = the index of the thing used as the tool, or null.
/// </summary>
public sealed record ProcessMatch(ProcessRule Rule, IReadOnlyList<int> Inputs, int? Tool);

/// <summary>
/// A3208 PR B (D4746): what one believes of a material - the properties one holds true and those one holds false.
/// What one has no belief about is in neither.
/// </summary>
public sealed record BelievedMaterial(FrozenSet<string> True, FrozenSet<string> False)
{
    /// <summary>Nothing believed either way.</summary>
    public static BelievedMaterial Nothing { get; } = new(FrozenSet<string>.Empty, FrozenSet<string>.Empty);
}

/// <summary>A3208 PR B (D4746): how a step of a plan stands by what the inventor believes (<see cref="ProcessRuleSet.BelievedPossible"/>).</summary>
public enum BeliefFit
{
    /// <summary>A rule of the step's process fits what is believed true.</summary>
    Possible,

    /// <summary>No rule of the process can apply here (none in the data, as for bind, cut and soak today): nothing to check against - it counts as possible, and the caller counts it.</summary>
    NoRule,

    /// <summary>A rule would fit if what is not known were so - no belief is in the way, something is just not known ('weiss nichts darueber').</summary>
    NotKnown,

    /// <summary>Every rule is ruled out by a belief: a needed property believed false or a forbidden one believed true ('glaubt, dass es nicht so ist').</summary>
    BelievedNot,
}

/// <summary>
/// The basic processing rules of the data (content/processes/rules.json, B2537) as the core applies them
/// to a combine trial (B2687 K2, D932): two things put together, the target first. Inputs and tool match by
/// TRUE properties, never by type names. Of several fitting rules the most specific wins (schema: more
/// inputs, more required properties, a tool, a heat condition; then the id). Rules that need heat do not
/// apply until the heat sources are known (A1574); rules above the world's tech level never apply.
/// </summary>
public sealed class ProcessRuleSet
{
    /// <summary>The most candidate processes the contract allows (D1025, GW2 #25006).</summary>
    public const int ContractMaxCandidates = 16;

    /// <summary>
    /// At most this many candidate processes go to the judge: <c>physics.max_candidates</c> of the data, else 8.
    /// Large enough for every process physics allows, so the ranking by our data rules only orders them and never
    /// decides which ones the judge sees (D1025).
    /// </summary>
    public int MaxCandidates => Math.Clamp(_physics?.MaxCandidates ?? 8, 1, ContractMaxCandidates);

    private readonly IReadOnlyList<ProcessRule> _rules;
    private IReadOnlyList<string> _processes = [];
    private Physics? _physics;
    private readonly IReadOnlyList<string> _techLevels;
    private readonly int _worldTech;

    /// <summary>A2403: how what a process made hot cools down (data cooling); null = nothing cools.</summary>
    public Cooling? Cooling { get; private init; }

    /// <summary>A3208 (D4694 Nr. 11): game hours before a try whose answer was refused asks again; null = at the next try.</summary>
    public double? RefusedAskAgainHours { get; private init; }

    private ProcessRuleSet(IReadOnlyList<ProcessRule> rules, IReadOnlyList<string> techLevels, string worldTechLevel, IReadOnlyList<string> heatLevels)
    {
        HeatLevels = heatLevels;
        _rules = rules;
        _techLevels = techLevels;
        _worldTech = IndexOf(techLevels, worldTechLevel);
        TechLevel = worldTechLevel;
    }

    /// <summary>The world's tech level (content/invention/settings.json), sent with a job.</summary>
    public string TechLevel { get; }

    /// <summary>The heat levels, lowest first (B2700).</summary>
    public IReadOnlyList<string> HeatLevels { get; }

    /// <summary>A1579 (B4b K6): how a burning thing's heat rises by what stands near it (an oven, a furnace); empty = none.</summary>
    public IReadOnlyList<HeatRaise> HeatRaise { get; private init; } = [];

    /// <summary>The process verb of a rule, or null for a rule this set does not have (D1096 #4: milestones by verb).</summary>
    public string? ProcessOf(string ruleId) => _rules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.Ordinal))?.Process;

    /// <summary>
    /// What a step of a plan makes of its materials by the data's rules (D1097): the most specific rule of the step's process
    /// that fits them - two materials as a pair, or one alone - at the given tech level and any heat (a plan does not say how
    /// hot; the tech level bounds what it can reach). The result is the target's properties with the rule's additions and
    /// removals, and which materials the step worked on - its target and what it uses up (review GW2 #424: the others stay
    /// as they are); null when no rule fits.
    /// </summary>
    public (FrozenSet<string> Made, IReadOnlyList<int> Worked)? StepResult(string process, IReadOnlyList<FrozenSet<string>> materials, int? worldTech)
    {
        ArgumentNullException.ThrowIfNull(materials);
        if (StepFit(process, materials, worldTech) is not { } fit)
        {
            return null;
        }

        var (rule, inputs) = fit;

        var worked = rule.Result.Consumes.Where(i => i < inputs.Count).Select(i => inputs[i]).Append(inputs[0]).Distinct().ToList();
        return (Made(rule, materials[inputs[0]]), worked);
    }

    /// <summary>The most specific rule of a step's process that fits its materials (as <see cref="StepResult"/> takes them) and which material is which input, or null.</summary>
    private (ProcessRule Rule, IReadOnlyList<int> Inputs)? StepFit(string process, IReadOnlyList<FrozenSet<string>> materials, int? worldTech)
    {
        var hottest = HeatLevels.Count - 1;
        foreach (var rule in _rules)
        {
            if (!string.Equals(rule.Process, process, StringComparison.Ordinal) || !Applies(rule, worldTech, hottest))
            {
                continue;
            }

            if (materials.Count >= 2 && Fit(rule, [materials[0], materials[1]]) is { } pair)
            {
                return (rule, pair.Inputs);
            }

            if (materials.Count >= 1 && rule.Inputs.Count == 1 && rule.Tool is null && FitsOne(rule, materials[0]))
            {
                return (rule, [0]);
            }
        }

        return null;
    }

    private static FrozenSet<string> Made(ProcessRule rule, FrozenSet<string> target) =>
        target.Union(rule.Result.AddProperties, StringComparer.Ordinal).Except(rule.Result.RemoveProperties, StringComparer.Ordinal).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// A3208 PR B (D4746, GWTL #55287/#55288, B2578 'kann er darauf kommen'): how each step of a plan stands by what the
    /// inventor believes of its starting materials. A step is judged as <see cref="StepResult"/> judges it by the truth, but
    /// on beliefs (<see cref="BeliefFit"/>). A material a fitting earlier step worked on carries what that step made of it,
    /// so a property the plan itself makes (shaped, dried) is never missing: beliefs are asked of starting materials only,
    /// each once. Only the reason may go back to the inventor, never which property or material is missing (D4746 Nr. 6).
    /// </summary>
    /// <param name="steps">The plan's steps in order: each its process and its materials (target first).</param>
    /// <param name="belief">What the inventor believes of a starting material.</param>
    /// <param name="worldTech">The tech level as for <see cref="StepResult"/>.</param>
    public IReadOnlyList<BeliefFit> BelievedPossible(IReadOnlyList<(string Process, IReadOnlyList<string> Materials)> steps, Func<string, BelievedMaterial> belief, int? worldTech)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(belief);
        var current = new Dictionary<string, BelievedMaterial>(StringComparer.Ordinal);
        BelievedMaterial Of(string material)
        {
            if (!current.TryGetValue(material, out var believed))
            {
                believed = belief(material);
                current[material] = believed;
            }

            return believed;
        }

        var hottest = HeatLevels.Count - 1;
        var fits = new List<BeliefFit>(steps.Count);
        foreach (var (process, materials) in steps)
        {
            var rules = _rules.Where(r => string.Equals(r.Process, process, StringComparison.Ordinal) && Applies(r, worldTech, hottest)).ToList();
            var believed = materials.Select(Of).ToList();
            if (rules.Count == 0)
            {
                fits.Add(BeliefFit.NoRule);
            }
            else if (StepFit(process, [.. believed.Select(b => b.True)], worldTech) is { } fit)
            {
                var (rule, inputs) = fit;
                // What the step makes of its target is now what the inventor expects of it - not a belief to be asked for.
                var target = believed[inputs[0]];
                var made = Made(rule, target.True);
                current[materials[inputs[0]]] = new BelievedMaterial(made, target.False.Union(target.True.Except(made)).Except(made).ToFrozenSet(StringComparer.Ordinal));
                fits.Add(BeliefFit.Possible);
            }
            else
            {
                fits.Add(rules.Any(r => Open(r, believed)) ? BeliefFit.NotKnown : BeliefFit.BelievedNot);
            }
        }

        return fits;
    }

    /// <summary>Whether a rule would fit the materials if what is not known were so: no needed property believed false, no forbidden one believed true.</summary>
    private static bool Open(ProcessRule rule, List<BelievedMaterial> materials)
    {
        static bool Fits(PropertyCondition condition, BelievedMaterial material) =>
            !condition.PropertiesAll.Any(material.False.Contains) && !condition.PropertiesNone.Any(material.True.Contains);

        var first = rule.Inputs.ElementAt(0);
        if (materials.Count >= 2)
        {
            foreach (var (a, b) in new[] { (0, 1), (1, 0) })
            {
                if ((rule.Inputs.Count == 2 && rule.Tool is null && Fits(first, materials[a]) && Fits(rule.Inputs.ElementAt(1), materials[b]))
                    || (rule.Inputs.Count == 1 && rule.Tool is { } tool && Fits(first, materials[a]) && Fits(tool, materials[b])))
                {
                    return true;
                }
            }
        }

        return materials.Count >= 1 && rule.Inputs.Count == 1 && rule.Tool is null && Fits(first, materials[0]);
    }

    /// <summary>Rule ids in specificity order.</summary>
    public IEnumerable<string> RuleIds => _rules.Select(r => r.Id);

    /// <summary>Builds and checks the rules against the vocabularies and the catalog.</summary>
    public static ProcessRuleSet Create(ProcessRules data, ObjectCatalog catalog, IReadOnlySet<string> processes, IReadOnlyList<string> techLevels, string worldTechLevel)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(techLevels);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in data.Rules)
        {
            var problems = new List<string>();
            if (!seen.Add(rule.Id))
            {
                problems.Add("id is defined twice");
            }

            if (!processes.Contains(rule.Process))
            {
                problems.Add($"unknown process '{rule.Process}'");
            }

            if (IndexOf(techLevels, rule.TechLevel) < 0)
            {
                problems.Add($"unknown tech level '{rule.TechLevel}'");
            }

            if (rule.HeatMin is { } heat && !data.HeatLevels.Contains(heat, StringComparer.Ordinal))
            {
                problems.Add($"unknown heat level '{heat}'");
            }

            problems.AddRange(Properties(rule).Where(p => !catalog.PropertyVocabulary.Contains(p)).Select(p => $"unknown property '{p}'"));
            if (rule.Result.Produces is { } produces && !catalog.Contains(produces))
            {
                problems.Add($"produces unknown type '{produces}'");
            }

            problems.AddRange(rule.Result.Consumes.Where(i => i >= rule.Inputs.Count).Select(i => $"consumes missing input {i}"));
            if (problems.Count > 0)
            {
                throw new InvalidDataException($"Process rule '{rule.Id}': {string.Join("; ", problems)}.");
            }
        }

        // B2700: a burning type's heat level must be one of the table's.
        foreach (var typeId in catalog.TypeIds)
        {
            if (catalog.Params(typeId).HeatLevel is { } level && !data.HeatLevels.Contains(level, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Object type '{typeId}': unknown heat level '{level}'.");
            }
        }

        // A1579 (B4b K6): a heat raise names known properties and a heat level of the table.
        foreach (var raise in data.HeatRaise ?? [])
        {
            if (raise.PropertiesNear.FirstOrDefault(p => !catalog.PropertyVocabulary.Contains(p)) is { } unknown)
            {
                throw new InvalidDataException($"heat_raise: unknown property '{unknown}'.");
            }

            if (!data.HeatLevels.Contains(raise.RaisesTo, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"heat_raise: unknown heat level '{raise.RaisesTo}'.");
            }
        }

        return new ProcessRuleSet([.. data.Rules.OrderBy(r => r, Specificity.Instance)], techLevels, worldTechLevel, [.. data.HeatLevels])
        {
            HeatRaise = [.. data.HeatRaise ?? []],
            Cooling = data.Cooling,
            RefusedAskAgainHours = data.RefusedAskAgainHours,
            _processes = [.. processes.Order(StringComparer.Ordinal)],
            _physics = data.Physics,
        };
    }

    /// <summary>
    /// The most specific data rule that fits the try (things[0] = target, things[1] = partner, each with
    /// its true properties), or null.
    /// </summary>
    /// <param name="things">The true properties of the things, target first.</param>
    /// <param name="worldTech">The world's reached tech level as a number (A1625); null = the start level of the data.</param>
    /// <param name="heat">The heat level at the try (position in <see cref="HeatLevels"/>), or null.</param>
    /// <param name="heatSource">Index of the thing that is the heat source itself (a fire put together with food), or null.</param>
    public ProcessMatch? Match(IReadOnlyList<FrozenSet<string>> things, int? worldTech = null, int? heat = null, int? heatSource = null)
    {
        ArgumentNullException.ThrowIfNull(things);
        foreach (var rule in _rules)
        {
            if (Applies(rule, worldTech, heat) && Fit(rule, things, heatSource) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// The processes the judge may choose from for an unknown try (B2687 K2): those with a rule of the
    /// right shape for these things (two inputs, or one input and a tool) that can apply here (no heat
    /// needed, tech level reached), by their most specific such rule, each once, at most <see cref="MaxCandidates"/>.
    /// </summary>
    public IReadOnlyList<string> Candidates(int things, int? worldTech = null, int? heat = null, bool withHeatSource = false) =>
        [.. _rules.Where(r => Applies(r, worldTech, heat) && Shaped(r, things, withHeatSource)).Select(r => r.Process).Distinct(StringComparer.Ordinal).Take(MaxCandidates)];

    /// <summary>
    /// The processes the judge may choose from for an unknown try, derived from the data as a whole (TL #23700, GW2
    /// D991): every process of the vocabulary that the judge's physics table does not rule out for these things
    /// (heat processes without heat, needs_any, never_if), most promising first - the most required properties the
    /// things share with a rule of that process (any tech level and shape: the judge may find a new rule), ties by
    /// id - at most <see cref="MaxCandidates"/>. Rules of the data apply before a try ever gets here.
    /// </summary>
    /// <param name="inputs">The true properties of the things the process would work on.</param>
    /// <param name="heat">The heat level at the try, or null.</param>
    public IReadOnlyList<string> CandidatesFor(IReadOnlyList<FrozenSet<string>> inputs, int? heat)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var all = inputs.SelectMany(i => i).ToHashSet(StringComparer.Ordinal);
        var physics = _physics;
        bool Ruled(string process) =>
            (heat is null && physics?.HeatProcesses.Contains(process) == true)
            || (physics?.NeedsAny is { } needs && needs.TryGetValue(process, out var anyOf) && !anyOf.Any(all.Contains))
            || (physics?.NeverIf is { } never && never.TryGetValue(process, out var not) && not.Any(all.Contains));
        // How close a rule of the process comes (GW2 D999): first the conditions (inputs and tool) one of the things
        // fully meets, then the required properties they share - so a rule with many inputs does not win by
        // collecting single properties (two stones: strike and split before bind).
        int Promise(string process) => _rules.Where(r => r.Process == process)
            .Select(r =>
            {
                var conditions = r.Tool is { } tool ? r.Inputs.Append(tool) : r.Inputs;
                var met = MostMet([.. conditions], inputs, 0, new bool[inputs.Count]);
                var shared = conditions.Sum(c => c.PropertiesAll.Count(all.Contains));
                // The share of the rule's conditions met (GW2 D1016): one of two (strike) before one of three (bind).
                var count = conditions.Count();
                return (count == 0 ? 0 : met * 1000 / count * 1000) + shared;
            })
            .DefaultIfEmpty(0).Max();
        return [.. _processes.Where(p => !Ruled(p))
            .Select(p => (Process: p, Promise: Promise(p)))
            .OrderByDescending(p => p.Promise).ThenBy(p => p.Process, StringComparer.Ordinal)
            .Take(MaxCandidates)
            .Select(p => p.Process)];
    }

    /// <summary>
    /// A3206 (D4694 Nr. 5): pass as the world's tech level to let every rule apply whatever its tech level - laws of nature
    /// depend on heat, stuff and tool only, not on what the world has reached.
    /// </summary>
    public const int AnyTech = int.MaxValue;

    /// <summary>The last tech level of the vocabulary (the world's own level when there are none): what the AI judge is told in a world whose laws do not depend on the level (A3206, GWTL #54244).</summary>
    public string HighestTechLevel => _techLevels.Count == 0 ? TechLevel : _techLevels[^1];

    /// <summary>Whether a rule (of the data or found in the world) can apply here: no heat needed, tech level reached.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="worldTech">The world's reached tech level as a number (A1625); null = the start level of the data.</param>
    /// <param name="heat">The heat level at the try (position in <see cref="HeatLevels"/>, B2700), or null = no heat.</param>
    public bool Applies(ProcessRule rule, int? worldTech = null, int? heat = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var hotEnough = rule.HeatMin is null || (heat is { } h && IndexOf(HeatLevels, rule.HeatMin) is var need && need >= 0 && need <= h);
        return hotEnough && IndexOf(_techLevels, rule.TechLevel) is var level && level >= 0 && level <= (worldTech ?? _worldTech);
    }

    /// <summary>The position of a heat level, or -1.</summary>
    public int HeatIndex(string level) => IndexOf(HeatLevels, level);

    /// <summary>
    /// How a rule fits the things: two inputs on both (target first), or one input and a tool (the target
    /// as the input first). Null when it does not fit.
    /// </summary>
    /// <param name="rule">The rule.</param>
    /// <param name="things">The true properties of the things, target first.</param>
    /// <param name="heatSource">Index of the thing that is the heat source (B2700): a rule with one input and no tool then works on the other thing.</param>
    public static ProcessMatch? Fit(ProcessRule rule, IReadOnlyList<FrozenSet<string>> things, int? heatSource = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(things);
        if (things.Count != 2)
        {
            return null;
        }

        if (heatSource is { } source && rule.Inputs.Count == 1 && rule.Tool is null && Fits(rule.Inputs.ElementAt(0), things[1 - source]))
        {
            // Food held to the fire: the fire is the heat, the other thing the input.
            return new ProcessMatch(rule, [1 - source], null);
        }

        int[][] orders = [[0, 1], [1, 0]];
        foreach (var order in orders)
        {
            if (rule.Inputs.Count == 2 && rule.Tool is null
                && Fits(rule.Inputs.ElementAt(0), things[order[0]]) && Fits(rule.Inputs.ElementAt(1), things[order[1]]))
            {
                return new ProcessMatch(rule, order, null);
            }

            if (rule.Inputs.Count == 1 && rule.Tool is { } tool
                && Fits(rule.Inputs.ElementAt(0), things[order[0]]) && Fits(tool, things[order[1]]))
            {
                return new ProcessMatch(rule, [order[0]], order[1]);
            }
        }

        return null;
    }

    private static bool Shaped(ProcessRule rule, int things, bool withHeatSource) =>
        things == 2 && ((rule.Inputs.Count == 2 && rule.Tool is null) || (rule.Inputs.Count == 1 && (rule.Tool is not null || withHeatSource)));

    /// <summary>Whether one input fits a set of true properties (a judged one-input rule against its try).</summary>
    public static bool FitsOne(ProcessRule rule, FrozenSet<string> properties)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Inputs.Count == 1 && rule.Tool is null && Fits(rule.Inputs.ElementAt(0), properties);
    }

    /// <summary>
    /// The most conditions the things can meet, each thing for one condition only (review GW1 #376): the best
    /// assignment, as <see cref="Fit"/> tries both orders. Small: at most four conditions and a few things.
    /// </summary>
    private static int MostMet(List<PropertyCondition> conditions, IReadOnlyList<FrozenSet<string>> things, int from, bool[] used)
    {
        if (from == conditions.Count)
        {
            return 0;
        }

        var best = MostMet(conditions, things, from + 1, used);
        for (var i = 0; i < things.Count; i++)
        {
            if (!used[i] && Fits(conditions[from], things[i]))
            {
                used[i] = true;
                best = Math.Max(best, 1 + MostMet(conditions, things, from + 1, used));
                used[i] = false;
            }
        }

        return best;
    }

    private static bool Fits(PropertyCondition condition, FrozenSet<string> properties) =>
        condition.PropertiesAll.All(properties.Contains) && !condition.PropertiesNone.Any(properties.Contains);

    private static IEnumerable<string> Properties(ProcessRule rule) =>
        rule.Inputs.SelectMany(i => i.PropertiesAll.Concat(i.PropertiesNone))
            .Concat(rule.Tool is { } tool ? tool.PropertiesAll.Concat(tool.PropertiesNone) : [])
            .Concat(rule.Result.AddProperties).Concat(rule.Result.RemoveProperties);

    private static int IndexOf(IReadOnlyList<string> list, string id)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The schema's order: more inputs, more required properties, a tool, a heat condition, then the id.</summary>
    private sealed class Specificity : IComparer<ProcessRule>
    {
        public static readonly Specificity Instance = new();

        public int Compare(ProcessRule? x, ProcessRule? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var c = y.Inputs.Count.CompareTo(x.Inputs.Count);
            if (c == 0)
            {
                c = y.Inputs.Sum(i => i.PropertiesAll.Count).CompareTo(x.Inputs.Sum(i => i.PropertiesAll.Count));
            }

            if (c == 0)
            {
                c = (y.Tool is not null).CompareTo(x.Tool is not null);
            }

            if (c == 0)
            {
                c = (y.HeatMin is not null).CompareTo(x.HeatMin is not null);
            }

            return c != 0 ? c : string.CompareOrdinal(x.Id, y.Id);
        }
    }
}
