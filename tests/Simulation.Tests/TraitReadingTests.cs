using System.Text.Json;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2049 (Invariant 18, TH171, D1532): every character trait acts in the core through the data - at least two readings each,
/// and two inhabitants with mirrored traits behave measurably differently without any AI. Diligence is gone (B2873 E6).
/// </summary>
public sealed class TraitReadingTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void EveryTraitOfTheModelIsReadAtLeastTwiceByTheDataAndDiligenceIsGone()
    {
        // Every object in content/ with a "trait" naming a trait is one reading the core takes (utility weights, mood drivers,
        // repetition, passing, place memory, ideas, leisure, reading).
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Count(doc.RootElement, counts);
        }

        var traits = Content.Value.InhabitantModel.Start.Traits.Select(t => t.Id).ToList();
        Assert.DoesNotContain("diligence", traits);
        Assert.Equal(8, traits.Count);
        foreach (var trait in traits)
        {
            Assert.True(counts.GetValueOrDefault(trait) >= 2, $"trait '{trait}' is read {counts.GetValueOrDefault(trait)} time(s) by the data");
        }
    }

    [Fact]
    public void StartSkillsCookingHealingReadingAndWritingAreZero()
    {
        foreach (var skill in Content.Value.InhabitantModel.Skills.Where(s => s.Id is "cooking" or "healing" or "reading" or "writing"))
        {
            Assert.Equal(0, skill.StartLevelMin);
            Assert.Equal(0, skill.StartLevelMax);
        }
    }

    [Fact]
    public void TwoInhabitantsWithMirroredTraitsBehaveMeasurablyDifferentWithoutAnAi()
    {
        var content = Content.Value;
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = content.Knowledge,
        };
        world.Add(objects);
        inhabitants.SpawnStartInhabitants(world, [new(0, 0), new(1, 0), new(60, 60), new(-60, -60)]);
        var low = inhabitants.Get("inh-000001");
        var high = inhabitants.Get("inh-000002");
        foreach (var trait in content.InhabitantModel.Start.Traits.Select(t => t.Id))
        {
            low.Traits[trait] = 0.1;
            high.Traits[trait] = 0.9;
        }

        // Patience: hungry the same, the impatient one grows frustrated faster.
        foreach (var who in new[] { low, high })
        {
            who.Needs["hunger"] = 0.1;
            who.Moods["frustration"] = 0;
            who.Activity = new Activity("idle", null, who.Position, 1_000_000);
        }

        world.Add(inhabitants);
        world.Run(world.Calendar.Settings.TicksPerHour);
        Assert.True(low.Moods["frustration"] > high.Moods["frustration"], $"{low.Moods["frustration"]:0.000} vs {high.Moods["frustration"]:0.000}");

        // Kindness: a belief just below the threshold is passed on by the kind teller only.
        var teach = content.Knowledge.Passing.First(p => p.Action == "teach");
        var sure = content.Knowledge.MinTellerConfidence * 0.9;
        var listener = inhabitants.Get("inh-000003");
        foreach (var teller in new[] { low, high })
        {
            teller.Beliefs.Set("apple", "edible", true, sure, KnowledgeSources.Experienced, null, 0);
        }

        Assert.Null(InhabitantsSystem.PassableBelief(content.Knowledge, low, listener, teach.Action));
        Assert.NotNull(InhabitantsSystem.PassableBelief(content.Knowledge, high, listener, teach.Action));
    }

    private static void Count(JsonElement element, SortedDictionary<string, int> counts)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == "trait" && property.Value.ValueKind == JsonValueKind.String)
                    {
                        var id = property.Value.GetString()!;
                        counts[id] = counts.GetValueOrDefault(id) + 1;
                    }
                    else
                    {
                        Count(property.Value, counts);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Count(item, counts);
                }

                break;
        }
    }
}
