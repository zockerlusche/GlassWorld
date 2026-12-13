using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.Simulation.Tests;

/// <summary>A1384 (B5 R20/R38): the build quality is material x tool x skill x scatter, all factors from the data.</summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void ASharpToolInTheHandMakesABetterBuildThanEmptyHandsAndEachBuildScattersOnItsOwn()
    {
        var quality = ContractSerializer.Deserialize<BuildSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "build", "settings.json"))).Quality!;
        var (host, port, typeId) = Invented(36);
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().PlanJson is not null, 3000);
        var task = host.Inventions.Builds.Single();
        var builder = host.Inhabitants.Get(task.InhabitantId);

        builder.Held = null;
        var bare = host.Inventions.QualityFactor(task, quality, "obj-000900", 100);
        var stone = host.Objects.Spawn("flint", builder.Position);
        builder.Held = stone.Id;
        var sharp = host.Inventions.QualityFactor(task, quality, "obj-000900", 100);
        Assert.True(sharp > bare, $"a sharp stone ({sharp:0.000}) weighs more than empty hands ({bare:0.000})");
        Assert.Equal(sharp, host.Inventions.QualityFactor(task, quality, "obj-000900", 100));

        // Review GWTL #668: each build its own scatter (another thing, another tick), the same build the same.
        var scatters = Enumerable.Range(0, 8).Select(i => host.Inventions.QualityFactor(task, quality, $"obj-0009{i:00}", 100 + i)).ToList();
        Assert.True(scatters.Distinct().Count() > 1, "two builds of the same thing by the same builder can differ");
        Assert.Equal(scatters[3], host.Inventions.QualityFactor(task, quality, "obj-000903", 103));

        // Without the new data the skill alone decides (as before A1384).
        var plain = new BuildQuality { Skill = quality.Skill, Tiers = quality.Tiers };
        Assert.Equal(1.0, host.Inventions.QualityFactor(task, plain, "obj-000900", 100));
    }
}
