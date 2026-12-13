using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.Simulation.Tests;

/// <summary>A1384 (B5 R20/R38): the build quality is material x tool x skill x scatter, all factors from the data.</summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void ASharpToolInTheHandMakesABetterBuildThanEmptyHandsAndTheScatterIsFixed()
    {
        var quality = ContractSerializer.Deserialize<BuildSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "build", "settings.json"))).Quality!;
        var (host, port, typeId) = Invented(36);
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().PlanJson is not null, 3000);
        var task = host.Inventions.Builds.Single();
        var builder = host.Inhabitants.Get(task.InhabitantId);

        builder.Held = null;
        var bare = host.Inventions.QualityFactor(task, quality);
        var stone = host.Objects.Spawn("flint", builder.Position);
        builder.Held = stone.Id;
        var sharp = host.Inventions.QualityFactor(task, quality);
        Assert.True(sharp > bare, $"a sharp stone ({sharp:0.000}) weighs more than empty hands ({bare:0.000})");
        Assert.Equal(sharp, host.Inventions.QualityFactor(task, quality));

        // Without the new data the skill alone decides (as before A1384).
        var plain = new BuildQuality { Skill = quality.Skill, Tiers = quality.Tiers };
        Assert.Equal(1.0, host.Inventions.QualityFactor(task, plain));
    }
}
