using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// B2687 K2 (A1451 part 2 = D471 P3, plan D932): what comes of two things put together that no combination
/// rule fits - the data's processing rules, else the world's judged rule for exactly this try, else one
/// job to the judge (v2: process null + candidates) whose answer becomes world truth for good.
/// </summary>
public sealed class ProcessTests
{
    private const string Combine = "combine";
    private const string Actor = "inh-000001";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    // A3208 PR B: of hard, waterproof, edible, cooked and burnable one notices while making only these (sorted).
    private static readonly string[] NoticedOfFive = ["cooked", "hard"];

    [Fact]
    public void TheSignatureMatchesTheContractsTestVectors()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "testvectors", "process-signature.json")));
        var vectors = file.RootElement.GetProperty("vectors").EnumerateArray().ToList();
        Assert.NotEmpty(vectors);
        foreach (var vector in vectors)
        {
            var signature = vector.GetProperty("signature");
            var process = signature.GetProperty("process").GetString()!;
            var inputs = signature.GetProperty("inputs").EnumerateArray().Select(i => i.EnumerateArray().Select(p => p.GetString()!).ToList()).ToList();
            var tool = signature.GetProperty("tool").ValueKind == JsonValueKind.Null ? null : signature.GetProperty("tool").EnumerateArray().Select(p => p.GetString()!).ToList();
            var heat = signature.GetProperty("heat_level").ValueKind == JsonValueKind.Null ? null : signature.GetProperty("heat_level").GetString();
            Assert.Equal(vector.GetProperty("canonical").GetString(), ProcessSignatures.Canonical(process, inputs, tool, heat));
            Assert.Equal(vector.GetProperty("rule_id").GetString(), ProcessSignatures.RuleId(process, inputs, tool, heat));
        }
    }

    [Fact]
    public void AStoneStruckWithAStoneGetsAnEdgeAndStaysTheSameThing()
    {
        var (host, events, _) = World(port: null);
        var stone = host.Objects.Spawn("pyrite", new Position(1, 0));
        var hammer = host.Objects.Spawn("pyrite", new Position(1.5, 0));

        RunCombine(host, stone, hammer);
        Assert.True(host.Objects.TryGet(stone.Id, out var changed));
        Assert.NotEqual("pyrite", changed.TypeId);
        Assert.Equal("pyrite", host.Processes!.RootOf(changed.TypeId));
        Assert.Contains("sharp", (IReadOnlySet<string>)host.Types.TrueProperties(changed.TypeId));
        // + sharp, + crafted (B2700: what was processed is made).
        Assert.Equal(host.Types.TrueProperties("pyrite").Count + 2, host.Types.TrueProperties(changed.TypeId).Count);
        Assert.Contains("crafted", (IReadOnlySet<string>)host.Types.TrueProperties(changed.TypeId));
        Assert.Equal("strike_hard_stone", Assert.Single(events, e => e.Kind == InhabitantsSystem.Combined).Detail);
        Assert.True(host.Inhabitants.Get(Actor).Beliefs.TryGet(changed.TypeId, "sharp", out var sharp) && sharp.Value);

        // The same change of the same type is one variant: a second stone becomes the same type.
        var other = host.Objects.Spawn("pyrite", new Position(1, 0.5));
        RunCombine(host, other, hammer);
        Assert.True(host.Objects.TryGet(other.Id, out var second));
        Assert.Equal(changed.TypeId, second.TypeId);
    }

    [Fact]
    public void WhoWorksAThingLearnsWhatItSeesAndFeelsOfItNotWhatItIsGoodFor()
    {
        // A3208 PR B (D4694 Nr. 9, B2649): of a struck stone one notices the edge, that it is hard and made - not that it sparks.
        var (host, _, _) = World(port: null);
        var stone = host.Objects.Spawn("pyrite", new Position(1, 0));
        var hammer = host.Objects.Spawn("pyrite", new Position(1.5, 0));
        RunCombine(host, stone, hammer);
        Assert.True(host.Objects.TryGet(stone.Id, out var changed));
        var beliefs = host.Inhabitants.Get(Actor).Beliefs;
        foreach (var property in new[] { "sharp", "hard", "crafted" })
        {
            Assert.True(beliefs.TryGet(changed.TypeId, property, out var belief) && belief.Value, property);
        }

        Assert.Contains("sparks", (IReadOnlySet<string>)host.Types.TrueProperties(changed.TypeId));
        Assert.False(beliefs.TryGet(changed.TypeId, "sparks", out _), "sparks is learned by trying, not by striking the edge");

        // One rule for every place that makes a thing (data: looking's visible and making's felt properties).
        Assert.Equal(NoticedOfFive, host.Inhabitants.NoticedWhileMaking(["hard", "waterproof", "edible", "cooked", "burnable"]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryRuleOfTheDataRunOnceTeachesTheMakerOnlyWhatItNotices()
    {
        // A3208 PR B (GWTL #55594 point 1): every process rule and combination rule of the data is run once in a world, with
        // the making data (after) and without them (before = every true property, as on main). What the maker then believes
        // of the result is compared; with GLASSWORLD_MAKING_REPORT=out.md the table is written.
        var knowledge = Content.Value.Knowledge!;
        var noticed = knowledge.Making!.FeltProperties.Concat(knowledge.Looking!.VisibleProperties).ToHashSet(StringComparer.Ordinal);
        var processRules = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "processes", "rules.json")))!["rules"]!.AsArray();
        var combinations = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "rules", "combinations.json")))!["rules"]!.AsArray();
        var rules = processRules.Select(r => (Rule: r!, Combination: false)).Concat(combinations.Select(r => (Rule: r!, Combination: true))).ToList();
        var table = new List<string>
        {
            "| rule | ran as | true properties of the result | believed before | believed after | no longer given |",
            "|---|---|---|---|---|---|",
        };
        var ran = 0;
        var withoutMaking = CopyWithoutMaking();
        try
        {
            foreach (var (rule, combination) in rules)
            {
                var id = rule["id"]!.GetValue<string>();
                var after = RunRuleOnce(ContentDirectory, rule, combination);
                var before = RunRuleOnce(withoutMaking, rule, combination);
                if (after is null || before is null)
                {
                    table.Add($"| {id} | not by combining (one thing, no heat: a step of a plan only) | | | | |");
                    continue;
                }

                if (after.Value.Made is null)
                {
                    table.Add($"| {id} | nothing came of it | | | | |");
                    continue;
                }

                ran++;
                var (detail, truth, believed) = after.Value;
                Assert.Equal(before.Value.Truth, truth);
                Assert.Equal(truth, before.Value.Believed); // before: every true property, as on main
                Assert.All(believed, p => Assert.Contains(p, noticed));
                Assert.Equal(truth.Where(noticed.Contains), believed);
                var dropped = truth.Except(believed, StringComparer.Ordinal).ToList();
                table.Add($"| {id} | {detail} | {string.Join(", ", truth)} | {string.Join(", ", before.Value.Believed)} | {string.Join(", ", believed)} | {string.Join(", ", dropped)} |");
            }
        }
        finally
        {
            Directory.Delete(withoutMaking, recursive: true);
        }

        Assert.True(ran >= 10, $"only {ran} rules ran");
        if (Environment.GetEnvironmentVariable("GLASSWORLD_MAKING_REPORT") is { Length: > 0 } path)
        {
            File.WriteAllText(path, string.Join("\n", table) + "\n");
        }
    }

    [Theory]
    [InlineData("bind_fibres_into_bundle")]
    [InlineData("soak_fibres_in_water")]
    public void BindingAndSoakingHaveRulesOfTheData(string id)
    {
        // A3253 (GWTL #55287 (7), #55660, D4746): bind and soak had no rule - a plan step with them could only be counted as
        // 'no rule'. Each now has one, and things with what it asks become what it makes, by the same combining as all.
        // Cutting stays with the process judge: cutting dry grass does not make it braidable.
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "processes", "rules.json")))!["rules"]!.AsArray();
        var rule = rules.Single(r => r!["id"]!.GetValue<string>() == id)!;
        var ran = RunRuleOnce(ContentDirectory, rule, combination: false);
        Assert.NotNull(ran);
        Assert.Equal(id, ran.Value.Made);
        var added = rule["result"]!["add_properties"]!.AsArray().Select(a => a!.GetValue<string>());
        Assert.All(added, a => Assert.Contains(a, ran.Value.Truth));
    }

    private static readonly string[] WoodFireProcesses = ["fire", "char"];

    [Fact]
    public void ABundleOfBoundGrassOverTheFireBecomesNeitherHardNorCharcoal()
    {
        // GWTL #55660: a bound grass bundle is burnable, portable and building material like wood - but the fire rules for
        // wood (fire_harden_wood, char_wood) mean wood, not fibres. It burns to ash like grass.
        var objects = Content.Value.Objects;
        var rules = Content.Value.Processes!;
        var bundle = objects.TrueProperties("dry_grass").Append("building_material").ToFrozenSet(StringComparer.Ordinal);
        foreach (var process in WoodFireProcesses)
        {
            var made = rules.StepResult(process, [bundle], ProcessRuleSet.AnyTech)?.Made;
            Assert.False(made?.Contains("hard") == true, process);
            Assert.False(made?.Contains("smoulders") == true, process);
        }

        IReadOnlySet<string> ash = rules.StepResult("fire", [bundle], ProcessRuleSet.AnyTech)!.Value.Made;
        IReadOnlySet<string> fired = rules.StepResult("fire", [objects.TrueProperties("dry_wood")], ProcessRuleSet.AnyTech)!.Value.Made;
        IReadOnlySet<string> charred = rules.StepResult("char", [objects.TrueProperties("dry_wood")], ProcessRuleSet.AnyTech)!.Value.Made;
        Assert.Contains("alkaline", ash);
        Assert.Contains("hard", fired);
        Assert.Contains("smoulders", charred);
    }

    [Fact]
    public void AHungryCookWhoKnowsOnlyThatItsFoodIsCookedTriesItAndLearnsItIsEdible()
    {
        // A3208 PR B (GWTL #55594 point 2, B2668): someone cooks something edible and then knows 'cooked', not 'edible'. It is
        // hungry and there is no other food. It must come to trying it in fair time and learn - red here is a finding for the
        // TL (one would starve beside one's own food), not a test to bend.
        var (host, events, _) = World(port: null);
        host.Types.Register("test_raw_food", ["edible", "portable"]);
        host.Types.Register("test_pot", ["container", "hard", "waterproof", "portable"]);
        var food = host.Objects.Spawn("test_raw_food", new Position(1, 0));
        var pot = host.Objects.Spawn("test_pot", new Position(1.5, 0));
        host.Objects.Spawn("fire", new Position(1, 0.6));
        RunCombine(host, food, pot);
        var cooked = Assert.Single(events, e => e.Kind == InhabitantsSystem.Combined);
        Assert.Equal("cook_food", cooked.Detail);
        var type = cooked.TargetType!;
        var cook = host.Inhabitants.Get(Actor);
        Assert.True(cook.Beliefs.TryGet(type, "cooked", out var isCooked) && isCooked.Value);
        Assert.False(cook.Beliefs.TryGet(type, "edible", out _), "being cooked does not tell that it is edible");

        cook.Needs["hunger"] = 0.15;
        var day = host.World.Calendar.Settings.TicksPerHour * 24;
        for (var i = 0; i < day && !events.Any(e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == "eat" && e.TargetType == type); i++)
        {
            host.World.Step();
        }

        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == "eat" && e.TargetType == type);
        Assert.True(cook.Beliefs.TryGet(type, "edible", out var edible) && edible.Value, "having eaten it, it knows it is edible");
    }

    /// <summary>
    /// A3208 PR B: runs one rule of the data once in a new world - things of test types with exactly the properties the rule
    /// asks (plus portable), a fire for heat (an oven and drawn air when the rule needs more). Null when combining cannot
    /// run it (one thing without heat); Made null when nothing came of it.
    /// </summary>
    private static (string? Made, List<string> Truth, List<string> Believed)? RunRuleOnce(string content, JsonNode rule, bool combination)
    {
        var inputs = rule["inputs"]!.AsArray().Select(i => i![combination ? "properties" : "properties_all"]!.AsArray().Select(p => p!.GetValue<string>()).ToList()).ToList();
        if (!combination && rule["tool"] is JsonObject tool)
        {
            inputs.Add([.. tool["properties_all"]!.AsArray().Select(p => p!.GetValue<string>())]);
        }

        var heat = combination ? null : rule["heat_min"]?.GetValue<string>();
        if (inputs.Count == 1 && heat is null)
        {
            return null;
        }

        var host = SimulationHost.CreateEmpty(content, 13, new SilentPort(), "de", null);
        var model = Content.Value.InhabitantModel;
        host.Inhabitants.Add(new Inhabitant(Actor, "female", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        var things = new List<WorldObject>();
        for (var i = 0; i < inputs.Count; i++)
        {
            host.Types.Register($"test_input_{i}", inputs[i].Append("portable").Distinct(StringComparer.Ordinal));
            things.Add(host.Objects.Spawn($"test_input_{i}", new Position(1 + (0.4 * i), 0)));
        }

        if (heat is not null)
        {
            var fire = host.Objects.Spawn("fire", new Position(1, 0.6));
            var table = Content.Value.Processes!;
            if (table.HeatIndex(heat) >= table.HeatIndex("strong_heat"))
            {
                host.Types.Register("test_oven", ["encloses_fire", "building_material"]);
                host.Objects.Spawn("test_oven", new Position(1.4, 0.6));
            }

            if (table.HeatIndex(heat) >= table.HeatIndex("melting_heat"))
            {
                host.Types.Register("test_bellows", ["draws_air", "portable"]);
                host.Objects.Spawn("test_bellows", new Position(0.6, 0.6));
            }

            if (inputs.Count == 1)
            {
                things.Add(fire); // food held to the fire: the fire is the heat, the other thing the input
            }
        }

        var maker = host.Inhabitants.Get(Actor);
        maker.Activity = new Activity(Combine, things[0].Id, things[0].Position, null, Partners: [.. things.Skip(1).Select(t => t.Id)]);
        for (var i = 0; i < 2000 && maker.Activity is { Action: Combine }; i++)
        {
            host.World.Run(1);
        }

        if (events.LastOrDefault(e => e.Kind == InhabitantsSystem.Combined) is not { TargetType: { } made } done)
        {
            return (null, [], []);
        }

        var truth = host.Types.TrueProperties(made).Order(StringComparer.Ordinal).ToList();
        var believed = maker.Beliefs.About(made).Where(b => b.Belief.Value).Select(b => b.PropertyId).Order(StringComparer.Ordinal).ToList();
        return (done.Detail ?? "?", truth, believed);
    }

    /// <summary>
    /// A3208 PR B: a copy of the data without the making list - making then teaches every true property, as on main. The
    /// caller removes it (GWTL #55619).
    /// </summary>
    private static string CopyWithoutMaking()
    {
        var copy = Path.Combine(Path.GetTempPath(), "glassworld-no-making-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var settings = Path.Combine(copy, "knowledge", "settings.json");
        var json = JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        Assert.True(json.Remove("making"));
        File.WriteAllText(settings, json.ToJsonString());
        return copy;
    }

    [Fact]
    public void AStepComesToMindOnlyByWhatTheInventorBelievesOfItsStartingMaterials()
    {
        // A3208 PR B (D4746, GWTL #55287/#55288): braiding needs fibres one believes braidable - belief, not the truth.
        var rules = Content.Value.Processes!;
        static BelievedMaterial Believed(string[] yes, string[] no) => new(yes.ToFrozenSet(StringComparer.Ordinal), no.ToFrozenSet(StringComparer.Ordinal));
        IReadOnlyList<BeliefFit> Plan(BelievedMaterial grass, params (string Process, string[] Materials)[] steps) =>
            rules.BelievedPossible([.. steps.Select(s => (s.Process, (IReadOnlyList<string>)s.Materials))], m => m == "dry_grass" ? grass : BelievedMaterial.Nothing, ProcessRuleSet.AnyTech);

        Assert.Equal(new[] { BeliefFit.Possible }, Plan(Believed(["fibrous", "braidable"], []), ("braid", ["dry_grass"])));
        Assert.Equal(new[] { BeliefFit.NotKnown }, Plan(BelievedMaterial.Nothing, ("braid", ["dry_grass"])));
        Assert.Equal(new[] { BeliefFit.BelievedNot }, Plan(Believed(["fibrous"], ["braidable"]), ("braid", ["dry_grass"])));

        // What an earlier step of the same plan makes is not missing: dried fibres burn (dry_fibres), so they can be burnt to ash.
        var fibres = Believed(["fibrous"], []);
        Assert.Equal(new[] { BeliefFit.Possible, BeliefFit.Possible }, Plan(fibres, ("dry", ["dry_grass"]), ("fire", ["dry_grass"])));
        Assert.Equal(new[] { BeliefFit.NotKnown }, Plan(fibres, ("fire", ["dry_grass"])));

        // A process without a rule in the data has nothing to check against: it counts as possible and is named.
        var processes = Content.Value.Vocabularies[VocabularyKind.Process].Entries.Select(e => e.Id).ToList();
        var ruleless = processes.First(p => !rules.RuleIds.Any(id => rules.ProcessOf(id) == p));
        Assert.Equal(new[] { BeliefFit.NoRule }, Plan(fibres, (ruleless, ["dry_grass"])));
    }

    [Fact]
    public void TwoFibresBraidedTogetherBecomeACord()
    {
        // A1378 R10 (TL #23438): fibres to cord as a pair rule of the data - the one braided lasts, the other is used up.
        var (host, events, _) = World(port: null);
        var reed = host.Objects.Spawn("reed", new Position(1, 0));
        var other = host.Objects.Spawn("reed", new Position(1.5, 0));

        RunCombine(host, reed, other);
        Assert.True(host.Objects.TryGet(reed.Id, out var cord));
        Assert.Equal("reed", host.Processes!.RootOf(cord.TypeId));
        Assert.Contains("long_lasting", (IReadOnlySet<string>)host.Types.TrueProperties(cord.TypeId));
        Assert.False(host.Objects.TryGet(other.Id, out _));
        Assert.Equal("braid_two_fibres", Assert.Single(events, e => e.Kind == InhabitantsSystem.Combined).Detail);

        // GW1 #25742: the variant id is hashed with the rule's first id (data 'was'), so the rename of D1096 #2/#3 keeps
        // the type a save from before knows: reed + braid_two_fibres_to_cord.
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("reed|braid_two_fibres_to_cord"));
        Assert.Equal("reed_v" + Convert.ToHexStringLower(hash.AsSpan(0, 6)), cord.TypeId);
    }

    [Fact]
    public void AnEnclosingHollowMakesAFireAnOvenAndDrawnAirAFurnaceWhereOreSmelts()
    {
        // A1579 (B4b K6, D1228): no rule names a thing - a fire gives flame; a thing that encloses fire within reach raises
        // it to strong heat, one that draws air too to melting heat; there ore with charcoal smelts to something metallic.
        var (host, _, _) = World(port: null, silent: true);
        var table = Content.Value.Processes!;
        var fire = host.Objects.Spawn("fire", new Position(1, 0));
        host.World.Run(1);
        Assert.Equal(table.HeatIndex("flame"), host.Fire.HeatLevelOf(fire, table.HeatLevels));

        host.Types.Register("test_oven", ["encloses_fire", "building_material"]);
        host.Objects.Spawn("test_oven", new Position(1.5, 0));
        Assert.Equal(table.HeatIndex("strong_heat"), host.Fire.HeatLevelOf(fire, table.HeatLevels));

        // Air drawn through it: melting heat. Out of reach it adds nothing.
        host.Types.Register("test_bellows", ["draws_air", "portable"]);
        var far = host.Objects.Spawn("test_bellows", new Position(9, 0));
        Assert.Equal(table.HeatIndex("strong_heat"), host.Fire.HeatLevelOf(fire, table.HeatLevels));
        host.Objects.Remove(far.Id);
        host.Objects.Spawn("test_bellows", new Position(0.5, 0));
        var melting = host.Fire.HeatLevelOf(fire, table.HeatLevels);
        Assert.Equal(table.HeatIndex("melting_heat"), melting);

        // Ore and charcoal at melting heat: smelt_ore - the ore becomes metallic and malleable, the charcoal is used up.
        host.Types.Register("test_charcoal", ["smoulders", "portable"]);
        var truth = new List<System.Collections.Frozen.FrozenSet<string>> { host.Types.TrueProperties("ore_chunk"), host.Types.TrueProperties("test_charcoal") };
        // A world that has reached smelting (the tech gate is the world's, not this rule's - R12).
        const int Reached = 99;
        var match = table.Match(truth, Reached, melting);
        Assert.Equal("smelt_ore", match?.Rule.Id);
        Assert.Contains("metallic", match!.Rule.Result.AddProperties);
        Assert.Contains("ore_bearing", match.Rule.Result.RemoveProperties);

        // Without the drawn air there is no melting heat, so the ore does not smelt.
        Assert.Null(table.Match(truth, Reached, table.HeatIndex("strong_heat")));
    }

    [Fact]
    public void ClayAtAnOvensFireIsFiredInANewWorldWhateverItsTechLevelButNotInAWorldFromBefore()
    {
        // A3206 (D4694 Nr. 5): laws of nature depend on heat, stuff and tool, not on the world's tech level. Firing clay is a
        // rule of the building level; a new world at its start level fires it all the same, a world from before does not.
        foreach (var laws in new[] { SimulationHost.CurrentLawsVersion, 0 })
        {
            var (host, _, _) = World(port: null, silent: true);
            host.UseLaws(laws);
            var table = Content.Value.Processes!;
            var clay = host.Objects.Spawn("clay", new Position(1, 0));
            var fire = host.Objects.Spawn("fire", new Position(1.5, 0));
            host.Types.Register("test_oven", ["encloses_fire", "building_material"]);
            host.Objects.Spawn("test_oven", new Position(2, 0));
            host.World.Run(1);
            Assert.Equal(table.HeatIndex("strong_heat"), host.Fire.HeatLevelOf(fire, table.HeatLevels));
            Assert.True(host.Milestones.TechLevelIndex < Content.Value.Inventions.TechLevels.ToList().IndexOf("building"), "the world is below the rule's level");

            RunCombine(host, clay, fire);
            Assert.True(host.Objects.TryGet(clay.Id, out var after));
            Assert.Equal(laws >= 1, host.Types.HasProperty(after.TypeId, "waterproof"));
        }
    }

    [Fact]
    public void AWorldKeepsItsLawsVersionAcrossSavingAndLoadingAndASaveFromBeforeKeepsTheTechLevels()
    {
        // A3206: a new world saves its laws version; a save without one is a world from before and stays as it was made.
        var (host, _, _) = World(port: null, silent: true);
        var state = StateCodec.Capture(host);
        Assert.Equal(SimulationHost.CurrentLawsVersion, state.LawsVersion);
        var path = Path.Combine(Path.GetTempPath(), "gw-laws-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, state);
            var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log)), SaveGameStore.Load(path));
            Assert.Equal(SimulationHost.CurrentLawsVersion, loaded.LawsVersion);
            Assert.False(loaded.Processes!.TechGated);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

            var old = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log)), state with { LawsVersion = null });
            Assert.Equal(0, old.LawsVersion);
            Assert.True(old.Processes!.TechGated);
            Assert.True(old.Inventions.TechGated);
            Assert.Null(StateCodec.Capture(old).LawsVersion);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ANutHeldToTheFireIsRoastedAndCountsAsMade()
    {
        // B2700: the fire gives its heat level (open_fire); roast_food needs embers, so it applies to the nut.
        // A decider that never answers: the fire must burn a tick first, and no answer may replace the try.
        var (host, events, _) = World(port: null, silent: true);
        var nut = host.Objects.Spawn("hazelnut", new Position(1, 0));
        var fire = host.Objects.Spawn("fire", new Position(1.5, 0));
        host.World.Run(1);

        // The fire burns and gives its heat level; at that level roast_food fits the nut with the fire as the heat.
        var table = Content.Value.Processes!;
        var level = host.Fire.HeatLevelOf(fire, table.HeatLevels);
        Assert.Equal(table.HeatIndex("flame"), level);
        var truth0 = new[] { nut, fire }.Select(t => host.Types.TrueProperties(t.TypeId)).ToList();
        Assert.Equal("roast_food", table.Match(truth0, null, level, 1)?.Rule.Id);

        RunCombine(host, nut, fire);
        Assert.True(host.Objects.TryGet(nut.Id, out var roasted));
        var truth = (IReadOnlySet<string>)host.Types.TrueProperties(roasted.TypeId);
        Assert.Contains("cooked", truth);
        Assert.Contains("crafted", truth);
        Assert.Equal("roast_food", Assert.Single(events, e => e.Kind == InhabitantsSystem.Combined).Detail);
        Assert.True(host.Objects.TryGet(fire.Id, out _));
    }

    [Fact]
    public void AStoneHeatedByTheFireCoolsAfterTheDatasHoursAndKeepsItsClockAcrossSavingAndLoading()
    {
        // A2403 (finding of #614): what a process made hot loses it again - a stone after cooling.by_property's hours.
        var (host, _, _) = World(port: null, silent: true);
        var types = host.Content.Objects;
        var stoneType = types.TypeIds.First(t => types.HasProperty(t, "stone") && types.HasProperty(t, "hard") && types.HasProperty(t, "portable") && !types.HasProperty(t, "hot"));
        var stone = host.Objects.Spawn(stoneType, new Position(1, 0));
        var fire = host.Objects.Spawn("fire", new Position(1.5, 0));
        host.World.Run(1);
        RunCombine(host, stone, fire);
        Assert.True(host.Objects.TryGet(stone.Id, out var heated));
        Assert.True(host.Types.HasProperty(heated.TypeId, "hot"), "the fire made the stone hot");

        var cooling = Content.Value.Processes!.Cooling!;
        var hours = cooling.ByProperty!.First(p => p.Property == "stone").Hours;
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        host.World.Run((long)(hours * ticksPerHour / 2));
        Assert.True(host.Objects.TryGet(stone.Id, out var half));
        Assert.True(host.Types.HasProperty(half.TypeId, "hot"), "still hot halfway");

        var path = Path.Combine(Path.GetTempPath(), "gw-cooling-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log)), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            foreach (var world in new[] { host, loaded })
            {
                world.World.Run((long)(hours * ticksPerHour / 2) + 2);
                Assert.True(world.Objects.TryGet(stone.Id, out var cooled));
                Assert.False(world.Types.HasProperty(cooled.TypeId, "hot"), "cooled after the data's hours");
                Assert.True(world.Types.HasProperty(cooled.TypeId, "stone"));
            }

            // (The loaded world answers decisions with the factory's mock, so only the cooling is compared after the load.)
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WithoutAFireNothingIsRoasted()
    {
        var (host, _, _) = World(port: null);
        var nut = host.Objects.Spawn("hazelnut", new Position(1, 0));
        var flint = host.Objects.Spawn("flint", new Position(1.5, 0));

        RunCombine(host, nut, flint);
        Assert.True(host.Objects.TryGet(nut.Id, out var after));
        Assert.DoesNotContain("cooked", (IReadOnlySet<string>)host.Types.TrueProperties(after.TypeId));
    }

    [Fact]
    public void AnUnknownTryIsJudgedOnceAndTheAnswerBecomesWorldTruth()
    {
        var port = new ScriptedJobPort();
        var (host, events, _) = World(port);
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));

        RunCombine(host, grass, flint);
        var job = Assert.Single(port.Submitted);
        Assert.Equal(JobKind.Process, job.Kind);
        var payload = job.Payload.Process!;
        Assert.Null(payload.Process);
        Assert.Equal(ProcessSignatures.CombineTrial, payload.Signature.Process);
        Assert.Contains("split", payload.Candidates!);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.Combined);

        // While it is judged, the same try asks nobody again.
        RunCombine(host, grass, flint);
        Assert.Single(port.Submitted);

        var id = Assert.Single(host.Processes!.Pending).Id;
        port.Answer(job, Feasible(job, id, "split", Props(host, grass), Props(host, flint), add: "building_material"));
        host.World.Run(2);
        var judged = Assert.Single(host.Processes.Rules);
        Assert.True(judged.Feasible);
        Assert.Empty(host.Processes.Pending);

        // From now on the world knows: the grass becomes building material, without asking.
        RunCombine(host, grass, flint);
        Assert.Single(port.Submitted);
        Assert.True(host.Objects.TryGet(grass.Id, out var changed));
        Assert.Contains("building_material", (IReadOnlySet<string>)host.Types.TrueProperties(changed.TypeId));
        Assert.Equal(id, Assert.Single(events, e => e.Kind == InhabitantsSystem.Combined).Detail);
    }

    [Fact]
    public void ForTwoStonesStrikingAndSplittingComeBeforeBinding()
    {
        // GW2 D999: a rule whose condition a thing fully meets ranks before one that only shares single properties.
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port, silent: true);
        var stone = host.Objects.Spawn("fieldstone", new Position(1, 0));
        var other = host.Objects.Spawn("fieldstone", new Position(1.5, 0));

        RunCombine(host, stone, other);
        var candidates = Assert.Single(port.Submitted).Payload.Process!.Candidates!.ToList();
        Assert.Equal("strike", candidates[0]);
        Assert.True(candidates.IndexOf("split") < candidates.IndexOf("bind") || !candidates.Contains("bind"), string.Join(",", candidates));
    }

    [Fact]
    public void ForSandstoneAndFlintStrikingComesBeforeBinding()
    {
        // GW2 D1016: the flint meets one of bind's three conditions, but one of strike's two - the share decides.
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port, silent: true);
        var sandstone = host.Objects.Spawn("sandstone", new Position(1, 0));
        var flint = host.Objects.Spawn("flint", new Position(1.5, 0));

        RunCombine(host, sandstone, flint);
        var candidates = Assert.Single(port.Submitted).Payload.Process!.Candidates!.ToList();
        Assert.True(candidates.IndexOf("strike") < candidates.IndexOf("bind"), string.Join(",", candidates));
    }

    [Fact]
    public void TheJudgeMayChooseFromEveryProcessThePhysicsAllowsNotOnlyFromRulesOfTheData()
    {
        // TL #23700 / GW2 D991: clay with spring water - no data rule fits at this level, but mixing may.
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port, silent: true);
        var clay = host.Objects.Spawn("clay", new Position(1, 0));
        var water = host.Objects.Spawn("spring_water", new Position(1.5, 0));

        RunCombine(host, clay, water);
        var candidates = Assert.Single(port.Submitted).Payload.Process!.Candidates!;
        Assert.Contains("mix", candidates);
        Assert.Contains("soak", candidates);
        Assert.DoesNotContain("heat", candidates);
        Assert.InRange(candidates.Count, 1, ProcessRuleSet.ContractMaxCandidates);
        // D1025 (GW2 #25006): nothing was cut - the ranking by our data rules only orders, it never chooses.
        Assert.True(candidates.Count < ContentSet.Load(Path.Combine(TestData.Root, "content")).Processes!.MaxCandidates, string.Join(",", candidates));
    }

    [Fact]
    public void TheCutOfTheCandidatesLeavesRoomForEveryProcessOfTheVocabulary()
    {
        // D1025: with the cut above the number of processes, physics alone decides which ones the judge sees.
        var content = ContentSet.Load(Path.Combine(TestData.Root, "content"));
        var processes = content.Vocabularies[VocabularyKind.Process].Entries.Count;
        var cut = content.Processes!.MaxCandidates;
        Assert.True(cut >= processes, $"{cut} < {processes}");
        Assert.True(cut <= ProcessRuleSet.ContractMaxCandidates);
    }

    [Fact]
    public void SomeoneWhoDiedOrAGraveIsNeverWorkedNorJudged()
    {
        // A3217 (B2472): put together with anything, nothing happens and the judge is not asked.
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var inhabitant = host.Inhabitants.All.Single();
        foreach (var type in new[] { "departed", "grave" })
        {
            var remains = host.Objects.Spawn(type, new Position(1.5, 0));
            Assert.False(host.Processes!.Try(host.World, inhabitant, "combine", [remains, flint]));
            Assert.False(host.Processes.Try(host.World, inhabitant, "combine", [flint, remains]));
            Assert.True(host.Objects.TryGet(remains.Id, out var same));
            Assert.Equal(type, same.TypeId);
        }

        Assert.Empty(port.Submitted);
        Assert.Empty(host.Processes!.Pending);
    }

    [Fact]
    public void AnAnswerThatDoesNotFitIsRefusedAndTheSameTryAsksAgain()
    {
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));

        RunCombine(host, grass, flint);
        var job = Assert.Single(port.Submitted);
        var id = Assert.Single(host.Processes!.Pending).Id;

        // A candidate the core did not offer: refused, and no world rule - not even 'nothing happens' (D4694 Nr. 11).
        port.Answer(job, Feasible(job, id, "melt", Props(host, grass), Props(host, flint), add: "building_material"));
        host.World.Run(2);
        Assert.Empty(host.Processes.Rules);
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobResult && e.Note!.Contains("not_a_candidate", StringComparison.Ordinal));
        Assert.True(host.Objects.TryGet(grass.Id, out var same));
        Assert.Equal("dry_grass", same.TypeId);

        // Not at once (GWTL #54675): an answer that keeps not fitting must not ask at every try. The wait is saved and
        // in the hash, so a loaded world keeps it.
        RunCombine(host, grass, flint);
        Assert.Single(port.Submitted);
        Assert.Equal(id, Assert.Single(host.Processes.Capture().Refused!).Id);
        var path = Path.Combine(Path.GetTempPath(), "gw-refused-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log)), SaveGameStore.Load(path));
            Assert.Equal(id, Assert.Single(loaded.Processes!.Capture().Refused!).Id);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
        finally
        {
            File.Delete(path);
        }

        // After the data's hours the same try asks again; a 'nothing happens' then is world truth and is kept.
        var hours = Content.Value.Processes!.RefusedAskAgainHours!.Value;
        host.World.Run((long)Math.Ceiling(hours * host.World.Calendar.Settings.TicksPerHour));
        // (The world goes on meanwhile and may try things of its own: only this try's job counts.)
        RunCombine(host, grass, flint);
        Assert.Null(host.Processes.Capture().Refused);
        var asked = Assert.Single(host.Processes.Pending, p => p.Id == id);
        var again = Assert.Single(port.Submitted, j => j.RequestId == asked.RequestId);
        Assert.NotEqual(job.RequestId, again.RequestId);
        port.Answer(again, NotFeasible(again));
        host.World.Run(2);
        Assert.False(Assert.Single(host.Processes.Rules, r => r.Id == id).Feasible);
        var sent = port.Submitted.Count;
        RunCombine(host, grass, flint);
        Assert.Equal(sent, port.Submitted.Count);
    }

    [Fact]
    public void NothingHappensOfALowerTechLevelIsAskedAgainOnceTheWorldIsHigher()
    {
        // Review GW1 #356: 'nothing happens' holds at the level it was judged at - in a world from before A3206, where rules
        // still apply from their tech level on (laws version 0).
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        host.UseLaws(0);
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));
        var truth = new[] { grass, flint }.Select(t => host.Types.TrueProperties(t.TypeId)).ToList();
        var id = ProcessSignatures.RuleId(ProcessSignatures.CombineTrial, truth, null, null);
        var now = host.Milestones.TechLevelIndex;

        // Judged at the level the world has now: stays 'nothing', nobody is asked.
        host.Processes!.Restore(new ProcessState(0, [new WorldProcessRule(id, false, null, "req", 0, now)], [], []));
        RunCombine(host, grass, flint);
        Assert.Empty(port.Submitted);

        // Judged at a lower level: the world has risen since, so it is judged again - at the level of now.
        host.Processes.Restore(new ProcessState(0, [new WorldProcessRule(id, false, null, "req", 0, now - 1)], [], []));
        RunCombine(host, grass, flint);
        var job = Assert.Single(port.Submitted);
        Assert.Equal(host.Milestones.TechLevel, job.Payload.Process!.TechLevel);
        Assert.Equal(now, Assert.Single(host.Processes.Pending).TechLevel);
    }

    [Fact]
    public void TheJudgeIsToldTheHighestTechLevelInANewWorldAndTheWorldsOwnInAWorldFromBefore()
    {
        // A3206 (GWTL #54244): in a world whose laws do not depend on the level the judge must not refuse a try for it - its
        // 'nothing happens' would stay for good; a world from before tells its own level as it did.
        foreach (var laws in new[] { SimulationHost.CurrentLawsVersion, 0 })
        {
            var port = new ScriptedJobPort();
            var (host, _, _) = World(port);
            host.UseLaws(laws);
            var flint = host.Objects.Spawn("flint", new Position(1, 0));
            var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));
            RunCombine(host, grass, flint);
            var job = Assert.Single(port.Submitted);
            var levels = Content.Value.Inventions.TechLevels;
            Assert.True(host.Milestones.TechLevelIndex < levels.Count - 1, "the world is below the highest level");
            Assert.Equal(laws >= 1 ? levels[^1] : host.Milestones.TechLevel, job.Payload.Process!.TechLevel);
        }
    }

    [Fact]
    public void AnErrorIsNoAnswerALaterTryAsksAgain()
    {
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));

        RunCombine(host, grass, flint);
        port.AnswerError(port.Submitted[0].RequestId, "{\"code\":\"bad_request\",\"message\":\"combine trial needs judge v2\",\"retryable\":false}");
        host.World.Run(2);
        Assert.Empty(host.Processes!.Rules);
        Assert.Empty(host.Processes.Pending);
        RunCombine(host, grass, flint);
        Assert.Equal(2, port.Submitted.Count);
    }

    [Fact]
    public void JudgedRulesAndVariantsSurviveSavingAndLoadingWithTheSameHash()
    {
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        var stone = host.Objects.Spawn("pyrite", new Position(1, 0));
        var hammer = host.Objects.Spawn("pyrite", new Position(1.5, 0));
        var flint = host.Objects.Spawn("flint", new Position(1, 0.5));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.2, 0.5));
        RunCombine(host, stone, hammer);
        RunCombine(host, grass, flint);
        var job = Assert.Single(port.Submitted);
        port.Answer(job, Feasible(job, Assert.Single(host.Processes!.Pending).Id, "split", Props(host, grass), Props(host, flint), add: "building_material"));
        host.World.Run(2);
        Assert.True(host.Objects.TryGet(stone.Id, out var changed));

        var path = Path.Combine(Path.GetTempPath(), "gw-process-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log)), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal("pyrite", loaded.Processes!.RootOf(changed.TypeId));
            Assert.Equal(host.Types.TrueProperties(changed.TypeId).Order(), loaded.Types.TrueProperties(changed.TypeId).Order());
            Assert.Single(loaded.Processes.Rules);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnInventionMadeOfAProcessedMaterialKeepsItsPropertiesAcrossSavingAndLoading()
    {
        // GW2 #28573 (B4b runs 1 and 7): the variants of processing must be known before the inventions are restored,
        // else an invention of a processed material loses what the variant passes on and the hash after a load differs.
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        var stone = host.Objects.Spawn("pyrite", new Position(1, 0));
        var hammer = host.Objects.Spawn("pyrite", new Position(1.5, 0));
        RunCombine(host, stone, hammer);
        Assert.True(host.Objects.TryGet(stone.Id, out var changed));
        Assert.NotEqual("pyrite", changed.TypeId);

        // An invention record of the contract example, made of the variant only.
        var example = File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.invention-approved.json"));
        var invention = ContractSerializer.Deserialize<JobStatus>(example).Result!.Invention!.Invention!;
        invention.Materials = [changed.TypeId];
        foreach (var step in invention.Steps)
        {
            step.Materials = [changed.TypeId];
        }

        var rules = host.Content.Inventions;
        IEnumerable<string> Truth(string t) => host.Types.Contains(t) ? host.Types.TrueProperties(t) : [];
        var expected = rules.PropertiesOf(invention, Truth).Order(StringComparer.Ordinal).ToList();
        Assert.NotEqual(expected, rules.PropertiesOf(invention, _ => []).Order(StringComparer.Ordinal).ToList());

        var typeId = InventionSystem.TypeIdFor("req-variant-invention");
        var captured = StateCodec.Capture(host);
        var record = new InventionRecord(typeId, "req-variant-invention", host.Inhabitants.All.First().Id, host.World.Tick, JsonSerializer.Serialize(invention), null);
        var state = captured with { Inventions = captured.Inventions! with { Inventions = [.. captured.Inventions!.Inventions, record] } };

        var path = Path.Combine(Path.GetTempPath(), "gw-process-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, state);
            var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log)), SaveGameStore.Load(path));
            Assert.Equal(expected, loaded.Types.TrueProperties(typeId).Order(StringComparer.Ordinal).ToList());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static readonly string[] BasketProperties = ["container", "fibrous", "braidable", "crafted", "portable"];

    [Fact]
    public void WaterIsHeatedAndFoodCookedOnlyInAWaterproofVesselAndFiredClayIsOne()
    {
        // A1533 (D711 section 5, first general rule): water stays only in what is waterproof - a basket (a made container
        // of fibres) holds none, a shell or a fired pot does.
        var processes = Content.Value.Processes!;
        var levels = processes.HeatLevels.ToList();
        var flame = levels.IndexOf("flame");
        var strong = levels.IndexOf("strong_heat");
        // The rules are of the building tech level: a world that reached the last level.
        var tech = Content.Value.Inventions.TechLevels.Count - 1;
        FrozenSet<string> Of(string typeId) => Content.Value.Objects.TrueProperties(typeId).ToFrozenSet(StringComparer.Ordinal);
        var basket = BasketProperties.ToFrozenSet(StringComparer.Ordinal);
        var shell = Of("shell");
        // A one-input heat rule works on what is held to the fire (the fire is the heat source, B2700).
        var fire = Of("fire");
        Assert.True(shell.Contains("waterproof"), "a shell is waterproof");

        Assert.Equal("heat_water_container", processes.Match([shell, fire], tech, flame, 1)?.Rule.Id);
        Assert.NotEqual("heat_water_container", processes.Match([basket, fire], tech, flame, 1)?.Rule.Id);

        // Cooking needs a hard, waterproof vessel next to the food; the same vessel made waterproof would do.
        var food = Of(Content.Value.Objects.TypeIds.Order(StringComparer.Ordinal).First(t => Of(t).Contains("edible") && !Of(t).Contains("long_lasting") && !Of(t).Contains("cooked")));
        var hardBasket = basket.Union(["hard"]).ToFrozenSet(StringComparer.Ordinal);
        Assert.NotEqual("cook_food", processes.Match([food, hardBasket], tech, flame)?.Rule.Id);
        Assert.Equal("cook_food", processes.Match([food, hardBasket.Union(["waterproof"]).ToFrozenSet(StringComparer.Ordinal)], tech, flame)?.Rule.Id);

        // Fired clay holds water: firing makes it hard, long-lasting and waterproof.
        var fired = processes.Match([Of("clay"), fire], tech, strong, 1);
        Assert.Equal("fire_malleable_hard", fired?.Rule.Id);
        Assert.Contains("waterproof", fired!.Rule.Result.AddProperties);
    }

    [Fact]
    public void TwoCordsWovenTogetherMakeAFabricThatKeepsWarm()
    {
        // A1533 (D711 section 3: "Schnur weben -> Gewebe (isolierend)"): braided fibres are a cord (long-lasting); two cords
        // braided together are a fabric that insulates - the stuff a warm invention is made of (material transfer).
        var processes = Content.Value.Processes!;
        var tech = Content.Value.Inventions.TechLevels.Count - 1;
        var flax = Content.Value.Objects.TrueProperties("flax");
        var cord = flax.Union(["long_lasting"]).ToFrozenSet(StringComparer.Ordinal);

        var woven = processes.Match([cord, cord], tech);
        Assert.Equal("weave_cords", woven?.Rule.Id);
        Assert.Contains("insulating", woven!.Rule.Result.AddProperties);

        // A fabric is woven no further (review GWTL #643: it keeps fibrous, braidable and long-lasting - with a cord it would
        // be woven again and use up only the cord).
        var fabric = cord.Union(["insulating"]).ToFrozenSet(StringComparer.Ordinal);
        Assert.NotEqual("weave_cords", processes.Match([fabric, cord], tech)?.Rule.Id);
        Assert.NotEqual("weave_cords", processes.Match([cord, fabric], tech)?.Rule.Id);

        // Raw fibres first become a cord, not a fabric.
        Assert.NotEqual("weave_cords", processes.Match([flax, flax], tech)?.Rule.Id);
        Assert.Contains("insulating", Content.Value.Inventions.Settings.MaterialTransfer ?? []);
    }

    [Fact]
    public void WorldsThatNeverProcessKeepTheirHash()
    {
        var (host, _, _) = World(new ScriptedJobPort());
        Assert.False(host.Processes!.HasState);
        var before = host.World.StateHash();
        host.World.Run(5);
        Assert.False(host.Processes.HasState);
        Assert.NotEqual(before, string.Empty);
    }

    private static string[] Props(SimulationHost host, WorldObject thing) => [.. host.Types.TrueProperties(thing.TypeId).Order(StringComparer.Ordinal)];

    /// <summary>A judge's answer in the contract's form, built from the valid example.</summary>
    private static JobStatus Feasible(GenerationJob job, string ruleId, string process, string[] changing, string[] other, string add)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.process-feasible.json")))!;
        node["job_id"] = job.RequestId;
        node["tick"] = job.Tick;
        var rule = node["result"]!["process"]!["rule"]!;
        rule["id"] = ruleId;
        rule["process"] = process;
        rule["inputs"] = new JsonArray(Condition(changing), Condition(other));
        rule["tool"] = null;
        rule["heat_min"] = null;
        rule["tech_level"] = "shaping";
        rule["result"] = new JsonObject
        {
            ["add_properties"] = new JsonArray(add),
            ["remove_properties"] = new JsonArray(),
            ["produces"] = null,
            ["consumes"] = new JsonArray(),
        };
        return ContractSerializer.Deserialize<JobStatus>(node.ToJsonString());

        static JsonObject Condition(string[] all) => new()
        {
            ["properties_all"] = new JsonArray([.. all.Select(p => (JsonNode)JsonValue.Create(p)!)]),
            ["properties_none"] = new JsonArray(),
        };
    }

    [Fact]
    public void ATryOutWhenSavedGoesOutOnceAsBeforeAfterLoading()
    {
        // A3222 (GWTL #54551): a processing try out with the AI at the save goes out again as it was sent.
        var port = new ScriptedJobPort();
        var (host, _, _) = World(port);
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));
        RunCombine(host, grass, flint);
        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Process);

        var again = new ScriptedJobPort();
        var loaded = JobsAfterLoad.Reload(host, ContentDirectory, again, new MockDecisionPort());
        JobsAfterLoad.SentOnceAsBefore(port, again, job.RequestId);
        Assert.Equal(job.RequestId, Assert.Single(loaded.Processes!.Pending).RequestId);
    }

    /// <summary>A judge's 'nothing happens' in the contract's form, built from the valid example.</summary>
    private static JobStatus NotFeasible(GenerationJob job)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.process-feasible.json")))!;
        node["job_id"] = job.RequestId;
        node["tick"] = job.Tick;
        node["result"]!["process"]!["feasible"] = false;
        node["result"]!["process"]!["rule"] = null;
        return ContractSerializer.Deserialize<JobStatus>(node.ToJsonString());
    }

    private static (SimulationHost Host, List<WorldEvent> Events, IJobPort? Port) World(IJobPort? port, bool silent = false)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 13, silent ? new SilentPort() : new MockDecisionPort(), "de", port);
        var model = Content.Value.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        var moods = model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
        var traits = model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal);
        host.Inhabitants.Add(new Inhabitant(Actor, "female", 1, new Position(0, 0), needs, moods, traits, model.WillToLive.Start));
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return (host, events, port);
    }

    private static void RunCombine(SimulationHost host, WorldObject target, WorldObject partner)
    {
        var inhabitant = host.Inhabitants.Get(Actor);

        // Each try on its own: the repetition guard (W1696) would let a try without effect rest.
        inhabitant.Resting.Clear();
        inhabitant.Repeat = null;
        inhabitant.Activity = new Activity(Combine, target.Id, target.Position, null, Partners: [partner.Id]);
        for (var i = 0; i < 2000 && inhabitant.Activity is { Action: Combine }; i++)
        {
            host.World.Run(1);
        }

        Assert.False(inhabitant.Activity is { Action: Combine }, "the try did not end");
    }

    private static SimulationHostFactory Factory(IJobPort jobs)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de", jobs);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
