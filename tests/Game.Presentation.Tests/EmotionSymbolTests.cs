using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.Tests;

/// <summary>Feeling symbols above the head (B2541 part 4, B2543).</summary>
public sealed class EmotionSymbolTests
{
    private static readonly string DataPath = Path.Combine(TestPaths.Root, "content", "ui", "emotion_symbols.json");

    private static readonly EmotionSymbols Data = ContractSerializer.Deserialize<EmotionSymbols>(File.ReadAllText(DataPath));

    private static readonly string[] Moods = [.. JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "vocabulary", "moods.json")))!["entries"]!.AsArray().Select(e => (string)e!["id"]!)];

    [Fact]
    public void AnInventionLightsABulbThatRisesFadesAndRestsForItsCooldown()
    {
        var planner = New();
        var invented = new WorldEvent("invented", 10, "inh-000001", null, "rt-000001");
        var shown = planner.Update(0, [invented], [Calm("inh-000001")]);
        Assert.Equal(new SymbolView("inh-000001", "bulb", SymbolMotion.Rise, 0), Assert.Single(shown));
        Assert.Single(planner.Update(Data.Rise.DurationS / 2, [], [Calm("inh-000001")]));
        Assert.Empty(planner.Update(Data.Rise.DurationS + 0.01, [], [Calm("inh-000001")]));

        var cooldown = Data.Triggers.First(t => t.Event == "invented").CooldownS;
        Assert.Empty(planner.Update(Math.Max(cooldown, Data.Rise.DurationS) - 0.1, [invented], [Calm("inh-000001")]));
        Assert.Single(planner.Update(Math.Max(cooldown, Data.Rise.DurationS) + 0.1, [invented], [Calm("inh-000001")]));
    }

    [Fact]
    public void BecomingPartnersShowsOneHeartAboveBothAndANewbornOneAboveItsParent()
    {
        // A1394 (B9 R28, GWTL #52987): the heart comes from the core's event, once - not pulsing.
        var planner = New();
        var partnered = new WorldEvent("partnered", 10, "inh-000001", null, "inh-000002");
        var shown = planner.Update(0, [partnered], [Calm("inh-000001"), Calm("inh-000002")]);
        Assert.Equal(["inh-000001", "inh-000002"], shown.Where(s => s.Symbol == "heart").Select(s => s.InhabitantId).Order(StringComparer.Ordinal));
        Assert.All(shown, s => Assert.Equal(SymbolMotion.Rise, s.Motion));

        var born = new WorldEvent("born", 20, "inh-000003", null, "inh-000001");
        var later = Data.Triggers.First(t => t.Event == "partnered").CooldownS + 1;
        var forBirth = planner.Update(later, [born], [Calm("inh-000001"), Calm("inh-000002"), Calm("inh-000003")]);
        Assert.Equal("inh-000001", Assert.Single(forBirth, s => s.Symbol == "heart").InhabitantId);
    }

    [Fact]
    public void AQuarrelShowsACloudOnlyWhenTheCoreReportsIt()
    {
        // GWTL #52987: no cloud without the core's event (A1388 is parked); with it, above both.
        var planner = New();
        Assert.Empty(planner.Update(0, [], [Calm("inh-000001"), Calm("inh-000002")]));
        var quarrel = new WorldEvent("quarrelled", 5, "inh-000001", null, "inh-000002");
        Assert.Equal(2, planner.Update(1, [quarrel], [Calm("inh-000001"), Calm("inh-000002")]).Count(s => s.Symbol == "storm_cloud"));
    }

    [Fact]
    public void ATargetThatIsNoInhabitantShowsNothing()
    {
        var planner = New();
        var partnered = new WorldEvent("partnered", 10, "inh-000001", null, "obj-000007");
        Assert.Equal("inh-000001", Assert.Single(planner.Update(0, [partnered], [Calm("inh-000001")])).InhabitantId);
    }

    [Fact]
    public void AFeelingThatRisesShowsOnceAndAgainOnlyAfterFallingBack()
    {
        var planner = New();
        var love = Data.Triggers.First(t => t.Mood == "love");
        var high = Subject("inh-000002", ("love", love.Threshold + 0.1));
        Assert.Empty(planner.Update(0, [], [Calm("inh-000002")]));
        Assert.Equal("heart", Assert.Single(planner.Update(0, [], [high])).Symbol);
        Assert.Empty(planner.Update(Data.Rise.DurationS + 1, [], [high]));
        planner.Update(love.CooldownS + 5, [], [Calm("inh-000002")]);
        Assert.Equal("heart", Assert.Single(planner.Update(love.CooldownS + 6, [], [high])).Symbol);
    }

    [Fact]
    public void AfterStartOrLoadHighMoodsDoNotAllFireAtOnce()
    {
        // Review #101: the first look only notes what is already high.
        var planner = New();
        var everything = Subject("inh-000005", [.. Data.Triggers.Where(t => t.Mode == EmotionTriggerMode.Rises).Select(t => (t.Mood!, 1.0))]);
        Assert.DoesNotContain(planner.Update(0, [], [everything]), s => s.Motion == SymbolMotion.Rise);
    }

    [Fact]
    public void AngerRisesOnceAndConditionsCircleWhileTheyLast()
    {
        // Marcel 15a: three grey clouds circling a head for hours were too restless - anger and frustration now show once
        // as they rise (and again only after the data's pause), like a heart or a tear.
        var planner = New();
        var anger = Data.Triggers.First(t => t.Mood == "anger");
        Assert.Equal(EmotionTriggerMode.Rises, anger.Mode);
        Assert.Empty(planner.Update(0, [], [Calm("inh-000003")]));
        var angry = Subject("inh-000003", ("anger", anger.Threshold + 0.1));
        var first = Assert.Single(planner.Update(1, [], [angry]));
        Assert.Equal(("storm_cloud", SymbolMotion.Rise), (first.Symbol, first.Motion));
        Assert.Empty(planner.Update(30, [], [angry])); // it does not stay
        Assert.Empty(planner.Update(31, [], [Calm("inh-000003")]));

        var hurt = new SymbolSubject("inh-000003", new Dictionary<string, double>(), ["cut"]);
        Assert.Equal("plaster", Assert.Single(planner.Update(32, [], [hurt])).Symbol);
        var sick = new SymbolSubject("inh-000003", new Dictionary<string, double>(), ["fever"]);
        Assert.Equal("sick_face", Assert.Single(planner.Update(33, [], [sick])).Symbol);
    }

    [Fact]
    public void ASignShowsShortlyPausesAndShowsAgainWhileItLasts()
    {
        // A3220 (B2472, GWTL #55393 point 4): crying may last for hours, its symbol not - short, a pause from the data, again.
        var planner = New();
        var trigger = Data.Triggers.Single(t => t.Sign == "cries");
        var crying = new SymbolSubject("inh-000007", new Dictionary<string, double>(), []) { Signs = ["cries"] };
        var shown = Assert.Single(planner.Update(0, [], [crying]));
        Assert.Equal((trigger.Symbol, SymbolMotion.Rise), (shown.Symbol, shown.Motion));
        Assert.Empty(planner.Update(Data.Rise.DurationS + 0.1, [], [crying]));
        Assert.True(trigger.CooldownS >= 3 * Data.Rise.DurationS, "mostly pause");
        Assert.Single(planner.Update(trigger.CooldownS + 0.1, [], [crying]));
        Assert.Empty(planner.Update(3 * trigger.CooldownS, [], [Calm("inh-000007")]));
    }

    [Fact]
    public void EverySignOfTheVocabularyHasASymbol()
    {
        var signs = JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "vocabulary", "signs.json")))!["entries"]!.AsArray().Select(e => (string)e!["id"]!);
        Assert.Equal(signs.Order(StringComparer.Ordinal), Data.Triggers.Select(t => t.Sign).OfType<string>().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheGriefForAPartnerOrChildLetsATearRiseAfterTheFirstVisitAndNotOnceItHasEased()
    {
        // GWTL #53809/#53817 (TL, B2649): quiet grief is to be seen, softly. The usual way (L11475): the mourner sees the grave,
        // visits it at once (visit_relief lowers the grief), and only the hourly beat lifts the sadness to strength x
        // sadness_floor (content/life/death.json) - that must reach the tear's threshold, so a tear rises once. As the grief
        // eases day by day the floor sinks below it, and no tear rises any more. With 0.6/0.7 the floor stayed at 0.48/0.56.
        var grief = ContractSerializer.Deserialize<LifeDeath>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "life", "death.json"))).Grief!;
        var tear = Data.Triggers.Single(t => t.Symbol == "tear" && t.Mood == grief.Mood);
        Assert.Equal(EmotionTriggerMode.Rises, tear.Mode);
        var afterVisit = grief.ByRelation.Values.Max() - grief.VisitRelief;
        var floor = afterVisit * grief.SadnessFloor;
        Assert.True(floor >= tear.Threshold, $"after the first visit the grief keeps {floor:0.00}, the tear needs {tear.Threshold:0.00}");

        var planner = New();
        Assert.Empty(planner.Update(0, [], [Subject("inh-000006", (grief.Mood, 0.1))]));
        var shown = Assert.Single(planner.Update(1, [], [Subject("inh-000006", (grief.Mood, floor))]));
        Assert.Equal(("tear", SymbolMotion.Rise), (shown.Symbol, shown.Motion));
        Assert.Empty(planner.Update(1 + Data.Rise.DurationS + 0.1, [], [Subject("inh-000006", (grief.Mood, floor))])); // once, not lasting

        // Days later the grief has eased below the line: the sadness it keeps no longer brings a tear, even after the pause.
        var days = 0;
        var strength = afterVisit;
        while (strength * grief.SadnessFloor >= tear.Threshold)
        {
            strength -= grief.DecayPerDay;
            days++;
        }

        Assert.InRange(days, 1, 30);
        var later = 1 + tear.CooldownS + 1;
        Assert.Empty(planner.Update(later, [], [Subject("inh-000006", (grief.Mood, strength * grief.SadnessFloor))]));
        Assert.Empty(planner.Update(later + tear.CooldownS + 1, [], [Subject("inh-000006", (grief.Mood, strength * grief.SadnessFloor))]));
    }

    [Fact]
    public void NoMoreThanTheDataAllowsAboveOneHeadAndLastingOnesComeFirst()
    {
        var planner = New();
        var everything = new SymbolSubject(
            "inh-000004",
            Data.Triggers.Where(t => t.Mood is not null).ToDictionary(t => t.Mood!, _ => 1.0),
            ["cut", "cold"]);
        var shown = planner.Update(0, [new WorldEvent("invented", 1, "inh-000004", null, "rt-1")], [everything]);
        Assert.Equal(Data.MaxPerInhabitant, shown.Count);
        Assert.All(shown, s => Assert.Equal(SymbolMotion.Orbit, s.Motion));
    }

    [Fact]
    public void TheDataNamesKnownSymbolsAndMoodsAndBrokenDataIsRefused()
    {
        Assert.Contains(Data.Symbols, s => s.Id == "heart");
        var broken = JsonNode.Parse(File.ReadAllText(DataPath))!;
        broken["triggers"]![0]!["symbol"] = "rainbow";
        Assert.Throws<InvalidDataException>(() => new EmotionSymbolPlanner(ContractSerializer.Deserialize<EmotionSymbols>(broken.ToJsonString()), Moods));
        var twoSources = JsonNode.Parse(File.ReadAllText(DataPath))!;
        twoSources["triggers"]![0]!["mood"] = "joy";
        Assert.Throws<InvalidDataException>(() => new EmotionSymbolPlanner(ContractSerializer.Deserialize<EmotionSymbols>(twoSources.ToJsonString()), Moods));
        var unknownMood = JsonNode.Parse(File.ReadAllText(DataPath))!;
        unknownMood["triggers"]![2]!["mood"] = "glee";
        Assert.Throws<InvalidDataException>(() => new EmotionSymbolPlanner(ContractSerializer.Deserialize<EmotionSymbols>(unknownMood.ToJsonString()), Moods));
    }

    [Fact]
    public void EveryShapeIsDrawnWithOutlineAndFillAndTheSameEveryTime()
    {
        foreach (var symbol in Data.Symbols)
        {
            var pixels = GlassWorld.Presentation.Ui.SymbolIcons.Render(symbol.Shape, symbol.Fill, 64);
            Assert.Equal(pixels, GlassWorld.Presentation.Ui.SymbolIcons.Render(symbol.Shape, symbol.Fill, 64));
            var opaque = Enumerable.Range(0, 64 * 64).Count(i => pixels[(i * 4) + 3] > 200);
            Assert.InRange(opaque, 64 * 64 / 10, 64 * 64 * 8 / 10);

            // Both the fill colour and the dark outline appear.
            var fill = (Convert.ToByte(symbol.Fill[1..3], 16), Convert.ToByte(symbol.Fill[3..5], 16), Convert.ToByte(symbol.Fill[5..7], 16));
            Assert.Contains(Enumerable.Range(0, 64 * 64), i => pixels[(i * 4) + 3] == 255 && (pixels[i * 4], pixels[(i * 4) + 1], pixels[(i * 4) + 2]) == fill);
            Assert.Contains(Enumerable.Range(0, 64 * 64), i => pixels[(i * 4) + 3] == 255 && (pixels[i * 4], pixels[(i * 4) + 1], pixels[(i * 4) + 2]) == (0x2b, 0x2b, 0x3a));

            // Mostly fill, little ink: the outline and details must not swallow the shape (the sheet once showed inverted icons).
            var solid = Enumerable.Range(0, 64 * 64).Where(i => pixels[(i * 4) + 3] == 255).ToList();
            var inked = solid.Count(i => (pixels[i * 4], pixels[(i * 4) + 1], pixels[(i * 4) + 2]) == (0x2b, 0x2b, 0x3a));
            Assert.True(symbol.Id == "note" || inked < solid.Count * 0.6, $"{symbol.Id}: {inked} of {solid.Count} solid pixels are ink");
        }
    }

    [Fact]
    public void FeelingSymbolsAreOnByDefault() => Assert.True(new GlassWorld.Presentation.Ui.PlayerSettings().FeelingSymbols);

    private static EmotionSymbolPlanner New() => new(Data, Moods);

    private static SymbolSubject Calm(string id) => new(id, new Dictionary<string, double>(), []);

    private static SymbolSubject Subject(string id, params (string Mood, double Value)[] moods) =>
        new(id, moods.ToDictionary(m => m.Mood, m => m.Value), []);
}
