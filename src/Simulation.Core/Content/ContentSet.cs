using System.Collections.Frozen;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Safety;
using GlassWorld.Simulation.Time;

namespace GlassWorld.Simulation.Content;

/// <summary>
/// All data files the core needs, loaded from a content folder. Every file goes through
/// <see cref="ContractSerializer"/> (schema check before use, ADR-0007); cross-file rules are checked
/// by the receiving types. Files are read in ordinal name order so the result never depends on the
/// file system's enumeration order.
/// </summary>
public sealed class ContentSet
{
    private ContentSet(
        WorldCalendar calendar,
        ObjectCatalog objects,
        CombinationRuleSet combinations,
        IReadOnlyDictionary<VocabularyKind, Vocabulary> vocabularies,
        InhabitantModel inhabitantModel,
        ActionRules actions,
        UtilityBrain brain,
        WorldGenContent worldGen,
        GiftRules giftRules,
        FavorSettings favor,
        InventionRules inventions,
        ChronicleKinds chronicle,
        WritingMedia writing,
        SkillPractice skillPractice,
        MessageKinds messageKinds)
    {
        MessageKinds = messageKinds;
        GiftRules = giftRules;
        Favor = favor;
        Inventions = inventions;
        Chronicle = chronicle;
        Writing = writing;
        SkillPractice = skillPractice;
        Calendar = calendar;
        Objects = objects;
        Combinations = combinations;
        Vocabularies = vocabularies;
        InhabitantModel = inhabitantModel;
        Actions = actions;
        Brain = brain;
        WorldGen = worldGen;
    }

    /// <summary>Value ranges of the appearance record (content/look/appearance.json, B2 R27).</summary>
    public LookAppearance Appearance { get; private init; } = null!;

    /// <summary>Look epochs (content/look/epochs.json, B2-5 R16): the core checks epoch commands against them.</summary>
    public LookEpochs LookEpochs { get; private init; } = null!;

    /// <summary>Mailbox message kinds (content/player/message_kinds.json).</summary>
    public MessageKinds MessageKinds { get; }

    /// <summary>Knowledge with its source, trust and passing on (content/knowledge/settings.json, B4a R3/R4/R7).</summary>
    public KnowledgeSettings Knowledge { get; private init; } = null!;

    /// <summary>Event kinds the core may report (vocabulary <c>event</c>); reporting another kind is a data error.</summary>
    public FrozenSet<string> EventKinds { get; private init; } = FrozenSet<string>.Empty;

    /// <summary>Rules for gifts and calls for help (content/player/gift_rules.json).</summary>
    public GiftRules GiftRules { get; }

    /// <summary>Favour: maximum, start options, growth and costs (content/player/favor.json).</summary>
    public FavorSettings Favor { get; }

    /// <summary>World time.</summary>
    public WorldCalendar Calendar { get; }

    /// <summary>Object types and their truth.</summary>
    public ObjectCatalog Objects { get; }

    /// <summary>Combination rules.</summary>
    public CombinationRuleSet Combinations { get; }

    /// <summary>Vocabularies by kind.</summary>
    public IReadOnlyDictionary<VocabularyKind, Vocabulary> Vocabularies { get; }

    /// <summary>How needs, moods and the will to live behave; start ranges (content/inhabitants/model.json).</summary>
    public InhabitantModel InhabitantModel { get; }

    /// <summary>What actions do (content/effects).</summary>
    public ActionRules Actions { get; }

    /// <summary>Routine layer (content/behaviour/utility.json).</summary>
    public UtilityBrain Brain { get; }

    /// <summary>Walking speed and gaits (content/behaviour/gaits.json, F5264).</summary>
    public GaitTable Gaits { get; private init; } = null!;

    /// <summary>World generator and weather data (content/world, content/climate; B2).</summary>
    public WorldGenContent WorldGen { get; }

    /// <summary>Invention settings, vocabularies and content guard for the core's final check (D471 D5).</summary>
    public InventionRules Inventions { get; }

    /// <summary>The learning log per game day (content/learning/log.json, A1620), or null without the file.</summary>
    public LearningLogSettings? LearningLog { get; init; }

    /// <summary>Which core events become chronicle entries (content/chronicle/kinds.json).</summary>
    public ChronicleKinds Chronicle { get; }

    /// <summary>Writing carriers and what write/read need (content/writing/media.json, B8 R13-R15).</summary>
    public WritingMedia Writing { get; }

    /// <summary>Which action practises which skill (content/skills/practice.json, B5 R18).</summary>
    public SkillPractice SkillPractice { get; }

    /// <summary>
    /// A1653 (D1017 §3, B2707): the activity field of every action and every process (content/skills/fields.json) - the
    /// ground for counting what an inhabitant does and for professions; checked at load. Null in a data set without it.
    /// </summary>
    public ActivityFields? ActivityFields { get; init; }

    /// <summary>Talking with an inhabitant: limits and changes by outcome (content/player/conversation.json, B6 R13).</summary>
    public ConversationSettings Conversation { get; init; } = new();

    /// <summary>A1766 (B2789): which jobs the night queue holds by day in night_only, and how many a night sends (content/jobs/phases.json); null = none held.</summary>
    public NightQueue? NightQueue { get; init; }

    /// <summary>The basic processing rules (content/processes/rules.json, B2537) as a combine trial applies them (B2687 K2); null without the file.</summary>
    public ProcessRuleSet? Processes { get; init; }

    /// <summary>The nature takt (content/nature/settings.json, A1380); null without the file.</summary>
    public NatureSettings? Nature { get; init; }

    /// <summary>A1343 8c: population settings (content/world/population.json): the daily census, the cap (A1390 R25); null without the file.</summary>
    public PopulationSettings? Population { get; init; }

    /// <summary>A1390 (B9-4): family settings (content/family/settings.json): partnership frame, romantic actions; null without the file.</summary>
    public FamilySettings? Family { get; init; }

    /// <summary>The animal stocks (content/nature/animals.json, B4b K4); null without the file.</summary>
    public NatureAnimals? Animals { get; init; }

    /// <summary>A3091: the single animals as representatives of the stocks (content/nature/creatures.json); null without the file.</summary>
    public NatureCreatures? Creatures { get; init; }

    /// <summary>How long things last by material class (content/durability/settings.json, D711 section 5); null without the file.</summary>
    public DurabilitySettings? Durability { get; init; }

    /// <summary>A1578 (B4b K5): digging into the island's underground (content/world/digging.json), or null.</summary>
    public DiggingSettings? Digging { get; init; }

    /// <summary>A1393 PR2b (B9 R23): crossing the water on a thing that floats and carries (content/world/crossing.json), or null.</summary>
    public CrossingSettings? Crossing { get; init; }

    /// <summary>A3219 (D4866): small children in the arms of others (content/family/carry.json), or null.</summary>
    public CarrySettings? Carry { get; init; }

    /// <summary>A1393 PR4 (B9 R21): founding and joining settlements (content/world/settlements.json), or null.</summary>
    public SettlementSettings? Settlements { get; init; }

    /// <summary>A3146: what a held container can do (content/world/containers.json), or null.</summary>
    public ContainerSettings? Containers { get; init; }

    /// <summary>Rain, drying and sun on the body (B5-11, D1084); null = only the air is felt.</summary>
    public BodySettings? Body { get; init; }

    /// <summary>A2843: the data values a headless run may set for one world (content/headless/switches.json); null without the file.</summary>
    public DataSwitches? Switches { get; init; }

    /// <summary>How inhabitants age (B9 R1, content/life/aging.json); null = they do not.</summary>
    public LifeAging? Aging { get; init; }

    /// <summary>A1392 PR1 (B9 R15): the one death rule (content/life/death.json); null without the file.</summary>
    public LifeDeath? Death { get; init; }

    /// <summary>A1392 PR4 (B9 R14): pain (content/life/pain.json); null without the file - then nothing hurts.</summary>
    public LifePain? Pain { get; init; }

    /// <summary>Drying, spreading and remains of fire (B5-10, D1084); null = fires only burn down or go out.</summary>
    public FireSettings? Fire { get; init; }

    /// <summary>A1689 (B5 R33/R36/R44): daylight, moonlight, light sources and the sight by them; null = the weather alone decides the sight.</summary>
    public LightSettings? Light { get; init; }

    /// <summary>A1691 (B5 R34/R35): outlines beyond sight and where others were last seen; null = neither is told.</summary>
    public PerceptionSettings? Perception { get; init; }

    /// <summary>The milestones of the world (content/milestones/catalog.json, B2598); null = none.</summary>
    public MilestoneCatalog? Milestones { get; init; }

    /// <summary>Talent, forgetting and maximum of skill levels per inhabitant (content/skills/levels.json).</summary>
    public SkillLevelSettings SkillLevels { get; init; } = new();

    /// <summary>Loads and checks the content folder.</summary>
    public static ContentSet Load(string contentDirectory)
    {
        var vocabularies = Files(contentDirectory, "vocabulary")
            .Select(f => ContractSerializer.Deserialize<Vocabulary>(File.ReadAllText(f)))
            .ToDictionary(v => v.Kind);
        var calendar = WorldCalendar.FromJson(File.ReadAllText(Path.Combine(contentDirectory, "world", "time.json")));
        var objects = ObjectCatalog.Create(
            Files(contentDirectory, "objects").Select(f => ContractSerializer.Deserialize<ObjectTypes>(File.ReadAllText(f))),
            Required(vocabularies, VocabularyKind.Property));
        var combinations = CombinationRuleSet.Create(
            Files(contentDirectory, "rules").Select(f => ContractSerializer.Deserialize<CombinationRules>(File.ReadAllText(f))),
            objects,
            Required(vocabularies, VocabularyKind.Action));
        var model = ContractSerializer.Deserialize<InhabitantModel>(File.ReadAllText(Path.Combine(contentDirectory, "inhabitants", "model.json")));
        var needs = Ids(vocabularies, VocabularyKind.Need);
        var moods = Ids(vocabularies, VocabularyKind.Mood);
        // D1105 H3: the reach names known actions.
        if (model.Reach?.Actions.Where(a => !Ids(vocabularies, VocabularyKind.Action).Contains(a)).ToList() is { Count: > 0 } unknownReach)
        {
            throw new InvalidDataException($"Inhabitant model: reach names unknown actions [{string.Join(", ", unknownReach)}].");
        }

        // A3321: the property that lengthens the reach is a known one.
        if (model.Reach?.WithHeld is { } withHeld && !Ids(vocabularies, VocabularyKind.Property).Contains(withHeld.Property))
        {
            throw new InvalidDataException($"Inhabitant model: reach.with_held names the unknown property '{withHeld.Property}'.");
        }

        CheckModel(model, needs, moods, Ids(vocabularies, VocabularyKind.Trait),
            vocabularies.TryGetValue(VocabularyKind.Sensation, out var sensations) ? sensations.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal) : []);
        var conversation = ContractSerializer.Deserialize<ConversationSettings>(File.ReadAllText(Path.Combine(contentDirectory, "player", "conversation.json")));
        if (conversation.Praise is { } praise && !moods.Contains(praise.Mood))
        {
            // A1538 (review GW2 #345): a typo would silently skip the mood.
            throw new InvalidDataException($"conversation praise names unknown mood '{praise.Mood}'");
        }

        // A1735: a talk begins with an action aimed at another inhabitant; a typo would silently never talk.
        var towardsInhabitant = Required(vocabularies, VocabularyKind.Action).Entries.Where(e => e.Target == VocabularyEntryTarget.Inhabitant).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        if (conversation.Dialogue?.Actions.FirstOrDefault(a => !towardsInhabitant.Contains(a)) is { } notTowards)
        {
            throw new InvalidDataException($"conversation dialogue names '{notTowards}', which is no action aimed at an inhabitant");
        }

        var actionIds = Ids(vocabularies, VocabularyKind.Action);
        if (model.Diary?.LeftOutActions?.FirstOrDefault(a => !actionIds.Contains(a)) is { } unknownAction)
        {
            throw new InvalidDataException($"Inhabitant model: diary.left_out_actions names unknown action '{unknownAction}'.");
        }

        CheckComfortZone(model.ComfortZone, needs, actionIds);

        var actions = ActionRules.Create(
            Files(contentDirectory, "effects").Select(f => ContractSerializer.Deserialize<ActionEffects>(File.ReadAllText(f))),
            objects,
            Required(vocabularies, VocabularyKind.Action),
            needs,
            moods,
            calendar.Settings.TicksPerHour,
            Ids(vocabularies, VocabularyKind.Event),
            model.Start.Traits.Select(t => t.Id).ToHashSet(StringComparer.Ordinal),
            vocabularies.TryGetValue(VocabularyKind.Mark, out var markWords) ? markWords.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal) : null); // A3161
        // A1384 (R18): an action's table by level names a skill the inhabitants have.
        var skillIds = model.Skills.Select(k => k.Id).ToHashSet(StringComparer.Ordinal);
        if (actions.Actions.Select(a => (Action: a, Skilled: actions.Skilled(a))).FirstOrDefault(a => a.Skilled is { } k && !skillIds.Contains(k.Skill)) is { Skilled: { } unknownSkill } wrong)
        {
            throw new InvalidDataException($"Action '{wrong.Action}' is shaped by unknown skill '{unknownSkill.Skill}'.");
        }

        var knowledge = LoadKnowledge(contentDirectory, vocabularies, objects, actions, model);
        var brain = new UtilityBrain(
            ContractSerializer.Deserialize<UtilityWeights>(File.ReadAllText(Path.Combine(contentDirectory, "behaviour", "utility.json"))),
            actions,
            needs,
            objects.PropertyVocabulary,
            Required(vocabularies, VocabularyKind.Action).Entries.Where(e => (e.Target ?? VocabularyEntryTarget.None) == VocabularyEntryTarget.None).Select(e => e.Id).ToFrozenSet(StringComparer.Ordinal),
            Ids(vocabularies, VocabularyKind.Trait),
            model.Needs.Where(n => n.NeglectBelow > 0).ToFrozenDictionary(n => n.Id, n => n.NeglectBelow, StringComparer.Ordinal),
            Familiarity.From(model.Togetherness, knowledge.RelationshipStart),
            Required(vocabularies, VocabularyKind.Action).Entries.Where(e => e.Target == VocabularyEntryTarget.Inhabitant).Select(e => e.Id).ToFrozenSet(StringComparer.Ordinal));
        if (brain.AimsAtInhabitants && brain.Familiarity is null)
        {
            // Who is familiar and who is asleep is defined once, by togetherness (W1744).
            throw new InvalidDataException("Utility weights: a consideration with target_inhabitant needs the togetherness section of the inhabitant model.");
        }

        var gaits = ContractSerializer.Deserialize<GaitSettings>(File.ReadAllText(Path.Combine(contentDirectory, "behaviour", "gaits.json")));
        var worldGen = WorldGenContent.Load(contentDirectory, vocabularies, objects, calendar, gaits.Spacing?.MinSeparationM ?? 0);
        var jobPhases = ContractSerializer.Deserialize<JobPhases>(File.ReadAllText(Path.Combine(contentDirectory, "jobs", "phases.json")));
        // A1766: a typo in a held kind would silently hold nothing of it.
        var jobKinds = Enum.GetValues<JobKind>().Select(k => k.ToString().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (jobPhases.NightQueue?.HeldKinds.FirstOrDefault(k => !jobKinds.Contains(k)) is { } unknownKind)
        {
            throw new InvalidDataException($"jobs/phases.json night_queue holds '{unknownKind}', which is no job kind");
        }

        var inventionSettings = ContractSerializer.Deserialize<InventionSettings>(File.ReadAllText(Path.Combine(contentDirectory, "invention", "settings.json")));
        var inventions = new InventionRules(
            inventionSettings,
            objects.PropertyVocabulary,
            // An action that exists only in one situation (only_when, e.g. a stuck building) is no invention's purpose.
            // A reserved word (B9 R26) neither, nor a word never made for (no_invention: partnership, A1390 PR2).
            Required(vocabularies, VocabularyKind.Action).Entries.Where(e => e.OnlyWhen is null && e.Reserved != true && e.NoInvention != true).Select(e => e.Id).ToFrozenSet(StringComparer.Ordinal),
            Ids(vocabularies, VocabularyKind.Process).ToFrozenSet(StringComparer.Ordinal),
            [.. Required(vocabularies, VocabularyKind.Tech_level).Entries.Select(e => e.Id)],
            TextGuard.FromJson(File.ReadAllText(Path.Combine(contentDirectory, "safety", "rules.json"))),
            new BuildRules(
                ContractSerializer.Deserialize<BuildSettings>(File.ReadAllText(Path.Combine(contentDirectory, "build", "settings.json"))),
                ContractSerializer.Deserialize<BuildKit>(File.ReadAllText(Path.Combine(contentDirectory, "build", "kit.json"))),
                model.Needs.Where(n => n.NeglectBelow > 0).Select(n => n.Id).ToFrozenSet(StringComparer.Ordinal),
                jobPhases.NightDayPhases.ToFrozenSet(StringComparer.Ordinal),
                ContractSerializer.Deserialize<SoundGeneration>(File.ReadAllText(Path.Combine(contentDirectory, "sound", "generation.json"))),
                ContractSerializer.Deserialize<ImageGeneration>(File.ReadAllText(Path.Combine(contentDirectory, "image", "generation.json"))),
                jobPhases.WaitForSleepersHours,
                jobPhases.NotBeforeMinute))
        {
            BaseFunctions = LoadBaseFunctions(contentDirectory, objects.PropertyVocabulary),
            Derivation = LoadDerivation(contentDirectory, objects.PropertyVocabulary),
        };
        // GW2 D971: what a thing is by being made is not assumed for a found thing.
        brain.MadeProperties = inventions.Settings.ImpliedProperties.ToFrozenSet(StringComparer.Ordinal);

        // A1713 (D1112 #11): what one sees of a thing in sight (the looking data's visible properties) is perceived without
        // looking closely - water looks like water; what it is good for is still learned by trying.
        if (knowledge.Looking is { } looking)
        {
            var visible = looking.VisibleProperties.ToFrozenSet(StringComparer.Ordinal);
            brain.Visible = (typeId, property) => visible.Contains(property) && objects.Contains(typeId) && objects.HasProperty(typeId, property);
        }
        CheckInventions(inventions, actions, Ids(vocabularies, VocabularyKind.Shape), Ids(vocabularies, VocabularyKind.Time_of_day));
        // B9 R26: a reserved word does not exist in the world yet - no timing may offer it.
        foreach (var entry in Required(vocabularies, VocabularyKind.Action).Entries.Where(e => e.Reserved == true))
        {
            if (actions.OfferedActions.Contains(entry.Id, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Action {entry.Id} is reserved (vocabulary) but offered (actions/timing.json).");
            }
        }

        var chronicle = ContractSerializer.Deserialize<ChronicleKinds>(File.ReadAllText(Path.Combine(contentDirectory, "chronicle", "kinds.json")));
        var events = Ids(vocabularies, VocabularyKind.Event);
        var unknownEvents = chronicle.Kinds.Where(k => !events.Contains(k.Event)).Select(k => $"kind '{k.Id}' names unknown event '{k.Event}'").ToList();
        if (unknownEvents.Count > 0)
        {
            // The event vocabulary is the contract with the core: a kind for an event nobody can report is a typo.
            throw new InvalidDataException("Chronicle kinds: " + string.Join("; ", unknownEvents) + ".");
        }
        var player = Path.Combine(contentDirectory, "player");
        var writing = ContractSerializer.Deserialize<WritingMedia>(File.ReadAllText(Path.Combine(contentDirectory, "writing", "media.json")));
        CheckWriting(writing, Ids(vocabularies, VocabularyKind.Writing_medium), Ids(vocabularies, VocabularyKind.Weather), Ids(vocabularies, VocabularyKind.Property), Ids(vocabularies, VocabularyKind.Trait), Ids(vocabularies, VocabularyKind.Biome));
        var skillPractice = ContractSerializer.Deserialize<SkillPractice>(File.ReadAllText(Path.Combine(contentDirectory, "skills", "practice.json")));
        CheckSkills(model, skillPractice, Ids(vocabularies, VocabularyKind.Skill), Ids(vocabularies, VocabularyKind.Action));
        if (combinations.SkillsNamed.FirstOrDefault(r => !model.Skills.Any(s => s.Id == r.Skill)) is { Rule: not null } unknownRuleSkill)
        {
            // A1384: a rule's success and practice name a skill the inhabitants have.
            throw new InvalidDataException($"Combination rule '{unknownRuleSkill.Rule}' names unknown skill '{unknownRuleSkill.Skill}'.");
        }
        var fieldsPath = Path.Combine(contentDirectory, "skills", "fields.json");
        var activityFields = File.Exists(fieldsPath) ? ContractSerializer.Deserialize<ActivityFields>(File.ReadAllText(fieldsPath)) : null;
        if (activityFields is not null)
        {
            CheckActivityFields(
                activityFields,
                Ids(vocabularies, VocabularyKind.Activity_field),
                Ids(vocabularies, VocabularyKind.Action),
                Ids(vocabularies, VocabularyKind.Process),
                Ids(vocabularies, VocabularyKind.Skill));
        }
        var names = LoadNames(contentDirectory);
        var processData = File.Exists(Path.Combine(contentDirectory, "processes", "rules.json"))
            ? ContractSerializer.Deserialize<ProcessRules>(File.ReadAllText(Path.Combine(contentDirectory, "processes", "rules.json")))
            : null;
        if (processData?.Physics is { } physics)
        {
            // D1096 #1: the process physics' no_new / never_remove hold for inventions too.
            inventions = inventions with
            {
                NoNew = physics.NoNew.ToFrozenSet(StringComparer.Ordinal),
                NeverRemove = physics.NeverRemove.ToFrozenSet(StringComparer.Ordinal),
            };
        }

        var processes = processData is not null
            ? ProcessRuleSet.Create(
                processData,
                objects,
                inventions.Processes,
                inventions.TechLevels,
                inventions.Settings.TechLevel)
            : null;
        // D1097: what a plan's steps make of its materials, by the same rules as everywhere.
        inventions = inventions with { StepRules = processes };
        var milestones = LoadMilestones(contentDirectory, Ids(vocabularies, VocabularyKind.Property), Ids(vocabularies, VocabularyKind.Process), Ids(vocabularies, VocabularyKind.Event), inventions.TechLevels);
        var aging = LoadAging(contentDirectory, vocabularies);
        var set = new ContentSet(
            calendar,
            objects,
            combinations,
            vocabularies,
            model,
            actions,
            brain,
            worldGen,
            ContractSerializer.Deserialize<GiftRules>(File.ReadAllText(Path.Combine(player, "gift_rules.json"))),
            ContractSerializer.Deserialize<FavorSettings>(File.ReadAllText(Path.Combine(player, "favor.json"))),
            inventions,
            chronicle,
            writing,
            skillPractice,
            ContractSerializer.Deserialize<MessageKinds>(File.ReadAllText(Path.Combine(player, "message_kinds.json"))))
        {
            SkillLevels = LoadSkillLevels(contentDirectory),
            LearningLog = LoadLearningLog(contentDirectory, events),
            Conversation = conversation,
            ActivityFields = activityFields,
            NightQueue = jobPhases.NightQueue,
            Processes = processes,
            Milestones = milestones,
            Fire = File.Exists(Path.Combine(contentDirectory, "fire", "settings.json"))
                ? ContractSerializer.Deserialize<FireSettings>(File.ReadAllText(Path.Combine(contentDirectory, "fire", "settings.json")))
                : null,
            Light = File.Exists(Path.Combine(contentDirectory, "light", "settings.json"))
                ? ContractSerializer.Deserialize<LightSettings>(File.ReadAllText(Path.Combine(contentDirectory, "light", "settings.json")))
                : null,
            Perception = File.Exists(Path.Combine(contentDirectory, "perception", "settings.json"))
                ? ContractSerializer.Deserialize<PerceptionSettings>(File.ReadAllText(Path.Combine(contentDirectory, "perception", "settings.json")))
                : null,
            Body = LoadBody(contentDirectory, vocabularies),
            Aging = aging,
            Death = LoadDeath(contentDirectory, vocabularies, aging),
            Pain = LoadPain(contentDirectory, vocabularies),
            Crossing = LoadCrossing(contentDirectory, vocabularies),
            Settlements = LoadSettlements(contentDirectory, vocabularies),
            Carry = LoadCarry(contentDirectory, vocabularies),
            Containers = LoadContainers(contentDirectory, objects, vocabularies),
            Digging = LoadDigging(contentDirectory, objects, vocabularies, worldGen.Presets.Values.SelectMany(p => p.Underground.SoilRules.Select(r => r.Soil).Append(p.Underground.FallbackSoil)).ToHashSet(StringComparer.Ordinal)),
            Durability = File.Exists(Path.Combine(contentDirectory, "durability", "settings.json"))
                ? ContractSerializer.Deserialize<DurabilitySettings>(File.ReadAllText(Path.Combine(contentDirectory, "durability", "settings.json")))
                : null,
            Nature = File.Exists(Path.Combine(contentDirectory, "nature", "settings.json"))
                ? ContractSerializer.Deserialize<NatureSettings>(File.ReadAllText(Path.Combine(contentDirectory, "nature", "settings.json")))
                : null,
            Population = LoadPopulation(contentDirectory, vocabularies),
            Family = LoadFamily(contentDirectory, Ids(vocabularies, VocabularyKind.Biome)),
            Animals = LoadAnimals(contentDirectory, Ids(vocabularies, VocabularyKind.Biome), TextGuard.FromJson(File.ReadAllText(Path.Combine(contentDirectory, "safety", "rules.json")))),
            Creatures = LoadCreatures(contentDirectory, Ids(vocabularies, VocabularyKind.Sensation), Ids(vocabularies, VocabularyKind.Event), new CreatureWords(
                objects.TypeIds.ToHashSet(StringComparer.Ordinal),
                Required(vocabularies, VocabularyKind.Action).Entries.Where(e => e.Target == VocabularyEntryTarget.Creature).Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
                objects.PropertyVocabulary)),
            Appearance = LoadAppearance(
                contentDirectory,
                [.. calendar.Settings.Seasons.Select(s => s.Id)],
                [.. worldGen.Climates.Keys],
                Ids(vocabularies, VocabularyKind.Biome),
                [.. inventions.TechLevels]),
            Gaits = GaitTable.Create(
                gaits,
                Ids(vocabularies, VocabularyKind.Action),
                brain.Weights,
                model),
            Knowledge = knowledge,
            EventKinds = Required(vocabularies, VocabularyKind.Event).Entries.Select(e => e.Id).ToFrozenSet(StringComparer.Ordinal),
            InhabitantNames = names.All,
            InhabitantNamesBySex = names.BySex,
            LookEpochs = LoadLookEpochs(contentDirectory, Ids(vocabularies, VocabularyKind.Epoch), inventions.TechLevels.Count),
            Switches = File.Exists(Path.Combine(contentDirectory, ContentSwitches.DataFile))
                ? ContractSerializer.Deserialize<DataSwitches>(File.ReadAllText(Path.Combine(contentDirectory, ContentSwitches.DataFile)))
                : null,
        };

        // A2843: every listed data switch names a value of this content that can be set.
        if (ContentSwitches.Problems(set).ToList() is { Count: > 0 } problems)
        {
            throw new InvalidDataException($"{ContentSwitches.DataFile}: {string.Join("; ", problems)}");
        }

        return set;
    }

    /// <summary>
    /// Reads the look epochs: at least one, every id once and in the vocabulary <c>epoch</c>, and a
    /// <c>tech_level</c> that is a position in the vocabulary <c>tech_level</c> (first = 0).
    /// </summary>
    private static LearningLogSettings? LoadLearningLog(string contentDirectory, HashSet<string> events)
    {
        var path = Path.Combine(contentDirectory, "learning", "log.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var settings = ContractSerializer.Deserialize<LearningLogSettings>(File.ReadAllText(path));
        var unknown = settings.Kinds.Where(k => !events.Contains(k.Event)).Select(k => k.Event).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidDataException("Learning log names unknown events: " + string.Join(", ", unknown) + ".");
        }

        return settings;
    }

    private static LookEpochs LoadLookEpochs(string contentDirectory, HashSet<string> epochs, int techLevels)
    {
        var data = ContractSerializer.Deserialize<LookEpochs>(File.ReadAllText(Path.Combine(contentDirectory, "look", "epochs.json")));
        var problems = new List<string>();
        if (data.Epochs.Count == 0)
        {
            problems.Add("at least one epoch is needed");
        }

        problems.AddRange(data.Epochs.GroupBy(e => e.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"epoch '{g.Key}' twice"));
        problems.AddRange(data.Epochs.Where(e => !epochs.Contains(e.Id)).Select(e => $"epoch '{e.Id}' not in vocabulary 'epoch'"));
        problems.AddRange(data.Epochs.Where(e => e.TechLevel < 0 || e.TechLevel >= techLevels).Select(e => $"epoch '{e.Id}' names tech level {e.TechLevel}, the vocabulary 'tech_level' has {techLevels}"));
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Look epochs: " + string.Join("; ", problems) + ".");
        }

        return data;
    }

    /// <summary>
    /// Own names of the inhabitants (content/inhabitants/names.json, W1698), all of them: those that fit anybody,
    /// then the female and the male ones; empty without the file.
    /// </summary>
    public IReadOnlyList<string> InhabitantNames { get; private init; } = [];

    /// <summary>The names only for one sex (<c>female</c>, <c>male</c>; A1557, D809 M2); empty without such lists.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> InhabitantNamesBySex { get; private init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// Reads the name lists; every name must be a ProperName (^[A-Z][a-z]{1,15}$) and appear only once in all
    /// lists together.
    /// </summary>
    private static (List<string> All, Dictionary<string, IReadOnlyList<string>> BySex) LoadNames(string contentDirectory)
    {
        var bySex = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var path = Path.Combine(contentDirectory, "inhabitants", "names.json");
        if (!File.Exists(path))
        {
            return ([], bySex);
        }

        var data = ContractSerializer.Deserialize<ProperNames>(File.ReadAllText(path));

        // The keys are the sex ids of the inhabitant model (inhabitant-model.schema.json: female, male). A new sex
        // id there needs its list here too; without one, its inhabitants pick from all names (review GW1 #267).
        if (data.Female is { Count: > 0 } female)
        {
            bySex["female"] = [.. female];
        }

        if (data.Male is { Count: > 0 } male)
        {
            bySex["male"] = [.. male];
        }

        List<string> names = [.. data.Names, .. bySex.Values.SelectMany(n => n)];
        var bad = names.Where(n => !IsProperName(n)).ToList();
        if (bad.Count > 0 || names.Distinct(StringComparer.Ordinal).Count() != names.Count)
        {
            throw new InvalidDataException("Inhabitant names: every name must match ^[A-Z][a-z]{1,15}$ and appear once in all lists" + (bad.Count > 0 ? " ('" + string.Join("', '", bad) + "')." : "."));
        }

        return (names, bySex);
    }

    /// <summary>
    /// The shape every inhabitant name has (names.json, and a designed name, A1774): 2 to 16 letters, a capital first,
    /// then small ones - names reach the AI prompts and the speech, so they stay plain words.
    /// </summary>
    public static bool IsProperName(string name) =>
        name.Length is >= 2 and <= 16 && name[0] is >= 'A' and <= 'Z' && name.Skip(1).All(c => c is >= 'a' and <= 'z');

    /// <summary>Every carrier of the vocabulary has exactly one entry; all ids it uses are known (B8 R13).</summary>
    private static void CheckWriting(WritingMedia writing, HashSet<string> media, HashSet<string> weather, HashSet<string> properties, HashSet<string> traits, HashSet<string> biomes)
    {
        var problems = new List<string>();
        var defined = writing.Media.Select(m => m.Id).ToList();
        problems.AddRange(defined.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"carrier '{g.Key}' twice"));
        problems.AddRange(defined.Where(id => !media.Contains(id)).Select(id => $"unknown carrier '{id}'"));
        problems.AddRange(media.Where(id => !defined.Contains(id, StringComparer.Ordinal)).Select(id => $"carrier '{id}' has no entry"));
        problems.AddRange(writing.Media.SelectMany(m => m.WeatherLoss).Where(w => !weather.Contains(w.Weather)).Select(w => $"unknown weather '{w.Weather}'"));
        problems.AddRange(writing.Media.SelectMany(m => m.WeatherLoss.GroupBy(w => w.Weather, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"carrier '{m.Id}' names weather '{g.Key}' twice")));
        problems.AddRange(writing.Media.SelectMany(m => m.ToolProperties).Where(p => !properties.Contains(p)).Select(p => $"unknown tool property '{p}'"));
        problems.AddRange(writing.Media.SelectMany(m => m.Carrier.Properties).Where(p => !properties.Contains(p)).Select(p => $"unknown carrier property '{p}'"));
        problems.AddRange(writing.Media.SelectMany(m => m.Carrier.Biomes).Where(b => !biomes.Contains(b)).Select(b => $"unknown carrier biome '{b}'"));
        foreach (var m in writing.Media)
        {
            // Ground takes marks only in named biomes; objects are chosen by properties only.
            if (m.Carrier.Surface == CarrierSurface.Ground && (m.Carrier.Biomes.Count == 0 || m.Carrier.Properties.Count > 0))
            {
                problems.Add($"carrier '{m.Id}' on the ground needs biomes and no properties");
            }

            if (m.Carrier.Surface == CarrierSurface.Object && m.Carrier.Biomes.Count > 0)
            {
                problems.Add($"carrier '{m.Id}' on objects names biomes");
            }
        }

        if (!traits.Contains(writing.Read.CuriosityTrait))
        {
            problems.Add($"unknown trait '{writing.Read.CuriosityTrait}'");
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Writing media: " + string.Join("; ", problems) + ".");
        }
    }

    private static SkillLevelSettings LoadSkillLevels(string contentDirectory)
    {
        var levels = ContractSerializer.Deserialize<SkillLevelSettings>(File.ReadAllText(Path.Combine(contentDirectory, "skills", "levels.json")));
        if (levels.TalentMin > levels.TalentMax)
        {
            throw new InvalidDataException($"Skill levels: talent_min {levels.TalentMin} above talent_max {levels.TalentMax}.");
        }

        return levels;
    }

    /// <summary>The register names every skill of the vocabulary once; practice uses known actions and skills (A1372).</summary>
    /// <summary>
    /// A1653 (D1017 §3): every action and every process of the vocabularies belongs to exactly one activity field of the
    /// vocabulary; a field's skill is a skill of the vocabulary; a field is listed once.
    /// </summary>
    /// <exception cref="InvalidDataException">The map does not fit the vocabularies.</exception>
    internal static void CheckActivityFields(ActivityFields map, HashSet<string> fields, HashSet<string> actions, HashSet<string> processes, HashSet<string> skills)
    {
        var problems = new List<string>();
        problems.AddRange(map.Fields.GroupBy(f => f.Field, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"field '{g.Key}' twice"));
        problems.AddRange(map.Fields.Where(f => !fields.Contains(f.Field)).Select(f => $"unknown field '{f.Field}'"));
        problems.AddRange(map.Fields.Where(f => f.Skill is { } skill && !skills.Contains(skill)).Select(f => $"field '{f.Field}' names unknown skill '{f.Skill}'"));
        Each("action", map.Fields.SelectMany(f => f.Actions.Select(a => (f.Field, Id: a))), actions);
        Each("process", map.Fields.SelectMany(f => f.Processes.Select(p => (f.Field, Id: p))), processes);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Activity fields: " + string.Join("; ", problems) + ".");
        }

        void Each(string what, IEnumerable<(string Field, string Id)> listed, HashSet<string> known)
        {
            var all = listed.ToList();
            problems.AddRange(all.Where(x => !known.Contains(x.Id)).Select(x => $"unknown {what} '{x.Id}' in field '{x.Field}'"));
            problems.AddRange(all.GroupBy(x => x.Id, StringComparer.Ordinal).Where(g => g.Count() > 1)
                .Select(g => $"{what} '{g.Key}' in more than one field ({string.Join(", ", g.Select(x => x.Field))})"));
            var mapped = all.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(known.Where(id => !mapped.Contains(id)).Order(StringComparer.Ordinal).Select(id => $"{what} '{id}' has no field"));
        }
    }

    private static void CheckSkills(InhabitantModel model, SkillPractice practice, HashSet<string> skills, HashSet<string> actions)
    {
        var problems = new List<string>();
        var registered = model.Skills.Select(s => s.Id).ToList();
        problems.AddRange(registered.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"skill '{g.Key}' twice"));
        problems.AddRange(registered.Where(id => !skills.Contains(id)).Select(id => $"unknown skill '{id}'"));
        problems.AddRange(skills.Where(id => !registered.Contains(id, StringComparer.Ordinal)).Select(id => $"skill '{id}' is not in the register"));
        problems.AddRange(model.Skills.Where(s => s.StartLevelMin > s.StartLevelMax).Select(s => $"skill '{s.Id}' has min above max"));
        problems.AddRange(practice.Practice.Where(p => !skills.Contains(p.Skill)).Select(p => $"practice of unknown skill '{p.Skill}'"));
        problems.AddRange(practice.Practice.Where(p => !actions.Contains(p.Action)).Select(p => $"practice by unknown action '{p.Action}'"));
        if (model.SkillRules.RuntimeStartLevelMin > model.SkillRules.RuntimeStartLevelMax)
        {
            problems.Add("new skills: start level min above max");
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Skills: " + string.Join("; ", problems) + ".");
        }
    }

    private static KnowledgeSettings LoadKnowledge(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies, ObjectCatalog objects, ActionRules effects, InhabitantModel model)
    {
        var data = ContractSerializer.Deserialize<KnowledgeSettings>(File.ReadAllText(Path.Combine(contentDirectory, "knowledge", "settings.json")));
        var actions = Required(vocabularies, VocabularyKind.Action).Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var passing in data.Passing)
        {
            if (!actions.TryGetValue(passing.Action, out var action) || action.Target != VocabularyEntryTarget.Inhabitant)
            {
                problems.Add($"passing action '{passing.Action}' is not an action with an inhabitant target");
            }

            problems.AddRange(passing.Properties.Where(p => !objects.PropertyVocabulary.Contains(p)).Select(p => $"passing action '{passing.Action}' names unknown property '{p}'"));
        }

        problems.AddRange(data.WaitWhileQuestionOpen.Where(a => !actions.ContainsKey(a)).Select(a => $"unknown action '{a}' in wait_while_question_open"));
        if (data.Naming is { } naming && (!actions.TryGetValue(naming.Action, out var namingAction) || namingAction.Target != VocabularyEntryTarget.Inhabitant || data.Passing.Any(p => p.Action == naming.Action)))
        {
            problems.Add($"naming action '{naming.Action}' is not an action with an inhabitant target, or is also a passing action");
        }

        if (data.Looking is { } looking)
        {
            // What a thing is by being made (the invention data's implied properties) is seen: a made thing looks made (TL #23489).
            // So is what its base function grants (D827 R31): a made container looks like a container.
            var made = ContractSerializer.Deserialize<InventionSettings>(File.ReadAllText(Path.Combine(contentDirectory, "invention", "settings.json"))).ImpliedProperties
                .Concat(LoadBaseFunctions(contentDirectory, objects.PropertyVocabulary).Values.SelectMany(p => p)).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(LookingProblems(looking, data, actions, objects, effects, made));
        }

        // A3208 (D4694 Nr. 9): what one feels while making is a property of the vocabulary.
        problems.AddRange((data.Making?.FeltProperties ?? []).Where(p => !objects.PropertyVocabulary.Contains(p)).Select(p => $"unknown felt property '{p}' (making)"));

        problems.AddRange(SocialProblems(data, actions, effects, model));
        problems.AddRange(MemoryProblems(data, actions, Ids(vocabularies, VocabularyKind.Event), model));
        if (data.Review?.IdeaGrowByTrait is { } ideaCurve && !model.Start.Traits.Any(t => t.Id == ideaCurve.Trait))
        {
            problems.Add($"review idea_grow_by_trait names trait '{ideaCurve.Trait}' the inhabitants do not have");
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Knowledge settings: " + string.Join("; ", problems) + ".");
        }

        return data;
    }

    /// <summary>
    /// Memory and night questions (B4a R5, B7): the limits fit each other and the job contract; every
    /// remembered event names a known event, known actions and, for an effect, a known need or mood with a
    /// bound; a trigger is listed for at most one question.
    /// </summary>
    private static IEnumerable<string> MemoryProblems(KnowledgeSettings data, Dictionary<string, VocabularyEntry> actions, HashSet<string> events, InhabitantModel model)
    {
        foreach (var twice in (data.NightQuestions?.Questions ?? []).GroupBy(q => q.Trigger).Where(g => g.Count() > 1))
        {
            yield return $"night_questions lists trigger '{twice.Key.ToString().ToLowerInvariant()}' twice";
        }

        if (data.Memory is not { } memory)
        {
            yield break;
        }

        if (memory.JobMaxFormative > memory.JobMaxEvents)
        {
            yield return "memory.job_max_formative is above job_max_events";
        }

        if (memory.MaxEvents < memory.CondenseAt)
        {
            yield return "memory.max_events is below condense_at (the memory would never be condensed)";
        }

        foreach (var entry in memory.Events)
        {
            if (!events.Contains(entry.Event))
            {
                yield return $"memory event '{entry.Event}' is not in vocabulary 'event'";
            }

            if (entry.Kind is not null && entry.ActionAsKind == true)
            {
                yield return $"memory event '{entry.Event}' has both kind and action_as_kind";
            }

            foreach (var action in (entry.LeftOutActions ?? []).Where(a => !actions.ContainsKey(a)))
            {
                yield return $"memory event '{entry.Event}' leaves out unknown action '{action}'";
            }

            foreach (var outcome in (entry.EverydayOutcomes ?? []).Where(o => !Inhabitants.ActionOutcomes.All.Contains(o, StringComparer.Ordinal)))
            {
                yield return $"memory event '{entry.Event}' names unknown outcome '{outcome}' in everyday_outcomes";
            }

            if (entry.Effect is not { } effect)
            {
                continue;
            }

            if (effect.DeltaAtMost is null && effect.DeltaAtLeast is null)
            {
                yield return $"memory event '{entry.Event}' has an effect without delta_at_most or delta_at_least";
            }

            if (effect.Id is { } id
                && ((effect.Kind == KnowledgeMemoryEffectKind.Need && !model.Needs.Any(n => n.Id == id))
                    || (effect.Kind == KnowledgeMemoryEffectKind.Mood && !model.Moods.Any(m => m.Id == id))))
            {
                yield return $"memory event '{entry.Event}' names unknown {effect.Kind.ToString().ToLowerInvariant()} '{id}'";
            }
        }
    }

    /// <summary>
    /// Meeting, relationships and imprinting (B4a R6-R8): meeting actions are offered inhabitant actions that are
    /// neither passing nor naming, with a known need; relationship actions aim at inhabitants; strangers start
    /// below the togetherness thresholds (an unknown human is not company); imprinting names known actions.
    /// </summary>
    private static IEnumerable<string> SocialProblems(KnowledgeSettings data, Dictionary<string, VocabularyEntry> actions, ActionRules effects, InhabitantModel model)
    {
        bool AtInhabitant(string action) => actions.TryGetValue(action, out var entry) && entry.Target == VocabularyEntryTarget.Inhabitant;
        foreach (var option in data.Meeting?.Options ?? [])
        {
            if (!AtInhabitant(option.Action) || !effects.OfferedActions.Contains(option.Action, StringComparer.Ordinal)
                || data.Passing.Any(p => p.Action == option.Action) || data.Naming?.Action == option.Action)
            {
                yield return $"meeting action '{option.Action}' is not an offered action with an inhabitant target, or is also a passing or naming action";
            }

            if (option.Need is { } need && !model.Needs.Any(n => n.Id == need))
            {
                yield return $"meeting action '{option.Action}' names unknown need '{need}'";
            }
        }

        foreach (var rule in data.RelationshipChanges?.Actions ?? [])
        {
            if (!AtInhabitant(rule.Action))
            {
                yield return $"relationship action '{rule.Action}' is not an action with an inhabitant target";
            }
        }

        if (data.StartRelationships is { } starts && model.Togetherness is { } together
            && starts.Strangers.Trust >= together.MinTrust && starts.Strangers.Affection >= together.MinAffection)
        {
            yield return "strangers start as familiar (start_relationships.strangers reach the togetherness thresholds of the inhabitant model)";
        }

        if (data.Imprinting is { } imprinting)
        {
            foreach (var action in imprinting.LeftOutActions.Where(a => !actions.ContainsKey(a)))
            {
                yield return $"unknown action '{action}' in imprinting.left_out_actions";
            }

            if (imprinting.FullAt < imprinting.HabitFrom)
            {
                yield return "imprinting.full_at is below habit_from";
            }
        }
    }

    /// <summary>A2802: the files that describe animals - stocks, what they leave behind, the animals seen and heard.</summary>
    private static readonly string[][] AnimalFiles =
    [
        ["nature", "animals.json"],
        ["nature", "settings.json"],
        ["nature", "creatures.json"],
        ["fauna", "ambient.json"],
        ["sound", "animals.json"],
    ];

    /// <summary>
    /// A2802 (B2481, B2536): every field name and text value of an animal data file that the content guard refuses
    /// (killing, dead bodies and the like; ids read with their underscores as spaces) - as problems, empty when clean.
    /// Colours (#rrggbb) are no words and are skipped.
    /// </summary>
    public static IReadOnlyList<string> AnimalDataProblems(System.Text.Json.Nodes.JsonNode? data, TextGuard guard, string file)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var problems = new List<string>();
        void Check(string text, string where)
        {
            if (text.StartsWith('#'))
            {
                return;
            }

            var verdict = guard.Check(text.Replace('_', ' '));
            if (!verdict.Allowed && verdict.Reason != "too_long")
            {
                problems.Add($"{file} {where}: '{text}' ({verdict.Category})");
            }
        }

        void Walk(System.Text.Json.Nodes.JsonNode? node, string where)
        {
            switch (node)
            {
                case System.Text.Json.Nodes.JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        Check(key, where + "." + key);
                        Walk(value, where + "." + key);
                    }

                    break;
                case System.Text.Json.Nodes.JsonArray a:
                    for (var i = 0; i < a.Count; i++)
                    {
                        Walk(a[i], $"{where}[{i}]");
                    }

                    break;
                case System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var s):
                    Check(s, where);
                    break;
            }
        }

        Walk(data, string.Empty);
        return problems;
    }

    /// <summary>The animal stocks (B4b K4); every biome in the vocabulary, every growth group in the nature data.</summary>
    private static NatureAnimals? LoadAnimals(string contentDirectory, HashSet<string> biomes, TextGuard guard)
    {
        // A2802 (B2481, B2536): no killing, hunting, slaughter, fishing or dead animals' products in any animal data - every
        // field name and text of these files is checked with the one word list of content/safety/rules.json.
        var harm = AnimalFiles.Select(f => Path.Combine([contentDirectory, .. f]))
            .Where(File.Exists)
            .SelectMany(f => AnimalDataProblems(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(f)), guard, Path.GetRelativePath(contentDirectory, f)))
            .ToList();
        if (harm.Count > 0)
        {
            throw new InvalidDataException("Animal data: " + string.Join("; ", harm) + ".");
        }

        var path = Path.Combine(contentDirectory, "nature", "animals.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var animals = ContractSerializer.Deserialize<NatureAnimals>(File.ReadAllText(path));
        var natureFile = Path.Combine(contentDirectory, "nature", "settings.json");
        var groups = File.Exists(natureFile)
            ? ContractSerializer.Deserialize<NatureSettings>(File.ReadAllText(natureFile)).Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal)
            : [];
        var problems = animals.Species.GroupBy(s => s.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"species '{g.Key}' twice")
            .Concat(animals.Species.SelectMany(s => s.Biomes.Where(b => !biomes.Contains(b)).Select(b => $"species '{s.Id}' lives in unknown biome '{b}'")))
            .Concat(animals.Species.SelectMany(s => s.Groups.Where(g => !groups.Contains(g)).Select(g => $"species '{s.Id}' feeds unknown growth group '{g}'")))
            // A2803: a species gathers only in biomes it lives in.
            .Concat(animals.Species.SelectMany(s => (s.Seasons ?? []).SelectMany(f => (f.GathersIn ?? []).Where(b => !s.Biomes.Contains(b, StringComparer.Ordinal))
                .Select(b => $"species '{s.Id}' gathers in '{b}' in {f.Season}, where it does not live"))))
            .ToList();
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Animals: " + string.Join("; ", problems) + ".");
        }

        return animals;
    }

    /// <summary>
    /// A3091: the single animals (content/nature/creatures.json; none without the file) - every species once and one of
    /// the stock (content/nature/animals.json), ranges with min not above max, every felt sensation in the vocabulary.
    /// The words are checked with the other animal files (A2802).
    /// </summary>
    internal static NatureCreatures? LoadCreatures(string contentDirectory, HashSet<string> sensations, HashSet<string> events, CreatureWords? words = null)
    {
        var path = Path.Combine(contentDirectory, "nature", "creatures.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var creatures = ContractSerializer.Deserialize<NatureCreatures>(File.ReadAllText(path));
        var stockFile = Path.Combine(contentDirectory, "nature", "animals.json");
        var stock = File.Exists(stockFile)
            ? ContractSerializer.Deserialize<NatureAnimals>(File.ReadAllText(stockFile)).Species.Select(s => s.Id).ToHashSet(StringComparer.Ordinal)
            : [];
        var bodyFile = Path.Combine(contentDirectory, "body", "settings.json");
        var complaints = File.Exists(bodyFile) ? ContractSerializer.Deserialize<BodySettings>(File.ReadAllText(bodyFile)).Stores?.Conditions?.ToList() ?? [] : [];
        var problems = CreatureProblems(creatures, stock, sensations, events, complaints);
        if (words is not null)
        {
            problems.AddRange(ProductProblems(creatures, words));
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Creatures: " + string.Join("; ", problems) + ".");
        }

        return creatures;
    }

    /// <summary>A3091: what is wrong with the single-animal data (empty = fine).</summary>
    internal static List<string> CreatureProblems(
        NatureCreatures creatures,
        IReadOnlySet<string> stock,
        IReadOnlySet<string> sensations,
        IReadOnlySet<string>? events = null,
        IReadOnlyList<BodyCondition>? complaints = null)
    {
        ArgumentNullException.ThrowIfNull(creatures);
        // A2805 (B2536 'never deadly'): a complaint an animal's push starts costs at most PushHealthLimitPermille health in
        // its whole course and grows into nothing else.
        var pushEvents = creatures.Species.Select(s => s.Contact?.Event).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var pushed = (complaints ?? []).Where(c => (c.OnEvents ?? []).Any(e => pushEvents.Contains(e.Event))).ToList();
        var contactProblems = creatures.Species.Where(s => s.Contact is { } c && events is not null && !events.Contains(c.Event)).Select(s => $"species '{s.Id}' pushes with unknown event '{s.Contact!.Event}'")
            .Concat(creatures.Species.Where(s => s.Contact is { } c && !sensations.Contains(c.Sensation)).Select(s => $"species '{s.Id}' pushes with unknown sensation '{s.Contact!.Sensation}'"))
            .Concat(pushed.Where(c => (long)c.Hours * Math.Max(0, -c.HealthPerHour) > PushHealthLimitPermille).Select(c => $"complaint '{c.Id}' after a push costs more than {PushHealthLimitPermille} permille health"))
            .Concat(pushed.Where(c => (complaints ?? []).Any(o => o.GrowsFrom?.Condition == c.Id)).Select(c => $"complaint '{c.Id}' after a push grows into another"));
        return [.. creatures.Species.GroupBy(s => s.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"species '{g.Key}' twice")
            .Concat(creatures.Species.Where(s => !stock.Contains(s.Id)).Select(s => $"species '{s.Id}' has no stock in nature/animals.json"))
            .Concat(creatures.Species.Where(s => s.AgeDays.Min > s.AgeDays.Max).Select(s => $"species '{s.Id}' age_days min above max"))
            .Concat(creatures.Species.Where(s => s.LifespanDays.Min > s.LifespanDays.Max).Select(s => $"species '{s.Id}' lifespan_days min above max"))
            .Concat(creatures.Species.Where(s => s.Group.Min > s.Group.Max).Select(s => $"species '{s.Id}' group min above max"))
            .Concat(creatures.Species.SelectMany(s => (s.Felt ?? []).Where(f => !sensations.Contains(f.Sensation)).Select(f => $"species '{s.Id}' is felt as unknown sensation '{f.Sensation}'")))
            .Concat(contactProblems)];
    }

    /// <summary>A2806 PR3: the words the animal data name - object types, actions aimed at an animal, properties.</summary>
    internal sealed record CreatureWords(IReadOnlySet<string> ObjectTypes, IReadOnlySet<string> CreatureActions, IReadOnlySet<string> Properties);

    /// <summary>
    /// A2806 PR3: the taming action and every product's 'via' are actions aimed at an animal ('self' for a product the
    /// animal lays itself), every product an object type, every needs_held a property; needs_held only via an action.
    /// </summary>
    internal static IEnumerable<string> ProductProblems(NatureCreatures creatures, CreatureWords words)
    {
        ArgumentNullException.ThrowIfNull(creatures);
        ArgumentNullException.ThrowIfNull(words);
        if (creatures.Taming is { } taming && !words.CreatureActions.Contains(taming.ByAction))
        {
            yield return $"taming by '{taming.ByAction}', which is no action aimed at an animal";
        }

        foreach (var species in creatures.Species)
        {
            foreach (var product in species.Produces ?? [])
            {
                if (!words.ObjectTypes.Contains(product.Type))
                {
                    yield return $"species '{species.Id}' produces unknown object type '{product.Type}'";
                }

                if (product.Via != Simulation.Nature.CreatureSystem.SelfVia && !words.CreatureActions.Contains(product.Via))
                {
                    yield return $"species '{species.Id}' gives '{product.Type}' via '{product.Via}', which is neither 'self' nor an action aimed at an animal";
                }

                if (product.NeedsHeld is { } needs && (!words.Properties.Contains(needs) || product.Via == Simulation.Nature.CreatureSystem.SelfVia))
                {
                    yield return $"species '{species.Id}' gives '{product.Type}' needing held '{needs}' (unknown property, or laid by itself)";
                }
            }

            foreach (var laid in (species.Produces ?? []).Where(p => p.Via == Simulation.Nature.CreatureSystem.SelfVia && p.LiesHours is null))
            {
                yield return $"species '{species.Id}' lays '{laid.Type}' without lies_hours (it would stay for ever)";
            }

            if ((species.Produces ?? []).GroupBy(p => p.Type, StringComparer.Ordinal).Any(g => g.Count() > 1))
            {
                yield return $"species '{species.Id}' names a product twice";
            }
        }
    }

    /// <summary>A2805: the most health (permille) a complaint after an animal's push may cost in its whole course.</summary>
    internal const int PushHealthLimitPermille = 50;

    /// <summary>
    /// The base functions (D827 R31, content/invention/base_functions.json; none without the file): every id once, every
    /// granted property in the property vocabulary.
    /// </summary>
    private static FunctionDerivation? LoadDerivation(string contentDirectory, FrozenSet<string> properties)
    {
        var path = Path.Combine(contentDirectory, "invention", "base_functions.json");
        return File.Exists(path) ? FunctionDerivation.Of(ContractSerializer.Deserialize<InventionBaseFunctions>(File.ReadAllText(path)), properties) : null;
    }

    private static FrozenDictionary<string, FrozenSet<string>> LoadBaseFunctions(string contentDirectory, FrozenSet<string> properties)
    {
        var path = Path.Combine(contentDirectory, "invention", "base_functions.json");
        if (!File.Exists(path))
        {
            return FrozenDictionary<string, FrozenSet<string>>.Empty;
        }

        var functions = ContractSerializer.Deserialize<InventionBaseFunctions>(File.ReadAllText(path)).Functions;
        var problems = functions.GroupBy(f => f.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"base function '{g.Key}' twice")
            .Concat(functions.SelectMany(f => f.GrantsProperties.Where(p => !properties.Contains(p)).Select(p => $"base function '{f.Id}' grants unknown property '{p}'")))
            .ToList();
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Base functions: " + string.Join("; ", problems) + ".");
        }

        return functions.ToFrozenDictionary(f => f.Id, f => f.GrantsProperties.ToFrozenSet(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>
    /// Looking (TL #19921) teaches what can be seen, never an effect: no visible property may be one an
    /// action's effect depends on - except what a thing is by being made (implied properties): a made thing looks made; what is seen is less sure than what is tried, a guess at most guessed_cap.
    /// </summary>
    private static IEnumerable<string> LookingProblems(KnowledgeLooking looking, KnowledgeSettings data, Dictionary<string, VocabularyEntry> actions, ObjectCatalog objects, ActionRules effects, HashSet<string> made)
    {
        if (!actions.TryGetValue(looking.Action, out var action) || action.Target != VocabularyEntryTarget.Object)
        {
            yield return $"looking action '{looking.Action}' is not an action with an object target";
        }

        var effectProperties = effects.Actions.SelectMany(a => effects.Rules(a)).Select(r => r.RequiresProperty).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var property in looking.VisibleProperties)
        {
            if (!objects.PropertyVocabulary.Contains(property))
            {
                yield return $"unknown visible property '{property}'";
            }
            else if (effectProperties.Contains(property) && !made.Contains(property))
            {
                yield return $"visible property '{property}' is an effect (learned only by trying, being told or asking)";
            }
        }

        foreach (var property in looking.FeltOnlyRefutes ?? [])
        {
            if (!looking.VisibleProperties.Contains(property))
            {
                yield return $"felt_only_refutes '{property}' is not a visible property";
            }
        }

        foreach (var guess in looking.Guesses)
        {
            if (!looking.VisibleProperties.Contains(guess.Seen) || !objects.PropertyVocabulary.Contains(guess.Property))
            {
                yield return $"guess '{guess.Seen}' -> '{guess.Property}' needs a visible property and a known property";
            }
        }

        if (looking.InspectConfidence >= data.ExperiencedConfidence)
        {
            yield return "inspect_confidence must be below experienced_confidence";
        }

        if (looking.GuessedConfidence > data.GuessedCap)
        {
            yield return "guessed_confidence must not exceed guessed_cap";
        }
    }

    /// <summary>Renamed ids (F4) point to a current id and are no longer current themselves.</summary>
    private static IEnumerable<string> Renames(ICollection<AppearanceRename>? renamed, IEnumerable<string> current, string what)
    {
        var ids = current.ToHashSet(StringComparer.Ordinal);
        foreach (var r in renamed ?? [])
        {
            if (!ids.Contains(r.NewId))
            {
                yield return $"renamed {what} '{r.OldId}' points to unknown '{r.NewId}'";
            }

            if (ids.Contains(r.OldId))
            {
                yield return $"renamed {what} '{r.OldId}' is still a current id";
            }
        }
    }

    private static LookAppearance LoadAppearance(string contentDirectory, HashSet<string> seasons, HashSet<string> climates, HashSet<string> biomes, HashSet<string> techLevels)
    {
        var data = ContractSerializer.Deserialize<LookAppearance>(File.ReadAllText(Path.Combine(contentDirectory, "look", "appearance.json")));
        var problems = new List<string>();
        if (data.HeightCm.Min > data.HeightCm.Max || data.BuildPermille.Min > data.BuildPermille.Max || data.HeadScale.Min > data.HeadScale.Max)
        {
            problems.Add("a range has min > max");
        }

        problems.AddRange(data.Shapes.Where(s => s.Min > s.Max).Select(s => $"shape '{s.Id}' has min > max"));
        if (data.AgeStages.Count == 0 || data.SkinTones.Count == 0 || data.HairStyles.Count == 0 || data.HairColors.Count == 0
            || data.Outfits.Count == 0 || data.ClothingColors.Count == 0)
        {
            problems.Add("every list needs at least one value");
        }

        // Outfits (F4): known ids in the conditions, and one outfit fits everywhere, so nobody is undressed.
        problems.AddRange(Twice(data.HairStyles.Select(h => h.Id), "hair style"));
        problems.AddRange(Twice(data.Outfits.Select(o => o.Id), "outfit"));
        problems.AddRange(Renames(data.RenamedHairStyles, data.HairStyles.Select(h => h.Id), "hair style"));
        problems.AddRange(Renames(data.RenamedOutfits, data.Outfits.Select(o => o.Id), "outfit"));
        if (!data.Outfits.Any(o => o.When is null))
        {
            problems.Add("no outfit without conditions (someone could find no clothes)");
        }

        foreach (var outfit in data.Outfits.Where(o => o.When is not null))
        {
            var when = outfit.When!;
            problems.AddRange(Unknown(when.Seasons, seasons, outfit.Id, "season"));
            problems.AddRange(Unknown(when.Climates, climates, outfit.Id, "climate"));
            problems.AddRange(Unknown(when.Biomes, biomes, outfit.Id, "biome"));
            problems.AddRange(Unknown(when.TechLevels, techLevels, outfit.Id, "tech level"));
        }

        // Sex proportions (F4): known stages, sane ranges, no clash with the body shapes.
        var stages = data.AgeStages.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(data.SexShapes.Where(s => s.Min > s.Max).Select(s => $"sex shape '{s.Id}' has min > max"));
        problems.AddRange(data.SexShapes.SelectMany(s => s.AgeStages).Where(a => !stages.Contains(a)).Distinct().Select(a => $"sex shape names unknown age stage '{a}'"));
        problems.AddRange(data.SexShapes.Where(s => data.Shapes.Any(b => b.Id == s.Id)).Select(s => $"sex shape '{s.Id}' is also a body shape"));

        // A1394: every life phase shows a known age stage, each phase once.
        var looks = data.LifeStageLooks ?? [];
        problems.AddRange(looks.Where(l => !stages.Contains(l.AgeStage)).Select(l => $"life stage '{l.LifeStage}' shows unknown age stage '{l.AgeStage}'"));
        problems.AddRange(looks.GroupBy(l => l.LifeStage, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"life stage '{g.Key}' is mapped twice"));

        return problems.Count == 0 ? data : throw new InvalidDataException("Appearance data: " + string.Join("; ", problems) + ".");
    }

    private static IEnumerable<string> Twice(IEnumerable<string> ids, string what) =>
        ids.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"{what} '{g.Key}' twice");

    private static IEnumerable<string> Unknown(ICollection<string>? ids, HashSet<string> known, string outfit, string what) =>
        (ids ?? []).Where(id => !known.Contains(id)).Select(id => $"outfit '{outfit}' names unknown {what} '{id}'");

    private static void CheckInventions(InventionRules rules, ActionRules actions, HashSet<string> shapes, HashSet<string> dayPhases)
    {
        var problems = new List<string>();
        problems.AddRange(rules.Settings.ImpliedProperties.Where(p => !rules.Properties.Contains(p)).Select(p => $"unknown implied property '{p}'"));
        var build = rules.Build.Settings;
        foreach (var action in new[] { build.StepAction, build.UseAction })
        {
            if (!actions.Actions.Contains(action, StringComparer.Ordinal))
            {
                problems.Add($"build action '{action}' has no timing in content/effects");
            }
        }

        if (build.Escalation is { } escalation)
        {
            foreach (var action in new[] { escalation.UseInsteadAction, escalation.SmallerAction, escalation.GiveUpAction, escalation.HelpAction }.OfType<string>())
            {
                if (!actions.Actions.Contains(action, StringComparer.Ordinal))
                {
                    problems.Add($"escalation action '{action}' has no timing in content/effects");
                }
                else if (actions.OfferedActions.Contains(action, StringComparer.Ordinal))
                {
                    problems.Add($"escalation action '{action}' must not be a decider option (decider_option false): only a stuck building offers it");
                }
            }
        }

        if (actions.OfferedActions.Contains(build.StepAction, StringComparer.Ordinal))
        {
            problems.Add($"step action '{build.StepAction}' must not be a decider option (decider_option false)");
        }

        problems.AddRange(rules.Build.Kit.Shapes.Where(s => !shapes.Contains(s)).Select(s => $"kit shape '{s}' not in vocabulary 'shape'"));
        problems.AddRange(rules.Build.NightPhases.Where(p => !dayPhases.Contains(p)).Select(p => $"night phase '{p}' not in vocabulary 'time_of_day'"));
        if (!rules.TechLevels.Contains(rules.Settings.TechLevel, StringComparer.Ordinal))
        {
            problems.Add($"unknown tech level '{rules.Settings.TechLevel}'");
        }

        problems.AddRange(rules.Settings.LivingProperties.Where(p => !rules.Properties.Contains(p)).Select(p => $"unknown living property '{p}'"));
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Invention settings: " + string.Join("; ", problems) + ".");
        }
    }

    /// <summary>
    /// A1392 PR4: pain (content/life/pain.json), if the file exists - its felt condition, events, places and moods are in the
    /// vocabulary, and a relation change needs by_other (only another can be trusted less).
    /// </summary>
    private static LifePain? LoadPain(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "life", "pain.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var pain = ContractSerializer.Deserialize<LifePain>(File.ReadAllText(path));
        var conditions = Ids(vocabularies, VocabularyKind.Condition);
        var events = Ids(vocabularies, VocabularyKind.Event);
        var places = Ids(vocabularies, VocabularyKind.Body_part);
        var moods = Ids(vocabularies, VocabularyKind.Mood);
        var problems = new List<string>();
        if (!conditions.Contains(pain.FeltCondition))
        {
            problems.Add($"felt condition '{pain.FeltCondition}' is no condition");
        }

        foreach (var hurt in pain.ByEvent)
        {
            problems.AddRange(events.Contains(hurt.Event) ? [] : [$"unknown event '{hurt.Event}'"]);
            problems.AddRange(places.Contains(hurt.Place) ? [] : [$"unknown body part '{hurt.Place}'"]);
            problems.AddRange((hurt.Moods?.Keys ?? []).Where(m => !moods.Contains(m)).Select(m => $"unknown mood '{m}'"));
            problems.AddRange(hurt.Relation is not null && hurt.ByOther != true ? [$"'{hurt.Event}': a relation change needs by_other"] : []);
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Pain data: " + string.Join("; ", problems) + ".");
        }

        return pain;
    }

    /// <summary>
    /// A1392: the death rule (content/life/death.json), if the file exists - its stages, remains actions and grief mood are in
    /// the vocabulary, and a remains action takes a thing as target (it is done at a body or a grave). A2795 (F5765, TH141):
    /// every life phase that does not decide (baby, toddler) is a never stage - the data may add stages, never drop these.
    /// </summary>
    private static LifeDeath? LoadDeath(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies, LifeAging? aging)
    {
        var path = Path.Combine(contentDirectory, "life", "death.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var death = ContractSerializer.Deserialize<LifeDeath>(File.ReadAllText(path));
        var stages = Ids(vocabularies, VocabularyKind.Life_stage);
        var objectActions = vocabularies.TryGetValue(VocabularyKind.Action, out var actions)
            ? actions.Entries.Where(e => e.Target == VocabularyEntryTarget.Object).Select(e => e.Id).ToHashSet(StringComparer.Ordinal)
            : [];
        var problems = death.NeverStages.Where(s => !stages.Contains(s)).Select(s => $"unknown life stage '{s}'")
            .Concat((death.RemainsActions is { } r ? r.Body.Concat(r.Grave) : []).Where(a => !objectActions.Contains(a)).Select(a => $"remains action '{a}' is no action on a thing"))
            .Concat(death.BodyFadesAtLatestAfterDays < death.BodyFadesAfterDays ? ["body_fades_at_latest_after_days lies before body_fades_after_days"] : [])
            .Concat(death.Grief is { } grief && !Ids(vocabularies, VocabularyKind.Mood).Contains(grief.Mood) ? [$"grief mood '{grief.Mood}' is no mood"] : [])
            .Concat((aging?.Phases ?? []).Where(p => p.Decides == false && !death.NeverStages.Contains(p.Id)).Select(p => $"life stage '{p.Id}' does not decide and must be a never stage"))
            .ToList();
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Death data: " + string.Join("; ", problems) + ".");
        }

        return death;
    }

    /// <summary>The body data (B5-11/B5-12), if the file exists: the feelings of felt_places are in the vocabulary felt.</summary>
    private static LifeAging? LoadAging(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "life", "aging.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var aging = ContractSerializer.Deserialize<LifeAging>(File.ReadAllText(path));
        var stages = Ids(vocabularies, VocabularyKind.Life_stage);
        var actions = Ids(vocabularies, VocabularyKind.Action);
        var problems = aging.Phases.Where(p => !stages.Contains(p.Id)).Select(p => $"unknown life stage '{p.Id}'")
            .Concat(aging.Phases.SelectMany(p => p.Actions.Where(a => a != "*" && !actions.Contains(a)).Select(a => $"phase '{p.Id}' allows unknown action '{a}'")))
            .ToList();
        // A3220: signs name known needs and signs; a need shows in one group only, a level once per state (awake, asleep).
        var needs = Ids(vocabularies, VocabularyKind.Need);
        var signs = Ids(vocabularies, VocabularyKind.Sign);
        foreach (var phase in aging.Phases)
        {
            var groups = phase.Signs ?? [];
            problems.AddRange(groups.SelectMany(g => g.Needs).Where(n => !needs.Contains(n)).Select(n => $"phase '{phase.Id}' shows signs of unknown need '{n}'"));
            problems.AddRange(groups.SelectMany(g => g.Levels).Where(l => !signs.Contains(l.Sign)).Select(l => $"phase '{phase.Id}' shows unknown sign '{l.Sign}'"));
            problems.AddRange(groups.SelectMany(g => g.Needs).GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"phase '{phase.Id}' has need '{g.Key}' in two sign groups"));
            problems.AddRange(groups.SelectMany(g => g.Levels.GroupBy(l => (l.Below, l.Asleep ?? false)).Where(l => l.Count() > 1)).Select(l => $"phase '{phase.Id}' has two sign levels below {l.Key.Below}"));
        }

        // A3324: who wakes early and by what.
        if (aging.Crying is { } crying)
        {
            problems.AddRange(crying.ChildWakes.Stages.Where(s => !stages.Contains(s)).Select(s => $"crying names unknown life stage '{s}'"));
            problems.AddRange(crying.ChildWakes.Needs.Where(n => !needs.Contains(n)).Select(n => $"crying names unknown need '{n}'"));
        }

        if (aging.Phases.Min(p => p.FromYears) != 0)
        {
            problems.Add("the first phase must start at 0 years");
        }

        if (aging.StartAgeYears.Min > aging.StartAgeYears.Max)
        {
            problems.Add("start_age_years min above max");
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Aging: " + string.Join("; ", problems) + ".");
        }

        return aging;
    }

    private static BodySettings? LoadBody(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "body", "settings.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var body = ContractSerializer.Deserialize<BodySettings>(File.ReadAllText(path));

        // A1731 (review GW3 #573): the reflex steps back beyond its own radius, else it would flinch again at once.
        if (body.Reflex is { } reflex && reflex.StepBackCm <= reflex.RadiusCm)
        {
            throw new InvalidDataException($"body/settings.json: reflex step_back_cm {reflex.StepBackCm} must be greater than radius_cm {reflex.RadiusCm}.");
        }

        if (body.FeltPlaces is { } places)
        {
            var felt = vocabularies.TryGetValue(VocabularyKind.Felt, out var known) ? known.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal) : [];
            var unknown = places.FromComfort.Select(f => f.Felt).Append(places.Wet).Append(places.KeptDry).OfType<string>().Where(id => !felt.Contains(id)).ToList();
            if (unknown.Count > 0)
            {
                throw new InvalidDataException($"Body felt_places: unknown feelings [{string.Join(", ", unknown)}].");
            }
        }

        return body;
    }

    private static HashSet<string> Ids(Dictionary<VocabularyKind, Vocabulary> vocabularies, VocabularyKind kind) =>
        Required(vocabularies, kind).Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The milestones (B2598), if the file exists: known properties, processes, events and tech levels, unique ids,
    /// and exactly one of made_with, process and event per milestone (B3057: an event milestone never listens to
    /// the milestone event itself).
    /// </summary>
    private static MilestoneCatalog? LoadMilestones(string contentDirectory, HashSet<string> properties, HashSet<string> processes, HashSet<string> events, IReadOnlyList<string> techLevels)
    {
        var path = Path.Combine(contentDirectory, "milestones", "catalog.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var catalog = ContractSerializer.Deserialize<MilestoneCatalog>(File.ReadAllText(path));
        var problems = new List<string>();
        foreach (var milestone in catalog.Milestones)
        {
            var kinds = (milestone.MadeWith is { Count: > 0 } ? 1 : 0) + (milestone.Process is not null ? 1 : 0) + (milestone.Event is not null ? 1 : 0);
            if (kinds != 1)
            {
                problems.Add($"'{milestone.Id}' needs exactly one of made_with, process and event");
            }

            // Review GW1 #661: built and combined go to the made-thing milestones and would never reach an event milestone.
            if (milestone.Event is { } kind && (!events.Contains(kind) || kind is MilestoneSystem.MilestoneReached or InventionSystem.Built or Inhabitants.InhabitantsSystem.Combined))
            {
                problems.Add($"'{milestone.Id}' names unknown or own event '{kind}'");
            }

            problems.AddRange((milestone.MadeWith ?? []).Where(p => !properties.Contains(p)).Select(p => $"'{milestone.Id}' names unknown property '{p}'"));
            if (milestone.Process is { } process && !processes.Contains(process))
            {
                problems.Add($"'{milestone.Id}' names unknown process '{process}'");
            }

            if (milestone.RaisesTechLevel is { } level && !techLevels.Contains(level, StringComparer.Ordinal))
            {
                problems.Add($"'{milestone.Id}' names unknown tech level '{level}'");
            }
        }

        problems.AddRange(catalog.Milestones.GroupBy(m => m.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"'{g.Key}' twice"));
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Milestones: " + string.Join("; ", problems) + ".");
        }

        return catalog;
    }

    /// <summary>The day phases a need's decay_when may name (the calendar's phases, B2773).</summary>
    private static readonly HashSet<string> DayPhaseIds = [.. Enum.GetNames<DayPhase>().Select(n => n.ToLowerInvariant())];

    private static void CheckModel(InhabitantModel model, HashSet<string> needs, HashSet<string> moods, HashSet<string> traits, HashSet<string> sensations)
    {
        // A mood driver follows exactly one of: a need below a threshold, a sensation (B5 R47).
        static bool ByNeed(MoodDriver d) => d.Need is not null && d.Below is not null && d.Sensation is null;
        static bool BySensation(MoodDriver d) => d.Sensation is not null && d.Need is null && d.Below is null;
        var badDrivers = model.MoodDrivers.Where(d => !ByNeed(d) && !BySensation(d)).ToList();
        if (badDrivers.Count > 0)
        {
            throw new InvalidDataException($"Inhabitant model: a mood driver needs either need and below or a sensation ({string.Join(", ", badDrivers.Select(d => d.Mood))}).");
        }

        var unknown = model.Needs.Select(n => n.Id).Where(id => !needs.Contains(id))
            .Concat(model.Moods.Select(m => m.Id).Where(id => !moods.Contains(id)))
            .Concat(model.MoodDrivers.Select(d => d.Mood).Where(id => !moods.Contains(id)))
            .Concat(model.MoodDrivers.Select(d => d.Need).OfType<string>().Where(id => !needs.Contains(id)))
            .Concat(model.MoodDrivers.Select(d => d.Sensation).OfType<string>().Where(id => !sensations.Contains(id)))
            .Concat((model.ComfortZone?.Felt ?? []).Select(f => f.Sensation).Where(id => !sensations.Contains(id)))
            .Concat((model.ComfortZone?.NeedModifiers ?? []).Select(m => m.Need).Where(id => !needs.Contains(id)))
            .Concat(model.Needs.SelectMany(n => n.DecayWhen?.DayPhases ?? []).Where(id => !DayPhaseIds.Contains(id)))
            .Concat(model.Start.Traits.Select(r => r.Id).Where(id => !traits.Contains(id)))
            .Concat(model.Start.Needs.Select(r => r.Id).Where(id => !needs.Contains(id)))
            .Concat(model.Togetherness is { } together && !needs.Contains(together.Need) ? [together.Need] : [])
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var badRanges = model.Start.Traits.Concat(model.Start.Needs).Where(r => r.Min > r.Max).Select(r => r.Id).ToList();
        if (unknown.Count > 0 || badRanges.Count > 0)
        {
            throw new InvalidDataException($"Inhabitant model: unknown ids [{string.Join(", ", unknown)}], min > max for [{string.Join(", ", badRanges)}].");
        }
    }

    /// <summary>The comfort zone names a known need and known actions (each once), and its zone is not upside down.</summary>
    private static void CheckComfortZone(ComfortZone? comfort, HashSet<string> needs, HashSet<string> actions)
    {
        if (comfort is null)
        {
            return;
        }

        var problems = new List<string>();
        if (!needs.Contains(comfort.Need))
        {
            problems.Add($"unknown need '{comfort.Need}'");
        }

        if (comfort.MinTenthC > comfort.MaxTenthC)
        {
            problems.Add($"min_tenth_c {comfort.MinTenthC} is above max_tenth_c {comfort.MaxTenthC}");
        }

        var factors = (comfort.ActionFactors ?? []).Select(f => f.Action).ToList();
        problems.AddRange(factors.Where(a => !actions.Contains(a)).Select(a => $"action_factors names unknown action '{a}'"));
        problems.AddRange(factors.GroupBy(a => a, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"action_factors names action '{g.Key}' twice"));
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Inhabitant model: comfort_zone: " + string.Join("; ", problems) + ".");
        }
    }

    private static IEnumerable<string> Files(string contentDirectory, string folder) =>
        Directory.GetFiles(Path.Combine(contentDirectory, folder), "*.json").Order(StringComparer.Ordinal);

    private static Vocabulary Required(Dictionary<VocabularyKind, Vocabulary> vocabularies, VocabularyKind kind) =>
        vocabularies.TryGetValue(kind, out var vocabulary)
            ? vocabulary
            : throw new InvalidDataException($"Vocabulary '{kind}' is missing.");

    /// <summary>
    /// Reads the family settings; every biome a newborn prefers to lie on (A3213, GWTL #54329) is a biome of the vocabulary -
    /// a typo would otherwise silently prefer nothing.
    /// </summary>
    private static FamilySettings? LoadFamily(string contentDirectory, HashSet<string> biomes)
    {
        var path = Path.Combine(contentDirectory, "family", "settings.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<FamilySettings>(File.ReadAllText(path));
        if (data.Child?.NewbornPreferBiomes is { } prefer && prefer.Where(b => !biomes.Contains(b)).ToList() is { Count: > 0 } unknown)
        {
            throw new InvalidDataException($"family/settings.json: newborn_prefer_biomes names biomes the vocabulary does not have [{string.Join(", ", unknown)}].");
        }

        return data;
    }

    /// <summary>A1393 PR2b: the crossing data, checked against the vocabularies; null without the file.</summary>
    // A1393 PR3 (B9 R24): the population data; what newcomers know from home names properties of the vocabulary, and the arrival
    // chance is a curve over the population (ascending points), a group at least one.
    private static PopulationSettings? LoadPopulation(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "world", "population.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<PopulationSettings>(File.ReadAllText(path));
        if (data.OriginKnowledge is { } fromHome && fromHome.Properties.Where(p => !Ids(vocabularies, VocabularyKind.Property).Contains(p)).ToList() is { Count: > 0 } unknown)
        {
            throw new InvalidDataException($"Population: origin_knowledge names properties the vocabulary does not have [{string.Join(", ", unknown)}].");
        }

        if (data.Arrival is { } arrival)
        {
            if (arrival.GroupSize.Min > arrival.GroupSize.Max)
            {
                throw new InvalidDataException("Population: arrival group_size min lies above max.");
            }

            _ = new Behaviour.Curve(arrival.ChancePerDayPermille); // ascending points, at least two (throws otherwise)
        }

        return data;
    }

    private static CrossingSettings? LoadCrossing(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "world", "crossing.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<CrossingSettings>(File.ReadAllText(path));
        var unknown = new List<string>();
        void Check(VocabularyKind kind, IEnumerable<string> ids)
        {
            var known = Ids(vocabularies, kind);
            unknown.AddRange(ids.Where(id => !known.Contains(id)).Select(id => $"{kind} '{id}'"));
        }

        Check(VocabularyKind.Action, [data.Action]);
        Check(VocabularyKind.Property, data.CraftProperties);
        Check(VocabularyKind.Life_stage, data.LifeStages.Concat(data.OnlyWithFamily).Concat(data.CarriedStages));
        Check(VocabularyKind.Weather, data.Weather);
        Check(VocabularyKind.Need, data.Needs);
        if (unknown.Count > 0)
        {
            throw new InvalidDataException($"Crossing names what the vocabulary does not have [{string.Join(", ", unknown)}].");
        }

        if (data.TurnBackBelow >= data.SetOutAbove)
        {
            throw new InvalidDataException("Crossing: turn_back_below must lie below set_out_above (one would turn back at once).");
        }

        // A1393 PR2c: a carried stage crosses only with family; a stage that may set out alone is never one of them.
        if (data.CarriedStages.Any(s => !data.OnlyWithFamily.Contains(s, StringComparer.Ordinal)) || data.OnlyWithFamily.Any(s => data.LifeStages.Contains(s, StringComparer.Ordinal)))
        {
            throw new InvalidDataException("Crossing: carried_stages must lie within only_with_family, and only_with_family outside life_stages.");
        }

        if (Required(vocabularies, VocabularyKind.Action).Entries.Single(e => e.Id == data.Action).Target != VocabularyEntryTarget.Object)
        {
            throw new InvalidDataException($"Crossing: the action '{data.Action}' must take an object (the craft) as its target.");
        }

        return data;
    }

    private static CarrySettings? LoadCarry(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "family", "carry.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<CarrySettings>(File.ReadAllText(path));
        var (actions, stages) = (Ids(vocabularies, VocabularyKind.Action), Ids(vocabularies, VocabularyKind.Life_stage));
        var unknown = data.AllowedActions.Append(data.TakeAction).Append(data.SetDownAction).Where(a => !actions.Contains(a)).Concat(data.KgByStage.Keys.Where(s => !stages.Contains(s))).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidDataException($"Carrying names what the vocabulary does not have [{string.Join(", ", unknown)}].");
        }

        if (Required(vocabularies, VocabularyKind.Action).Entries.Any(e => (e.Id == data.TakeAction || e.Id == data.SetDownAction) && e.Target != VocabularyEntryTarget.Inhabitant))
        {
            throw new InvalidDataException($"Carrying: '{data.TakeAction}' and '{data.SetDownAction}' take an inhabitant (the child).");
        }

        return data;
    }

    private static SettlementSettings? LoadSettlements(string contentDirectory, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "world", "settlements.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<SettlementSettings>(File.ReadAllText(path));
        var unknown = new List<string>();
        void Check(VocabularyKind kind, IEnumerable<string> ids)
        {
            var known = Ids(vocabularies, kind);
            unknown.AddRange(ids.Where(id => !known.Contains(id)).Select(id => $"{kind} '{id}'"));
        }

        Check(VocabularyKind.Action, [data.FoundAction, data.JoinAction]);
        Check(VocabularyKind.Life_stage, data.LifeStages.Concat(data.OnlyWithFamily).Concat(data.CarriedStages));
        Check(VocabularyKind.Property, data.Crowding.Properties);
        Check(VocabularyKind.Trait, data.Adventure.Select(a => a.Trait));
        if (unknown.Count > 0)
        {
            throw new InvalidDataException($"Settlements name what the vocabulary does not have [{string.Join(", ", unknown)}].");
        }

        // A small child goes along with a parent, a child or youth only with family; a stage that goes on its own is neither.
        if (data.CarriedStages.Any(s => !data.OnlyWithFamily.Contains(s, StringComparer.Ordinal)) || data.OnlyWithFamily.Any(s => data.LifeStages.Contains(s, StringComparer.Ordinal)))
        {
            throw new InvalidDataException("Settlements: carried_stages must lie within only_with_family, and only_with_family outside life_stages.");
        }

        var actions = Required(vocabularies, VocabularyKind.Action).Entries;
        if ((actions.Single(e => e.Id == data.FoundAction).Target ?? VocabularyEntryTarget.None) != VocabularyEntryTarget.None
            || actions.Single(e => e.Id == data.JoinAction).Target != VocabularyEntryTarget.Inhabitant)
        {
            throw new InvalidDataException($"Settlements: '{data.FoundAction}' takes no target (where one stands), '{data.JoinAction}' an inhabitant (a member).");
        }

        return data;
    }

    /// <summary>
    /// A3146: the container data, checked against the vocabulary and the catalog (every source named once); null without the file.
    /// </summary>
    private static ContainerSettings? LoadContainers(string contentDirectory, ObjectCatalog catalog, Dictionary<VocabularyKind, Vocabulary> vocabularies)
    {
        var path = Path.Combine(contentDirectory, "world", "containers.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<ContainerSettings>(File.ReadAllText(path));
        var properties = Ids(vocabularies, VocabularyKind.Property);
        var unknown = new[] { data.Property, data.Scoop.NeedsProperty }.Where(p => !properties.Contains(p))
            .Concat(data.Scoop.Portions.SelectMany(p => new[] { p.Source, p.Portion }).Where(t => !catalog.Contains(t))).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidDataException($"Containers name what the vocabulary or the catalog does not have [{string.Join(", ", unknown)}].");
        }

        if (data.Scoop.Portions.Select(p => p.Source).Distinct(StringComparer.Ordinal).Count() != data.Scoop.Portions.Count)
        {
            throw new InvalidDataException("Containers: every source gives one kind of portion (a source is named once).");
        }

        return data;
    }

    /// <summary>A1578: the digging data, checked against the catalog and the vocabularies; null without the file.</summary>
    private static DiggingSettings? LoadDigging(string contentDirectory, ObjectCatalog catalog, Dictionary<VocabularyKind, Vocabulary> vocabularies, HashSet<string> soils)
    {
        var path = Path.Combine(contentDirectory, "world", "digging.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var data = ContractSerializer.Deserialize<DiggingSettings>(File.ReadAllText(path));
        var types = new[] { data.PitType, data.WellType, data.Ore?.Type }
            .Concat(data.Layers.Select(l => l.Material))
            .Concat(data.Layers.SelectMany(l => l.BySoil?.Values ?? []))
            .OfType<string>()
            .Where(type => !catalog.Contains(type))
            .ToList();
        if (types.Count > 0)
        {
            throw new InvalidDataException($"Digging names unknown object types [{string.Join(", ", types.Distinct(StringComparer.Ordinal))}].");
        }

        if (!Ids(vocabularies, VocabularyKind.Action).Contains(data.Action) || !Ids(vocabularies, VocabularyKind.Property).Contains(data.ToolProperty))
        {
            throw new InvalidDataException($"Digging: action '{data.Action}' or tool property '{data.ToolProperty}' is not in the vocabulary.");
        }

        // Review GW4 #506: a soil the underground never has would fall back to the layer's material in silence.
        var unknownSoils = data.Layers.SelectMany(l => (l.BySoil?.Keys ?? []).Concat(l.NotByHandOn ?? [])).Where(s => !soils.Contains(s)).Distinct(StringComparer.Ordinal).ToList();
        if (unknownSoils.Count > 0)
        {
            throw new InvalidDataException($"Digging names soils no world preset has [{string.Join(", ", unknownSoils)}].");
        }

        if (data.Layers.Zip(data.Layers.Skip(1)).Any(p => p.Second.UntilCm <= p.First.UntilCm))
        {
            throw new InvalidDataException("Digging: layers must go deeper from top to bottom.");
        }

        return data;
    }
}
