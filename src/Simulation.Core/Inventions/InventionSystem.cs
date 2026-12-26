using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inventions;

/// <summary>An open wish to invent something (D471 stage 1), waiting for its job.</summary>
/// <param name="InhabitantId">Who wants it.</param>
/// <param name="Want">Need (vocabulary id) without a solution.</param>
/// <param name="RequestId">Current job (new attempt = new id).</param>
/// <param name="SinceTick">Tick the wish arose.</param>
/// <param name="Materials">Types sent as perceived materials with the current job (the final check uses them).</param>
/// <param name="RetryAtTick">Set after a retryable error: the wish is sent again at this tick.</param>
/// <param name="IdeaId">The inhabitant's own ripe idea the wish came from (B2687, trigger idea), or null.</param>
/// <param name="Believed">
/// A3262: what the inventor believed of the materials when the job was sent (true and false properties per type), to count
/// at the answer which steps it could come to by its own beliefs; null in saves from before and without process rules.
/// </param>
public sealed record OpenWant(string InhabitantId, string Want, string RequestId, long SinceTick, IReadOnlyList<string> Materials, long? RetryAtTick, string? IdeaId = null, IReadOnlyList<WantBelief>? Believed = null);

/// <summary>A3262: what an inventor believed of one material when its wish was sent - the properties held true and false.</summary>
/// <param name="Type">The material's type.</param>
/// <param name="True">Properties believed true, in ordinal order.</param>
/// <param name="False">Properties believed false, in ordinal order.</param>
public sealed record WantBelief(string Type, IReadOnlyList<string> True, IReadOnlyList<string> False);

/// <summary>An invention that passed the final check and is now a runtime type of the world.</summary>
/// <param name="TypeId">Runtime type id (deterministic from the request id).</param>
/// <param name="RequestId">Job that produced it.</param>
/// <param name="InhabitantId">Inventor.</param>
/// <param name="Tick">Tick it entered the world.</param>
/// <param name="InventionJson">The approved <c>Invention</c> record as received (contract JSON).</param>
/// <param name="SoundJson">The guard's sound decision, if any (contract JSON).</param>
public sealed record InventionRecord(string TypeId, string RequestId, string InhabitantId, long Tick, string InventionJson, string? SoundJson)
{
    /// <summary>
    /// A3206: what the core measured of the thing when its plan was accepted - kept, never measured again, so changed limits
    /// do not change a loaded world; null before (or without a plan, or in a world of the old laws).
    /// </summary>
    public Derived? Derived { get; init; }
}

/// <summary>What the UI needs about an invention (name in both languages, category).</summary>
/// <param name="TypeId">Runtime type id.</param>
/// <param name="Name">Generated name, DE and EN.</param>
/// <param name="Category">Object or building.</param>
/// <param name="Purpose">Action it is made for.</param>
/// <param name="InhabitantId">Inventor.</param>
/// <param name="Tick">Tick it entered the world.</param>
/// <param name="SoundFile">Its own sound from the sound model (file name in the service's output folder), or null: then the game takes the base library by the description (D471 D7).</param>
/// <param name="SoundDescription">The rule guard's sound description, or null when it needs no sound.</param>
public sealed record InventionInfo(string TypeId, LocalizedName Name, InventionCategory Category, string Purpose, string InhabitantId, long Tick, string? SoundFile = null, string? SoundDescription = null)
{
    /// <summary>The base function it was mapped to (D827 R31), or null; for log, prompt and UI only - no rule branches on it (D1022).</summary>
    public string? BaseFunction { get; init; }
}

/// <summary>Runtime types of the world (inventions) for UI and later systems.</summary>
public interface IRuntimeCatalog
{
    /// <summary>The invention behind a runtime type, or null for content types.</summary>
    InventionInfo? Invention(string typeId);

    /// <summary>All inventions in type id order.</summary>
    IReadOnlyList<InventionInfo> Inventions { get; }
}

/// <summary>Complete state of the invention system (save games).</summary>
/// <param name="Counter">Request counter.</param>
/// <param name="Below">Since which tick a need of an inhabitant has been below the threshold ("inhabitant|need").</param>
/// <param name="Cooldowns">Tick until which an inhabitant does not wish again for a need ("inhabitant|need") or out of an idea ("inhabitant|#idea"); the inhabitant alone (saves before A3238) = for any.</param>
/// <param name="Wants">Open wishes.</param>
/// <param name="Inventions">Inventions in type id order.</param>
/// <param name="Log">Job log.</param>
/// <param name="Builds">Building tasks (null in save games from before building).</param>
/// <param name="FirstUsed">Runtime types already used once.</param>
/// <param name="Sounds">Sound jobs of inventions and their results.</param>
/// <param name="Images">Picture jobs of inventions and their results (A1564); null in saves from before.</param>
public sealed record InventionState(
    long Counter,
    IReadOnlyList<KeyValuePair<string, long>> Below,
    IReadOnlyList<KeyValuePair<string, long>> Cooldowns,
    IReadOnlyList<OpenWant> Wants,
    IReadOnlyList<InventionRecord> Inventions,
    IReadOnlyList<DecisionLogEntry> Log,
    IReadOnlyList<BuildTask>? Builds = null,
    IReadOnlyList<string>? FirstUsed = null,
    IReadOnlyList<SoundTask>? Sounds = null,
    IReadOnlyList<ImageTask>? Images = null);

/// <summary>
/// Inventions in the core (D471 D5, a world system): a lasting lack becomes a wish, the wish becomes an
/// <c>invention</c> job, and the result passes the core's final check before it becomes a runtime type
/// with the true properties it introduces. Without a job port the system is dormant (no AI, no wishes).
/// Without an answer the wish stays open (B2487); there is never a substitute result. Every value comes
/// from data; nothing here names an invention.
/// </summary>
public sealed partial class InventionSystem : IWorldSystem, IOptionalWorldState, IRuntimeCatalog
{
    /// <summary>The world's milestones and reached tech level (A1625); null = the start level of the data.</summary>
    public MilestoneSystem? Milestones { get; set; }

    /// <summary>
    /// Whether a step's rule applies only from the invention's tech level on (worlds from before A3206, laws version 0);
    /// the host sets it from the world's laws version.
    /// </summary>
    public bool TechGated { get; set; } = true;

    /// <summary>The type a changed thing was made from (processing variants; set by the host), for its density (A3206).</summary>
    public Func<string, string?>? RootOf { get; set; }

    /// <summary>Event: the core measured an accepted plan (A3206; target = type, detail = given properties or '-', then notes).</summary>
    public const string FunctionsDerived = "functions_derived";

    /// <summary>
    /// Event (A3262, count only): how the steps of an answered invention stand by what the inventor believed of its materials
    /// when it asked (target = the type it became or would have become, detail = possible, no_rule, not_known, believed_not
    /// as counts, then 'rejected' if the core refused it). Nothing is refused for it.
    /// </summary>
    public const string StepsBelieved = "steps_believed";

    /// <summary>
    /// Whether a thing is someone who died or a grave (A3217, B2472): never a material - not offered to the inventor or the
    /// planner, not gathered, not taken instead. Set by the host from the life-end data; null = nothing is.
    /// </summary>
    public Func<WorldObject, bool>? IsRemains { get; set; }

    /// <summary>Whether a thing may be a material at all (not the remains of someone, A3217).</summary>
    private bool MayBeMaterial(WorldObject thing) => IsRemains?.Invoke(thing) != true;

    /// <summary>Event: an invention entered the world (target = runtime type id, action = purpose).</summary>
    public const string Invented = "invented";

    /// <summary>Event: the core's final check refused an invention.</summary>
    public const string Rejected = "invention_rejected";

    /// <summary>Event: an inhabitant wants to invent something (action = the need).</summary>
    public const string Wanted = "invention_wanted";

    /// <summary>Event: an invention job failed without a retry.</summary>
    public const string Failed = "invention_failed";

    /// <summary>Prefix of runtime type ids from inventions.</summary>
    public const string TypePrefix = "inv_";

    private static readonly JsonSerializerOptions RecordJson = new();

    private readonly SortedDictionary<string, long> _below = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _cooldowns = new(StringComparer.Ordinal);

    // The cooldown key of wishes out of ideas; no need id starts with '#'.
    private const string IdeaRest = "|#idea";
    private readonly SortedDictionary<string, OpenWant> _wants = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, InventionRecord> _inventions = new(StringComparer.Ordinal);
    private readonly InventionRules _rules;
    private readonly InhabitantsSystem _inhabitants;
    private readonly WorldObjects _objects;
    private readonly WorldTypeCatalog _types;
    private readonly double _perceptionRadiusM;
    private readonly IJobPort? _port;
    private string _displayLocale;
    private long _counter;

    /// <summary>Creates the system. <paramref name="port"/> null = dormant (no AI connected).</summary>
    public InventionSystem(InventionRules rules, InhabitantsSystem inhabitants, WorldObjects objects, WorldTypeCatalog types, double perceptionRadiusM, IJobPort? port, string displayLocale)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(inhabitants);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(types);
        _rules = rules;
        _inhabitants = inhabitants;
        _objects = objects;
        _types = types;
        _perceptionRadiusM = perceptionRadiusM;
        _port = port;
        _displayLocale = displayLocale;
        inhabitants.Reported += Observe;
    }

    /// <inheritdoc/>
    public string Name => "invention";

    /// <summary>
    /// Whether a request is validated against its schema before it leaves (ADR-0009; set by the host from
    /// <see cref="SimulationHostOptions.ValidateRequests"/>): on in tests and check runs, off in the running game.
    /// </summary>
    public bool ValidateRequests { get; init; } = true;

    /// <summary>
    /// Knowledge data (B4a): with it the inventor's job carries what the inhabitant believes about the materials it
    /// sees (R8, A1582) - its own beliefs with source and confidence, never the truth; null = needs, moods and memory only.
    /// </summary>
    public KnowledgeSettings? Knowledge { get; set; }

    /// <summary>Language of the texts the jobs write (display_locale; set with the player's language).</summary>
    public string DisplayLocale
    {
        get => _displayLocale;
        internal set => _displayLocale = value;
    }

    /// <inheritdoc/>
    public bool HasState => _counter > 0 || _below.Count > 0 || _cooldowns.Count > 0 || _wants.Count > 0 || _inventions.Count > 0 || _builds.Count > 0 || _firstUsed.Count > 0 || _sounds.Count > 0 || _images.Count > 0;

    /// <summary>Job log (requests and the outcomes that took effect).</summary>
    public DecisionLog Log { get; } = new();

    /// <summary>Open wishes by inhabitant.</summary>
    public IEnumerable<OpenWant> Wants => _wants.Values;

    /// <summary>Inventions in type id order.</summary>
    public IEnumerable<InventionRecord> Records => _inventions.Values;

    /// <inheritdoc/>
    public IReadOnlyList<InventionInfo> Inventions => [.. _inventions.Values.Select(InfoOf)];

    /// <inheritdoc/>
    public InventionInfo? Invention(string typeId) => _inventions.TryGetValue(typeId, out var record) ? InfoOf(record) : null;

    /// <summary>
    /// The name of an invention as far as one inhabitant knows it: its inventor does, and so does whoever
    /// believes anything about the thing - built it, tried it, looked at it, was told about it, guessed
    /// (any belief about the type, whatever its source; review GW2 #245: a builder holds an experienced
    /// belief, and a remembered event must not read "inv_..."). Null for whoever knows nothing of it and
    /// for content types. Used for the labels of remembered events.
    /// </summary>
    public LocalizedName? NameKnownTo(Inhabitant inhabitant, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(typeId);
        return _inventions.TryGetValue(typeId, out var record)
            && (record.InhabitantId == inhabitant.Id || inhabitant.Beliefs.Knows(typeId))
            ? Parse(record).Name
            : null;
    }

    /// <summary>New skills an approved invention brings (B4b R11); empty for other types.</summary>
    public IReadOnlyList<NewNeed> NeedsOf(string typeId) =>
        _inventions.TryGetValue(typeId, out var record) ? [.. Parse(record).IntroducesNeeds ?? []] : [];

    /// <summary>The new abilities an approved invention brings (none for an unknown type).</summary>
    public IReadOnlyList<NewAbility> AbilitiesOf(string typeId) =>
        _inventions.TryGetValue(typeId, out var record) ? [.. Parse(record).IntroducesAbilities ?? []] : [];

    /// <summary>Runtime type id for an approved invention of a job (deterministic).</summary>
    public static string TypeIdFor(string requestId)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requestId));
        return TypePrefix + Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_port is null)
        {
            return;
        }

        foreach (var message in _port.Receive(world.Tick))
        {
            Apply(world, message);
        }

        foreach (var due in _wants.Values.Where(w => w.RetryAtTick is { } at && at <= world.Tick).ToList())
        {
            var materials = Materials(_inhabitants.Get(due.InhabitantId));
            if (materials.Count == 0)
            {
                Close(world, due, Failed);
                continue;
            }

            var asker = _inhabitants.Get(due.InhabitantId);
            var idea = due.IdeaId is { } dueIdea ? asker.Ideas.Ideas.FirstOrDefault(i => i.Id == dueIdea) : null;
            _wants[due.InhabitantId] = Submit(world, asker, due.Want, materials, idea) with { SinceTick = due.SinceTick };
        }

        Trigger(world);
        AdvanceBuilds(world);
        SignalPhase(world);
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_counter).Write(_below.Count);
        foreach (var (key, tick) in _below)
        {
            hasher.Write(key).Write(tick);
        }

        hasher.Write(_cooldowns.Count);
        foreach (var (key, tick) in _cooldowns)
        {
            hasher.Write(key).Write(tick);
        }

        hasher.Write(_wants.Count);
        foreach (var w in _wants.Values)
        {
            hasher.Write(w.InhabitantId).Write(w.Want).Write(w.RequestId).Write(w.SinceTick).Write(w.RetryAtTick ?? -1).Write(w.Materials.Count);
            if (w.IdeaId is { } ideaId)
            {
                // B2687: written only for a wish from an idea, so older worlds keep their hashes.
                hasher.Write(ideaId);
            }
            foreach (var m in w.Materials)
            {
                hasher.Write(m);
            }

            if (w.Believed is { Count: > 0 } believed)
            {
                // A3262: written only when kept (with process rules), so worlds without them keep their hashes.
                hasher.Write("believed").Write(believed.Count);
                foreach (var b in believed)
                {
                    hasher.Write(b.Type).Write(b.True.Count).Write(b.False.Count);
                    foreach (var p in b.True.Concat(b.False))
                    {
                        hasher.Write(p);
                    }
                }
            }
        }

        hasher.Write(_inventions.Count);
        foreach (var r in _inventions.Values)
        {
            hasher.Write(r.TypeId).Write(r.RequestId).Write(r.InhabitantId).Write(r.Tick).Write(r.InventionJson).Write(r.SoundJson ?? string.Empty);
            if (r.Derived is { } derived)
            {
                hasher.Write("derived").Write(derived.DensityPermille ?? -1).Write(derived.HoldMl ?? -1);
            }

            foreach (var p in _types.TrueProperties(r.TypeId).Order(StringComparer.Ordinal))
            {
                hasher.Write(p);
            }
        }

        WriteBuildState(hasher);
    }

    /// <summary>Takes the complete state.</summary>
    public InventionState Capture() =>
        new(_counter, [.. _below], [.. _cooldowns], [.. _wants.Values], [.. _inventions.Values], [.. Log.Entries], [.. _builds.Values], [.. _firstUsed], [.. _sounds.Values], _images.Count == 0 ? null : [.. _images.Values]);

    /// <summary>
    /// After loading a save game (A3222, like A3066 for decisions): every job that was out when the game was saved -
    /// an invention, a building plan, a picture, a sound - goes out again with the same id and the same request, so
    /// the world goes on as if it had never been saved; nothing is logged twice. A request the log keeps only as its
    /// fingerprint (or a save from before) is asked anew by the job's own retry: a want and a plan at once, a picture
    /// and a sound at the next compute night. Nothing is sent while no AI is attached.
    /// </summary>
    /// <param name="world">The loaded world (its tick is when a job asked anew is due).</param>
    public void ResendPendingAfterLoad(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_port is null)
        {
            return;
        }

        var whole = Log.WholeRequests();
        bool Again(string requestId)
        {
            if (!whole.TryGetValue(requestId, out var json))
            {
                return false;
            }

            _port.Submit(requestId, json);
            return true;
        }

        foreach (var want in _wants.Values.Where(w => w.RetryAtTick is null && w.RequestId.Length > 0)
            .OrderBy(w => w.SinceTick).ThenBy(w => w.InhabitantId, StringComparer.Ordinal).ToList())
        {
            if (!Again(want.RequestId))
            {
                _wants[want.InhabitantId] = want with { RetryAtTick = world.Tick };
            }
        }

        foreach (var build in _builds.Values.Where(b => b.RequestId is not null && b.RetryAtTick is null).ToList())
        {
            if (!Again(build.RequestId!))
            {
                _builds[build.TypeId] = build with { RequestId = null, RetryAtTick = world.Tick };
            }
        }

        foreach (var image in _images.Values.Where(i => (i.ResultJson is null || i.Placeholder) && !i.Failed && !i.RetryAtNight).ToList())
        {
            if (!Again(image.RequestId))
            {
                _images[image.TypeId] = image with { RetryAtNight = true };
            }
        }

        foreach (var sound in _sounds.Values.Where(s => s.ResultJson is null && !s.Failed && !s.RetryAtNight).ToList())
        {
            if (!Again(sound.RequestId))
            {
                _sounds[sound.TypeId] = sound with { RetryAtNight = true };
            }
        }
    }

    /// <summary>Restores a captured state; registers the runtime types of the inventions.</summary>
    public void Restore(InventionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _counter = state.Counter;
        foreach (var (key, tick) in state.Below)
        {
            _below[key] = tick;
        }

        foreach (var (key, tick) in state.Cooldowns)
        {
            _cooldowns[key] = tick;
        }

        foreach (var want in state.Wants)
        {
            _wants[want.InhabitantId] = want;
        }

        // In the order they were made (D1096 #1): a material that is itself an invention is known before what is made of it.
        foreach (var record in state.Inventions.OrderBy(r => r.Tick).ThenBy(r => r.TypeId, StringComparer.Ordinal))
        {
            _types.Register(record.TypeId, _rules.PropertiesOf(Parse(record), TruthOf, TechGated));
            if (record.Derived is { Granted.Count: > 0 } derived)
            {
                // A3206: what was measured when the plan was accepted, as it was (GWTL #54200 point 7).
                _types.Grant(record.TypeId, derived.Granted);
            }

            _inventions[record.TypeId] = record;
        }

        foreach (var entry in state.Log)
        {
            Log.Add(entry);
        }

        RestoreBuilds(state);
        MeasureOldHollows();
    }

    /// <summary>
    /// A3232 (GWTL #54711 (1)): things of a save from before the hollow was kept are measured now, from the plan they were built
    /// by. Only the hollow - what the measures granted when the plan was accepted stays as it was.
    /// </summary>
    private void MeasureOldHollows()
    {
        if (TechGated || _rules.Derivation is not { } derivation)
        {
            return;
        }

        foreach (var record in _inventions.Values.Where(r => r.Derived is { HoldMl: null }).ToList())
        {
            if (_builds.TryGetValue(record.TypeId, out var task) && task.PlanJson is { } json && JsonSerializer.Deserialize<BuildPlan>(json, RecordJson) is { } plan)
            {
                _inventions[record.TypeId] = record with { Derived = record.Derived! with { HoldMl = derivation.HoldMl(plan, FluidOf) } };
            }
        }
    }

    /// <summary>A3232: what the largest hollow of an invented thing holds, in millilitres (0 = none); null when it was never measured.</summary>
    /// <param name="typeId">The type.</param>
    public int? HoldMlOf(string typeId) => _inventions.TryGetValue(typeId, out var record) ? record.Derived?.HoldMl : null;

    /// <summary>A3321: the longest edge of an invented thing in centimetres; null when it is none.</summary>
    /// <param name="typeId">The type.</param>
    public int? LongestCmOf(string typeId)
    {
        if (!_inventions.TryGetValue(typeId, out var record))
        {
            return null;
        }

        if (!_longestCm.TryGetValue(typeId, out var longest))
        {
            var size = Parse(record).SizeM;
            _longestCm[typeId] = longest = (int)Math.Round(Math.Max(size.X, Math.Max(size.Y, size.Z)) * 100, MidpointRounding.AwayFromZero);
        }

        return longest;
    }

    // Read once from the record, which never changes; no state of the world.
    private readonly Dictionary<string, int> _longestCm = new(StringComparer.Ordinal);

    private static Invention Parse(InventionRecord record) =>
        JsonSerializer.Deserialize<Invention>(record.InventionJson, RecordJson)
        ?? throw new InvalidDataException($"Invention '{record.TypeId}' has no record.");

    private InventionInfo InfoOf(InventionRecord record)
    {
        var invention = Parse(record);
        var decision = SoundOf(record);
        string? file = _sounds.TryGetValue(record.TypeId, out var sound) && sound.ResultJson is not null
            ? JsonSerializer.Deserialize<SoundResult>(sound.ResultJson, RecordJson)?.File
            : null;
        return new InventionInfo(record.TypeId, invention.Name, invention.Category, invention.Purpose, record.InhabitantId, record.Tick, file, decision?.Needed == true ? decision.Description : null)
        {
            BaseFunction = invention.BaseFunction,
        };
    }

    private static int SeedOf(string requestId) => DecisionIds.SeedOf(requestId);

    private static bool IsRetryable(string json)
    {
        try
        {
            return ContractSerializer.Deserialize<ServiceError>(json).Retryable;
        }
        catch (ContractViolationException)
        {
            return false;
        }
    }

    /// <summary>
    /// A lasting lack without an open wish becomes a wish (data: threshold, duration, cooldown, limit). A3238 (GWTL #57548):
    /// the threshold is a share of the range a need can reach - one the world never lets below a floor (cold, from the data)
    /// is as lacking at that floor as another at 0. The deepest lack counts, of equally deep ones the one that lasts longest.
    /// The cooldown is the occasion's (GWTL #57599/#57607), a need's or that of ideas: who freezes all winter may still wish
    /// for something against another lack or make an idea of its own real.
    /// </summary>
    private void Trigger(World world)
    {
        var trigger = _rules.Settings.Trigger;
        var ticksPerHour = world.Calendar.Settings.TicksPerHour;
        foreach (var inhabitant in _inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            // A3175 (fixture trial 5): a wish leads to building, so one whose life phase does not build (a baby) has none.
            if (_inhabitants.PhaseAllows?.Invoke(inhabitant, Build.Settings.StepAction) == false)
            {
                continue;
            }

            var allRest = Rests(inhabitant.Id, world.Tick);
            var ideasRest = Rests(inhabitant.Id + IdeaRest, world.Tick);
            (string Need, double Value, long Since)? lack = null;
            foreach (var (need, level) in inhabitant.Needs)
            {
                var value = InReach(level, _inhabitants.NeedFloor(need));
                var key = inhabitant.Id + "|" + need;
                var rests = Rests(key, world.Tick);
                if (value >= trigger.NeedBelow)
                {
                    _below.Remove(key);
                    continue;
                }

                var since = _below.TryAdd(key, world.Tick) ? world.Tick : _below[key];
                if (world.Tick - since >= (long)trigger.HoursBelow * ticksPerHour && !rests
                    && (lack is not { } deepest || value < deepest.Value || (value.Equals(deepest.Value) && since < deepest.Since)))
                {
                    lack = (need, value, since);
                }
            }

            if (allRest || _wants.ContainsKey(inhabitant.Id) || _wants.Count >= trigger.MaxOpen)
            {
                continue;
            }

            // B2687 step 2 (R28): without a lack, a ripe idea of its own may become the wish - once per idea; ideas rest among themselves.
            var idea = lack is null && !ideasRest ? RipeIdea(inhabitant, trigger.IdeaRipeAt) : null;
            if (lack is null && idea is null)
            {
                continue;
            }

            var materials = Materials(inhabitant);
            if (materials.Count == 0)
            {
                continue;
            }

            var want = lack?.Need ?? LowestNeed(inhabitant);
            _wants[inhabitant.Id] = Submit(world, inhabitant, want, materials, idea);
            if (idea is not null)
            {
                inhabitant.Ideas.MarkTried(idea.Id);
            }

            _inhabitants.Report(new WorldEvent(Wanted, world.Tick, inhabitant.Id, want, null));
        }
    }

    // Whether a cooldown still runs; one that is over is dropped. Looked up by its key: this is asked every tick (GWTL #57643).
    private bool Rests(string key, long tick)
    {
        if (!_cooldowns.TryGetValue(key, out var until))
        {
            return false;
        }

        if (tick < until)
        {
            return true;
        }

        _cooldowns.Remove(key);
        return false;
    }

    private List<string> CooldownsOf(string inhabitantId) =>
        [.. _cooldowns.Keys.Where(k => string.Equals(k, inhabitantId, StringComparison.Ordinal) || k.StartsWith(inhabitantId + "|", StringComparison.Ordinal))];

    // Where a need stands between the lowest value it can reach (0) and satisfied (1); without a floor the need's own value.
    private static double InReach(double value, double floor) => floor is > 0 and < 1 ? Math.Max(0.0, value - floor) / (1 - floor) : value;

    /// <summary>
    /// The oldest idea not tried yet whose strength reached the data's value and whose roots the inhabitant still
    /// believes (types it holds beliefs about, ideas it still has), with at least one subject root; null otherwise.
    /// </summary>
    private static Idea? RipeIdea(Inhabitant inhabitant, double? ripeAt)
    {
        if (ripeAt is not { } ripe)
        {
            return null;
        }

        var ideas = inhabitant.Ideas.Ideas;
        return ideas.FirstOrDefault(i => !i.Tried && i.Strength >= ripe
            && i.Roots.Any(r => r.Kind != IdeaRootKinds.Idea)
            && i.Roots.All(r => r.Kind switch
            {
                IdeaRootKinds.Type => inhabitant.Beliefs.About(r.Id).Any(),
                IdeaRootKinds.Idea => ideas.Any(o => o.Id == r.Id),
                _ => true,
            }));
    }

    // The want of a wish from an idea: its least satisfied need (then by id) - the idea is the reason, the need what it is for.
    private static string LowestNeed(Inhabitant inhabitant) =>
        inhabitant.Needs.OrderBy(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key;

    /// <summary>Perceived things as the inhabitant sees them: one per type, nearest first, with believed-true properties only.</summary>
    private List<ObservedThing> Materials(Inhabitant inhabitant)
    {
        var radius = _inhabitants.Sight.Metres(_perceptionRadiusM);
        var radiusSquared = radius * radius;
        var asked = _inhabitants.AskedBy(Build.Settings.StepAction);
        var excluded = _inhabitants.ExcludedBy(Build.Settings.StepAction);
        return [.. _objects.All
            .Where(MayBeMaterial)
            .Select(o => (o, d: Square(o.Position.X - inhabitant.Position.X) + Square(o.Position.Z - inhabitant.Position.Z)))
            .Where(x => x.d <= radiusSquared)
            .OrderBy(x => x.d)
            .ThenBy(x => x.o.Id, StringComparer.Ordinal)
            .Select(x => x.o.TypeId)
            .Distinct(StringComparer.Ordinal)
            .Where(type => !BelievedNeverBuilt(inhabitant, type, asked, excluded))
            .Take(_rules.Settings.MaxMaterials)
            .Select(type => new ObservedThing
            {
                Type = type,
                Observed = [.. inhabitant.Beliefs.About(type).Where(b => b.Belief.Value).Select(b => b.PropertyId).Order(StringComparer.Ordinal).Take(12)],

                // An earlier invention among the materials goes by the name the inhabitant knows it by.
                Label = NameKnownTo(inhabitant, type),
            })];
    }

    private static double Square(double value) => value * value;

    /// <summary>
    /// A3265 (GWTL #55629/#55659): a material the inhabitant believes lacks every property a building step asks one of (not
    /// portable and no building material - learned by trying a spring) is not one it thinks of for an invention. What it
    /// does not know never leaves a material out (B2578: a felled trunk believed not portable stays). Its own belief.
    /// A3279: so is one it believes has a property that keeps the step off it (<paramref name="excluded"/>: a tree is rooted).
    /// </summary>
    internal static bool BelievedNeverBuilt(Inhabitant inhabitant, string type, IReadOnlyList<string>? asked, IReadOnlyList<string>? excluded = null) =>
        (asked is { Count: > 0 } && asked.All(p => inhabitant.Beliefs.TryGet(type, p, out var belief) && !belief.Value))
        || (excluded is { Count: > 0 } && excluded.Any(p => inhabitant.Beliefs.TryGet(type, p, out var belief) && belief.Value));

    private OpenWant Submit(World world, Inhabitant inhabitant, string want, List<ObservedThing> materials, Idea? idea = null)
    {
        _counter++;
        var requestId = DecisionIds.RequestId(world.Seed, world.Tick, inhabitant.Id + "/invention", _counter);
        var settings = _rules.Settings;
        var job = new GenerationJob
        {
            ContractVersion = ContractInfo.Version,
            RequestId = requestId,
            Tick = world.Tick,
            Seed = SeedOf(requestId),
            DisplayLocale = Enum.Parse<Locale>(_displayLocale, ignoreCase: true),
            Kind = JobKind.Invention,
            Priority = settings.JobPriority,
            Inhabitant = inhabitant.Id,
            Object = null,
            Payload = new JobPayload
            {
                Invention = new InventionPayload
                {
                    Trigger = idea is null ? InventionPayloadTrigger.Need : InventionPayloadTrigger.Idea,
                    Idea = idea is null ? null : new InventionIdea
                    {
                        Id = idea.Id,
                        Text = idea.Text,
                        Roots = [.. idea.Roots.Where(r => r.Kind is not (IdeaRootKinds.Idea or IdeaRootKinds.Voice)).Take(8).Select(r => new Subject { Kind = Enum.Parse<SubjectKind>(r.Kind, ignoreCase: true), Id = r.Id })],
                    },
                    Want = want,
                    Subject = null,
                    Inhabitant = InhabitantStates.Of(inhabitant, Knowledge, [.. materials.Select(m => m.Type).Distinct(StringComparer.Ordinal)], [], _inhabitants.LabelOf, _inhabitants.TypeLabelOf, _inhabitants.NeedLabelOf, _inhabitants.UnsureOf),
                    Materials = materials,
                    TechLevel = Milestones?.TechLevel ?? settings.TechLevel,
                    Limits = new InventionLimits { MaxSizeM = settings.Limits.MaxSizeM, MaxParts = settings.Limits.MaxParts, MaxRounds = settings.Limits.MaxRounds },
                    Earlier = idea is null ? EarlierFor(inhabitant, want) : null,
                },
            },
        };
        var json = ContractSerializer.Serialize(job, ValidateRequests);
        Log.Add(new DecisionLogEntry(DecisionLogKind.JobRequest, requestId, world.Tick, json, null));
        _port!.Submit(requestId, json);
        return new OpenWant(inhabitant.Id, want, requestId, world.Tick, [.. materials.Select(m => m.Type)], null, idea?.Id, BelievedOf(inhabitant, materials));
    }

    /// <summary>
    /// A3262: what the inhabitant believes now of each material it sends (distinct types, ordinal order); null without
    /// process rules - then nothing is counted and the wish is kept as before.
    /// </summary>
    private List<WantBelief>? BelievedOf(Inhabitant inhabitant, List<ObservedThing> materials)
    {
        if (_rules.StepRules is null)
        {
            return null;
        }

        var believed = new List<WantBelief>();
        foreach (var type in materials.Select(m => m.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var about = inhabitant.Beliefs.About(type).ToList();
            believed.Add(new WantBelief(
                type,
                [.. about.Where(b => b.Belief.Value).Select(b => b.PropertyId).Order(StringComparer.Ordinal)],
                [.. about.Where(b => !b.Belief.Value).Select(b => b.PropertyId).Order(StringComparer.Ordinal)]));
        }

        return believed;
    }

    /// <summary>
    /// A3262 (count only, GWTL #55594): how each step of the answer stands by what the inventor believed of its materials
    /// when it asked (<see cref="ProcessRuleSet.BelievedPossible"/>); reported, never used to refuse.
    /// </summary>
    private void CountBelieved(World world, OpenWant want, Invention invention, string typeId, bool rejected)
    {
        if (want.Believed is not { } believed || _rules.StepRules is not { } rules || invention.Steps.Count == 0)
        {
            return;
        }

        var byType = believed.ToDictionary(b => b.Type, b => new BelievedMaterial(b.True.ToFrozenSet(StringComparer.Ordinal), b.False.ToFrozenSet(StringComparer.Ordinal)), StringComparer.Ordinal);
        var tech = _rules.TechLevels.ToList().IndexOf(invention.TechLevel);
        int? level = TechGated ? (tech < 0 ? null : tech) : ProcessRuleSet.AnyTech;
        var fits = rules.BelievedPossible(
            [.. invention.Steps.Select(s => (s.Process, (IReadOnlyList<string>)[.. s.Materials]))],
            type => byType.TryGetValue(type, out var material) ? material : BelievedMaterial.Nothing,
            level);
        var detail = string.Join(';', Enum.GetValues<BeliefFit>().Select(f => fits.Count(x => x == f).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _inhabitants.Report(new WorldEvent(StepsBelieved, world.Tick, want.InhabitantId, null, typeId) { Detail = rejected ? detail + ";rejected" : detail });
    }

    private void Apply(World world, PortMessage message)
    {
        if (ApplySound(world, message) || ApplyImage(world, message) || ApplyBuild(world, message))
        {
            return;
        }

        var want = _wants.Values.FirstOrDefault(w => w.RequestId == message.RequestId && w.RetryAtTick is null);
        if (message.IsError)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.JobError, message.RequestId, world.Tick, message.Json, ReplayNotes.OfError(message.Json)));
            Retry(world, want, IsRetryable(message.Json));
            return;
        }

        JobStatus status;
        try
        {
            status = ContractSerializer.Deserialize<JobStatus>(message.Json);
        }
        catch (ContractViolationException)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.JobDiscarded, message.RequestId, world.Tick, message.Json, ReplayNotes.ContractViolation));
            Close(world, want, Failed);
            return;
        }

        if (want is null || status.JobId != want.RequestId || status.Kind != JobKind.Invention)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.JobDiscarded, message.RequestId, world.Tick, message.Json, ReplayNotes.QuestionClosed));
            return;
        }

        switch (status.State)
        {
            case JobState.Failed:
                Log.Add(new DecisionLogEntry(DecisionLogKind.JobError, message.RequestId, world.Tick, message.Json, status.Error?.Code.ToString()));
                Retry(world, want, status.Error?.Retryable == true);
                return;
            case JobState.Done when status.Result?.Invention is { } result:
                Decide(world, want, result, message.Json);
                return;
            default:
                // Not a final state, or a result of another kind: nothing takes effect.
                Log.Add(new DecisionLogEntry(DecisionLogKind.JobDiscarded, message.RequestId, world.Tick, message.Json, "not_final"));
                return;
        }
    }

    /// <summary>The world's true properties of a type, or none for a type the world does not know (D1096 #1).</summary>
    private IEnumerable<string> TruthOf(string typeId) => _types.Contains(typeId) ? _types.TrueProperties(typeId) : [];

    /// <summary>
    /// A material's density (A3206): an invented thing's as measured, a changed thing's that of what it was made from, else
    /// the object data's <c>density_permille</c>; null when none is known.
    /// </summary>
    private int? DensityOf(string typeId)
    {
        for (var i = 0; i < 8 && typeId is not null; i++)
        {
            if (_inventions.TryGetValue(typeId, out var record))
            {
                return record.Derived?.DensityPermille;
            }

            if (_types.Content.Contains(typeId))
            {
                return _types.Content.Params(typeId).DensityPermille;
            }

            typeId = RootOf?.Invoke(typeId)!;
        }

        return null;
    }

    /// <summary>
    /// A3206 2b (GWTL #54915): whether a material flows - the object data's <c>fluid</c>, a changed thing's that of what it
    /// was made from, an invented material's only when all it is made of flows.
    /// </summary>
    private bool FluidOf(string typeId) => FunctionDerivation.Flows(
        typeId,
        t => _inventions.TryGetValue(t, out var record) ? [.. Parse(record).Materials] : null,
        t => _types.Content.Contains(t) ? _types.Content.Params(t).Fluid == true : null,
        RootOf);

    /// <summary>
    /// A3206: measures the accepted plan of <paramref name="typeId"/> and gives the thing what its measures show - only in a
    /// world of the new laws and with derivation data; kept with the invention.
    /// </summary>
    private void Measure(World world, string typeId, string inhabitantId, BuildPlan plan)
    {
        if (TechGated || _rules.Derivation is not { } derivation || !_inventions.TryGetValue(typeId, out var record))
        {
            return;
        }

        var derived = derivation.Derive(plan, t => _types.Contains(t) ? _types.TrueProperties(t) : FrozenSet<string>.Empty, DensityOf, FluidOf);
        if (derived.Granted.Count > 0)
        {
            _types.Grant(typeId, derived.Granted);
        }

        _inventions[typeId] = record with { Derived = derived };
        var detail = derived.Granted.Count > 0 ? string.Join(',', derived.Granted) : "-";
        _inhabitants.Report(new WorldEvent(FunctionsDerived, world.Tick, inhabitantId, null, typeId)
        {
            Detail = derived.Notes.Count > 0 ? detail + ";" + string.Join(',', derived.Notes) : detail,
        });
    }

    private void Decide(World world, OpenWant want, InventionResult result, string json)
    {
        var reasons = InventionCheck.Check(result, want.Materials.ToHashSet(StringComparer.Ordinal), _rules, Milestones?.TechLevel, TruthOf).ToList();
        var typeId = TypeIdFor(want.RequestId);
        if (reasons.Count == 0 && _types.Contains(typeId))
        {
            reasons.Add("type_id_taken");
        }

        Log.Add(new DecisionLogEntry(DecisionLogKind.JobResult, want.RequestId, world.Tick, json, reasons.Count == 0 ? null : "rejected:" + string.Join(',', reasons)));
        if (result.Invention is { } answered)
        {
            CountBelieved(world, want, answered, typeId, reasons.Count > 0);
        }

        // The inventor's thought is text of the AI that the player sees: it passes the same content guard
        // as every other visible AI text (youth protection, B2466; the invention's names pass it in
        // InventionCheck). A thought the guard does not allow is not shown - nothing replaces it.
        var shown = result.Thought is { } thought && _rules.Guard.Check(thought.Text).Allowed ? thought : null;
        if (shown is not null)
        {
            _inhabitants.Report(new WorldEvent("thought", world.Tick, want.InhabitantId, null, null) { Text = shown.Text });
        }

        if (reasons.Count > 0)
        {
            VoiceTried(world, want, proven: false);
            Close(world, want, Rejected);
            return;
        }

        var invention = result.Invention!;
        var occasion = OccasionOf(want, shown);
        _types.Register(typeId, _rules.PropertiesOf(invention, TruthOf, TechGated));
        _inventions[typeId] = new InventionRecord(
            typeId,
            want.RequestId,
            want.InhabitantId,
            world.Tick,
            JsonSerializer.Serialize(invention, RecordJson),
            result.Sound is null ? null : JsonSerializer.Serialize(result.Sound, RecordJson));
        VoiceTried(world, want, proven: true);
        Close(world, want, null);
        _inhabitants.Report(new WorldEvent(Invented, world.Tick, want.InhabitantId, invention.Purpose, typeId));
        StartBuild(world, typeId, want.InhabitantId, occasion);

        // A1564: its picture is painted in the compute night (an icon; the kit's colours until then or without it).
        SubmitImage(world, typeId);
    }

    /// <summary>
    /// A3206 builder v5 (GWTL #55957): why the inventor made the thing and its own thought, for the planner - the trigger and
    /// want its invention job named (an idea by its text, while the inhabitant still has it) and the thought the player saw.
    /// </summary>
    private PlanOccasion OccasionOf(OpenWant want, Thought? shown)
    {
        var idea = want.IdeaId is { } ideaId && _inhabitants.TryGet(want.InhabitantId, out var inhabitant)
            ? inhabitant.Ideas.Ideas.FirstOrDefault(i => i.Id == ideaId)?.Text
            : null;
        return new PlanOccasion(want.IdeaId is null ? NeedOccasion : "idea", want.Want, idea, shown?.Text, shown?.Locale.ToString());
    }

    /// <summary>B2487: a retryable failure keeps the wish and sends it again later with a new id; otherwise it closes.</summary>
    private void Retry(World world, OpenWant? want, bool retryable)
    {
        if (want is null)
        {
            return;
        }

        if (!retryable)
        {
            Close(world, want, Failed);
            return;
        }

        var after = (long)_rules.Settings.RetryAfterMinutes * world.Calendar.Settings.TicksPerHour / 60;
        _wants[want.InhabitantId] = want with { RetryAtTick = world.Tick + Math.Max(1, after) };
    }

    /// <summary>
    /// A1805 (B2830 point 5): a wish that came from an idea of the voice was tried - it worked (an invention) or it did
    /// not (refused). The trust in the voice moves on the existing way (voice_tested, weighed by the conversation).
    /// A technical failure says nothing about the tip and moves nothing.
    /// </summary>
    private void VoiceTried(World world, OpenWant want, bool proven)
    {
        if (want.IdeaId is not { } ideaId || !_inhabitants.TryGet(want.InhabitantId, out var inhabitant)
            || inhabitant.Ideas.Ideas.FirstOrDefault(i => i.Id == ideaId) is not { } idea
            || !idea.Roots.Any(r => r.Kind == IdeaRootKinds.Voice))
        {
            return;
        }

        var thing = idea.Roots.FirstOrDefault(r => r.Kind == IdeaRootKinds.Type)?.Id;
        _inhabitants.Report(new WorldEvent(InhabitantsSystem.VoiceTested, world.Tick, inhabitant.Id, want.Want, thing)
        {
            Detail = IdeaRootKinds.Idea + "/" + (proven ? InhabitantsSystem.VoiceProven : InhabitantsSystem.VoiceFailed),
        });
    }

    /// <summary>
    /// A3237 (GWTL #54702): one who no longer lives leaves the inventions - its wish, its waiting times and its lack are gone (it
    /// holds max_open no more), its open buildings are given up (<see cref="BuildFailed"/> with <see cref="BuilderGone"/>; what was
    /// built and what is invented stays in the world), and where it helped, the help ends. An answer of the AI that comes for its
    /// wish or plan afterwards finds nothing open and is logged as discarded. Without a world (a load) no event is reported.
    /// </summary>
    /// <param name="world">The world now, or null while loading.</param>
    /// <param name="inhabitantId">Who left.</param>
    public void Leave(World? world, string inhabitantId)
    {
        ArgumentNullException.ThrowIfNull(inhabitantId);
        foreach (var key in _below.Keys.Where(k => k.StartsWith(inhabitantId + "|", StringComparison.Ordinal)).ToList())
        {
            _below.Remove(key);
        }

        foreach (var key in CooldownsOf(inhabitantId))
        {
            _cooldowns.Remove(key);
        }

        _wants.Remove(inhabitantId);
        foreach (var task in _builds.Values.Where(b => b.BuiltObjectId is null && !b.GaveUp && (b.InhabitantId == inhabitantId || b.Helper == inhabitantId)).ToList())
        {
            if (task.InhabitantId != inhabitantId)
            {
                _builds[task.TypeId] = task with { Helper = null, HelperPendingObjectId = null, HelperPendingType = null, HelpSinceTick = null };
                continue;
            }

            _builds[task.TypeId] = task with
            {
                RequestId = null,
                RetryAtTick = null,
                GaveUp = true,
                NeedsHelp = false,
                WaitingSinceTick = null,
                LookedTicks = 0,
                Helper = null,
                HelperPendingObjectId = null,
                HelperPendingType = null,
                HelpSinceTick = null,
            };
            if (world is not null)
            {
                _inhabitants.Report(new WorldEvent(BuildFailed, world.Tick, inhabitantId, null, task.TypeId) { Detail = BuilderGone });
            }
        }
    }

    /// <summary>A3237 point 4: a loaded state may hold the wish or building of one who no longer lives - it ends as at the farewell.</summary>
    /// <param name="lives">Whether an inhabitant with this id lives.</param>
    public void LeaveTheGone(Func<string, bool> lives)
    {
        ArgumentNullException.ThrowIfNull(lives);
        var ids = _below.Keys.Concat(_cooldowns.Keys).Select(k => k.Split('|')[0])
            .Concat(_wants.Keys)
            .Concat(_builds.Values.Where(b => b.BuiltObjectId is null && !b.GaveUp).SelectMany(b => b.Helper is { } helper ? new[] { b.InhabitantId, helper } : [b.InhabitantId]))
            .Distinct(StringComparer.Ordinal).Where(id => !lives(id)).Order(StringComparer.Ordinal).ToList();
        foreach (var id in ids)
        {
            Leave(null, id);
        }
    }

    private void Close(World world, OpenWant? want, string? eventKind)
    {
        if (want is null)
        {
            return;
        }

        _wants.Remove(want.InhabitantId);
        _cooldowns[want.InhabitantId + (want.IdeaId is null ? "|" + want.Want : IdeaRest)] = world.Tick + ((long)_rules.Settings.Trigger.CooldownHours * world.Calendar.Settings.TicksPerHour);
        if (eventKind is not null)
        {
            _inhabitants.Report(new WorldEvent(eventKind, world.Tick, want.InhabitantId, want.Want, null));
        }
    }
}
