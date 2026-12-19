using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.Audio;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// Spatial sound (B2512, Spec 33 acceptance 8): a source gets quieter with distance, is silent beyond
/// its range, and zoom changes the hearing range; the voice budget keeps the nearest sounds.
/// </summary>
public sealed class MixTests
{
    private static readonly string MixJson = File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "mix.json"));
    private static readonly SoundMixer Mixer = SoundMixer.FromJson(MixJson);
    private static readonly SoundLibrary Library = SoundLibrary.FromJson(
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "sound_map.json")),
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "synth_recipes.json")));

    public static TheoryData<MixBusId> SpatialBuses => [MixBusId.Ambience, MixBusId.Animals, MixBusId.Voices, MixBusId.Effects];

    [Theory]
    [MemberData(nameof(SpatialBuses))]
    public void SourceGetsQuieterWithDistanceAndIsSilentBeyondItsRange(MixBusId bus)
    {
        var silent = Mixer.SilentDistance(bus, 0.5);
        var previous = 1.0;
        for (var d = 0.0; d <= silent * 1.5; d += silent / 50)
        {
            var gain = Mixer.Gain(bus, d, 0.5);
            Assert.True(gain <= previous + 1e-12, $"{bus}: louder at {d:0.0} m");
            previous = gain;
        }

        Assert.Equal(1, Mixer.Gain(bus, 0, 0.5));
        Assert.Equal(0, Mixer.Gain(bus, silent, 0.5));
        Assert.Equal(0, Mixer.Gain(bus, silent * 3, 0.5));
        Assert.Equal(SoundMixer.SilentDb, SoundMixer.ToDb(Mixer.Gain(bus, silent * 3, 0.5)));
    }

    [Theory]
    [MemberData(nameof(SpatialBuses))]
    public void ZoomingOutWidensTheHearingRange(MixBusId bus)
    {
        var nearRange = Mixer.SilentDistance(bus, 0);
        var farRange = Mixer.SilentDistance(bus, 1);
        Assert.True(farRange > nearRange);
        var d = (nearRange + farRange) / 2;
        Assert.Equal(0, Mixer.Gain(bus, d, 0));
        Assert.True(Mixer.Gain(bus, d, 1) > 0);
    }

    [Theory]
    [InlineData(MixBusId.Music)]
    [InlineData(MixBusId.Master)]
    public void NonSpatialBusesIgnoreDistance(MixBusId bus) => Assert.Equal(1, Mixer.Gain(bus, 10_000, 0.5));

    [Fact]
    public void MusicAmbienceAndAnimalCallsAreOffUntilReplaced()
    {
        // W1699: ambience and animal calls are off until replaced; voices, effects and the master stay. The music is
        // replaced by the pieces Marcel chose (A1517, F5576), so its bus is on.
        var buses = JsonNode.Parse(MixJson)!["buses"]!.AsArray();
        var off = buses.Where(b => (bool?)b!["off"] == true).Select(b => (string)b!["id"]!).ToList();
        Assert.Equal(["ambience", "animals"], off);
    }

    [Fact]
    public void BrokenRangeIsRejected()
    {
        var mix = JsonNode.Parse(MixJson)!;
        mix["buses"]!.AsArray().First(b => (string)b!["id"]! == "effects")!["silent_m"] = 1;
        Assert.Throws<InvalidDataException>(() => SoundMixer.FromJson(mix.ToJsonString()));
    }

    [Fact]
    public void DirectorPlaysActionStartsAndSkipsInaudibleOnes()
    {
        var director = new SoundDirector(Library, Mixer);
        var positions = new Dictionary<string, Position>(StringComparer.Ordinal) { ["inh-1"] = new(1, 0), ["inh-2"] = new(5000, 0) };
        var events = new[]
        {
            new WorldEvent(InhabitantsSystem.ActionStarted, 10, "inh-1", "eat", null),
            new WorldEvent(InhabitantsSystem.ActionStarted, 10, "inh-2", "eat", null),
            new WorldEvent(InhabitantsSystem.ActionFinished, 10, "inh-1", "eat", null),
        };
        var plan = director.Plan(events, positions, new Position(0, 0), 0.5, new Dictionary<MixBusId, int>());
        var request = Assert.Single(plan);
        Assert.Equal("action.eat", request.SoundId);
        Assert.Equal(new Position(1, 0), request.Position);

        // A1719 (D1112 #7): the run trace line says who made it, which sound, what made it and when.
        Assert.Equal(("inh-1", "eat", 10L), (request.Source, request.Cause, request.Tick));
        var fields = SoundDirector.TraceFields(request);
        Assert.Equal(("inh-1", "action.eat", "eat", "effects"), (fields["source"], fields["sound"], fields["cause"], fields["bus"]));
    }

    [Fact]
    public void SingingIsHeardAsACalmWordlessHum()
    {
        // A3132 (A1391 rest 2: "sing is still"): sing (R13) plays its own sound from the data - a soft wordless humming
        // melody (MOSS, MIT, LICENSES.md), shipped with the game.
        var director = new SoundDirector(Library, Mixer);
        var positions = new Dictionary<string, Position>(StringComparer.Ordinal) { ["inh-1"] = new(1, 0) };
        var plan = director.Plan([new WorldEvent(InhabitantsSystem.ActionStarted, 10, "inh-1", "sing", null)], positions, new Position(0, 0), 0.5, new Dictionary<MixBusId, int>());
        var request = Assert.Single(plan);
        Assert.Equal("action.sing", request.SoundId);

        var library = JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "sound", "library.json")))!;
        var sing = library["sounds"]!.AsArray().Single(s => (string?)s!["id"] == "action.sing")!;
        var origin = (string)sing["origin"]!;
        Assert.Contains(library["origins"]!.AsArray(), s => (string?)s!["id"] == origin && (string?)s["license"] is "MIT" or "CC0-1.0" or "Apache-2.0");
        var file = sing["files"]!.AsArray().Single()!;
        Assert.Contains("wordless humming", (string)file["prompt"]!, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(TestPaths.Root, "game", "assets", "sound", "base", (string)file["file"]!)));
    }

    [Fact]
    public void VoiceBudgetKeepsTheNearest()
    {
        var director = new SoundDirector(Library, Mixer);
        var budget = Mixer.Bus(MixBusId.Effects).MaxVoices;
        var positions = Enumerable.Range(0, budget + 10).ToDictionary(i => $"inh-{i}", i => new Position(i * 0.5, 0), StringComparer.Ordinal);
        var events = positions.Keys.Select(id => new WorldEvent(InhabitantsSystem.ActionStarted, 5, id, "drink", null));
        var plan = director.Plan(events, positions, new Position(0, 0), 0.5, new Dictionary<MixBusId, int> { [MixBusId.Effects] = 2 });
        Assert.Equal(budget - 2, plan.Count);
        Assert.True(plan.Max(p => p.Position.X) < positions.Values.Max(p => p.X));
    }

    [Fact]
    public void WhileFollowingNothingBeyondThePicturesReachIsHeard()
    {
        // B2605, B8 R7: the camera follows an inhabitant; what lies outside the picture is silent.
        var mixer = SoundMixer.FromJson(MixJson);
        var silent = mixer.SilentDistance(MixBusId.Ambience, 0.5);
        var limit = silent / 4;
        Assert.True(mixer.Gain(MixBusId.Ambience, limit * 2, 0.5) > 0);

        mixer.HearingLimitM = limit;

        Assert.Equal(0, mixer.Gain(MixBusId.Ambience, limit * 2, 0.5));
        Assert.Equal(0, mixer.Gain(MixBusId.Ambience, limit, 0.5));
        Assert.True(mixer.Gain(MixBusId.Ambience, limit / 10, 0.5) > 0);
        Assert.Equal(limit, mixer.SilentDistance(MixBusId.Ambience, 0.5), 6);

        // It fades out towards the edge, no hard cut (review GW1 #274).
        var nearEdge = mixer.Gain(MixBusId.Ambience, limit * 0.95, 0.5);
        Assert.InRange(nearEdge, 0.0001, 0.5);
        Assert.True(mixer.Gain(MixBusId.Ambience, limit * 0.5, 0.5) > nearEdge);

        // A limit beyond the bus's own range changes nothing; without one the range is the bus's again.
        mixer.HearingLimitM = silent * 3;
        Assert.Equal(silent, mixer.SilentDistance(MixBusId.Ambience, 0.5), 6);
        mixer.HearingLimitM = null;
        Assert.True(mixer.Gain(MixBusId.Ambience, limit * 2, 0.5) > 0);
    }

    [Fact]
    public void VariantStaysWithinTheRecipeVariants()
    {
        var director = new SoundDirector(Library, Mixer);
        var positions = new Dictionary<string, Position>(StringComparer.Ordinal) { ["inh-1"] = new(1, 0) };
        var variants = Library.Recipe("action.drink").Variants;
        var seen = Enumerable.Range(0, 200)
            .Select(t => director.Plan([new WorldEvent(InhabitantsSystem.ActionStarted, t, "inh-1", "drink", null)], positions, new Position(0, 0), 0.5, new Dictionary<MixBusId, int>())[0].Variant)
            .ToHashSet();
        Assert.All(seen, v => Assert.InRange(v, 0, variants - 1));
        Assert.Equal(variants, seen.Count);
    }

    [Fact]
    public void AKnockAtTheGlassSoundsAtTheGlassWhereverTheCameraIs()
    {
        // B8 R17 (B2608): its own glass sound, not tied to a place in the world - the knock is meant for the player.
        var director = new SoundDirector(Library, Mixer);
        var knock = new WorldEvent(Simulation.Player.MailboxSystem.MailArrived, 7, "inh-1", null, "mail-1") { Detail = Simulation.Player.MailboxSystem.KnockKind };
        var other = new WorldEvent(Simulation.Player.MailboxSystem.MailArrived, 7, "inh-2", null, "mail-2") { Detail = "gift" };

        var signal = Assert.Single(director.Signals([knock, other, new WorldEvent(InhabitantsSystem.ActionStarted, 7, "inh-1", "eat", null)]));

        Assert.Equal("signal.knock_glass", signal.SoundId);
        Assert.Equal(Library.ForSignal(SoundForSignalSignal.Knock), signal.SoundId);
        Assert.Equal(("inh-1", Simulation.Player.MailboxSystem.KnockKind, 7L), (signal.Source, signal.Cause, signal.Tick)); // A1719: who knocked
        Assert.InRange(signal.Variant, 0, Library.Recipe(signal.SoundId).Variants - 1);
        Assert.Equal(signal.Variant, Assert.Single(director.Signals([knock])).Variant);
        Assert.Empty(director.Plan([knock], new Dictionary<string, Position>(StringComparer.Ordinal) { ["inh-1"] = new(1, 0) }, new Position(0, 0), 0.5, new Dictionary<MixBusId, int>()));
    }

    [Fact]
    public void SameEventGivesTheSameVariant()
    {
        var director = new SoundDirector(Library, Mixer);
        var positions = new Dictionary<string, Position>(StringComparer.Ordinal) { ["inh-1"] = new(1, 0) };
        var e = new[] { new WorldEvent(InhabitantsSystem.ActionStarted, 42, "inh-1", "drink", null) };
        var none = new Dictionary<MixBusId, int>();
        Assert.Equal(director.Plan(e, positions, new Position(0, 0), 0.5, none)[0].Variant, director.Plan(e, positions, new Position(0, 0), 0.5, none)[0].Variant);
    }

    [Fact]
    public void WalkingRustlesOnlyThroughPlantsAndStepsOnTheGroundElsewhere()
    {
        // A1515 (B2608, W1741): every sound has a visible cause - no rustling on sand, rock or snow.
        var director = new SoundDirector(Library, Mixer);
        var positions = new Dictionary<string, Position>(StringComparer.Ordinal) { ["inh-1"] = new(1, 0) };
        var walk = new[] { new WorldEvent(InhabitantsSystem.ActionStarted, 10, "inh-1", "wander", null) };
        string? On(string? biome, long snowMm) =>
            director.Plan(walk, positions, new Position(0, 0), 0.5, new Dictionary<MixBusId, int>(), null, _ => Library.SurfaceAt(biome, snowMm)).SingleOrDefault()?.SoundId;

        Assert.Equal("action.rustle", On("meadow", 0));
        Assert.Equal("step.sand", On("beach_sea", 0));
        Assert.Equal("step.rock", On("rocks_hills", 0));
        Assert.Equal("step.snow", On("meadow", Library.Map.Underfoot!.SnowFromMm!.Value));
        Assert.Equal("step.water", On("freshwater", Library.Map.Underfoot.SnowFromMm.Value)); // a stream in winter stays a stream
        Assert.Equal("action.rustle", On(null, 0)); // nothing known under the feet: its own sound
        Assert.Equal("action.eat", Library.ForAction("eat", "sand")); // an action without only_on sounds everywhere
    }

    [Fact]
    public void EveryBiomeAndSurfaceUnderfootIsKnown()
    {
        var biomes = ContractSerializer.Deserialize<BiomeTable>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "world", "biomes.json"))).Biomes.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var surfaces = Library.Map.Surfaces.Select(s => s.Surface).ToHashSet(StringComparer.Ordinal);
        var underfoot = Library.Map.Underfoot!;
        Assert.Equal(biomes, underfoot.Biomes.Select(b => b.Biome).ToHashSet(StringComparer.Ordinal));
        Assert.All(underfoot.Biomes, b => Assert.Contains(b.Surface, surfaces));
        Assert.Contains(underfoot.SnowSurface!, surfaces);
        Assert.All(Library.Map.Actions.Where(a => a.OnlyOn is not null).SelectMany(a => a.OnlyOn!), s => Assert.Contains(s, surfaces));
    }
}
