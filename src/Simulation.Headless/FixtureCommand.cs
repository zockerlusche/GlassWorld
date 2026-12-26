using System.Globalization;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless;

/// <summary>
/// A3175 (A1394 part 8, A13; GWTL #53223/#53271): <c>fixture --out FILE [--seed N] [--content DIR] [--max-days N]</c> writes a save
/// game for the Godot smoke with three generations, a grave with two stones, a baby lying beside its parent (A3213: no cradle), a boat that is an invention
/// with a plan and a built thing, and two settlements. Everything after the start goes the core's own way - the AI proposes
/// (here: fixed answers), the core checks: the boat is an invention job answered with the base function <c>carry_on_water</c>,
/// its plan a build-plan job, built by its inventor; the baby is a real birth of an expectation; the grandmother dies of age
/// asleep, someone digs a pit, buries her and sets two stones; two adventurous inhabitants found a settlement each. Only the
/// generations before the world are set at its start, through the load path the load check guards (start inhabitants' age, as
/// every start draws one; the parentage of the second generation as a birth before the world began; the expectation): 18
/// life years cannot be run through. Test fixture only - Simulation.Headless is never part of the release package.
/// Deterministic: a fixed seed, the mock decider with fixed weights, the mock job port. The file is made in CI, never checked
/// in (it would fall behind the schema). Prints <c>FIXTURE_SAVE &lt;path&gt; hash=… tick=…</c> and one line per part; exit 0,
/// or 2 when a part was not reached within <c>--max-days</c> (FIXTURE_INCOMPLETE lists them).
/// </summary>
internal static class FixtureCommand
{
    /// <summary>The seed of the fixture's island.</summary>
    public const ulong DefaultSeed = 11;

    /// <summary>
    /// A1503 (GWTL #53720): the generator version of the fixture's island - fixed, so the world the smoke draws does not change
    /// with the generator (version 6, the dry beach, gives seed 11 no second settlement; older versions stay the same).
    /// </summary>
    public const int GeneratorVersion = 5;

    /// <summary>The base function that makes a made thing a boat (content/invention/base_functions.json).</summary>
    public const string BoatFunction = "carry_on_water";

    private const int DefaultMaxDays = 12;

    /// <summary>Runs the command and writes its lines to <paramref name="output"/>.</summary>
    public static int Run(string[] args, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        string? path = null;
        var seed = DefaultSeed;
        var content = ContentFolder.Find();
        var maxDays = DefaultMaxDays;
        var until = FixtureUntil.EveryPart;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out":
                    path = Value(args, ++i);
                    break;
                case "--seed":
                    seed = ulong.Parse(Value(args, ++i), CultureInfo.InvariantCulture);
                    break;
                case "--content":
                    content = Value(args, ++i);
                    break;
                case "--max-days":
                    maxDays = int.Parse(Value(args, ++i), CultureInfo.InvariantCulture);
                    break;
                case "--until-born":
                    // A3218 (GWTL #54357): a world from the birth on, for measuring - saved at the first full hour after the
                    // fixture's child is born, whatever other part is still missing.
                    until = FixtureUntil.Born;
                    break;
                case "--until-body":
                    // A3221 (GWTL #57132): a world from the grandmother's death on, for measuring whether the dead are buried
                    // without the direction - saved in the tick her body lies there; nobody was sent to dig or bury.
                    until = FixtureUntil.Body;
                    break;
                default:
                    throw new ArgumentException($"unknown fixture argument '{args[i]}'");
            }
        }

        if (path is null)
        {
            throw new ArgumentException("fixture needs --out FILE");
        }

        var result = Make(content, seed, maxDays, output, until);
        if (until == FixtureUntil.Born && result.Host.Family is not { Births.Count: > 1 })
        {
            output.WriteLine($"FIXTURE_INCOMPLETE missing=birth tick={result.Host.World.Tick.ToString(CultureInfo.InvariantCulture)}");
            return ExitCodes.AcceptanceFailed;
        }

        if (until == FixtureUntil.Body && result.Body is null)
        {
            output.WriteLine($"FIXTURE_INCOMPLETE missing=body tick={result.Host.World.Tick.ToString(CultureInfo.InvariantCulture)}");
            return ExitCodes.AcceptanceFailed;
        }

        if (until == FixtureUntil.EveryPart && result.Missing.Count > 0)
        {
            output.WriteLine($"FIXTURE_INCOMPLETE missing={string.Join(',', result.Missing)} tick={result.Host.World.Tick.ToString(CultureInfo.InvariantCulture)}");
            return ExitCodes.AcceptanceFailed;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SaveGameStore.Save(path, StateCodec.Capture(result.Host));
        var loaded = StateCodec.Restore(Factory(content, result.Host.Content, result.Decisions, result.Jobs), SaveGameStore.Load(path));
        var hash = result.Host.World.StateHash();
        if (loaded.World.StateHash() != hash)
        {
            output.WriteLine($"FIXTURE_FAILED the loaded save has another hash ({loaded.World.StateHash()} instead of {hash})");
            return ExitCodes.AcceptanceFailed;
        }

        foreach (var line in result.Lines)
        {
            output.WriteLine(line);
        }

        if (until == FixtureUntil.Body)
        {
            output.WriteLine(result.Body);
        }

        output.WriteLine($"FIXTURE_SAVE {path} hash={hash} tick={result.Host.World.Tick.ToString(CultureInfo.InvariantCulture)}");
        return ExitCodes.Ok;
    }

    /// <summary>The fixture's world and what it shows (<see cref="FixtureResult.Missing"/> empty = every part reached).</summary>
    public static FixtureResult Make(string content, ulong seed, int maxDays, TextWriter? progress = null, FixtureUntil until = FixtureUntil.EveryPart)
    {
        var decisions = new FixtureDecisionPort(ContractSerializer.Deserialize<MockWeights>(File.ReadAllText(Path.Combine(content, MockDecisionPort.WeightsFile))));
        var jobs = new FixtureJobPort(MockJobPort.FromContent(content));
        var start = SimulationHost.CreateGeneratedWorld(content, seed, decisions, "de", "start_island", jobs, new SimulationHostOptions { StartPairs = 2, GeneratorVersion = GeneratorVersion });
        var objects = start.Content.Objects;
        jobs.Density = type => objects.Contains(type) ? objects.Params(type).DensityPermille : null;
        jobs.Usable = type => objects.Contains(type) && objects.HasProperty(type, "portable");
        start.World.Step();
        var cast = Cast.Of(start);
        var host = StateCodec.Restore(Factory(content, start.Content, decisions, jobs), Arrange(start, cast, StateCodec.Capture(start)));
        var ticksPerDay = host.World.Calendar.TicksPerDay;
        var limit = host.World.Tick + (maxDays * ticksPerDay);
        var parts = new Parts(host, cast);
        var burial = new BurialDirector(host, cast);
        if (host.Content.Death is { BodyType: { } body, BuryNeeds: { } pit, BuryReachM: { } reach })
        {
            decisions.Burying = (body, pit, reach);
        }
        var hour = host.World.Calendar.Settings.TicksPerHour;
        bool Done() => until switch
        {
            // At once, not at the full hour: from the next tick on the fixed answers of the burial phase would dig and bury.
            FixtureUntil.Body => burial.Body() is not null,
            FixtureUntil.Born => host.World.Tick % hour == 0 && host.Family is { Births.Count: > 1 },
            _ => host.World.Tick % hour == 0 && parts.All,
        };
        while (host.World.Tick < limit && burial.Failed is null && !Done())
        {
            decisions.Phase = parts.Phase();
            if (host.World.Tick % hour == 0)
            {
                burial.Step();
            }
            else if (host.Inhabitants.BeforeBedtime(host.World) || host.Inhabitants.BedtimeBegins(host.World))
            {
                // A3231: in the evening a place to sleep may be gone to (beside her daughter, on any soil) - her bed is kept each minute then.
                burial.KeepBed();
            }

            host.World.Step();
            parts.Update();
            if (progress is not null && host.World.Tick % ticksPerDay == 0)
            {
                progress.WriteLine($"FIXTURE_DAY {(host.World.Tick / ticksPerDay).ToString(CultureInfo.InvariantCulture)} {parts.Summary()}");
            }
        }

        // A3218 (GWTL #54544 (2)): a step of the burial direction the core refused ends the fixture at once, with its name and reason.
        var missing = burial.Failed is { } failed ? [$"burial_step:{failed}", .. parts.Missing()] : parts.Missing();
        return new FixtureResult(host, decisions, jobs, missing, parts.Lines(), burial.BodyLine());
    }

    private static SimulationHostFactory Factory(string content, ContentSet set, IDecisionPort decisions, IJobPort jobs)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(content, "decider", "settings.json")));
        return new SimulationHostFactory(set, settings, decisions, "de", jobs);
    }

    // The generations before the world, set where every start sets them - through the load path and its check.
    private static SaveState Arrange(SimulationHost start, Cast cast, SaveState state)
    {
        var now = state.Tick;
        var year = start.Aging!.TicksPerYear;

        // A3218 (GWTL #54648, lock d): the thing nearest the grandfather with a true property - what he knows (a belief of his own)
        // and what his idea grows from; at the start nobody believes anything yet, so an idea on a believed thing needs both.
        var elder = state.Inhabitants.Single(i => i.Id == cast.Grandfather).Position;
        var known = start.Objects.All
            .Select(o => (o.Id, o.TypeId, Property: start.Objects.Catalog.TrueProperties(o.TypeId).Order(StringComparer.Ordinal).FirstOrDefault(), Away: Math.Pow(o.Position.X - elder.X, 2) + Math.Pow(o.Position.Z - elder.Z, 2)))
            .Where(o => o.Property is not null)
            .OrderBy(o => o.Away).ThenBy(o => o.Id, StringComparer.Ordinal)
            .Select(o => (o.TypeId, Property: o.Property!))
            .FirstOrDefault();
        var day = start.World.Calendar.TicksPerDay;
        long Born(double years) => now - (long)Math.Round(years * year) - day;
        var born = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            [cast.Grandmother] = Born(76),
            [cast.Grandfather] = Born(78),
            [cast.Mother] = Born(30),
            [cast.Father] = Born(32),
        };
        var partners = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [cast.Grandmother] = cast.Grandfather,
            [cast.Grandfather] = cast.Grandmother,
            [cast.Mother] = cast.Father,
            [cast.Father] = cast.Mother,
        };
        var inhabitants = state.Inhabitants.Select(i =>
        {
            var traits = new Dictionary<string, double>(i.Traits, StringComparer.Ordinal);
            var needs = new Dictionary<string, double>(i.Needs, StringComparer.Ordinal);
            if (i.Id == cast.Grandfather || i.Id == cast.Father)
            {
                // The two founders are adventurous (content/world/settlements.json adventure) - their own trait, drawn high.
                traits["courage"] = 0.9;
            }

            if (i.Id == cast.Grandfather)
            {
                // A lasting lack (content/invention/settings.json trigger) becomes his wish to make something.
                needs["safety"] = 0.0;
            }

            return i with
            {
                BornTick = born[i.Id],
                Partners = [partners[i.Id]],
                Traits = traits,
                Needs = needs,
                // Her will is low, as an old life's is near its end: she dies of age asleep (content/life/death.json age).
                WillToLive = i.Id == cast.Grandmother ? 0.03 : i.WillToLive,
                // A3218 (GWTL #54540): his wish to make something comes from a ripe idea of his own (content/invention/settings.json
                // idea_ripe_at) on a thing he knows - the core's own trigger, at once; a lasting lack alone came by luck.
                Beliefs = i.Id == cast.Grandfather && known.TypeId is not null
                    ? [.. i.Beliefs, new SavedBelief(known.TypeId, known.Property, true, 0.9, Tick: now)]
                    : i.Beliefs,
                Ideas = i.Id == cast.Grandfather && known.TypeId is not null && start.Content.Inventions.Settings.Trigger.IdeaRipeAt is { } ripe
                    ? new SavedIdeas(1, [new Idea("idea-0001", "What if I made something from this that carries me over the water?", [new IdeaRoot(IdeaRootKinds.Type, known.TypeId)], Math.Min(1.0, ripe + 0.1), now)], [])
                    : i.Ideas,
            };
        }).ToList();

        // The expectation began before the world; its day is tomorrow (content/family/settings.json child.expecting_days).
        var expecting = start.Content.Family!.Child!.ExpectingDays;
        var family = new FamilyState(
            [],
            [],
            Expecting: [new SavedExpecting(cast.Mother, cast.Father, now - ((expecting - 1) * day), now + day)],
            Births: [new SavedBirth(cast.Mother, cast.Grandmother, cast.Grandfather, born[cast.Mother])]);
        return state with { Inhabitants = inhabitants, Family = family };
    }

    private static string Value(string[] args, int i) =>
        i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value");

    /// <summary>Who is who: the first pair the grandparents, the second the parents (the mother their daughter).</summary>
    internal sealed record Cast(string Grandmother, string Grandfather, string Mother, string Father)
    {
        public static Cast Of(SimulationHost host)
        {
            var all = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
            var women = all.Where(i => i.Sex == "female").Select(i => i.Id).ToList();
            var men = all.Where(i => i.Sex == "male").Select(i => i.Id).ToList();
            return women.Count >= 2 && men.Count >= 2
                ? new Cast(women[0], men[0], women[1], men[1])
                : throw new InvalidOperationException($"the fixture needs two women and two men at the start, found {women.Count} and {men.Count}");
        }
    }

    /// <summary>What the fixture waits for, and the phase of the fixed answers.</summary>
    private sealed class Parts(SimulationHost host, Cast cast)
    {
        private readonly string _body = host.Content.Death!.BodyType!;
        private readonly string _grave = host.Content.Death!.GraveType!;
        private string? _baby;
        private string? _boat;

        public bool All => Missing().Count == 0;

        public string Phase()
        {
            if (host.Objects.All.Any(o => o.TypeId == _body))
            {
                return FixtureDecisionPort.Burial;
            }

            return host.LifeEnd!.Remains.Any(r => host.Objects.TryGet(r.Thing, out var t) && t.TypeId == _grave && r.Stones < 2)
                ? FixtureDecisionPort.Stones
                : FixtureDecisionPort.Living;
        }

        public void Update()
        {
            _baby ??= host.Family!.Births.FirstOrDefault(b => b.Tick >= 0)?.Child;
            _boat ??= host.Inventions.Builds.Where(b => b.BuiltObjectId is not null)
                .Select(b => b.BuiltObjectId!)
                .FirstOrDefault(id => host.Objects.TryGet(id, out var thing) && host.Crossing?.IsCraft(thing.TypeId) == true);
        }

        public List<string> Missing()
        {
            var missing = new List<string>();
            if (Generations() < 3)
            {
                missing.Add("generations");
            }

            // A3213 (F5829 = A): no cradle at a birth - the baby is there and still a baby (it lies where it is, beside a parent).
            if (_baby is null || !host.Snapshot().Inhabitants.Any(i => i.Id == _baby && i.LifeStage == "baby"))
            {
                missing.Add("baby");
            }

            if (Grave() is not { Stones: >= 2 })
            {
                missing.Add("grave_with_two_stones");
            }

            if (_boat is null)
            {
                missing.Add("boat");
            }

            if ((host.Settlements?.Settlements.Count ?? 0) < 2)
            {
                missing.Add("two_settlements");
            }

            return missing;
        }

        public string Summary() =>
            $"generations={Generations()} baby={_baby ?? "-"} lies={BabyState()} grave_stones={Grave()?.Stones.ToString(CultureInfo.InvariantCulture) ?? "-"} boat={_boat ?? "-"} settlements={(host.Settlements?.Settlements.Count ?? 0).ToString(CultureInfo.InvariantCulture)} alive={host.Inhabitants.All.Count().ToString(CultureInfo.InvariantCulture)}";

        public IReadOnlyList<string> Lines()
        {
            var grave = Grave();
            return
            [
                $"FIXTURE_GENERATIONS {Generations().ToString(CultureInfo.InvariantCulture)} baby={_baby} mother={cast.Mother} father={cast.Father} grandmother={cast.Grandmother} grandfather={cast.Grandfather}",
                $"FIXTURE_GRAVE {grave?.Thing} of={grave?.Who} stones={grave?.Stones.ToString(CultureInfo.InvariantCulture)}",
                $"FIXTURE_BOAT {_boat} type={(_boat is not null && host.Objects.TryGet(_boat, out var boat) ? boat.TypeId : null)}",
                $"FIXTURE_SETTLEMENTS {string.Join(',', host.Settlements!.Settlements.Select(s => $"{s.Id}@{s.Founder}"))}",
            ];
        }

        // The baby's line back: baby, parent, grandparent - three generations in the family tree (each node names its parents).
        private int Generations()
        {
            if (_baby is null)
            {
                return 0;
            }

            var parents = ParentsOf(_baby);
            return parents.Any(p => ParentsOf(p).Any(g => g == cast.Grandmother || g == cast.Grandfather)) ? 3 : parents.Count > 0 ? 2 : 1;
        }

        private IReadOnlyList<string> ParentsOf(string who) => host.FamilyView.Tree(who, 1) is { Count: > 0 } tree ? tree[0].Parents : [];

        // A3213: where the baby lies - its stage and how far it is from the nearer parent.
        private string BabyState()
        {
            if (_baby is null || !host.Inhabitants.TryGet(_baby, out var baby))
            {
                return "-";
            }

            var parents = ParentsOf(_baby).Select(p => host.Inhabitants.TryGet(p, out var parent) ? parent : null).OfType<Inhabitants.Inhabitant>().ToList();
            var far = parents.Count == 0 ? "-" : parents.Min(p => Math.Sqrt(Math.Pow(p.Position.X - baby.Position.X, 2) + Math.Pow(p.Position.Z - baby.Position.Z, 2))).ToString("0.0", CultureInfo.InvariantCulture);
            return $"{baby.LifeStage ?? "-"}/{far}m";
        }

        private SavedRemains? Grave() =>
            host.LifeEnd!.Remains.FirstOrDefault(r => r.Who == cast.Grandmother && host.Objects.TryGet(r.Thing, out var t) && t.TypeId == _grave);
    }
}

/// <summary>
/// A3218 (GWTL #54540/#54543): the fixture's grave made sure - the tool only picks who and where, every step is a core action the
/// core checks and carries out as any other. (1) Before bedtime the grandmother (her will low, she dies of age asleep) lies down
/// at the nearest place beside her daughter where a hand can dig (the digging data: dry land, its soil not in not_by_hand_on,
/// reachable). (2) When her body lies there, her nearest living relative digs at it until a pit (the death data's bury_needs)
/// lies within bury_reach_m, then buries her; then two relatives set a stone each. Without it the mock left the grave to luck
/// (a body on stone soil can only be buried with an invented tool).
/// </summary>
internal sealed class BurialDirector(SimulationHost host, FixtureCommand.Cast cast)
{
    private readonly FixtureCommand.Cast _cast = cast;
    private readonly HashSet<string> _stoneBy = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _given = new(StringComparer.Ordinal);
    private Position? _bed;
    private bool _watching;

    /// <summary>The step the core refused and why (step:reason), or null.</summary>
    public string? Failed { get; private set; }

    // A step given by the direction that the core cancels or that fails before any pit is there (no hand for the soil) ends it.
    // A step that finished is no longer watched (a later choice of the same action by the decider is its own); a dig that fails
    // beside its pit (as deep as the hand goes) leaves the pit - the next step buries in it, and the core says whether it may.
    private void Watch(WorldEvent e)
    {
        if (Failed is not null || !_given.TryGetValue(e.InhabitantId, out var step) || e.Action != step)
        {
            return;
        }

        if (e.Kind == InhabitantsSystem.ActionFinished)
        {
            _given.Remove(e.InhabitantId);
        }
        else if ((e.Kind == InhabitantsSystem.ActionCancelled || (e.Kind == DiggingSystem.DigFailed && e.TargetId is null)) && !Done(step))
        {
            Failed = $"{step}:{e.Detail ?? e.Kind}";
        }
    }

    // Whether the part a step served is already reached by someone (two mourners were sent, one buried her first).
    private bool Done(string step)
    {
        var grave = host.LifeEnd!.Remains.FirstOrDefault(r => r.Who == _cast.Grandmother && host.Objects.TryGet(r.Thing, out var t) && t.TypeId != host.Content.Death!.BodyType);
        return step == "set_stone" ? grave is { Stones: >= 2 } : grave is not null;
    }

    private void Give(Inhabitant who, Activity activity)
    {
        who.Activity = activity;
        _given[who.Id] = activity.Action;
    }

    /// <summary>A3231: only part (1) - the grandmother, while she lives, lies down at her bed again (outside the hourly step).</summary>
    public void KeepBed()
    {
        var sleep = host.Content.InhabitantModel.Togetherness?.SleepAction ?? "sleep";
        if (_bed is { } bed && host.Inhabitants.TryGet(_cast.Grandmother, out var grandmother) && !host.Inhabitants.IsAsleep(grandmother)
            && (grandmother.Activity?.Action != sleep || grandmother.Activity.Destination != bed))
        {
            grandmother.Activity = new Activity(sleep, null, bed, null);
        }
    }

    public void Step()
    {
        if (host.Content.Death is not { BodyType: not null, GraveType: { } graveType, BuryNeeds: { } pitType, BuryReachM: { } reach }
            || host.Map is not { } map || host.Content.Digging is not { } digging)
        {
            return;
        }

        if (!_watching)
        {
            host.Inhabitants.Reported += Watch;
            _watching = true;
        }

        var sleep = host.Content.InhabitantModel.Togetherness?.SleepAction ?? "sleep";
        if (host.Inhabitants.TryGet(_cast.Grandmother, out var grandmother))
        {
            // (1) Her last days she rests at one place beside the family where a grave can be dug - every hour she is awake she
            // lies down there again (a nap elsewhere could end on stone, L11798 seed 11).
            if (_bed is null && host.Inhabitants.TryGet(_cast.Mother, out var daughter))
            {
                _bed = Diggable(map, digging, daughter.Position, grandmother.Position, 2, 40);
            }

            if (_bed is { } bed && !host.Inhabitants.IsAsleep(grandmother)
                && (grandmother.Activity?.Action != sleep || grandmother.Activity.Destination != bed))
            {
                grandmother.Activity = new Activity(sleep, null, bed, null);
            }

            return;
        }

        if (Body() is { } body)
        {
            // (2) Dig beside her until a pit is in reach, then bury her.
            var pit = host.Objects.All.Any(o => o.TypeId == pitType && Distance(o.Position, body.Position) <= reach);
            if (Nearest(body.Position, new HashSet<string>(StringComparer.Ordinal)) is { } mourner)
            {
                var action = pit ? "bury" : digging.Action;
                if (mourner.Activity?.Action != action)
                {
                    // She may have died on a nap away from her bed: the pit goes where a hand can dig within reach of her
                    // (a pit lies at its cell's centre, up to half a cell's diagonal from where the digger stands).
                    var at = pit ? body.Position : Diggable(map, digging, body.Position, mourner.Position, 0, reach - (0.75 * map.CellSizeCm / 100.0)) ?? body.Position;
                    Give(mourner, new Activity(action, pit ? body.Id : null, at, null));
                }
            }

            return;
        }

        var grave = host.LifeEnd!.Remains.FirstOrDefault(r => r.Who == _cast.Grandmother && host.Objects.TryGet(r.Thing, out var t) && t.TypeId == graveType);
        if (grave is { Stones: < 2 } && host.Objects.TryGet(grave.Thing, out var stone) && Nearest(stone.Position, _stoneBy) is { } setter)
        {
            if (setter.Activity?.Action != "set_stone")
            {
                Give(setter, new Activity("set_stone", grave.Thing, stone.Position, null));
                _stoneBy.Add(setter.Id);
            }
        }
    }

    /// <summary>The grandmother's body, or null while she lives and once it is gone or buried.</summary>
    public WorldObject? Body() =>
        host.Content.Death?.BodyType is { } bodyType
            ? host.Objects.All.FirstOrDefault(o => o.TypeId == bodyType && host.LifeEnd!.Remains.Any(r => r.Thing == o.Id && r.Who == _cast.Grandmother))
            : null;

    /// <summary>
    /// A3221 (GWTL #57132 (1)): where the body lies, in the words the measuring needs - whether a hand can dig right there and
    /// anywhere within the burial's reach, and how many pits lie within it already. Null without a body.
    /// </summary>
    public string? BodyLine()
    {
        if (Body() is not { } body || host.Content.Death is not { BuryNeeds: { } pitType, BuryReachM: { } reach } || host.Map is not { } map || host.Content.Digging is not { } digging)
        {
            return null;
        }

        var pits = host.Objects.All.Count(o => o.TypeId == pitType && Distance(o.Position, body.Position) <= reach);
        var here = Diggable(map, digging, body.Position, body.Position, 0, 0) is not null;
        var near = Diggable(map, digging, body.Position, body.Position, 0, reach) is not null;
        return string.Create(CultureInfo.InvariantCulture, $"FIXTURE_BODY {body.Id} of={_cast.Grandmother} x={body.Position.X:0.##} z={body.Position.Z:0.##} by_hand_here={(here ? "yes" : "no")} by_hand_in_reach={(near ? "yes" : "no")} pits_in_reach={pits}");
    }

    // The nearest living grown relative of the grandmother (her partner, daughter, son-in-law), not one of those in `but`.
    private Inhabitant? Nearest(Position at, HashSet<string> but) =>
        new[] { _cast.Grandfather, _cast.Mother, _cast.Father }
            .Where(id => !but.Contains(id))
            .Select(id => host.Inhabitants.TryGet(id, out var who) ? who : null)
            .OfType<Inhabitant>()
            .Where(who => !host.Inhabitants.IsAsleep(who))
            .OrderBy(who => Distance(who.Position, at))
            .ThenBy(who => who.Id, StringComparer.Ordinal)
            .FirstOrDefault();

    // GWTL #54626: of the places near `near` (rings from minM to maxM, 16 directions) a hand can dig and `from` can walk to,
    // the one whose groundwater (content: the ground's layers) lies deepest, so the hand's pit does not end in a waterhole;
    // the nearest of equal depth.
    private Position? Diggable(Map.WorldMapSystem map, DiggingSettings digging, Position near, Position from, double minM, double maxM)
    {
        var notByHand = digging.Layers.FirstOrDefault()?.NotByHandOn ?? [];
        (Position At, int Water)? best = null;
        for (var radius = minM; radius <= maxM; radius += radius < 2 ? 0.25 : 1)
        {
            for (var step = 0; step < (radius <= 0 ? 1 : 16); step++)
            {
                var angle = step * Math.PI / 8;
                var at = new Position(near.X + (radius * Math.Cos(angle)), near.Z + (radius * Math.Sin(angle)));
                if (map.GridAt(at) is { Grid.Underground: { } under } grid && grid.Grid.Cell(grid.X, grid.Z).Water == Map.WaterKind.None
                    && !notByHand.Contains(under.SoilAt(grid.X, grid.Z)) && host.Inhabitants.Routes?.Connected(from, at) != false
                    && under.Cell(grid.X, grid.Z).GroundwaterDepth is var water && (best is null || water > best.Value.Water))
                {
                    best = (at, water);
                }
            }
        }

        return best?.At;
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
}

/// <summary>The fixture's world (A3175) with its ports, what is still missing and its summary lines.</summary>
/// <param name="Host">The world.</param>
/// <param name="Decisions">The decision port it was made with.</param>
/// <param name="Jobs">The job port it was made with.</param>
/// <param name="Missing">Parts not reached (empty = every one).</param>
/// <param name="Lines">One line per part.</param>
/// <param name="Body">A3221: where the grandmother's body lies, or null while none does.</param>
internal sealed record FixtureResult(SimulationHost Host, IDecisionPort Decisions, IJobPort Jobs, IReadOnlyList<string> Missing, IReadOnlyList<string> Lines, string? Body = null);

/// <summary>What the fixture's world is run to.</summary>
internal enum FixtureUntil
{
    /// <summary>Every part is there (the Godot smoke's save).</summary>
    EveryPart,

    /// <summary>The fixture's child is born (A3218).</summary>
    Born,

    /// <summary>The grandmother's body lies there (A3221).</summary>
    Body,
}

/// <summary>
/// A3175: the mock decider (its shared pick rule, B34 R26) with the fixture's weights per phase - nobody sails off with the boat,
/// founding a settlement weighs much while it is offered, and while a body lies there burying and digging, then setting stones.
/// A3218 (GWTL #54453/#54454): while a body lies there a mourner does at the body what the burial needs - away from it, it goes
/// there (bury); beside it (within the death data's bury_reach_m) without a pit (its bury_needs) in reach, it digs; with one, it
/// buries. Digging elsewhere makes no pit beside the body (the fixture's grave was luck before).
/// The core still offers only what its rules allow and checks every choice; the weights only make the fixture's day come sooner.
/// </summary>
internal sealed class FixtureDecisionPort : IDecisionPort
{
    /// <summary>Phase: daily life.</summary>
    public const string Living = "living";

    /// <summary>Phase: a body lies there.</summary>
    public const string Burial = "burial";

    /// <summary>Phase: a grave with fewer than two stones.</summary>
    public const string Stones = "stones";

    // A3218: the burial phase beside the body without a pit in reach - dig there.
    private const string BesideBody = "beside_body";

    private readonly Dictionary<string, MockDecisionPort> _ports = new(StringComparer.Ordinal);

    public FixtureDecisionPort(MockWeights weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        _ports[Living] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("set_stone", 0)));
        _ports[Burial] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("bury", 2_000_000), ("dig", 0)));
        _ports[BesideBody] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("bury", 0), ("dig", 2_000_000)));
        _ports[Stones] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("set_stone", 2_000_000)));
    }

    /// <summary>The phase the next requests are answered in.</summary>
    public string Phase { get; set; } = Living;

    /// <summary>A3218: the body's type, the pit it needs and the reach between them (the death data); null = no burial rule.</summary>
    public (string Body, string Pit, double ReachM)? Burying { get; set; }

    /// <inheritdoc/>
    public void Send(string requestId, string requestJson) => _ports[PhaseFor(requestJson)].Send(requestId, requestJson);

    // A3218: in the burial phase, what the asker perceives decides - beside the body without a pit in reach it digs.
    private string PhaseFor(string requestJson)
    {
        if (Phase != Burial || Burying is not { } burying)
        {
            return Phase;
        }

        static double Nearest(JsonArray seen, string type) => seen
            .Where(o => o?["type"]?.GetValue<string>() == type)
            .Select(o => o!["distance_m"]?.GetValue<double>() ?? double.MaxValue)
            .DefaultIfEmpty(double.MaxValue)
            .Min();
        var objects = JsonNode.Parse(requestJson)?["perception"]?["objects"] as JsonArray ?? new JsonArray();
        return Nearest(objects, burying.Body) <= burying.ReachM && Nearest(objects, burying.Pit) > burying.ReachM ? BesideBody : Burial;
    }

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick) => [.. _ports.Values.SelectMany(p => p.Receive(tick))];

    private static MockWeights With(MockWeights weights, params (string Action, int Permille)[] changes)
    {
        var copy = new MockWeights { ContractVersion = weights.ContractVersion, DefaultPermille = weights.DefaultPermille };
        foreach (var weight in weights.Weights.Where(w => !changes.Any(c => c.Action == w.Action)))
        {
            copy.Weights.Add(weight);
        }

        foreach (var (action, permille) in changes)
        {
            copy.Weights.Add(new MockWeight { Action = action, Permille = permille });
        }

        return copy;
    }
}

/// <summary>
/// A3175: the mock job port of a headless run, with one fixed change - an approved invention is guarded to the base function
/// <see cref="FixtureCommand.BoatFunction"/> (the service sets it from the guard's verdict). A3206: in a world of the new laws
/// that function makes nothing true; the thing floats and carries only by its plan's measures. So the answer also takes the
/// lightest portable material the inventor perceives (its density from the object data) and a raft's size
/// (<see cref="RaftSizeM"/>); the mock's plan fills that size with that material. The core checks the answer as any other
/// (perceived materials, size limit, plan check) and measures the plan itself.
/// </summary>
internal sealed class FixtureJobPort(MockJobPort inner) : IJobPort
{
    /// <summary>A raft's size in metres (x, y, z): wood of this size carries an inhabitant (A3206).</summary>
    public static readonly (double X, double Y, double Z) RaftSizeM = (2.0, 0.4, 1.2);

    private readonly Dictionary<string, List<string>> _perceived = new(StringComparer.Ordinal);

    /// <summary>A material's density (permille), set once the content is loaded; null = unknown.</summary>
    public Func<string, int?> Density { get; set; } = _ => null;

    /// <summary>Whether a material may become the raft: something one carries (no tree, no one who died); set with the content.</summary>
    public Func<string, bool> Usable { get; set; } = _ => false;

    /// <inheritdoc/>
    public void Submit(string requestId, string jobJson)
    {
        if (JsonNode.Parse(jobJson)?["payload"]?["invention"]?["materials"] is JsonArray materials)
        {
            _perceived[requestId] = [.. materials.Select(m => m?["type"]?.GetValue<string>()).OfType<string>()];
        }

        inner.Submit(requestId, jobJson);
    }

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick) => [.. inner.Receive(tick).Select(Boat)];

    /// <inheritdoc/>
    public void SetPhase(string phase, long tick, bool force = false) => inner.SetPhase(phase, tick, force);

    private PortMessage Boat(PortMessage message)
    {
        if (message.IsError || JsonNode.Parse(message.Json) is not JsonObject status || status["result"]?["invention"]?["invention"] is not JsonObject invention)
        {
            return message;
        }

        invention["base_function"] = FixtureCommand.BoatFunction;
        if (_perceived.Remove(message.RequestId, out var perceived)
            && perceived.Where(m => Usable(m) && Density(m) is not null).OrderBy(m => Density(m)).ThenBy(m => m, StringComparer.Ordinal).FirstOrDefault() is { } light)
        {
            invention["materials"] = new JsonArray(light);
            foreach (var step in invention["steps"]?.AsArray().OfType<JsonObject>() ?? [])
            {
                step["materials"] = new JsonArray(light);
            }

            invention["size_m"] = new JsonObject { ["x"] = RaftSizeM.X, ["y"] = RaftSizeM.Y, ["z"] = RaftSizeM.Z };
        }

        return message with { Json = status.ToJsonString() };
    }
}
