using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A1500 (D682, Marcel's screenshot): the questions read "Vor Yara liegt etwas, das er noch nicht kennt:
/// vocab.object.inv_831d6252b1e8" - a runtime type has no vocabulary key. Every text names a kind of thing by one rule.
/// </summary>
public sealed class ThingNamesTests
{
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> Catalogs = new(() =>
        new[] { "de", "en" }.ToDictionary(l => l, l => (IReadOnlyDictionary<string, string>)JsonDocument.Parse(File.ReadAllText(Path.Combine(Content, "i18n", l + ".json")))
            .RootElement.GetProperty("entries").EnumerateArray()
            .ToDictionary(e => e.GetProperty("key").GetString()!, e => e.GetProperty("text").GetString()!, StringComparer.Ordinal)));

    [Theory]
    [InlineData("de", "Quellwasser", "Lehmschale", "etwas Unbekanntes")]
    [InlineData("en", "Spring water", "Clay bowl", "something unknown")]
    public void AKindOfThingIsNamedByItsWordItsInventionOrWhereItCameFromNeverByAKey(string locale, string spring, string bowl, string unknown)
    {
        var host = SimulationHost.CreatePlaceholderWorld(Content, 7, new MockDecisionPort(), "de");
        var english = locale == "en";
        string Tr(string key) => Catalogs.Value[locale].GetValueOrDefault(key, key);

        // An invention of the contract example, as a save brings it back.
        var example = File.ReadAllText(Path.Combine(TestPaths.Root, "contracts", "examples", "valid", "job-status.invention-approved.json"));
        var invention = ContractSerializer.Deserialize<JobStatus>(example).Result!.Invention!.Invention!;
        var bowlType = InventionSystem.TypeIdFor("req-thing-names");
        var record = new InventionRecord(bowlType, "req-thing-names", host.Inhabitants.All.First().Id, host.World.Tick, JsonSerializer.Serialize(invention), null);
        host.Inventions.Restore(host.Inventions.Capture() with { Inventions = [record], Log = [] });

        // Variants of processing: of a content type, of an invention, and of a variant.
        var processes = host.Processes;
        Assert.NotNull(processes);
        processes.Restore(new ProcessState(0, [], [], [
            new ProcessVariant("spring_water_v000000000001", "spring_water", ["water", "drinkable"]),
            new ProcessVariant(bowlType + "_v000000000002", bowlType, ["hard"]),
            new ProcessVariant("spring_water_v000000000001_v000000000003", "spring_water_v000000000001", ["water"]),
        ]));

        Assert.Equal(spring, ThingNames.Of("spring_water", Tr, host, english));
        Assert.Equal(bowl, ThingNames.Of(bowlType, Tr, host, english));
        Assert.Equal(spring, ThingNames.Of("spring_water_v000000000001", Tr, host, english));
        Assert.Equal(bowl, ThingNames.Of(bowlType + "_v000000000002", Tr, host, english));
        Assert.Equal(spring, ThingNames.Of("spring_water_v000000000001_v000000000003", Tr, host, english));

        // A type nobody named, and an invention without the world that knows it: never the key.
        Assert.Equal(unknown, ThingNames.Of("inv_000000000000", Tr, host, english));
        Assert.Equal(unknown, ThingNames.Of(bowlType, Tr, null, english));
        Assert.DoesNotContain("vocab.", ThingNames.Named("no_such_type", Tr), StringComparison.Ordinal);
    }

    [Fact]
    public void TheActivityLineAndTheDiaryNameTheThingByTheGivenRule()
    {
        // The list, the card and the diary share the line: with the screen's rule an invention reads by its name.
        string Tr(string key) => Catalogs.Value["de"].GetValueOrDefault(key, key);
        var line = InhabitantActivity.Line("inspect", null, null, "inv_831d6252b1e8", Tr, id => id, type => type == "inv_831d6252b1e8" ? "Lehmschale" : Tr(VocabKeys.ObjectType(type)));
        Assert.Contains("Lehmschale", line, StringComparison.Ordinal);
        Assert.DoesNotContain("vocab.", line, StringComparison.Ordinal);

        // Without a rule (tests, tools) the vocabulary's - and an unknown key still reads as "something unknown".
        var plain = InhabitantActivity.Line("inspect", null, null, "inv_831d6252b1e8", Tr, id => id);
        Assert.DoesNotContain("vocab.", plain, StringComparison.Ordinal);
    }
}
