using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Inventions;

namespace GlassWorld.Simulation.Tests;

/// <summary>A3217 follow-up (GWTL #54420): a building begun before remains were protected ends and nobody searches forever.</summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void ABuildingWhoseMaterialIsNowProtectedEndsAndNobodySearchesForIt()
    {
        // A world from before A3217 may hold a building whose plan names a body or a grave: the core marks that kind as
        // remains here (the life-end data do it in a real world). It lies in sight, but is never gathered, the knock does
        // not say it is in the world, and after the data's hours the builder gives up.
        var (host, port, typeId) = Invented(23, decisions: new EscalationPort(_ => null));
        var settings = ContractSerializer.Deserialize<BuildSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "build", "settings.json")));
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        var protectedType = NearbyTypes[^1];
        host.Inventions.IsRemains = thing => thing.TypeId == protectedType;
        var events = Record(host);
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().GaveUp, 3000 + (int)(settings.GiveUpAfterHours!.Value * perHour * 3));

        Assert.DoesNotContain(host.Inventions.Builds.Single().Gathered, m => m == protectedType);
        Assert.Contains(host.Objects.All, o => o.TypeId == protectedType);
        Assert.All(events.Where(e => e.Kind == InventionSystem.NeedsHelpEvent), e => Assert.NotEqual(InventionSystem.InWorld, e.Text));
        var failed = Assert.Single(events, e => e.Kind == InventionSystem.BuildFailed);
        Assert.Equal((typeId, InventionSystem.NoMaterial), (failed.TargetId, failed.Detail));
    }
}
