using GlassWorld.Contracts;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3239 (GWTL #54985 (1)): eyes closed asleep and after death, open again on waking; without the data they only blink.</summary>
public sealed class ClosedEyesTests
{
    private static readonly FigureClosedEyes Both = new() { Asleep = true, Departed = true };

    [Fact]
    public void AsleepTheEyesAreClosedAndTheyOpenAsItWakes()
    {
        Assert.True(ClosedEyes.Shut(Both, asleep: true, departed: false));
        Assert.False(ClosedEyes.Shut(Both, asleep: false, departed: false));
    }

    [Fact]
    public void OneWhoDiedKeepsItsEyesClosedOneWhoIsDyingDoesNot()
    {
        Assert.True(ClosedEyes.Shut(Both, asleep: false, departed: true));
        Assert.False(ClosedEyes.Shut(Both, asleep: false, departed: false)); // the dying keep their normal face until the death
    }

    [Fact]
    public void OnlyWhatTheDataSaysAndWithoutDataTheEyesBlink()
    {
        Assert.False(ClosedEyes.Shut(null, asleep: true, departed: true));
        Assert.False(ClosedEyes.Shut(new FigureClosedEyes { Asleep = false, Departed = true }, asleep: true, departed: false));
        Assert.True(ClosedEyes.Shut(new FigureClosedEyes { Asleep = false, Departed = true }, asleep: false, departed: true));
    }

    [Fact]
    public void TheShippedDataClosesTheEyesAsleepAndDeparted()
    {
        var figures = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<LookFigures>(
            File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")));
        Assert.True(figures.ClosedEyes is { Asleep: true, Departed: true });
    }
}
