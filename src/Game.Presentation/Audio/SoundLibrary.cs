using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.Presentation.Audio;

/// <summary>
/// Resolves what sounds for an event (B8 R2) and renders the retro fallback on demand with a bounded
/// cache (B8 R3). Sound is presentation only; nothing here changes the simulation.
/// </summary>
public sealed class SoundLibrary
{
    private readonly Dictionary<string, SynthRecipe> _recipes;
    private readonly Dictionary<(string Id, int Variant, ulong WorldSeed), short[]> _cache = [];
    private readonly Queue<(string Id, int Variant, ulong WorldSeed)> _cacheOrder = new();
    private readonly int _cacheLimit;

    private SoundLibrary(SoundMap map, SynthRecipes recipes, int cacheLimit)
    {
        Map = map;
        Recipes = recipes;
        _recipes = recipes.Recipes.ToDictionary(r => r.Id, StringComparer.Ordinal);
        _cacheLimit = cacheLimit;
    }

    /// <summary>The sound map.</summary>
    public SoundMap Map { get; }

    /// <summary>The recipe file.</summary>
    public SynthRecipes Recipes { get; }

    /// <summary>Sample rate of all rendered sounds.</summary>
    public int SampleRate => (int)Recipes.SampleRate;

    /// <summary>
    /// Loudness target of the base library (content/sound/library.json); when set, rendered sounds are
    /// normalised to it like the library files, so synth and files play at the same level (GW1 review
    /// #62 K1). Ambience sounds use the loop target, all others the single-sound target.
    /// </summary>
    public LibraryTarget? Loudness { get; init; }

    /// <summary>Parses and validates both files.</summary>
    public static SoundLibrary FromJson(string soundMapJson, string recipesJson, int cacheLimit = 256, LibraryTarget? loudness = null)
    {
        var library = new SoundLibrary(ContractSerializer.Deserialize<SoundMap>(soundMapJson), ContractSerializer.Deserialize<SynthRecipes>(recipesJson), cacheLimit) { Loudness = loudness };
        var problems = library.MissingRecipes();
        return problems.Count == 0 ? library : throw new InvalidDataException("sounds without recipe: " + string.Join(", ", problems));
    }

    /// <summary>Sound id for an action, or null if the action is silent by data.</summary>
    public string? ForAction(string action) => Map.Actions.FirstOrDefault(a => a.Action == action)?.Sound;

    /// <summary>Sound id for a signal to the player (B8 R17: knock at the glass), or null if silent or not in the data.</summary>
    public string? ForSignal(SoundForSignalSignal signal) => Map.Signals?.FirstOrDefault(s => s.Signal == signal)?.Sound;

    /// <summary>The sound of a surface under the feet (step.grass …), or null.</summary>
    public string? ForSurface(string surface) => Map.Surfaces.FirstOrDefault(s => string.Equals(s.Surface, surface, StringComparison.Ordinal))?.Sound;

    /// <summary>
    /// A1515 (B2608): the surface under the feet - snow from the data's depth, else the biome's surface; null without
    /// underfoot data or for a biome without one.
    /// </summary>
    public string? SurfaceAt(string? biome, long snowMm)
    {
        if (Map.Underfoot is not { } underfoot)
        {
            return null;
        }

        var surface = biome is null ? null : underfoot.Biomes.FirstOrDefault(b => string.Equals(b.Biome, biome, StringComparison.Ordinal))?.Surface;
        // Snow lies on the ground, not on the water (review GW4 #484: the island has one snow depth).
        var snowFree = surface is not null && underfoot.SnowNotOn?.Contains(surface, StringComparer.Ordinal) == true;
        return underfoot.SnowFromMm is { } from && underfoot.SnowSurface is { } snow && snowMm >= from && !snowFree ? snow : surface;
    }

    /// <summary>
    /// A1515 (B2608, W1741): an action's sound where it is done - an action that sounds only on some surfaces (rustling
    /// through plants) plays the surface's own sound elsewhere; with no surface known, its own sound.
    /// </summary>
    public string? ForAction(string action, string? surface)
    {
        if (Map.Actions.FirstOrDefault(a => string.Equals(a.Action, action, StringComparison.Ordinal)) is not { } entry)
        {
            return null;
        }

        return surface is null || entry.OnlyOn is not { Count: > 0 } only || only.Contains(surface, StringComparer.Ordinal) ? entry.Sound : ForSurface(surface);
    }

    /// <summary>Animals that can be heard in a biome, season and time of day (B2481 data table).</summary>
    public IReadOnlyList<SoundForAnimal> AudibleAnimals(string biome, string season, string timeOfDay) =>
        [.. Map.Animals.Where(a => a.Biomes.Contains(biome) && a.Seasons.Contains(season) && a.TimesOfDay.Contains(timeOfDay))];

    /// <summary>Every sound id the map uses.</summary>
    public IEnumerable<string> UsedSoundIds() =>
        Map.Actions.Select(a => a.Sound).OfType<string>()
            .Concat(Map.Surfaces.Select(s => s.Sound))
            .Concat(Map.Weather.Select(w => w.Sound))
            .Concat(Map.Ambience.Select(a => a.Sound))
            .Concat(Map.Animals.Select(a => a.Sound))
            .Concat((Map.Signals ?? []).Select(s => s.Sound).OfType<string>())
            .Distinct(StringComparer.Ordinal);

    /// <summary>Sound ids used by the map that have no retro recipe (must be empty: every sound has a fallback).</summary>
    public IReadOnlyList<string> MissingRecipes() => [.. UsedSoundIds().Where(id => !_recipes.ContainsKey(id)).Order(StringComparer.Ordinal)];

    /// <summary>The recipe of a sound.</summary>
    public SynthRecipe Recipe(string soundId) => _recipes[soundId];

    /// <summary>Rendered PCM of one variant, cached; the seed depends on world seed, sound id and variant.</summary>
    public short[] Render(string soundId, int variant, ulong worldSeed)
    {
        if (_cache.TryGetValue((soundId, variant, worldSeed), out var cached))
        {
            return cached;
        }

        var pcm = RenderFresh(soundId, variant, worldSeed);
        _cache[(soundId, variant, worldSeed)] = pcm;
        _cacheOrder.Enqueue((soundId, variant, worldSeed));
        while (_cacheOrder.Count > _cacheLimit)
        {
            _cache.Remove(_cacheOrder.Dequeue());
        }

        return pcm;
    }

    /// <summary>
    /// A3256: rendered PCM of one variant without the cache - the same samples as <see cref="Render"/>; it only reads the
    /// recipes, so it may run on another thread (sounds rendered ahead, beside the game).
    /// </summary>
    public short[] RenderFresh(string soundId, int variant, ulong worldSeed)
    {
        var seed = SplitMix64.SeedOf($"{worldSeed}/{soundId}/{variant}");
        var pcm = RetroSynth.Render(_recipes[soundId], SampleRate, Recipes.Peak, seed);
        return Loudness is { } target
            ? Normalise(pcm, target, _recipes[soundId].Bus == SynthRecipeBus.Ambience ? target.LoopDbfs : target.OneShotDbfs)
            : pcm;
    }

    /// <summary>Gated loudness of a rendered sound (dBFS).</summary>
    public double LoudnessOf(short[] pcm) => Pcm.Loudness(ToSound(pcm), Loudness?.GateDbfs ?? -50);

    private short[] Normalise(short[] pcm, LibraryTarget target, double wanted)
    {
        var sound = ToSound(pcm);
        var loudness = Pcm.Loudness(sound, target.GateDbfs);
        if (loudness <= -119)
        {
            return pcm;
        }

        var gain = Math.Min(wanted - loudness, target.PeakMaxDbfs - Pcm.PeakDbfs(sound));
        var factor = Math.Pow(10, gain / 20);
        return [.. pcm.Select(s => (short)Math.Clamp(Math.Round(s * factor), short.MinValue, short.MaxValue))];
    }

    private MonoSound ToSound(short[] pcm) => new([.. pcm.Select(s => s / 32768f)], SampleRate);

    /// <summary>Number of rendered sounds kept.</summary>
    public int CachedCount => _cache.Count;
}
