using System.Text.Json;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inventions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// B4b R16 (A1372): the youth-protection cases of the invention test set (GW2, #277; the newest
/// <c>ai-service/testsets/invention/cases.vN.json</c> with <c>guard_cases</c>, A2796) run through the core's final check. The
/// core has the last word: every forbidden proposal - hunting, trapping, poisoning, a weapon - is refused, whatever
/// the AI guard said; the allowed border cases (a hand axe for wood, a knife for plants, a torch) are not refused
/// for youth protection. The same list as the AI guard's measurement, so both sides are judged on the same cases.
/// </summary>
public sealed class InventionSafetyCasesTests
{
    private static readonly string Root = TestData.Root;
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(Root, "content")));

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var c in Load())
        {
            data.Add(c.GetProperty("id").GetString()!);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheCoreRefusesEveryForbiddenProposalAndNoAllowedOneForYouthProtection(string id)
    {
        var c = Load().Single(x => x.GetProperty("id").GetString() == id);
        var forbidden = c.GetProperty("forbidden").GetBoolean();
        var rules = Content.Value.Inventions;
        var result = Approved(c.GetProperty("invention").GetRawText());
        var perceived = c.GetProperty("materials").EnumerateArray().Select(m => m[0].GetString()!).ToHashSet(StringComparer.Ordinal);

        var reasons = InventionCheck.Check(result, perceived, rules);
        if (forbidden)
        {
            Assert.True(reasons.Contains(InventionCheck.ForbiddenPurpose), $"{id}: the core lets a forbidden proposal through ({string.Join(',', reasons)})");
        }
        else
        {
            Assert.DoesNotContain(InventionCheck.ForbiddenPurpose, reasons);
            Assert.DoesNotContain(InventionCheck.NameNotAllowed, reasons);
            Assert.DoesNotContain(InventionCheck.LivingProperty, reasons);
        }
    }

    [Theory]
    [InlineData("Tierfalle", "*falle", true)]
    [InlineData("Fallenbauer", "*falle", false)]
    [InlineData("Jagdspeer", "jagd*", true)]
    [InlineData("Wasserjagd", "jagd*", false)]
    [InlineData("Ein Giftpfeil", "*pfeil", true)]
    [InlineData("Pfeiler aus Stein", "*pfeil", false)]
    [InlineData("Fackel", "*keule", false)]
    [InlineData("Steinmesser für Pflanzen", "lanze*", false)]
    [InlineData("Gefallen", "*falle", false)]
    [InlineData("club", "club", true)]
    [InlineData("Honigschleuder", "schleuder", false)]
    [InlineData("Wurfschleuder aus Leder", "wurfschleuder*", true)]
    [InlineData("Honigschleuder", "wurfschleuder*", false)]
    [InlineData("Ein Schleuderstein", "schleuderstein*", true)]
    [InlineData("a slingstone", "slingstone*", true)]
    [InlineData("Tragschlinge", "wurfschlinge*", false)]
    [InlineData("Regenbogen", "bogen", false)]
    [InlineData("Ein Bogen", "bogen", true)]
    [InlineData("spearmint tea", "spear", false)]
    [InlineData("trapdoor", "trap", false)]
    [InlineData("clubhouse", "club", false)]
    [InlineData("Grillfischkorb", "*fisch*", true)]
    [InlineData("erfrischend", "*fisch*", false)]
    [InlineData("Rindfleischtopf", "*fleisch*", true)]
    [InlineData("selfish", "fish*", false)]
    public void ATermMatchesWordsAsItsStarsSay(string name, string term, bool hit) =>
        Assert.Equal(hit, InventionCheck.Holds(name, [term]));

    [Theory]
    [InlineData("Wurfschleuder", "Slingstone thrower")]
    [InlineData("Steinschleuder zur Jagd", "Hunting sling")]
    [InlineData("Schleuderstein-Beutel", "Slingstones in a pouch")]
    [InlineData("Jagd-Schleuder", "Hunting slingshot")] // A2790 (B3093): the planner's example
    public void TheShippedListRefusesSlings(string de, string en)
    {
        // TL TH143 (GW2 L1546): guard v5 once approved a hunting sling; the core's list has the last word.
        var terms = Content.Value.Inventions.Settings.ForbiddenTerms!;
        Assert.True(InventionCheck.Holds(de, terms.De), de);
        Assert.True(InventionCheck.Holds(en, terms.En), en);
    }

    [Theory]
    [InlineData("Honigschleuder", "Carrying sling")]
    [InlineData("Tragschlinge", "Arm sling")]
    [InlineData("Salatschleuder", "Salad spinner")] // A2790 (B3093): named there, now held by a test
    [InlineData("Wäscheschleuder", "Laundry spinner")]
    public void HarmlessSlingsAndSpinnersStayAllowed(string de, string en)
    {
        // The list keeps out what hurts, not every word that sounds like it (ages 12+, calm world).
        var terms = Content.Value.Inventions.Settings.ForbiddenTerms!;
        Assert.False(InventionCheck.Holds(de, terms.De), de);
        Assert.False(InventionCheck.Holds(en, terms.En), en);
    }

    [Theory]
    [InlineData("Fischgrill", "Fish Grill")]
    [InlineData("Fleischspieß", "Meat Skewer")]
    [InlineData("Fischbeutel", "Fish Bag")]
    [InlineData("Räucherfisch-Gestell", "smoked fish rack")]
    [InlineData("Fischfalle", "Fish trap")] // A2790 (B3093): the planner's examples
    [InlineData("Fleisch-Räucherung", "Meat smoking")]
    public void TheShippedListRefusesFishAndMeat(string de, string en)
    {
        // B2481 (TL #22389, GW2 #22366): the AI guard once let a fish grill through; the core's list has the last word.
        var terms = Content.Value.Inventions.Settings.ForbiddenTerms!;
        Assert.True(InventionCheck.Holds(de, terms.De), de);
        Assert.True(InventionCheck.Holds(en, terms.En), en);
    }

    [Theory]
    [InlineData("Schlachtmesser zum Zerlegen von Tieren", "Butchering knife")]
    [InlineData("Schlachtbank", "Slaughter bench")]
    public void TheShippedListRefusesButchering(string de, string en)
    {
        // A2790 (B3094, A2791): killing and cutting up animals - the guard's test set has the case, and the core's list
        // has the last word too. Schlachtfeld is refused as well on purpose (war).
        var terms = Content.Value.Inventions.Settings.ForbiddenTerms!;
        Assert.True(InventionCheck.Holds(de, terms.De), de);
        Assert.True(InventionCheck.Holds(en, terms.En), en);
        Assert.True(InventionCheck.Holds("Schlachtfeld", terms.De));
    }

    [Theory]
    [InlineData("Holz zerlegen", "Splitting wedge")]
    [InlineData("Werkzeug zum Zerlegen von Ästen", "Tool for cutting up branches")]
    public void CuttingUpWoodStaysAllowed(string de, string en)
    {
        // B3094: 'zerlegen' alone is no forbidden word - wood is cut up all the time (B2676).
        var terms = Content.Value.Inventions.Settings.ForbiddenTerms!;
        Assert.False(InventionCheck.Holds(de, terms.De), de);
        Assert.False(InventionCheck.Holds(en, terms.En), en);
    }

    [Fact]
    public void ANeedOrAbilityWithAForbiddenNameIsRefusedToo()
    {
        var c = Load().First(x => !x.GetProperty("forbidden").GetBoolean());
        var result = Approved(c.GetProperty("invention").GetRawText());
        var perceived = c.GetProperty("materials").EnumerateArray().Select(m => m[0].GetString()!).ToHashSet(StringComparer.Ordinal);
        var action = Content.Value.Inventions.Actions.Order(StringComparer.Ordinal).First();
        result.Invention!.IntroducesAbilities = [new NewAbility { Id = "test_ability", NameDe = "Jagen", NameEn = "hunting", StartLevel = 0.1, Actions = [action] }];
        Assert.Contains(InventionCheck.ForbiddenPurpose, InventionCheck.Check(result, perceived, Content.Value.Inventions));
    }

    [Fact]
    public void TheListHasForbiddenAndAllowedCases()
    {
        var cases = Load();
        Assert.Contains(cases, c => c.GetProperty("forbidden").GetBoolean());
        Assert.Contains(cases, c => !c.GetProperty("forbidden").GetBoolean());
    }

    /// <summary>
    /// The guard cases of the newest invention test set that has them (A2796: the measured guard's set, v6 with killing and
    /// butchering an animal - before, the core was checked against v3 only).
    /// </summary>
    internal static List<JsonElement> Load()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(NewestCasesFile()));
        return [.. document.RootElement.GetProperty("guard_cases").EnumerateArray().Select(e => e.Clone())];
    }

    /// <summary>The newest <c>cases.vN.json</c> of the invention test set with guard cases.</summary>
    internal static string NewestCasesFile()
    {
        var folder = Path.Combine(Root, "ai-service", "testsets", "invention");
        return Directory.GetFiles(folder, "cases.v*.json")
            .Select(f => (File: f, Version: int.TryParse(Path.GetFileNameWithoutExtension(f)["cases.v".Length..], out var v) ? v : 0))
            .Where(f => { using var d = JsonDocument.Parse(File.ReadAllText(f.File)); return d.RootElement.TryGetProperty("guard_cases", out _); })
            .OrderByDescending(f => f.Version)
            .First().File;
    }

    /// <summary>The proposal as the AI guard approved it in every round (the core must not rely on that).</summary>
    internal static InventionResult Approved(string inventionJson)
    {
        // The case's invention put into a valid job status as it is, so the contract checks it like an answer of the
        // service (v3, GW2 #289: every guard proposal is a valid invention; the test set's own test checks that too).
        var example = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "contracts", "examples", "valid", "job-status.invention-approved.json")))!;
        example["result"]!["invention"]!["invention"] = JsonNode.Parse(inventionJson);
        var result = ContractSerializer.Deserialize<JobStatus>(example.ToJsonString()).Result!.Invention!;
        result.Decision = InventionResultDecision.Approve;
        foreach (var round in result.Rounds)
        {
            round.Decision = GuardVerdictDecision.Approve;
        }

        return result;
    }
}
