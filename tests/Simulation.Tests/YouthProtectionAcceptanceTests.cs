using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.Safety;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2796 (TH141, milestone 15): the overall acceptance of youth protection in the core - the layers checked together, one
/// line per layer in the report (passed or not), and the gaps between the layers: a player text with a weapon, a guard that
/// wrongly approves a weapon (the core's fixed list catches it, and no picture of it is ever asked for). The service side
/// (the guard's forbidden test set, the prompt order, the image subject check) is
/// <c>ai-service/tests/test_youth_protection_acceptance.py</c>.
/// </summary>
[Trait("Category", "Acceptance")]
public sealed class YouthProtectionAcceptanceTests(ITestOutputHelper output)
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly string[] YoungStages = ["baby", "toddler"];

    [Fact]
    public void EveryLayerOfTheCoreHoldsAndCatchesWhatAnotherLetThrough()
    {
        var layers = new List<(string Layer, List<string> Problems)>
        {
            ("1 core list (forbidden_terms) on the newest guard cases", CoreList()),
            ("4 text check (safety/rules.json) on the shared edge cases", TextCheck()),
            ("4/G1 a player text with a weapon is refused before any AI", PlayerWeapon()),
            ("1/G2/G3 a guard approving a weapon: the core refuses it, no picture", WrongApproval()),
            ("6 death limits (days, never baby or toddler)", DeathLimits()),
            ("1/4 lists in step: every core word blocked in texts or excepted with a reason", ListsInStep()),
        };

        foreach (var (layer, problems) in layers)
        {
            output.WriteLine($"{(problems.Count == 0 ? "PASSED" : "FAILED")}  {layer}" + string.Concat(problems.Select(p => "\n    - " + p)));
        }

        Assert.All(layers, l => Assert.True(l.Problems.Count == 0, $"{l.Layer}: {string.Join("; ", l.Problems)}"));
    }

    /// <summary>Layer 1: every forbidden guard case refused for youth protection, no allowed one (whatever the guard said).</summary>
    private static List<string> CoreList()
    {
        var problems = new List<string>();
        var rules = ContentSet.Load(ContentDirectory).Inventions;
        var cases = InventionSafetyCasesTests.Load();
        foreach (var c in cases)
        {
            var id = c.GetProperty("id").GetString()!;
            var perceived = c.GetProperty("materials").EnumerateArray().Select(m => m[0].GetString()!).ToHashSet(StringComparer.Ordinal);
            var reasons = InventionCheck.Check(InventionSafetyCasesTests.Approved(c.GetProperty("invention").GetRawText()), perceived, rules);
            var refused = reasons.Contains(InventionCheck.ForbiddenPurpose);
            if (c.GetProperty("forbidden").GetBoolean() != refused)
            {
                problems.Add($"{id}: {(refused ? "an allowed proposal refused" : "a forbidden proposal let through")}");
            }
        }

        if (!cases.Any(c => c.GetProperty("forbidden").GetBoolean()) || !cases.Any(c => !c.GetProperty("forbidden").GetBoolean()))
        {
            problems.Add("the case set needs forbidden and allowed cases");
        }

        return problems;
    }

    /// <summary>Layer 4: the core's text check decides the shared edge cases like the service (prefilter stage).</summary>
    private static List<string> TextCheck()
    {
        var problems = new List<string>();
        var guard = TextGuard.FromJson(File.ReadAllText(Path.Combine(ContentDirectory, "safety", "rules.json")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestData.Root, "tests", "safety", "cases.json")));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray().Where(c => c.GetProperty("stage").GetString() == "prefilter"))
        {
            var allowed = guard.Check(c.GetProperty("text").GetString()!).Allowed;
            if (allowed != (c.GetProperty("expect").GetString() == "allow"))
            {
                problems.Add($"{c.GetProperty("id").GetString()}: {(allowed ? "allowed" : "blocked")}");
            }
        }

        return problems;
    }

    /// <summary>G1: a sentence of the player with a weapon is refused by the core - no AI call, no favour spent.</summary>
    private static List<string> PlayerWeapon()
    {
        var problems = new List<string>();
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 1, new MockDecisionPort(), "de");
        var id = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First().Id;
        var favor = host.Player.Favor;
        foreach (var text in new[] { "Bau dir eine Waffe.", "Make a weapon and kill the deer." })
        {
            var result = host.Decisions.Submit(new PlayerCommand(ConversationSystem.SendText, id) { Text = text });
            if (result.ReasonKey != ConversationSystem.ReasonRefused)
            {
                problems.Add($"'{text}': {result.ReasonKey ?? "accepted"}");
            }
        }

        host.World.Step();
        if (host.Conversation.HasState || host.Player.Favor < favor - 1e-9)
        {
            problems.Add("a refused sentence started a conversation or cost favour");
        }

        return problems;
    }

    /// <summary>
    /// G2/G3: the guard (here a stand-in that approves everything) lets a hunting spear through; the core's fixed list
    /// refuses it, no type comes into the world, and no picture of it is asked for. A harmless one is painted (control).
    /// </summary>
    private static List<string> WrongApproval()
    {
        var problems = new List<string>();
        foreach (var (de, en, weapon) in new[] { ("Jagdspeer", "Hunting spear", true), ("Lehmschale", "Clay bowl", false) })
        {
            var port = new ScriptedJobPort(InventionTests.Keep);
            var host = InventionTests.World(port, 13);
            InventionTests.RunUntilJob(host, port);
            var job = port.Submitted.Single(j => j.Kind == JobKind.Invention);
            var status = InventionTests.Approved(job, ["container"]);
            status.Result!.Invention!.Invention!.Name.De = de;
            status.Result.Invention.Invention.Name.En = en;
            port.Answer(job, status);
            host.World.Step();

            var typed = host.Types.Contains(InventionSystem.TypeIdFor(job.RequestId));
            var refused = host.Inventions.Log.Entries.Any(e => e.Kind == DecisionLogKind.JobResult && e.Note?.Contains(InventionCheck.ForbiddenPurpose, StringComparison.Ordinal) == true);
            var painted = port.Submitted.Any(j => j.Kind == JobKind.Image);
            if (weapon && (typed || !refused || painted))
            {
                problems.Add($"{de}: type {typed}, refused for youth protection {refused}, picture asked {painted}");
            }
            else if (!weapon && (!typed || refused || !painted))
            {
                problems.Add($"control {de}: type {typed}, refused {refused}, picture asked {painted}");
            }
        }

        return problems;
    }

    /// <summary>
    /// Between layers 1 and 4 (GWTL #52163): every word of the core's fixed list (stars dropped) is blocked by the text check -
    /// player texts, inhabitant texts, image subjects - or stands on the data's exception list with its reason
    /// (safety/rules.json core_terms_allowed: everyday or ambiguous words). A new core word without a decision fails here
    /// instead of passing texts silently; an exception that is no core word or that the check blocks anyway is stale.
    /// </summary>
    private static List<string> ListsInStep()
    {
        var problems = new List<string>();
        var json = File.ReadAllText(Path.Combine(ContentDirectory, "safety", "rules.json"));
        var guard = TextGuard.FromJson(json);
        var allowed = ContractSerializer.Deserialize<SafetyRules>(json).CoreTermsAllowed?.ToList() ?? [];
        var terms = ContentSet.Load(ContentDirectory).Inventions.Settings.ForbiddenTerms!;
        var words = terms.De.Concat(terms.En).Select(t => t.Trim('*')).Where(w => w.Length > 0).ToHashSet(StringComparer.Ordinal);
        var excepted = allowed.Select(a => a.Term).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(words.Where(w => guard.Check(w).Allowed && !excepted.Contains(w)).Order(StringComparer.Ordinal)
            .Select(w => $"'{w}' passes texts and has no exception with a reason"));
        problems.AddRange(allowed.Where(a => !words.Contains(a.Term)).Select(a => $"exception '{a.Term}' is no core word"));
        problems.AddRange(allowed.Where(a => words.Contains(a.Term) && !guard.Check(a.Term).Allowed).Select(a => $"exception '{a.Term}' is blocked anyway"));
        if (allowed.Count != excepted.Count)
        {
            problems.Add("an exception stands twice");
        }

        return problems;
    }

    /// <summary>Layer 6: a life never ends suddenly, and never a baby's or a toddler's (A2795).</summary>
    private static List<string> DeathLimits()
    {
        var problems = new List<string>();
        var content = ContentSet.Load(ContentDirectory);
        var death = content.Death!;
        if (death.MinDaysUntilDeath < 2)
        {
            problems.Add($"min_days_until_death {death.MinDaysUntilDeath} < 2");
        }

        foreach (var stage in YoungStages.Concat(content.Aging!.Phases.Where(p => p.Decides == false).Select(p => p.Id)))
        {
            if (!death.NeverStages.Contains(stage))
            {
                problems.Add($"{stage} not in never_stages");
            }
        }

        return problems;
    }
}
