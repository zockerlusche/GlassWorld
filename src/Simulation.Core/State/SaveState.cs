using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Random;

namespace GlassWorld.Simulation.State;

/// <summary>A1393 (ADR-0010): a reached neighbour island - index, offset of its map in world cells, the tick it was reached, the island (IslandCodec).</summary>
public sealed record SavedRegion(int Index, int OffsetX, int OffsetZ, long Tick, byte[] Data);

/// <summary>A belief as saved.</summary>
public sealed record SavedBelief(string TypeId, string PropertyId, bool Value, double Confidence, string Source = KnowledgeSources.Experienced, string? ToldBy = null, long Tick = 0, int? Depth = null);

/// <summary>A remembered place as saved (TL #19921).</summary>
public sealed record SavedPlace(string ObjectId, string TypeId, Position Position, long Tick);

/// <summary>How a place felt to an inhabitant, as saved (B5 R32).</summary>
public sealed record SavedFeltPlace(string Place, string Felt, long Tick);

/// <summary>A relationship as saved (B4a R7).</summary>
public sealed record SavedRelation(string Other, double Affection, double Trust, double Respect);

/// <summary>An imprinting counter as saved (B4a R6); empty kind and id for an action without a target.</summary>
public sealed record SavedImprint(string Action, string AboutKind, string AboutId, string TimeOfDay, double Count);

/// <summary>
/// An inhabitant's memory as saved (B4a R5): summary, running number, events, what it has remembered for the
/// first time, and up to which running number its events have gone out to a condensing.
/// </summary>
public sealed record SavedMemory(string Summary, long LastSeq, IReadOnlyList<MemoryEntry> Events, IReadOnlyList<string> Firsts, long SealedSeq = 0);

/// <summary>An inhabitant as saved.</summary>
public sealed record SavedInhabitant(
    string Id,
    string Sex,
    int Group,
    Position Position,
    IReadOnlyDictionary<string, double> Needs,
    IReadOnlyDictionary<string, double> Moods,
    IReadOnlyDictionary<string, double> Traits,
    double WillToLive,
    long NeglectTicks,
    Activity? Activity,
    Activity? Planned,
    IReadOnlyList<SavedBelief> Beliefs,
    Appearance? Appearance = null,
    IReadOnlyList<SavedRelation>? Relations = null,
    IReadOnlyDictionary<string, long>? SearchSince = null,
    IReadOnlyList<SavedPlace>? Places = null,
    RepeatRun? Repeat = null,
    IReadOnlyList<RestingAction>? Resting = null,
    string? Name = null,
    IReadOnlyList<string>? KnownNames = null,
    IReadOnlyList<string>? Met = null,
    IReadOnlyList<SavedImprint>? Imprints = null,
    SavedMemory? Memory = null,
    SavedIdeas? Ideas = null,
    IReadOnlyList<SavedFeltPlace>? FeltPlaces = null,
    string? Held = null,
    long? BornTick = null,
    string? Worn = null,
    Position? OwnPlace = null,
    IReadOnlyList<SavedSeen>? LastSeen = null,
    IReadOnlyList<string>? Partners = null,
    IReadOnlyList<SavedHabitStart>? HabitStarted = null,
    string? PlayerCalled = null,
    bool? PlayerNameHeard = null,
    IReadOnlyList<FruitlessTarget>? Fruitless = null,
    string? Origin = null,
    IReadOnlyList<string>? Carried = null,
    IReadOnlyList<SavedNickname>? Nicknames = null,
    IReadOnlyList<SavedNear>? LastNear = null,
    IReadOnlyList<TriedInVain>? TriedInVain = null,
    IReadOnlyList<UnreachedThing>? Unreached = null,
    WokenUp? Woken = null);

/// <summary>A3218 (GWTL #54626): when an inhabitant was last near a child it looks after, as saved.</summary>
public sealed record SavedNear(string Other, long Tick);

/// <summary>A3176 (B2572, R11.3): what an inhabitant calls another by a feature, as saved.</summary>
public sealed record SavedNickname(string Other, string Feature, bool Heard, long Tick);

/// <summary>A1691 (B5 R35): where an inhabitant last saw another, as saved.</summary>
public sealed record SavedSeen(string Other, Position Position, long Tick);

/// <summary>A1391 PR4 (B9 R12): when an imprinted action was last started, as saved.</summary>
public sealed record SavedHabitStart(string Action, string AboutKind, string AboutId, string TimeOfDay, long Tick);

/// <summary>An inhabitant's ideas and intentions as saved (A1584): the running number and both lists.</summary>
public sealed record SavedIdeas(long Counter, IReadOnlyList<Idea> Ideas, IReadOnlyList<Intention> Intentions);

/// <summary>An open question as saved.</summary>
public sealed record SavedQuestion(string Id, string InhabitantId, string Kind, string Subject, string RequestId, long AskedTick, IReadOnlyList<SavedOption> Options, long? RetryAtTick, string? Json = null);

/// <summary>An offered option as saved; <paramref name="Partners"/> = the things it uses with its target (combine, B2687), null for all others.
/// <paramref name="Remembered"/> = the thing whose remembered place it goes to (A3266), null for all others.</summary>
public sealed record SavedOption(string OptionId, string Action, string? TargetId, IReadOnlyList<string>? Partners = null, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Remembered = null);

/// <summary>
/// The complete simulation state as plain data (no IO in the core). Simulation.Data stores it
/// in SQLite; restoring it gives exactly the same state hash (ADR-0003).
/// </summary>
public sealed record SaveState(
    ulong Seed,
    long Tick,
    IReadOnlyList<KeyValuePair<string, PcgState>> Streams,
    long NextObjectNumber,
    IReadOnlyList<WorldObject> Objects,
    IReadOnlyList<SavedInhabitant> Inhabitants,
    long QuestionCounter,
    IReadOnlyList<SavedQuestion> Questions,
    IReadOnlyList<KeyValuePair<string, long>> LastAsked,
    IReadOnlyList<DecisionLogEntry> DecisionLog,
    string? WorldPreset = null,
    string? IslandHash = null,
    IReadOnlyList<Map.Occurrence>? Occurrences = null,
    InventionState? Inventions = null,
    IReadOnlyList<ChronicleRecord>? Chronicle = null)
{
    /// <summary>The generated island as compact bytes (B2 R11); null on the placeholder world and in older saves.</summary>
    public byte[]? IslandData { get; init; }

    /// <summary>A1393 (ADR-0010): the reached neighbour islands, each like the start island (IslandCodec); null = none reached.</summary>
    public IReadOnlyList<SavedRegion>? Regions { get; init; }

    /// <summary>Favour, futile attempts and calls for help (B6); null in save games from before.</summary>
    public Player.PlayerState? Player { get; init; }

    /// <summary>Writing on objects (B8 R15); null in save games from before.</summary>
    public IReadOnlyList<Writing.WrittenText>? Writing { get; init; }

    /// <summary>Who has seen which text ("inhabitant|object", R15 found again); null when nobody has.</summary>
    public IReadOnlyList<string>? WritingSeen { get; init; }

    /// <summary>The weather (B2 R13); null in worlds without weather and in older save games.</summary>
    public Weather.WeatherState? Weather { get; init; }

    /// <summary>
    /// The climate the player chose (B5 R1, B2676); null = the preset's climate (also every older save game).
    /// </summary>
    public string? Climate { get; init; }

    /// <summary>A1768 (B2805): every value of the new-world form (size, grid, climate, start favour); null in save games from before.</summary>
    public WorldSpec? Spec { get; init; }

    /// <summary>
    /// The look epoch (B2-5 R16); null while the world is in its first epoch and in save games from before,
    /// which load in the first epoch.
    /// </summary>
    public string? LookEpoch { get; init; }

    /// <summary>
    /// Seen cells (B2-6 R14): the player's view and the cells per inhabitant. Null on worlds without an
    /// island and in save games from before, which start with what the inhabitants see when loaded.
    /// </summary>
    public Exploration.ExplorationState? Exploration { get; init; }

    /// <summary>New skills of inventions (A1372); null in save games from before or without any.</summary>
    public SkillRegisterState? Skills { get; init; }

    /// <summary>Needs inventions brought (A1372); null in save games from before or without any.</summary>
    public NeedRegisterState? Needs { get; init; }

    /// <summary>Practised skill gains per inhabitant (B5 part); null when nobody has practised.</summary>
    public IReadOnlyList<SkillGain>? SkillGains { get; init; }

    /// <summary>The mailbox (B6 R11); null in save games from before.</summary>
    public Player.MailboxState? Mailbox { get; init; }

    /// <summary>The player's favourites (B6 R19); null in save games from before or with none marked.</summary>
    public Player.FavouritesState? Favourites { get; init; }

    /// <summary>
    /// True when the save game knows own names (W1698), even if nobody has one; false in save games from before,
    /// whose inhabitants get their names from the seed on load and know nobody's name.
    /// </summary>
    public bool NamesSaved { get; init; }

    /// <summary>Conversations with the player (B6 R13); null when nobody has been spoken to.</summary>
    public Player.ConversationState? Conversation { get; init; }

    /// <summary>
    /// Fingerprint of the content data the world ran with (set by the saving host, not world state and not in
    /// the hash); null in older save games and when the host did not set it. Replays compare it first.
    /// </summary>
    public string? ContentFingerprint { get; init; }

    /// <summary>
    /// Each inhabitant's diary of started actions (TL #20472): presentation-only history, saved but not world
    /// state and not in the hash; null in save games from before (they start with an empty diary).
    /// </summary>
    public IReadOnlyList<DiaryEntry>? Diary { get; init; }

    /// <summary>The diary's running number (continues across save and load); null in saves from before.</summary>
    public long? DiaryVersion { get; init; }

    /// <summary>
    /// The world's laws version (A3206, <see cref="SimulationHost.LawsVersion"/>); null in saves from before (version 0:
    /// rules apply from their tech level on, as when the world was made).
    /// </summary>
    public int? LawsVersion { get; init; }

    /// <summary>
    /// Open memory and question jobs of the compute night (B4a R5, B7); null while there are none and in save
    /// games from before.
    /// </summary>
    public Night.NightJobsState? NightJobs { get; init; }

    /// <summary>The world's judged tries, open process jobs and variant types (B2687 K2); null = none.</summary>
    public Objects.ProcessState? Processes { get; init; }

    /// <summary>Burning things with the tick they burn down (B2687 K3); null = none.</summary>
    public IReadOnlyList<Objects.BurningThing>? Burning { get; init; }

    /// <summary>Fading and forgotten knowledge (D1017 G1); null = none.</summary>
    public Inhabitants.ForgettingState? Forgetting { get; init; }

    /// <summary>The nature takt's sums (A1380); null = none.</summary>
    public Nature.NatureState? Nature { get; init; }

    /// <summary>The animal stocks (B4b K4); null = none.</summary>
    public Nature.AnimalStockState? Animals { get; init; }

    /// <summary>A3091: the single animals (only when there were any).</summary>
    public Nature.CreatureState? Creatures { get; init; }


    /// <summary>Things that came after the world start, with the tick they came (D711 section 5); null = none.</summary>
    public IReadOnlyList<Objects.PlacedThing>? Placed { get; init; }

    /// <summary>A1578: dug cells (null = none, older saves).</summary>
    public IReadOnlyList<Objects.DugCell>? Dug { get; init; }

    /// <summary>A1393 PR2b: who is on the water (null when nobody is).</summary>
    public IReadOnlyList<Map.Voyage>? Voyages { get; init; }

    /// <summary>A3219: who carries which small child (null while nobody does).</summary>
    public IReadOnlyList<Family.CarriedChild>? CarriedChildren { get; init; }

    /// <summary>A1393 PR4: the settlements (null while there is none).</summary>
    public IReadOnlyList<Map.Settlement>? Settlements { get; init; }
    /// <summary>A1576: things worn by use (null = none, older saves).</summary>
    public IReadOnlyList<Objects.UsedThing>? Used { get; init; }

    /// <summary>A3161: the marks on things (null = none, older saves).</summary>
    public IReadOnlyList<Objects.SavedMark>? Marks { get; init; }

    /// <summary>A1816: the body stores that are not full (stamina, health); null = all full or the switch off.</summary>
    public IReadOnlyList<Inhabitants.StoredBody>? Stores { get; init; }

    /// <summary>A1816 step 2: the complaints the inhabitants have; null = none or the switch off.</summary>
    public IReadOnlyList<Inhabitants.HeldCondition>? Conditions { get; init; }

    /// <summary>A1392 PR4: pains and care after a pain; null without any.</summary>
    public Inhabitants.PainState? Pain { get; init; }

    /// <summary>A2405: what the inhabitants did, the life record and callings; null = nothing counted.</summary>
    public IReadOnlyList<Inhabitants.CountedLife>? Activities { get; init; }

    /// <summary>A1343 8c: the daily census (statistics tab); null or empty = none yet.</summary>
    public IReadOnlyList<Inhabitants.CensusDay>? Census { get; init; }

    /// <summary>A1391 PR5: knowledge lost by deaths since the last census day (null = none).</summary>
    public int? CensusLostToday { get; init; }

    /// <summary>How wet the inhabitants are (B5-11); null = nobody.</summary>
    public IReadOnlyList<Inhabitants.WetInhabitant>? Wet { get; init; }

    /// <summary>Overuse of field cells (A1380 N2); null = none.</summary>
    public IReadOnlyList<Map.OveruseCell>? Overuse { get; init; }

    /// <summary>Who is up in a crown (D1105 H3b); null = nobody.</summary>
    public IReadOnlyList<Inhabitants.UpInhabitant>? Climbed { get; init; }

    /// <summary>The reached milestones (B2598, A1583); null = none.</summary>
    public IReadOnlyList<Inventions.ReachedMilestone>? Milestones { get; init; }

    /// <summary>The chronicle's day narratives and its open night job (B8 R10, A1355); null = none told yet.</summary>
    public Night.ChronicleNightState? ChronicleNight { get; init; }

    /// <summary>Talks between two inhabitants (A1735): open dialogue jobs, last talk per pair; null = none yet.</summary>
    public Inhabitants.DialogueState? Dialogue { get; init; }

    /// <summary>The day requests of the last game hour (A1587); null = none counted.</summary>
    public Decisions.AiBudgetState? AiBudget { get; init; }

    /// <summary>A1390 PR2: open proposals and resting pairs; null when there are none (and in older saves).</summary>
    public Family.FamilyState? Family { get; init; }

    /// <summary>A1392 PR1: who is fading since when, the dead and their resting bodies; null when there is nothing (and in older saves).</summary>
    public Inhabitants.LifeEndState? LifeEnd { get; init; }

    /// <summary>The night queue (A1766): jobs held by day for the night; null = none.</summary>
    public Night.NightQueueState? NightQueue { get; init; }
}

/// <summary>Captures and restores the complete state of a <see cref="SimulationHost"/>.</summary>
public static class StateCodec
{
    /// <summary>Takes the complete state.</summary>
    public static SaveState Capture(SimulationHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var (counter, questions, lastAsked) = host.Decisions.CaptureState();
        return new SaveState(
            host.World.Seed,
            host.World.Tick,
            host.World.Random.Snapshot(),
            host.Objects.NextNumber,
            [.. host.Objects.All],
            [.. host.Inhabitants.All.Select(i => new SavedInhabitant(
                i.Id,
                i.Sex,
                i.Group,
                i.Position,
                new Dictionary<string, double>(i.Needs, StringComparer.Ordinal),
                new Dictionary<string, double>(i.Moods, StringComparer.Ordinal),
                new Dictionary<string, double>(i.Traits, StringComparer.Ordinal),
                i.WillToLive,
                i.NeglectTicks,
                i.Activity,
                i.Planned,
                [.. i.Beliefs.All.Select(b => new SavedBelief(b.TypeId, b.PropertyId, b.Belief.Value, b.Belief.Confidence, b.Belief.Source, b.Belief.ToldBy, b.Belief.Tick, b.Belief.Depth > 0 ? b.Belief.Depth : null))],
                i.Appearance,
                [.. i.Relationships.All.Select(r => new SavedRelation(r.Other, r.Relation.Affection, r.Relation.Trust, r.Relation.Respect))],
                i.SearchSince.Count > 0 ? new Dictionary<string, long>(i.SearchSince, StringComparer.Ordinal) : null,
                i.Places.Count > 0 ? [.. i.Places.Select(p => new SavedPlace(p.Key, p.Value.TypeId, p.Value.Position, p.Value.Tick))] : null,
                i.Repeat,
                i.Resting.Count > 0 ? [.. i.Resting] : null,
                i.Name,
                i.KnownNames.Count > 0 ? [.. i.KnownNames] : null,
                i.Met.Count > 0 ? [.. i.Met] : null,
                i.Imprints.Count > 0 ? [.. i.Imprints.Select(p => new SavedImprint(p.Key.Action, p.Key.AboutKind, p.Key.AboutId, p.Key.TimeOfDay, p.Value))] : null,
                i.Memory.HasState ? new SavedMemory(i.Memory.Summary, i.Memory.LastSeq, [.. i.Memory.Events], [.. i.Memory.Firsts], i.Memory.SealedSeq) : null,
                i.Ideas.HasState ? new SavedIdeas(i.Ideas.Counter, [.. i.Ideas.Ideas], [.. i.Ideas.Intentions]) : null,
                i.FeltPlaces.Count > 0 ? [.. i.FeltPlaces.Select(p => new SavedFeltPlace(p.Key, p.Value.Felt, p.Value.Tick))] : null,
                i.Held,
                i.BornTick,
                i.Worn,
                i.OwnPlace,
                i.LastSeen.Count > 0 ? [.. i.LastSeen.Select(l => new SavedSeen(l.Key, l.Value.Position, l.Value.Tick))] : null,
                i.Partners.Count > 0 ? [.. i.Partners] : null,
                i.HabitStarted.Count > 0 ? [.. i.HabitStarted.Select(h => new SavedHabitStart(h.Key.Action, h.Key.AboutKind, h.Key.AboutId, h.Key.TimeOfDay, h.Value))] : null,
                i.PlayerCalled,
                i.PlayerCalled is null ? null : i.PlayerNameHeard,
                i.Fruitless.Count > 0 ? [.. i.Fruitless] : null,
                i.Origin,
                i.Carried.Count > 0 ? [.. i.Carried] : null,
                i.Nicknames.Count > 0 ? [.. i.Nicknames.Select(n => new SavedNickname(n.Key, n.Value.Feature, n.Value.Heard, n.Value.Tick))] : null,
                i.LastNear.Count > 0 ? [.. i.LastNear.Select(n => new SavedNear(n.Key, n.Value))] : null,
                i.TriedInVain.Count > 0 ? [.. i.TriedInVain] : null,
                i.Unreached.Count > 0 ? [.. i.Unreached] : null,
                i.Woken))],
            counter,
            [.. questions.Select(q => new SavedQuestion(q.Id, q.InhabitantId, q.Kind, q.Subject, q.RequestId, q.AskedTick, [.. q.Options.Select(o => new SavedOption(o.OptionId, o.Action, o.TargetId, q.PartnersOf(o.OptionId) is { Count: > 0 } p ? p : null, q.RememberedOf(o.OptionId)))], q.RetryAtTick, q.Json))],
            lastAsked,
            [.. host.Decisions.Log.Entries],
            host.Map?.Island.PresetId,
            host.Map?.IslandHash,
            host.Map is null ? null : [.. host.Map.Occurrences],
            host.Inventions.Capture(),
            [.. host.Chronicle.All])
        {
            Player = host.Player.Capture(),
            Writing = host.Writing.HasState ? host.Writing.Capture() : null,
            WritingSeen = host.Writing.Seen.Count > 0 ? host.Writing.Seen : null,
            IslandData = host.Map is { } map ? Map.IslandCodec.Encode(map.Island, map.CellSizeCm) : null,
            Regions = host.Map is { Regions.Count: > 0 } reachedMap
                ? [.. reachedMap.Regions.Select(r => new SavedRegion(r.Region.Index, r.Region.OffsetX, r.Region.OffsetZ, r.Tick, Map.IslandCodec.Encode(r.Region.Island, reachedMap.CellSizeCm)))]
                : null,
            Weather = host.WeatherSystem?.Capture(),
            Climate = host.Options.Climate,
            Spec = host.Options.Spec,
            LookEpoch = host.LookEpoch.Capture(),
            Exploration = host.Exploration?.Capture(),
            Skills = host.Skills.HasState ? host.Skills.Capture() : null,
            Needs = host.Needs.HasState ? host.Needs.Capture() : null,
            SkillGains = host.SkillLevels.HasState ? host.SkillLevels.Capture() : null,
            Mailbox = host.Mailbox.Capture(),
            Favourites = host.Favourites.HasState ? host.Favourites.Capture() : null,
            NamesSaved = true,
            Conversation = host.Conversation.HasState || host.Conversation.Log.Count > 0 ? host.Conversation.Capture() : null,
            Diary = host.Diary.All,
            DiaryVersion = host.Diary.Version,
            LawsVersion = host.LawsVersion == 0 ? null : host.LawsVersion,
            NightJobs = host.NightJobs.HasState ? host.NightJobs.Capture() : null,
            Processes = host.Processes is { HasState: true } processes ? processes.Capture() : null,
            Burning = host.Fire.HasState ? host.Fire.Capture() : null,
            Forgetting = host.Forgetting.HasState ? host.Forgetting.Capture() : null,
            Nature = host.Nature is { HasState: true } nature ? nature.Capture() : null,
            Animals = host.Animals is { HasState: true } animals ? animals.Capture() : null,
            Creatures = host.Creatures is { HasState: true } creatures ? creatures.Capture() : null,
            Placed = host.Durability is { HasState: true } durability ? durability.Capture() : null,
            Dug = host.Digging is { HasState: true } digging ? digging.Capture() : null,
            Voyages = host.Crossing is { HasState: true } crossing ? crossing.Capture() : null,
            Settlements = host.Settlements is { HasState: true } settled ? settled.Capture() : null,
            CarriedChildren = host.Carry?.ToSave(),
            Used = host.Durability?.CaptureUses() is { Count: > 0 } used ? used : null,
            Marks = host.ThingMarks is { HasState: true } marks ? marks.Capture() : null,
            Wet = host.Body is { HasState: true } body ? body.Capture() : null,
            Activities = host.Activities is { HasState: true } activities ? activities.Capture() : null,
            Census = host.Census is { Days.Count: > 0 } census ? census.Capture() : null,
            CensusLostToday = host.Census is { LostToday: > 0 } lost ? lost.LostToday : null,
            Stores = host.Stores is { HasState: true } stores ? stores.Capture() : null,
            Conditions = host.Conditions is { HasState: true } conditions ? conditions.Capture() : null,
            Pain = host.Pain is { HasState: true } pain ? pain.Capture() : null,
            Overuse = host.Map?.CaptureOveruse() is { Count: > 0 } overuse ? overuse : null,
            Climbed = host.Body is { HasState: true } up ? up.CaptureUp() : null,
            Milestones = host.Milestones.HasState ? host.Milestones.Capture() : null,
            ChronicleNight = host.ChronicleNight.HasState ? host.ChronicleNight.Capture() : null,
            Dialogue = host.Dialogue.HasState ? host.Dialogue.Capture() : null,
            AiBudget = host.Budget.HasState ? host.Budget.Capture() : null,
            Family = host.Family is { HasState: true } family ? family.Capture() : null,
            LifeEnd = host.LifeEnd is { HasState: true } lifeEnd ? lifeEnd.Capture() : null,
            NightQueue = host.NightQueue.HasState ? host.NightQueue.Capture() : null,
        };
    }

    /// <summary>Rebuilds a simulation from a saved state with the given content and decider port.</summary>
    public static SimulationHost Restore(SimulationHostFactory factory, SaveState state)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(state);
        var world = World.Restore(state.Seed, factory.Content.Calendar, state.Tick, state.Streams);
        // Saves with island data load that island (B2 R11); older saves generate it again and are
        // checked against their island hash below.
        var host = factory.Assemble(world, state.WorldPreset, state.IslandData is { } data ? Map.IslandCodec.Decode(data) : null, state.Climate, state.Spec);

        // The island is generated again from the current data; if data or generator changed since the
        // save, the world would differ silently, so such a save is refused (review GW2 #56).
        if (state.IslandHash is not null && host.Map?.IslandHash != state.IslandHash)
        {
            throw new InvalidDataException(
                $"The island of this save game (preset '{state.WorldPreset}', hash {state.IslandHash[..12]}) differs from the island the current data generate ({host.Map?.IslandHash[..12] ?? "none"}): world data or generator changed since the save.");
        }

        // Runtime types first: objects of invented types are restored right after. The variants of processing come before
        // the inventions (GW2 #28573): an invention made of a processed material takes the variant's properties, and they
        // are only known once the variant is registered - otherwise a loaded invention lost them (B4b runs 1 and 7).
        // A3206: the world keeps the laws it was made with - before the inventions, whose truth depends on them.
        host.UseLaws(state.LawsVersion ?? 0);
        host.Processes?.Restore(state.Processes);
        if (state.Inventions is not null)
        {
            host.Inventions.Restore(state.Inventions);
        }

        host.Chronicle.Restore(state.Chronicle ?? []);
        host.Skills.Restore(state.Skills);
        host.Needs.Restore(state.Needs);
        host.SkillLevels.Restore(state.SkillGains);
        foreach (var obj in state.Objects)
        {
            host.Objects.Restore(obj, state.NextObjectNumber);
        }

        // Texts after their objects (a text needs its object).
        host.Writing.Restore(state.Writing, state.WritingSeen);

        host.Objects.Restore(state.NextObjectNumber);
        host.Map?.Restore(state.Occurrences ?? []);
        foreach (var saved in state.Inhabitants)
        {
            var inhabitant = new Inhabitant(
                saved.Id,
                saved.Sex,
                saved.Group,
                saved.Position,
                // A1690 (B5 R25): a need the save does not know yet (cleanliness) starts full, as in a new world.
                WithNewNeeds(saved.Needs, host.Content.InhabitantModel),
                new Dictionary<string, double>(saved.Moods, StringComparer.Ordinal),
                // A2049: a trait the model no longer has (diligence, B2873 E6: gone into drive) is left behind on load.
                saved.Traits.Where(t => host.Content.InhabitantModel.Start.Traits.Any(r => r.Id == t.Key)).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal),
                saved.WillToLive)
            {
                NeglectTicks = saved.NeglectTicks,
                Activity = saved.Activity,
                Planned = saved.Planned,
                // Ids renamed since the save get their current ids (F4), so the figure can be drawn.
                Appearance = saved.Appearance?.WithCurrentIds(factory.Content.Appearance),
                Name = saved.Name,
            };
            inhabitant.KnownNames.UnionWith(saved.KnownNames ?? []);
            inhabitant.Met.UnionWith(saved.Met ?? []);
            foreach (var imprint in saved.Imprints ?? [])
            {
                inhabitant.Imprints[new ImprintKey(imprint.Action, imprint.AboutKind, imprint.AboutId, imprint.TimeOfDay)] = imprint.Count;
            }

            foreach (var belief in saved.Beliefs)
            {
                inhabitant.Beliefs.Set(belief.TypeId, belief.PropertyId, belief.Value, belief.Confidence, belief.Source, belief.ToldBy, belief.Tick, belief.Depth ?? 0);
            }

            foreach (var relation in saved.Relations ?? [])
            {
                inhabitant.Relationships.Set(relation.Other, new Relation(relation.Affection, relation.Trust, relation.Respect));
            }

            foreach (var (key, tick) in saved.SearchSince ?? new Dictionary<string, long>())
            {
                inhabitant.SearchSince[key] = tick;
            }

            if (saved.Memory is { } memory)
            {
                inhabitant.Memory.Restore(memory.Summary, memory.LastSeq, memory.Events, memory.Firsts, memory.SealedSeq);
            }

            if (saved.Ideas is { } ideas)
            {
                inhabitant.Ideas.Restore(ideas.Counter, ideas.Ideas, ideas.Intentions);
            }

            inhabitant.Repeat = saved.Repeat;
            inhabitant.BornTick = saved.BornTick;
            inhabitant.Held = saved.Held;
            if (saved.Held is { } held)
            {
                host.Objects.SetHeld(held, inhabitant.Id);
            }

            foreach (var thing in saved.Carried ?? [])
            {
                inhabitant.Carried.Add(thing);
                host.Objects.SetHeld(thing, inhabitant.Id);
            }

            foreach (var nickname in saved.Nicknames ?? [])
            {
                inhabitant.Nicknames[nickname.Other] = new HeldNickname(nickname.Feature, nickname.Heard, nickname.Tick);
            }

            inhabitant.Worn = saved.Worn;
            inhabitant.OwnPlace = saved.OwnPlace;
            if (saved.Worn is { } worn)
            {
                host.Objects.SetHeld(worn, inhabitant.Id);
            }

            inhabitant.Resting.AddRange(saved.Resting ?? []);
            inhabitant.Fruitless.AddRange(saved.Fruitless ?? []);
            inhabitant.TriedInVain.AddRange(saved.TriedInVain ?? []);
            inhabitant.Unreached.AddRange(saved.Unreached ?? []);
            inhabitant.Woken = saved.Woken;
            inhabitant.Origin = saved.Origin;

            foreach (var place in saved.Places ?? [])
            {
                inhabitant.Places[place.ObjectId] = new PlaceMemory(place.TypeId, place.Position, place.Tick);
            }

            foreach (var seen in saved.LastSeen ?? [])
            {
                inhabitant.LastSeen[seen.Other] = new SeenAt(seen.Position, seen.Tick);
            }

            foreach (var near in saved.LastNear ?? [])
            {
                inhabitant.LastNear[near.Other] = near.Tick;
            }

            foreach (var started in saved.HabitStarted ?? [])
            {
                inhabitant.HabitStarted[new ImprintKey(started.Action, started.AboutKind, started.AboutId, started.TimeOfDay)] = started.Tick;
            }

            foreach (var partner in saved.Partners ?? [])
            {
                inhabitant.Partners.Add(partner);
            }

            inhabitant.PlayerCalled = saved.PlayerCalled;
            inhabitant.PlayerNameHeard = saved.PlayerNameHeard == true;

            foreach (var felt in saved.FeltPlaces ?? [])
            {
                inhabitant.FeltPlaces[felt.Place] = new FeltPlace(felt.Felt, felt.Tick);
            }

            host.Inhabitants.Add(inhabitant);
        }

        // B2937 (A3096): a start pair has not met at the start any more - who met whom comes from the save alone.

        // B9 R1 (review GW3 #437): age and phase follow from the ticks of birth - set at once, not at the first step.
        host.Aging?.Refresh(state.Tick);

        // Save games from before names (W1698): everyone gets an own name from the seed, nobody knows another's.
        if (!state.NamesSaved)
        {
            host.Inhabitants.GiveNames(state.Seed);
        }

        host.Decisions.RestoreState(
            state.QuestionCounter,
            state.Questions.Select(q => new OpenQuestion(
                q.Id, q.InhabitantId, q.Kind, q.Subject, q.RequestId, q.AskedTick, [.. q.Options.Select(o => (o.OptionId, o.Action, o.TargetId))], q.RetryAtTick,
                q.Options.Any(o => o.Partners is { Count: > 0 }) ? q.Options.Where(o => o.Partners is { Count: > 0 }).ToDictionary(o => o.OptionId, o => o.Partners!, StringComparer.Ordinal) : null,
                q.Json,
                q.Options.Any(o => o.Remembered is not null) ? q.Options.Where(o => o.Remembered is not null).ToDictionary(o => o.OptionId, o => o.Remembered!, StringComparer.Ordinal) : null)),
            state.LastAsked,
            state.DecisionLog);
        host.Player.Restore(state.Player);
        host.Mailbox.Restore(state.Mailbox);
        host.Favourites.Restore(state.Favourites);
        host.Conversation.Restore(state.Conversation);
        if (state.Weather is not null)
        {
            host.WeatherSystem?.Restore(state.Weather, state.Tick);
        }

        host.LookEpoch.Restore(state.LookEpoch);

        // A1393: the reached regions before what lies on them (the seen cells of a region need its grid).
        foreach (var region in state.Regions ?? [])
        {
            host.Map?.Reach(new Map.RegionIsland(region.Index, region.OffsetX, region.OffsetZ, Map.IslandCodec.Decode(region.Data).Island), region.Tick);
        }

        if (host.Exploration is { } exploration)
        {
            if (state.Exploration is not null)
            {
                exploration.Restore(state.Exploration);
            }
            else
            {
                // A save game from before the cloud cover (B2-6 R14) starts with what the inhabitants see now.
                exploration.Look();
            }

            // Where each inhabitant last looked from and how far it saw then is saved with the seen cells
            // (B2594: the sight range changes with the weather), so the first tick after a load looks again
            // exactly where the world that was never saved would. The weather is restored above, before this.
        }

        host.Diary.Restore(state.Diary ?? [], state.DiaryVersion);
        host.NightJobs.Restore(state.NightJobs);
        host.Fire.Restore(state.Burning, state.Tick);
        host.Forgetting.Restore(state.Forgetting);
        host.Nature?.Restore(state.Nature);
        host.Animals?.Restore(state.Animals);
        host.Creatures?.Restore(state.Creatures);
        host.Durability?.Restore(state.Placed, state.Tick, state.Used);
        host.ThingMarks?.Restore(state.Marks); // A3161
        host.Digging?.Restore(state.Dug);
        host.Crossing?.Restore(state.Voyages);
        host.Settlements?.Restore(state.Settlements);
        host.Carry?.Restore(state.CarriedChildren);
        host.Body?.Restore(state.Wet);
        host.Activities?.Restore(state.Activities);
        host.Census?.Restore(state.Census, state.CensusLostToday ?? 0);
        host.Stores?.Restore(state.Stores);
        host.Conditions?.Restore(state.Conditions);
        host.Pain?.Restore(state.Pain);
        host.Map?.RestoreOveruse(state.Overuse);
        host.Body?.RestoreUp(state.Climbed);
        host.Milestones.Restore(state.Milestones);
        host.ChronicleNight.Restore(state.ChronicleNight);
        host.Dialogue.Restore(state.Dialogue);
        host.Budget.Restore(state.AiBudget);
        host.Family?.Restore(state.Family);
        host.LifeEnd?.Restore(state.LifeEnd);
        host.Inventions.LeaveTheGone(id => host.Inhabitants.TryGet(id, out _)); // A3237: an older save's wish of one who died
        foreach (var gone in host.Decisions.CaptureState().Questions.Select(q => q.InhabitantId).Distinct(StringComparer.Ordinal)
            .Where(id => !host.Inhabitants.TryGet(id, out _)).Order(StringComparer.Ordinal).ToList())
        {
            host.Decisions.DropQuestionsOf(host.World, gone); // A3237: and its open questions, as the farewell drops them
        }
        host.NightQueue.Restore(state.NightQueue);
        host.UseLoggedPlayerSettings();
        return host;
    }

    /// <summary>A1690 (B5 R25): the saved needs, with every need of the model the save does not know added full.</summary>
    private static Dictionary<string, double> WithNewNeeds(IReadOnlyDictionary<string, double> saved, Contracts.InhabitantModel model)
    {
        var needs = new Dictionary<string, double>(saved, StringComparer.Ordinal);
        foreach (var need in model.Needs)
        {
            needs.TryAdd(need.Id, 1.0);
        }

        return needs;
    }
}

/// <summary>Everything needed to assemble a simulation around a world (content, decider settings, port, locale).</summary>
public sealed class SimulationHostFactory(Content.ContentSet content, Contracts.DeciderSettings settings, IDecisionPort port, string displayLocale, IJobPort? jobPort = null, SimulationHostOptions? options = null)
{
    /// <summary>The content.</summary>
    public Content.ContentSet Content { get; } = content;

    /// <summary>Assembles the systems around <paramref name="world"/>.</summary>
    public SimulationHost Assemble(World world) => Assemble(world, null);

    /// <summary>Assembles the systems around <paramref name="world"/>, on the island of the preset if one is given.</summary>
    public SimulationHost Assemble(World world, string? worldPreset) => Assemble(world, worldPreset, null);

    /// <summary>Assembles the systems around <paramref name="world"/>, on a saved island if one is given (B2 R11).</summary>
    public SimulationHost Assemble(World world, string? worldPreset, (Map.GeneratedIsland Island, int CellSizeCm)? savedIsland) =>
        SimulationHost.Assemble(Content, settings, world, port, displayLocale, worldPreset, jobPort, savedIsland, options);

    /// <summary>
    /// Assembles the systems around <paramref name="world"/> with exactly the climate of a save game (B5 R1):
    /// null means the preset's climate, whatever the factory's options say (review GW1 #318). The world specification
    /// (A1768) comes with it, so the next save keeps it.
    /// </summary>
    public SimulationHost Assemble(World world, string? worldPreset, (Map.GeneratedIsland Island, int CellSizeCm)? savedIsland, string? climate, WorldSpec? spec = null) =>
        SimulationHost.Assemble(Content, settings, world, port, displayLocale, worldPreset, jobPort, savedIsland,
            (options ?? new SimulationHostOptions()) with { Climate = climate, Spec = spec });
}
