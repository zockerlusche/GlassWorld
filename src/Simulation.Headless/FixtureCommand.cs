using System.Globalization;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless;

/// <summary>
/// A3175 (A1394 part 8, A13; GWTL #53223/#53271): <c>fixture --out FILE [--seed N] [--content DIR] [--max-days N]</c> writes a save
/// game for the Godot smoke with three generations, a grave with two stones, a baby in its cradle, a boat that is an invention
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
                default:
                    throw new ArgumentException($"unknown fixture argument '{args[i]}'");
            }
        }

        if (path is null)
        {
            throw new ArgumentException("fixture needs --out FILE");
        }

        var result = Make(content, seed, maxDays, output);
        if (result.Missing.Count > 0)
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

        output.WriteLine($"FIXTURE_SAVE {path} hash={hash} tick={result.Host.World.Tick.ToString(CultureInfo.InvariantCulture)}");
        return ExitCodes.Ok;
    }

    /// <summary>The fixture's world and what it shows (<see cref="FixtureResult.Missing"/> empty = every part reached).</summary>
    public static FixtureResult Make(string content, ulong seed, int maxDays, TextWriter? progress = null)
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
        var hour = host.World.Calendar.Settings.TicksPerHour;
        while (host.World.Tick < limit && (host.World.Tick % hour != 0 || !parts.All))
        {
            decisions.Phase = parts.Phase();
            host.World.Step();
            parts.Update();
            if (progress is not null && host.World.Tick % ticksPerDay == 0)
            {
                progress.WriteLine($"FIXTURE_DAY {(host.World.Tick / ticksPerDay).ToString(CultureInfo.InvariantCulture)} {parts.Summary()}");
            }
        }

        return new FixtureResult(host, decisions, jobs, parts.Missing(), parts.Lines());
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
    private sealed record Cast(string Grandmother, string Grandfather, string Mother, string Father)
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

            if (_baby is null || !host.Snapshot().Inhabitants.Any(i => i.Id == _baby && i.Cradle is not null))
            {
                missing.Add("baby_in_cradle");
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
            $"generations={Generations()} baby={_baby ?? "-"} cradle={CradleState()} grave_stones={Grave()?.Stones.ToString(CultureInfo.InvariantCulture) ?? "-"} boat={_boat ?? "-"} settlements={(host.Settlements?.Settlements.Count ?? 0).ToString(CultureInfo.InvariantCulture)} alive={host.Inhabitants.All.Count().ToString(CultureInfo.InvariantCulture)}";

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

        // Why the baby is not in its cradle yet: its stage, its cradle and how far it is from it.
        private string CradleState()
        {
            if (_baby is null || !host.Inhabitants.TryGet(_baby, out var baby))
            {
                return "-";
            }

            var cradle = host.Family!.Births.FirstOrDefault(b => b.Child == _baby)?.Cradle;
            var far = "-";
            if (cradle is not null && host.Objects.TryGet(cradle, out var bed))
            {
                var (dx, dz) = (bed.Position.X - baby.Position.X, bed.Position.Z - baby.Position.Z);
                far = Math.Sqrt((dx * dx) + (dz * dz)).ToString("0.0", CultureInfo.InvariantCulture);
            }
            else if (cradle is not null)
            {
                far = "gone(held=" + (host.Inhabitants.All.FirstOrDefault(i => i.Held == cradle)?.Id ?? "-") + ")";
            }

            return $"{baby.LifeStage ?? "-"}/{cradle ?? "-"}/{far}m";
        }

        private Inhabitants.SavedRemains? Grave() =>
            host.LifeEnd!.Remains.FirstOrDefault(r => r.Who == cast.Grandmother && host.Objects.TryGet(r.Thing, out var t) && t.TypeId == _grave);
    }
}

/// <summary>The fixture's world (A3175) with its ports, what is still missing and its summary lines.</summary>
/// <param name="Host">The world.</param>
/// <param name="Decisions">The decision port it was made with.</param>
/// <param name="Jobs">The job port it was made with.</param>
/// <param name="Missing">Parts not reached (empty = every one).</param>
/// <param name="Lines">One line per part.</param>
internal sealed record FixtureResult(SimulationHost Host, IDecisionPort Decisions, IJobPort Jobs, IReadOnlyList<string> Missing, IReadOnlyList<string> Lines);

/// <summary>
/// A3175: the mock decider (its shared pick rule, B34 R26) with the fixture's weights per phase - nobody sails off with the boat,
/// founding a settlement weighs much while it is offered, and while a body lies there burying and digging, then setting stones.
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

    private readonly Dictionary<string, MockDecisionPort> _ports = new(StringComparer.Ordinal);

    public FixtureDecisionPort(MockWeights weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        _ports[Living] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("set_stone", 0)));
        _ports[Burial] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("bury", 2_000_000), ("dig", 1_000_000)));
        _ports[Stones] = new MockDecisionPort(With(weights, ("found_settlement", 400_000), ("sail", 0), ("end_partnership", 0), ("join_settlement", 0), ("set_stone", 2_000_000)));
    }

    /// <summary>The phase the next requests are answered in.</summary>
    public string Phase { get; set; } = Living;

    /// <inheritdoc/>
    public void Send(string requestId, string requestJson) => _ports[Phase].Send(requestId, requestJson);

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
