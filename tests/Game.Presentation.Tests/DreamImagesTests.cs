using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

public sealed class DreamImagesTests
{
    private static NightDreams Data() => ContractSerializer.Deserialize<LookNight>(
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "night.json"))).Dreams;

    private static NightItems Items(string session, params NightItem[] items)
    {
        var list = new NightItems { ContractVersion = ContractInfo.Version, Session = session, Phase = NightItemsPhase.Night };
        foreach (var item in items)
        {
            list.Items.Add(item);
        }

        return list;
    }

    private static NightItem Item(int seq, string job, JobKind kind, JobState state, string? type, string? image = null) =>
        new() { Seq = seq, JobId = job, Kind = kind, State = state, Inhabitant = "inh-000001", ObjectType = type, Image = image };

    private static List<DreamImage> Run(DreamImages dreams, double seconds, bool reduce = false)
    {
        IReadOnlyList<DreamImage> last = [];
        for (var t = 0.0; t < seconds; t += 0.1)
        {
            last = dreams.Update(0.1, reduce);
        }

        return [.. last];
    }

    [Fact]
    public void WhatWasLearnedInADoneJobAppearsAsTextsOnce()
    {
        // A1618 (B2683): facts of a done job, ids only; a running job shows none; the same page again adds nothing.
        var dreams = new DreamImages(Data());
        var running = Item(1, "j-1", JobKind.Question, JobState.Running, "pyrite");
        var done = Item(2, "j-1", JobKind.Question, JobState.Done, "pyrite");
        done.Learned = [new NightFact { Subject = "pyrite", Property = "hard", Value = true }, new NightFact { Subject = "pyrite", Property = "edible", Value = false }];
        dreams.Take(Items("s", running, done));
        dreams.Take(Items("s", done));
        var shown = new List<DreamImage>();
        for (var t = 0.0; t < 60; t += 0.1)
        {
            shown.AddRange(dreams.Update(0.1, false).Where(i => i.Learned is not null));
        }

        var facts = shown.Select(i => i.Learned!).Distinct().ToList();
        Assert.Equal(2, facts.Count);
        Assert.Contains(new DreamFact("inh-000001", "pyrite", "hard", true), facts);
        Assert.Contains(new DreamFact("inh-000001", "pyrite", "edible", false), facts);
    }

    [Fact]
    public void TheDreamOfADoneLookBackAppearsOnceAndStandsLonger()
    {
        // A1716 (B2776): the night scene shows the dream the service let through; a running job and a done one without a
        // dream show none; the dream stands for dream_hold_s instead of hold_s.
        var data = Data();
        Assert.True(data.ShowDreams);
        var dreams = new DreamImages(data);
        var running = Item(1, "j-1", JobKind.Review, JobState.Running, null);
        var done = Item(2, "j-1", JobKind.Review, JobState.Done, null);
        done.Dream = new NightDream { Text = "Ich laufe über den Strand.", Tone = "calm" };
        var quiet = Item(3, "j-2", JobKind.Review, JobState.Done, null);
        dreams.Take(Items("s", running, done, quiet));
        dreams.Take(Items("s", done));

        var seen = 0.0;
        DreamText? shown = null;
        for (var t = 0.0; t < 60; t += 0.1)
        {
            if (dreams.Update(0.1, false).SingleOrDefault(i => i.Dream is not null) is { } image)
            {
                shown = image.Dream;
                seen += 0.1;
            }
        }

        Assert.Equal(new DreamText("inh-000001", "Ich laufe über den Strand.", "calm"), shown);
        Assert.InRange(seen, data.FadeInS + data.DreamHoldS!.Value + data.FadeOutS - 0.25, data.FadeInS + data.DreamHoldS.Value + data.FadeOutS + 0.25);
        Assert.True(data.DreamHoldS > data.HoldS);
    }

    [Fact]
    public void ADreamInAnotherLanguageThanTheScreenStaysOut()
    {
        // Review GW2 #456: the player switched to English since the night's jobs went out - the German dream stays out.
        var dreams = new DreamImages(Data()) { Language = Locale.En };
        var german = Item(1, "j-1", JobKind.Review, JobState.Done, null);
        german.Dream = new NightDream { Text = "Ich laufe über den Strand.", Tone = "calm", Locale = Locale.De };
        var english = Item(2, "j-2", JobKind.Review, JobState.Done, null);
        english.Dream = new NightDream { Text = "I walk along the beach.", Tone = "calm", Locale = Locale.En };
        dreams.Take(Items("s", german, english));
        var texts = new HashSet<string>();
        for (var t = 0.0; t < 60; t += 0.1)
        {
            texts.UnionWith(dreams.Update(0.1, false).Where(i => i.Dream is not null).Select(i => i.Dream!.Text));
        }

        Assert.Equal(["I walk along the beach."], texts);
    }

    [Fact]
    public void AJobAboutAThingShowsItsSymbolOnceAndItsPictureWhenDone()
    {
        var dreams = new DreamImages(Data());
        dreams.Take(Items("s1", Item(1, "j-1", JobKind.Image, JobState.Queued, "flint"), Item(2, "j-1", JobKind.Image, JobState.Running, "flint")));
        var first = Assert.Single(Run(dreams, 0.2));
        Assert.Equal(("j-1", "flint", (string?)null), (first.JobId, first.ObjectType, first.ImageFile));

        dreams.Take(Items("s1", Item(3, "j-1", JobKind.Image, JobState.Done, "flint", "flint_7.png")));
        Run(dreams, 10);
        Assert.Equal(["j-1", "j-1"], dreams.Shown);
        Assert.Equal(3, dreams.Since);
    }

    [Fact]
    public void KindsWithoutAnAppearanceAndJobsWithoutAThingShowNothing()
    {
        var dreams = new DreamImages(Data());
        dreams.Take(Items("s1", Item(1, "j-1", JobKind.Dream, JobState.Queued, "flint"), Item(2, "j-2", JobKind.Question, JobState.Queued, null)));
        Assert.Empty(Run(dreams, 5));
        Assert.Empty(dreams.Shown);
    }

    [Fact]
    public void ImagesComeOneAfterTheOtherNeverMoreThanAllowedAndSoftly()
    {
        var data = Data();
        var dreams = new DreamImages(data);
        dreams.Take(Items("s1", [.. Enumerable.Range(1, 8).Select(i => Item(i, "j-" + i, JobKind.Question, JobState.Queued, "flint"))]));

        var starts = new List<double>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var previous = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var t = 0.0; t < 40; t += 0.05)
        {
            var now = dreams.Update(0.05, false);
            Assert.True(now.Count <= data.MaxAtOnce);
            foreach (var image in now)
            {
                if (seen.Add(image.Key))
                {
                    starts.Add(t);
                }

                // Soft: never a jump of more than a small step per frame, never above the brightness.
                Assert.True(Math.Abs(image.Alpha - previous.GetValueOrDefault(image.Key)) <= 0.12);
                Assert.True(image.Alpha <= data.Brightness + 1e-9);
                previous[image.Key] = image.Alpha;
            }
        }

        Assert.Equal(8, starts.Count);
        Assert.All(starts.Zip(starts.Skip(1)), pair => Assert.True(pair.Second - pair.First >= data.MinGapS - 0.051));

        // The protection bound (D637 R13): an image appearing and one fading are the changes of brightness;
        // with the least gap the data allows there are never more than three in any second.
        Assert.True(2 / data.MinGapS <= FlickerLimiter.AllowedChangesPerSecond);
    }

    [Fact]
    public void ANewServiceSessionStartsTheListOver()
    {
        var dreams = new DreamImages(Data());
        dreams.Take(Items("s1", Item(40, "j-1", JobKind.Question, JobState.Queued, "flint")));
        Assert.Equal(40, dreams.Since);
        // The page that reveals the new session was asked for with the old number: it is dropped and asked again.
        Assert.True(dreams.Take(Items("s2", Item(41, "j-50", JobKind.Question, JobState.Queued, "reed"))));
        Assert.Equal(0, dreams.Since);
        dreams.Take(Items("s2", Item(1, "j-9", JobKind.Question, JobState.Queued, "reed")));
        Assert.Equal(1, dreams.Since);
        Assert.Equal("j-9", Assert.Single(Run(dreams, 0.2)).JobId);
    }

    [Fact]
    public void AListFromBeforeTheServiceSwitchedToTheNightIsNotShown()
    {
        var dreams = new DreamImages(Data());
        var day = Items("s1", Item(1, "j-1", JobKind.Question, JobState.Queued, "flint"));
        day.Phase = NightItemsPhase.Day;
        Assert.False(dreams.Take(day));
        Assert.Empty(Run(dreams, 3));
        Assert.Equal(0, dreams.Since);
    }

    [Fact]
    public void ReduceMotionFadesSlowerAndPlacesStayOnScreenClearOfTheWords()
    {
        var data = Data();
        var dreams = new DreamImages(data);
        dreams.Take(Items("s1", Item(1, "j-1", JobKind.Question, JobState.Queued, "flint")));
        var slow = Assert.Single(Run(dreams, data.FadeInS, reduce: true));
        Assert.True(slow.Alpha < data.Brightness * 0.75);

        foreach (var key in Enumerable.Range(0, 500).Select(i => "job-" + i + "|symbol"))
        {
            var (x, y) = DreamImages.Place(key);
            Assert.InRange(x, 0.1, 0.9);
            Assert.InRange(y, 0.15, 0.85);
            Assert.False(y is > 0.42 and < 0.58 && x is > 0.3 and < 0.7);
            Assert.Equal((x, y), DreamImages.Place(key));
        }
    }

    [Fact]
    public void TheLastTakeSaysWhatThePageBroughtAndWhyNothingWasTaken()
    {
        // A3109: check runs read why the scene showed no dreams - a page of the day phase, a dream in another language.
        var dreams = new DreamImages(Data()) { Language = Locale.En };
        var day = Items("s1", Item(1, "j1", JobKind.Question, JobState.Queued, "apple"));
        day.Phase = NightItemsPhase.Day;
        Assert.False(dreams.Take(day));
        Assert.Equal("phase Day: 1 items not taken", dreams.LastTake);

        var review = Item(2, "j2", JobKind.Review, JobState.Done, null);
        review.Dream = new NightDream { Text = "Ich träume vom Meer.", Tone = "calm", Locale = Locale.De };
        dreams.Take(Items("s1", review));
        Assert.Equal("phase night: 1 items, 0 taken, 1 dreams in another language left out", dreams.LastTake);
    }

    [Fact]
    public void TwoDreamImagesNeverStandOnOnePlace()
    {
        // A3115 (L10605, D4482: Silo's and Elin's dreams lay over each other): every new one takes a free place.
        var data = Data();
        var dreams = new DreamImages(data);
        var items = new List<NightItem>();
        for (var i = 1; i <= 12; i++)
        {
            var review = Item(i, "review-" + i, JobKind.Review, JobState.Done, null);
            review.Dream = new NightDream { Text = "Ich träume vom Meer " + i + ".", Tone = "calm" };
            items.Add(review);
            items.Add(Item(100 + i, "q-" + i, JobKind.Question, JobState.Queued, "flint"));
        }

        dreams.Take(Items("s1", [.. items]));
        var most = 0;
        for (var t = 0.0; t < 120; t += 0.1)
        {
            var now = dreams.Update(0.1, false);
            most = Math.Max(most, now.Count);
            Assert.Equal(now.Count, now.Select(d => (d.X, d.Y)).Distinct().Count());
        }

        Assert.Equal(data.MaxAtOnce, most); // the test did fill the screen
    }

    [Fact]
    public void TheShippedPlacesKeepDreamTextsApartAndClearOfTheMiddleWords()
    {
        // A3115: enough places for the limit; at the reference size (1920x1080) two places in one row are at least a
        // dream text's width apart (three images, ShowDreams), and none lies on the words in the middle.
        var data = Data();
        var places = data.Places!.ToList();
        Assert.True(places.Count >= data.MaxAtOnce, "a place for every image on screen");
        var textWidth = 3.0 * data.SizePx;
        for (var i = 0; i < places.Count; i++)
        {
            Assert.False(places[i].Y is > 0.42 and < 0.58, $"place {i} lies on the words in the middle");
            for (var j = i + 1; j < places.Count; j++)
            {
                var sameRow = Math.Abs(places[i].Y - places[j].Y) * 1080 < 2.0 * data.SizePx;
                Assert.False(sameRow && Math.Abs(places[i].X - places[j].X) * 1920 < textWidth, $"places {i} and {j} would overlap");
            }
        }
    }

    [Theory]
    [InlineData("j-1|dream", "dream")]
    [InlineData("j-1|learned|0", "learned")]
    [InlineData("j-1|image", "picture")]
    [InlineData("j-1|symbol", "symbol")]
    public void TheKindOfAnImageComesFromItsKey(string key, string kind) => Assert.Equal(kind, DreamImages.KindOf(key));
}
