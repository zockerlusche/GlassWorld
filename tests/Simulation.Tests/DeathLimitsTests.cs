using System.Text.Json.Nodes;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2795 (TH141, B2484, F5765): the death rule's youth-protection limits as data values with a floor in the contract -
/// a life ends only after days of fading, never suddenly, whatever the age curve says; babies and toddlers never; the age
/// way never reaches a child, a youth or an adult. The rule itself and its other limits (one place, no accident, a child
/// under the same rule, neglect switched off) are in DeathRuleTests (A1392).
/// </summary>
public sealed class DeathLimitsTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void NoLifeEndsAfterFewerDaysThanTheFloorWhateverTheDataSays()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        var death = host.Content.Death!;
        death.NeglectEndsLife = true;
        death.FadingDaysUntilDeath = 1; // the data would end a life after one day - the floor holds
        var model = host.Content.InhabitantModel;
        var old = new Inhabitant("inh-000001", "female", 25, new Position(3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "elder",
        };
        host.Inhabitants.Add(old);
        old.BornTick = host.World.Tick - (long)Math.Round(65 * host.Aging!.TicksPerYear); // old, so the curve shortens most

        Assert.Equal(death.MinDaysUntilDeath, host.LifeEnd!.DaysUntilDeath(old, host.World.Tick), 9);
        var hour = host.World.Calendar.Settings.TicksPerHour;
        var floor = death.MinDaysUntilDeath * host.World.Calendar.TicksPerDay;
        Fade(host, old, floor - (2 * hour));
        Assert.True(host.Inhabitants.TryGet(old.Id, out _), "never suddenly: alive before the floor's days");
        Fade(host, old, 3 * hour);
        Assert.False(host.Inhabitants.TryGet(old.Id, out _), "after the floor's days of fading the rule goes on as before");
    }

    [Fact]
    public void TheShippedDataKeepTheLimits()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        var death = host.Content.Death!;
        var phases = host.Content.Aging!.Phases.OrderBy(p => p.FromYears).ToList();

        Assert.True(death.MinDaysUntilDeath >= 2, "days, never suddenly (B2484)");
        Assert.Contains("baby", death.NeverStages);
        Assert.Contains("toddler", death.NeverStages);
        Assert.All(phases.Where(p => p.Decides == false), p => Assert.Contains(p.Id, death.NeverStages));

        // The age way begins no sooner than the last life stage: it never reaches a child, a youth or an adult.
        Assert.True(death.Age!.FromYears >= phases[^1].FromYears, $"age way from {death.Age.FromYears}, last stage from {phases[^1].FromYears}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public void TheContractRefusesAFloorBelowTwoDays(int? floor)
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "life", "death.json")))!.AsObject();
        Assert.Empty(ContractValidator.Validate("life-death", data.ToJsonString()));
        if (floor is { } days)
        {
            data["min_days_until_death"] = days;
        }
        else
        {
            data.Remove("min_days_until_death");
        }

        Assert.NotEmpty(ContractValidator.Validate("life-death", data.ToJsonString()));
    }

    [Theory]
    [InlineData("baby")]
    [InlineData("toddler")]
    public void DeathDataThatDropABabyOrToddlerStageAreRefusedOnLoading(string stage)
    {
        // The schema's contains is checked by the content check (Python); the core refuses it on loading as well, from the data:
        // every life phase that does not decide must be a never stage (F5765).
        var directory = Path.Combine(Path.GetTempPath(), "gw-death-limits-" + Guid.NewGuid().ToString("N"));
        try
        {
            Copy(ContentDirectory, directory);
            var path = Path.Combine(directory, "life", "death.json");
            var data = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            data["never_stages"] = new JsonArray([.. data["never_stages"]!.AsArray().Select(n => n!.GetValue<string>()).Where(s => s != stage).Select(s => (JsonNode?)JsonValue.Create(s))]);
            File.WriteAllText(path, data.ToJsonString());
            var error = Assert.Throws<InvalidDataException>(() => ContentSet.Load(directory));
            Assert.Contains($"life stage '{stage}' does not decide", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Copy(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }

        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }

    private static void Fade(SimulationHost host, Inhabitant who, long ticks)
    {
        for (var t = 0; t < ticks; t++)
        {
            if (host.Inhabitants.TryGet(who.Id, out _))
            {
                who.WillToLive = 0.05; // below fading_below
            }

            host.World.Step();
        }
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
