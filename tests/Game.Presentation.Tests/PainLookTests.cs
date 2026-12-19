using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3120: pain shows comic and calm - stars at the place, an ouch, a limp, a holding hand; never blood.</summary>
public sealed class PainLookTests
{
    private static readonly LookPain Data = Read<LookPain>("look", "pain.json");
    private static readonly LookFigures Figures = Read<LookFigures>("look", "figures.json");

    private static readonly string[] BodyParts =
        [.. System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "vocabulary", "body_parts.json")))
            .RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("id").GetString()!)];

    private static readonly string[] Limping = ["leg", "foot"];

    private static PainLook Look() => new(Data, BodyParts, [.. (Figures.Gestures ?? []).Select(g => g.Id)]);

    private static T Read<T>(params string[] path)
        where T : class =>
        ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([TestPaths.Root, "content", .. path])));

    [Fact]
    public void TheDataFitsEveryBodyPartAndItsGesturesExist()
    {
        var look = Look();
        Assert.Equal(BodyParts.Order(StringComparer.Ordinal), look.Data.Places.Select(p => p.Place).Order(StringComparer.Ordinal));
        Assert.Contains(look.Data.Places, p => p.Place == "head" && p.Gesture == "hold_head");
        Assert.Contains(look.Data.Places, p => p.Place == "belly" && p.Gesture == "hold_belly");
        Assert.All(look.Data.Places.Where(p => p.Limp), p => Assert.Contains(p.Place, Limping));
    }

    [Fact]
    public void BrokenDataIsRefused()
    {
        var gestures = (Figures.Gestures ?? []).Select(g => g.Id).ToList();
        Assert.Throws<InvalidDataException>(() => new PainLook(Data, [.. BodyParts, "tail"], gestures)); // a body part without a place
        Assert.Throws<InvalidDataException>(() => new PainLook(Data, BodyParts, ["scoop"])); // hold_head is unknown
    }

    [Fact]
    public void NothingHurtsNothingShows()
    {
        Assert.Same(PainMarks.None, Look().Marks([]));
        Assert.Same(PainMarks.None, Look().Marks(null));
        var weak = Look().Marks([new FeltPain("head", Data.Stars.AtLeast / 2)]);
        Assert.Empty(weak.Stars);
        Assert.Null(weak.Gesture);
    }

    [Fact]
    public void StarsCircleTheSorePlaceMoreForAStrongerPain()
    {
        var look = Look();
        var leg = look.Marks([new FeltPain("leg", 0.3)]);
        var star = Assert.Single(leg.Stars);
        Assert.Equal("leg", star.Place);
        Assert.Equal(Data.Places.Single(p => p.Place == "leg").HeightM, star.HeightM);
        Assert.Equal(Data.Stars.CopiesMin, PainLook.Copies(Data.Stars, Data.Stars.AtLeast));
        Assert.Equal(Data.Stars.CopiesMax, PainLook.Copies(Data.Stars, 1));
        Assert.True(PainLook.Copies(Data.Stars, 0.9) >= PainLook.Copies(Data.Stars, 0.2));

        // Several places: the strongest first, at most the data's number.
        var all = look.Marks([.. BodyParts.Select((b, i) => new FeltPain(b, 0.1 + (0.1 * i)))]);
        Assert.Equal(Data.Stars.MaxPlaces, all.Stars.Count);
        Assert.Equal(BodyParts[^1], all.Stars[0].Place);
    }

    [Fact]
    public void ALegOrFootLimpsAndTheHeadOrBellyIsHeld()
    {
        var look = Look();
        Assert.Equal(0.3, look.Marks([new FeltPain("foot", 0.3)]).Limp, 6);
        Assert.Equal(0, look.Marks([new FeltPain("hand", 0.9)]).Limp);
        Assert.Equal("hold_head", look.Marks([new FeltPain("head", 0.3)]).Gesture);
        Assert.Equal("hold_belly", look.Marks([new FeltPain("belly", 0.6), new FeltPain("head", 0.3)]).Gesture); // the strongest held place
        Assert.Null(look.Marks([new FeltPain("head", Data.Hold.AtLeast / 2)]).Gesture);
        Assert.Null(look.Marks([new FeltPain("arm", 0.9)]).Gesture);
    }

    [Fact]
    public void TheLimpSinksOnTheSoreStepOnlyAndReduceMotionStopsItAndTheStars()
    {
        var limp = Data.Limp;
        var quarter = 0.25 / limp.StepHz; // the middle of the sore step
        var (dip, tilt) = PainLook.LimpAt(limp, 1, quarter, reduceMotion: false);
        Assert.Equal(-limp.DipM, dip, 6);
        Assert.Equal(limp.TiltDeg, tilt, 6);
        Assert.Equal((0.0, 0.0), PainLook.LimpAt(limp, 1, 3 * quarter, reduceMotion: false)); // the good step walks straight
        Assert.Equal((0.0, 0.0), PainLook.LimpAt(limp, 1, quarter, reduceMotion: true));
        Assert.Equal((0.0, 0.0), PainLook.LimpAt(limp, 0, quarter, reduceMotion: false));

        var still = PainLook.StarAt(Data.Stars, 0, 3, 0, reduceMotion: true);
        Assert.Equal(still, PainLook.StarAt(Data.Stars, 0, 3, 1.7, reduceMotion: true));
        Assert.NotEqual(still, PainLook.StarAt(Data.Stars, 0, 3, 1.7, reduceMotion: false));
        var (x, z) = PainLook.StarAt(Data.Stars, 1, 3, 0.4, reduceMotion: false);
        Assert.Equal(Data.Stars.RadiusM, Math.Sqrt((x * x) + (z * z)), 6);
    }

    [Fact]
    public void OuchComesOnceWhenAPainBeginsThenRestsForTheCooldown()
    {
        var look = Look();
        var watch = new PainLook.OuchWatch(look);
        Assert.False(watch.Update([new FeltPain("arm", 0.5)], 0, first: true)); // a loaded world does not say ouch
        Assert.False(watch.Update([new FeltPain("arm", 0.4)], 1)); // easing is no new pain
        Assert.True(watch.Update([new FeltPain("arm", 0.4), new FeltPain("leg", 0.3)], 2));
        Assert.False(watch.Update([new FeltPain("arm", 0.4), new FeltPain("leg", 0.3)], 3));
        Assert.False(watch.Update([new FeltPain("hand", 0.3)], 4)); // within the cooldown
        Assert.True(watch.Update([new FeltPain("head", 0.3)], 4 + Data.Ouch.CooldownS));

        Assert.NotNull(look.OuchAt(0.1, reduceMotion: false));
        Assert.Null(look.OuchAt(Data.Ouch.Seconds, reduceMotion: false));
        Assert.Equal(0, look.OuchAt(Data.Ouch.Seconds / 2, reduceMotion: true)!.Value.RiseM);
    }

    [Fact]
    public void TheOuchHidesTheQuestionMarkWhileItStandsThere()
    {
        // A3123 (L10755, D4498): the ouch and an open question's mark stood at the same place above the head.
        Assert.True(Look().HidesQuestionMark);
        Assert.True(ScreenModel.QuestionMarkShown(puzzlingQuestions: 1, lies: false, ouchHidesIt: false));
        Assert.False(ScreenModel.QuestionMarkShown(puzzlingQuestions: 1, lies: false, ouchHidesIt: true));
        Assert.False(ScreenModel.QuestionMarkShown(puzzlingQuestions: 1, lies: true, ouchHidesIt: false));
        Assert.False(ScreenModel.QuestionMarkShown(puzzlingQuestions: 0, lies: false, ouchHidesIt: false));
    }

    [Fact]
    public void ItIsComicNeverRed()
    {
        // B2501: no blood - the stars are not a red, and nothing in the data names blood or a wound.
        var fill = Convert.FromHexString(Data.Stars.Fill.TrimStart('#'));
        Assert.False(fill[0] > 150 && fill[1] < 80 && fill[2] < 80, "stars must not look like blood");
        var text = File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "pain.json"));
        Assert.DoesNotContain("blood", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wound", text, StringComparison.OrdinalIgnoreCase);
    }
}
