using System.Collections.Frozen;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1394 part 5 (A3158, B2466 12+): a closed door before a birth and the light of the birth.</summary>
public sealed class BirthLookTests
{
    private static readonly WorldObject Niche = new("obj-niche", "rock_niche", new Position(10, 10));
    private static readonly WorldObject Hut = new("obj-hut", "hut", new Position(40, 10));
    private static readonly WorldObject Stone = new("obj-stone", "stone", new Position(11, 10));

    private static bool IsShelter(string type) => type is "rock_niche" or "hut";

    [Fact]
    public void OneWhoRetreatedNearAShelterIsBehindItsClosedDoorTheOthersAreNot()
    {
        var a = Someone("inh-000001", new Position(11.5, 10));
        var b = Someone("inh-000002", new Position(10, 12));
        var other = Someone("inh-000003", new Position(10.5, 10)); // there, but did not retreat
        var doors = ShelterDoors.Plan(["inh-000002", "inh-000001"], [a, b, other], [Stone, Niche, Hut], IsShelter, 3);
        var door = Assert.Single(doors);
        Assert.Equal("obj-niche", door.ShelterId);
        Assert.Equal(["inh-000001", "inh-000002"], door.Hidden);
        Assert.Equal((11.5, 10, 1.0, 0.0), (door.AtX, door.AtZ, door.FacingX, door.FacingZ)); // the first one's place, away from the shelter
    }

    [Fact]
    public void NoDoorAwayFromAShelterOrForOneWhoIsGone()
    {
        var far = Someone("inh-000001", new Position(20, 10));
        Assert.Empty(ShelterDoors.Plan(["inh-000001", "inh-000009"], [far], [Niche, Hut, Stone], IsShelter, 3));
        Assert.Empty(ShelterDoors.Plan([], [far], [Niche], IsShelter, 3)); // the birth came: nobody retreated any more
    }

    [Fact]
    public void TheLightOfABirthTurnsTowardsTheNightStaysAndComesBackAndAPauseHoldsIt()
    {
        var data = new LookBirthNight { FadeInS = 2, HoldS = 1, FadeOutS = 2, Weight = 0.8 };
        var light = new BirthNight(data);
        light.Update(1);
        Assert.Equal(0, light.Weight); // nothing before a birth
        light.Start();
        light.Update(1);
        Assert.InRange(light.Weight, 0.3, 0.5);
        Assert.True(light.Holds);
        light.Update(0); // paused
        Assert.InRange(light.Weight, 0.3, 0.5);
        light.Update(1.5);
        Assert.Equal(0.8, light.Weight, 6);
        Assert.True(light.Holds); // the door stays as it was while it is dark
        light.Start(); // a second birth while it runs starts nothing anew
        light.Update(1);
        Assert.False(light.Holds);
        Assert.InRange(light.Weight, 0.3, 0.79);
        light.Update(5);
        Assert.Equal(0, light.Weight);
        Assert.False(light.Running);
    }

    [Fact]
    public void TheDataHaveADoorForTheShelterOfTheWorldAndACalmBirthLight()
    {
        var objects = ContractSerializer.Deserialize<LookObjects>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "objects.json")));
        var palette = ContractSerializer.Deserialize<LookPalette>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "palette.json")));
        var daylight = ContractSerializer.Deserialize<LookDaylight>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "daylight.json")));
        var door = Assert.IsType<ObjectShelterDoor>(objects.ShelterDoor);
        Assert.Contains(palette.Colors, c => c.Id == door.Color);
        Assert.Contains(objects.Visuals, v => v.Types.Contains("rock_niche") && v.Niche is not null); // the world's shelter has an opening
        var light = Assert.IsType<LookBirthNight>(daylight.BirthNight);
        Assert.True(light.FadeInS >= 1 && light.FadeOutS >= 1, "the light of a birth changes softly, never at once (B2472)");
    }

    private static InhabitantSnapshot Someone(string id, Position at) =>
        new(id, "female", at, FrozenDictionary<string, double>.Empty, FrozenDictionary<string, double>.Empty, FrozenDictionary<string, double>.Empty, 1, false, null, null, []);
}
