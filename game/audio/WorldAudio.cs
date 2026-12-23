using System.Reflection;
using GlassWorld.Contracts;
using GlassWorld.Game.World;
using GlassWorld.Presentation.Audio;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game.Audio;

/// <summary>
/// Plays the world's sounds in space (B8 R2/R7, B2512): buses from content/sound/mix.json, a pool of
/// <see cref="AudioStreamPlayer3D"/> per bus (its voice budget), Godot's own distance attenuation
/// switched off so the volume comes from <see cref="SoundMixer"/> (same rule as the tests); Godot pans
/// by direction. Volumes of playing sounds follow the camera every frame.
/// </summary>
public partial class WorldAudio : Node3D
{
    private const string BaseFolder = "res://assets/sound/base/";
    private readonly Dictionary<MixBusId, List<AudioStreamPlayer3D>> _pools = [];
    private readonly Dictionary<string, AudioStreamWav?> _fileStreams = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
    private BaseSounds? _baseSounds;
    private InventionSounds? _inventionSounds;
    private string? _useAction;
    private SoundMixer? _mixer;
    private SoundDirector? _director;
    private WorldFeed? _feed;
    private ulong _worldSeed;
    private WorldMusic? _music;
    private SimulationHost? _host;
    private AnimalCalls? _animals;
    private BirdsongSettings? _birdsong;
    private long _animalTick = -1;
    private CallBudget? _callBudget;
    private double _clock;
    private AmbienceDirector? _ambience;
    private readonly AudioStreamPlayer[] _ambiencePlayers = new AudioStreamPlayer[2];
    private readonly List<AudioStreamPlayer3D> _fires = []; // A1543: loops at the nearest burning things
    private double _firesAt = -1;
    private readonly (double From, double To, double Start, double Length)[] _ambienceFades = new (double, double, double, double)[2];
    private int _ambienceActive;
    private readonly Dictionary<string, AudioStreamWav> _loopStreams = new(StringComparer.Ordinal);
    private bool _silenced;

    // Signals to the player (B8 R17): the knock at the glass sounds at the glass, without a place in the world.
    private AudioStreamPlayer? _glass;
    private AudioStreamPlayer? _scene; // A2789: the sleepers' breath in the night scene (not placed in the world)

    /// <summary>
    /// Ground height in metres at (x, z) for the sound positions (island mode: the drawn ground, so a sound
    /// comes from the figure's feet, not from below a hill); null = flat at 0 (placeholder).
    /// </summary>
    public Func<double, double, float>? GroundHeight { get; set; }

    /// <summary>
    /// Island mode: where the mix listens and the zoom (0..1), read every frame (the camera rig's target on
    /// the ground and its distance in the zoom range) and, while following, the picture's reach around the
    /// inhabitant as the hearing limit (B2605); null = the camera listens and Zoom stays as set.
    /// </summary>
    public Func<(Position Listener, double Zoom, double? LimitM)?>? Hearing { get; set; }

    /// <summary>
    /// A1829 (B8, KR5): more sound sources of the presentation only, heard like the inhabitants' actions - the benchmark's
    /// placeholder crowd. Called once per frame; the events are taken (not kept). Null = none (the game).
    /// </summary>
    public Func<(IReadOnlyList<GlassWorld.Simulation.Inhabitants.WorldEvent> Events, IReadOnlyDictionary<string, Position> Positions)>? Extra { get; set; }

    /// <summary>Zoom 0 (fully in) .. 1 (fully out); set by the camera control.</summary>
    public double Zoom { get; set; } = 0.5;

    /// <summary>The mixer in use (null until <see cref="Setup"/>).</summary>
    public SoundMixer? Mixer => _mixer;

    /// <summary>Loads the mix, creates buses and player pools and binds to a running world.</summary>
    /// <returns>False if the mix or sound data is invalid (logged).</returns>
    public bool Setup(SimulationHost host, ulong worldSeed, string? madeSounds = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (RetroAudio.Library is null && !RetroAudio.Load())
        {
            return false;
        }

        try
        {
            _mixer = SoundMixer.FromJson(Read("content.sound.mix.json"));
        }
        catch (Exception e) when (e is InvalidDataException or GlassWorld.Contracts.Validation.ContractViolationException)
        {
            GD.PushError($"audio: {e.Message}");
            return false;
        }

        // A limiter on the master bus (B8 R7): many sounds at once never clip (Marcel W1643: "grauenhaft").
        var master = AudioServer.GetBusIndex(BusName(MixBusId.Master));
        if (master >= 0 && !Enumerable.Range(0, AudioServer.GetBusEffectCount(master)).Any(i => AudioServer.GetBusEffect(master, i) is AudioEffectHardLimiter))
        {
            AudioServer.AddBusEffect(master, new AudioEffectHardLimiter { CeilingDb = -1f });
        }

        _baseSounds = LoadBaseSounds();
        MurmurAudio.Samples = (soundId, variant) => _baseSounds?.File(soundId, variant) is null ? null : Stream(soundId, variant);
        _inventionSounds = new InventionSounds(host.Inventions, host.Objects, _baseSounds, madeSounds);
        _useAction = host.Content.Inventions.Build.Settings.UseAction;
        _director = new SoundDirector(RetroAudio.Library!, _mixer, _baseSounds?.Variants);
        _feed = new WorldFeed(host);
        _worldSeed = worldSeed;
        LoadAhead();
        _music = new WorldMusic { Name = "WorldMusic" };
        AddChild(_music);
        if (!_music.Setup(host, worldSeed, BusName(MixBusId.Music)))
        {
            _music.QueueFree();
            _music = null;
        }
        else if (Off(MixBusId.Music))
        {
            _music.SetProcess(false); // switched off in the data (W1699): no track is started
        }

        _host = host;
        try
        {
            var animals = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<AnimalSoundSettings>(Read("content.sound.animals.json"));
            _animals = new AnimalCalls(RetroAudio.Library!, animals);
            _callBudget = new CallBudget(animals.MaxCallsPerSecond);
            _birdsong = animals.Birdsong;
        }
        catch (Exception e) when (e is InvalidDataException or GlassWorld.Contracts.Validation.ContractViolationException)
        {
            // Without the data the world stays quiet of animals; everything else still sounds.
            GD.PushError($"audio: {e.Message}");
        }
        foreach (var bus in _mixer.Mix.Buses)
        {
            var name = BusName(bus.Id);
            var index = AudioServer.GetBusIndex(name);
            if (index < 0)
            {
                AudioServer.AddBus();
                index = AudioServer.BusCount - 1;
                AudioServer.SetBusName(index, name);
                AudioServer.SetBusSend(index, BusName(MixBusId.Master));
            }

            AudioServer.SetBusVolumeDb(index, (float)bus.VolumeDb);
            AudioServer.SetBusMute(index, bus.VolumeDb <= _mixer.Mix.PlayerVolumeDb.Min);
            if (bus.Id is MixBusId.Master or MixBusId.Music)
            {
                continue;
            }

            var pool = new List<AudioStreamPlayer3D>();
            for (var i = 0; i < bus.MaxVoices; i++)
            {
                var player = new AudioStreamPlayer3D
                {
                    Bus = name,
                    AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Disabled,
                    MaxDistance = (float)_mixer.SilentDistance(bus.Id, 1),
                };
                AddChild(player);
                pool.Add(player);
            }

            _pools[bus.Id] = pool;
        }

        _ambience = new AmbienceDirector(RetroAudio.Library!, _mixer.Mix.Ambience);
        _scene = new AudioStreamPlayer { Bus = BusName(MixBusId.Voices), VolumeDb = -80 };
        AddChild(_scene);
        for (var i = 0; i < 2; i++)
        {
            _ambiencePlayers[i] = new AudioStreamPlayer { Bus = BusName(MixBusId.Ambience), VolumeDb = -80 };
            AddChild(_ambiencePlayers[i]);
        }

        // A1543 (D1237): burning things crackle - a few loops on the effects bus, placed at the nearest fires.
        for (var i = 0; i < (RetroAudio.Library!.Map.Burning?.Most ?? 0); i++)
        {
            var fire = new AudioStreamPlayer3D { Name = "Fire" + i, Bus = BusName(MixBusId.Effects), AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Disabled, VolumeDb = -80 };
            AddChild(fire);
            _fires.Add(fire);
        }

        _glass = new AudioStreamPlayer { Name = "Glass", Bus = BusName(MixBusId.Effects) };
        AddChild(_glass);
        return true;
    }

    public override void _Process(double delta)
    {
        var begun = FrameProbe.Begin();
        FrameWork(delta);
        FrameProbe.End(FrameProbe.Section.Audio, begun);
    }

    /// <summary>A3144: the work of <see cref="_Process"/>, timed in the benchmark's profile (<see cref="FrameProbe"/>).</summary>
    private void FrameWork(double delta)
    {
        TakeLoaded();
        if (_silenced || _feed is null || _director is null || _mixer is null)
        {
            // Review GW2 #587: the extra sources are taken anyway, so they do not pile up while nothing is heard.
            _ = Extra?.Invoke();
            return;
        }

        _clock += delta;
        var listener = Listener();
        foreach (var (bus, pool) in _pools)
        {
            foreach (var player in pool.Where(p => p.Playing))
            {
                ApplyVolume(player, bus, listener);
            }
        }

        PlayAnimals(listener);
        PlayAmbience(listener);
        PlayFires(listener);
        var events = _feed.NewEvents();
        var extra = Extra?.Invoke();
        if (events.Count == 0 && (extra is null || extra.Value.Events.Count == 0))
        {
            return;
        }

        Speak(events, listener);

        // A knock at the glass: heard wherever the camera is (the tremor and the mail show where). There is
        // one glass player: two knocks in the same frame sound as one, which is what the player would hear.
        // A knock also sounds during the computing night's scene - a call for help is not swallowed; it comes
        // only from an inhabitant whose action just ended, so sleepers do not knock (review GW1 #273).
        foreach (var signal in _director.Signals(events))
        {
            if (_glass is not null && !Off(signal.Bus))
            {
                _glass.Stream = Stream(signal.SoundId, signal.Variant);
                _glass.Play();
                Traced(signal);
            }
        }

        var positions = _feed.Snapshot.Inhabitants.ToDictionary(i => i.Id, i => i.Position, StringComparer.Ordinal);
        if (extra is { } more && more.Events.Count > 0)
        {
            foreach (var (id, at) in more.Positions)
            {
                positions[id] = at;
            }

            events = [.. events, .. more.Events];
        }

        var playing = _pools.ToDictionary(p => p.Key, p => p.Value.Count(x => x.Playing));
        var inventions = _inventionSounds;
        // A1515 (B2608): walking rustles only through plants; on sand, rock or snow the step sound of the ground.
        var library = RetroAudio.Library!;
        foreach (var request in _director.Plan(events, positions, listener, Zoom, playing, e => e.Action == _useAction ? inventions?.For(e.TargetId) : null, at => library.SurfaceAt(BiomeAt(at), _host?.SnowMmAt(at) ?? 0)))
        {
            var player = _pools[request.Bus].FirstOrDefault(p => !p.Playing);
            if (player is null || Off(request.Bus))
            {
                continue;
            }

            player.Stream = request.File is { } made ? MadeStream(made) ?? Stream(request.SoundId, request.Variant) : Stream(request.SoundId, request.Variant);
            player.Position = At(request.Position);
            ApplyVolume(player, request.Bus, listener);
            player.Play();
            Traced(request);
        }
    }

    /// <summary>
    /// The run trace of the shown world (A1719), set by the game; every sound played goes into it with its source,
    /// so a sound without a visible cause can be found afterwards (D1112 #7). Null = no trace.
    /// </summary>
    public Func<Simulation.Data.RunTraceWriter?>? Trace { get; set; }

    private void Traced(PlayRequest request) => Trace?.Invoke()?.Note(request.Tick, "sound", SoundDirector.TraceFields(request));

    /// <summary>
    /// Stops the music and every sound still playing before the game quits and plays nothing new (see
    /// <see cref="WorldMusic.Silence"/>): the audio server lets go of a stopped playback only in its next
    /// mix step, so a sound still playing at exit leaks its stream (review #142 smoke).
    /// </summary>
    public void Silence()
    {
        _silenced = true;
        _music?.Silence();
        foreach (var player in _pools.Values.SelectMany(pool => pool))
        {
            player.Stop();
            player.Stream = null;
        }

        foreach (var player in _ambiencePlayers.Where(p => p is not null))
        {
            player.Stop();
            player.Stream = null;
        }

        if (_glass is not null)
        {
            _glass.Stop();
            _glass.Stream = null;
        }

        if (_scene is not null)
        {
            _scene.Stop();
            _scene.Stream = null;
        }

        // A3256: a load started at setup and never played is collected, so nothing is left loading at exit.
        foreach (var path in _loading)
        {
            _ = ResourceLoader.LoadThreadedGet(path);
        }

        _loading.Clear();
    }

    /// <summary>
    /// A2789: one breath of the sleepers in the night scene (look/night.json snore) on its recipe's bus (voices: the
    /// sleepers' voices, heard with the player's voices slider), not placed in the world - the scene is a picture over the
    /// island. Quiet by the data, fading with the scene; silent when that bus is off or the recipe is unknown.
    /// </summary>
    public void PlayScene(GlassWorld.Presentation.World.SnoreBreath breath)
    {
        ArgumentNullException.ThrowIfNull(breath);
        if (_silenced || _scene is null || breath.Gain <= 0.0001
            || RetroAudio.Library is not { } library || library.Recipes.Recipes.All(r => r.Id != breath.Sound))
        {
            return;
        }

        var recipe = library.Recipe(breath.Sound);
        var bus = SoundDirector.BusOf(recipe.Bus);
        if (Off(bus))
        {
            return;
        }

        var variant = breath.Variant % Math.Max(1, recipe.Variants);
        _scene.Bus = BusName(bus);
        _scene.Stream = Stream(breath.Sound, variant);
        _scene.VolumeDb = (float)(breath.VolumeDb + (20 * Math.Log10(breath.Gain)));
        _scene.Play();
    }

    /// <summary>Smoke run only: the master bus has its limiter (B8 R7).</summary>
    public static string LimiterSelfCheck()
    {
        var master = AudioServer.GetBusIndex(BusName(MixBusId.Master));
        return master >= 0 && Enumerable.Range(0, AudioServer.GetBusEffectCount(master)).Any(i => AudioServer.GetBusEffect(master, i) is AudioEffectHardLimiter)
            ? string.Empty
            : "no limiter on the master bus";
    }

    /// <summary>Whether the data switches the bus off until its sounds are replaced (W1699): nothing is started on it.</summary>
    private bool Off(MixBusId bus) => _mixer?.Mix.Buses.Any(b => b.Id == bus && b.Off == true) == true;

    /// <summary>Smoke run only: the background music (B8 R6).</summary>
    public string MusicSelfCheck() => _music?.SelfCheck() ?? "music not set up";

    /// <summary>
    /// Biome ambience (B8 R7): the loop of the biome under the listener on the ambience bus; a change of
    /// biome cross-fades over the mix data's fade time (two players, like the music).
    /// </summary>
    private void PlayAmbience(Position listener)
    {
        if (_ambience is null || _ambiencePlayers[0] is null || Off(MixBusId.Ambience))
        {
            return;
        }

        for (var i = 0; i < 2; i++)
        {
            var gain = CurrentGain(i);
            var to = _ambienceFades[i].To;
            _ambiencePlayers[i].VolumeDb = gain <= 0.0001 ? -80 : (float)(20 * Math.Log10(gain));
            if (gain <= 0.0001 && _ambiencePlayers[i].Playing && to <= 0)
            {
                _ambiencePlayers[i].Stop();
            }
        }

        var step = _ambience.Update(_clock, BiomeAt(listener));
        if (step.FadeS <= 0)
        {
            return;
        }

        var old = _ambienceActive;
        _ambienceFades[old] = (CurrentGain(old), 0, _clock, step.FadeS);
        if (step.Start is { } sound)
        {
            _ambienceActive = 1 - old;
            var player = _ambiencePlayers[_ambienceActive];
            player.Stream = LoopStream(sound);
            player.Play();
            _ambienceFades[_ambienceActive] = (0, 1, _clock, step.FadeS);
        }
    }

    /// <summary>
    /// A1543 (D1237): the nearest burning things crackle, as loud as they burn and as near as they are (effects bus,
    /// its distance curve); embers quietly. The burning things are looked up four times a second, the volume every frame.
    /// </summary>
    private void PlayFires(Position listener)
    {
        if (_fires.Count == 0 || _host?.Fire is not { } fire || RetroAudio.Library?.Map.Burning is not { } data)
        {
            return;
        }

        if (Off(MixBusId.Effects))
        {
            // Review GW4 #575: the effects switched off - the loops stop, they do not go on at their last volume.
            foreach (var player in _fires.Where(p => p.Playing))
            {
                player.Stop();
            }

            return;
        }

        if (_clock - _firesAt >= 0.25)
        {
            _firesAt = _clock;
            var nearest = fire.Capture()
                .Select(b => _host.Objects.TryGet(b.Id, out var thing) ? thing : null)
                .OfType<GlassWorld.Simulation.Objects.WorldObject>()
                .OrderBy(t => SoundDirector.Distance(t.Position, listener)).ThenBy(t => t.Id, StringComparer.Ordinal)
                .Take(_fires.Count)
                .ToList();
            for (var i = 0; i < _fires.Count; i++)
            {
                var player = _fires[i];
                if (i >= nearest.Count)
                {
                    player.Stop();
                    player.SetMeta("fire", string.Empty);
                    continue;
                }

                var thing = nearest[i];
                player.Position = At(thing.Position);
                player.SetMeta("fire", thing.Id);
                if (!player.Playing)
                {
                    player.Stream = LoopStream(data.Sound);
                    player.Play();
                }
            }
        }

        foreach (var player in _fires.Where(p => p.Playing))
        {
            var id = player.GetMeta("fire", string.Empty).AsString();
            var distance = SoundDirector.Distance(new Position(player.Position.X, player.Position.Z), listener);
            var gain = FireSound.Gain(_mixer!.Gain(MixBusId.Effects, distance, Zoom), fire.StrengthPermille(id), fire.IsEmbers(id), data.EmbersGain);
            player.VolumeDb = (float)SoundMixer.ToDb(gain);
        }
    }

    private double CurrentGain(int i)
    {
        var (from, to, start, length) = _ambienceFades[i];
        return length <= 0 ? to : from + ((to - from) * Math.Clamp((_clock - start) / length, 0, 1));
    }

    /// <summary>
    /// A sound as an endless loop (library file or retro recipe). The cached one-shot stream is never
    /// changed: a loop gets its own copy, so the same sound played as an event stays a one-shot.
    /// </summary>
    private AudioStreamWav LoopStream(string soundId)
    {
        if (_loopStreams.TryGetValue(soundId, out var cached))
        {
            return cached;
        }

        var stream = Stream(soundId, 0);
        if (stream.LoopMode == AudioStreamWav.LoopModeEnum.Disabled)
        {
            stream = (AudioStreamWav)stream.Duplicate();
            stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
            stream.LoopBegin = 0;
            stream.LoopEnd = (int)Math.Round(stream.GetLength() * stream.MixRate);
        }

        _loopStreams[soundId] = stream;
        return stream;
    }

    /// <summary>Smoke run only: beach and forest get their loops, and they loop.</summary>
    public string AmbienceSelfCheck()
    {
        if (_ambience is null)
        {
            return "ambience not set up";
        }

        foreach (var biome in new[] { "beach_sea", "forest" })
        {
            if (_ambience.SoundFor(biome) is not { } sound)
            {
                return $"no ambience for {biome}";
            }

            var oneShot = Stream(sound, 0);
            var wasLooping = oneShot.LoopMode != AudioStreamWav.LoopModeEnum.Disabled;
            if (LoopStream(sound).LoopMode == AudioStreamWav.LoopModeEnum.Disabled)
            {
                return $"ambience {sound} does not loop";
            }

            if (!wasLooping && Stream(sound, 0).LoopMode != AudioStreamWav.LoopModeEnum.Disabled)
            {
                return $"ambience {sound} changed the cached one-shot stream";
            }
        }

        return string.Empty;
    }

    /// <summary>The biome under a ground position, or null without a map or outside it.</summary>
    public string? BiomeAt(Position position)
    {
        if (_host?.Map is not { } map)
        {
            return null;
        }

        var x = (int)Math.Floor(position.X * 100 / map.CellSizeCm);
        var z = (int)Math.Floor(position.Z * 100 / map.CellSizeCm);
        return map.Map.Contains(x, z) ? map.Map.BiomeAt(x, z) : null;
    }

    /// <summary>
    /// Animal calls since the last frame near the listener (B8 R4). After a jump (fast forward, loading)
    /// only the last game hour sounds; a full animal bus skips calls (voice limit, B8 R7).
    /// </summary>
    private void PlayAnimals(Position listener)
    {
        if (_host is null || _animals is null || !_pools.TryGetValue(MixBusId.Animals, out var pool))
        {
            return;
        }

        var now = _host.World.Tick;
        var perHour = _host.World.Calendar.Settings.TicksPerHour;
        var from = _animalTick < 0 ? now : Math.Max(_animalTick, now - perHour);
        _animalTick = now;
        if (now <= from)
        {
            return;
        }

        var calendar = _host.World.Calendar;
        if (Off(MixBusId.Animals))
        {
            return; // switched off in the data (W1699): nothing is decoded or started
        }

        foreach (var call in _animals.Between(from, now, perHour, t => HourTime.Of(calendar.At(t)), BiomeAt(listener), listener, _worldSeed))
        {
            var player = pool.FirstOrDefault(p => !p.Playing);
            if (player is null)
            {
                return;
            }

            if (_callBudget is not null && !_callBudget.TryTake(_clock))
            {
                continue;
            }

            // A sung call is a synthesised melody or, by the data's share, a recorded song (both variants, W1651).
            player.Stream = call.Sung && _birdsong is not null && !Birdsong.Recorded(_birdsong, call.Seed) ? Song(call.Seed)
                : Stream(call.SoundId, call.Sung ? (int)(call.Seed % 1024) : call.Variant);
            player.Position = At(call.Position);
            ApplyVolume(player, MixBusId.Animals, listener);
            player.Play();
        }
    }

    /// <summary>A songbird melody for one call (each call its own seed, B8 R4).</summary>
    private AudioStreamWav Song(ulong seed)
    {
        var rate = RetroAudio.Library!.SampleRate;
        var pcm = Birdsong.Render(_birdsong!, rate, seed);
        var bytes = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Stereo = false, Data = bytes };
    }

    /// <summary>
    /// Smoke run only: over one game day in the forest and on the meadow, animals call near the listener
    /// and the songbird sings a melody of plausible length.
    /// </summary>
    /// <returns>Empty if fine, otherwise the first problem.</returns>
    public string AnimalSelfCheck()
    {
        if (_host is null || _animals is null || _birdsong is null)
        {
            return "animal sounds not set up";
        }

        var calendar = _host.World.Calendar;
        var heard = new HashSet<string>(StringComparer.Ordinal);
        foreach (var biome in new[] { "forest", "meadow" })
        {
            foreach (var call in _animals.Between(0, calendar.TicksPerDay, calendar.Settings.TicksPerHour, t => HourTime.Of(calendar.At(t)), biome, new Position(0, 0), _worldSeed))
            {
                heard.Add(call.Animal);
            }
        }

        if (!heard.Contains("songbird") || heard.Count < 3)
        {
            return "too few animals over a day: " + string.Join(", ", heard.Order(StringComparer.Ordinal));
        }

        var song = Song(1);
        return song.GetLength() is > 0.1 and < 5 ? string.Empty : $"songbird melody is {song.GetLength():0.00} s";
    }

    /// <summary>A sound position on the ground (the island's height in island mode).</summary>
    private Vector3 At(Position position) =>
        new((float)position.X, GroundHeight?.Invoke(position.X, position.Z) ?? 0, (float)position.Z);

    /// <summary>
    /// The murmur of what an inhabitant says to the player (B6 R13, B8 R5): words are only in the speech
    /// bubble, the ear hears a murmur without words in the inhabitant's voice.
    /// </summary>
    private void Speak(IReadOnlyList<Simulation.Inhabitants.WorldEvent> events, Position listener)
    {
        if (MurmurAudio.Voice is null || !_pools.TryGetValue(MixBusId.Voices, out var pool))
        {
            return;
        }

        foreach (var e in events)
        {
            if (e.Kind is not ("said" or "declined" or "not_understood") || e.Text is not { Length: > 0 } text
                || _feed!.Snapshot.Inhabitants.FirstOrDefault(i => i.Id == e.InhabitantId) is not { } speaker
                || pool.FirstOrDefault(p => !p.Playing) is not { } player)
            {
                continue;
            }

            player.Stream = MurmurAudio.Stream(speaker.Id, speaker.Sex, text);
            player.Position = At(speaker.Position);
            ApplyVolume(player, MixBusId.Voices, listener);
            player.Play();
            Traced(new PlayRequest("murmur", 0, MixBusId.Voices, speaker.Position, 1.0) { Source = speaker.Id, Cause = e.Kind, Tick = e.Tick });
        }
    }

    /// <summary>Sets a player's volume from its ground distance to the listener.</summary>
    public void ApplyVolume(AudioStreamPlayer3D player, MixBusId bus, Position listener)
    {
        ArgumentNullException.ThrowIfNull(player);
        var distance = SoundDirector.Distance(new Position(player.Position.X, player.Position.Z), listener);
        player.VolumeDb = (float)SoundMixer.ToDb(_mixer!.Gain(bus, distance, Zoom));
    }

    /// <summary>
    /// Smoke run only: one player moved away from the listener gets quieter and is muted beyond the
    /// range; zooming out makes it audible again (B2512).
    /// </summary>
    /// <returns>Empty if fine, otherwise the problem.</returns>
    public string SpatialSelfCheck()
    {
        if (_mixer is null)
        {
            return "mixer not set up";
        }

        var probe = new AudioStreamPlayer3D { AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Disabled };
        AddChild(probe);
        try
        {
            var range = _mixer.SilentDistance(MixBusId.Effects, Zoom);
            var volumes = new List<float>();
            foreach (var fraction in new[] { 0.0, 0.25, 0.5, 0.75, 1.0, 1.5 })
            {
                probe.Position = new Vector3((float)(range * fraction), 0, 0);
                ApplyVolume(probe, MixBusId.Effects, new Position(0, 0));
                volumes.Add(probe.VolumeDb);
            }

            if (volumes.Zip(volumes.Skip(1)).Any(p => p.Second > p.First))
            {
                return "volume rises with distance: " + string.Join(", ", volumes);
            }

            if (volumes[^1] > SoundMixer.SilentDb + 0.01 || volumes[^2] > SoundMixer.SilentDb + 0.01)
            {
                return "not silent beyond the range";
            }

            var zoom = Zoom;
            Zoom = 1;
            probe.Position = new Vector3((float)range * 1.1f, 0, 0);
            ApplyVolume(probe, MixBusId.Effects, new Position(0, 0));
            Zoom = zoom;
            return probe.VolumeDb > SoundMixer.SilentDb ? string.Empty : "zooming out does not widen the hearing range";
        }
        finally
        {
            probe.QueueFree();
        }
    }

    private Position Listener()
    {
        if (Hearing?.Invoke() is { } hearing)
        {
            Zoom = hearing.Zoom;
            if (_mixer is not null)
            {
                _mixer.HearingLimitM = hearing.LimitM;
            }

            return hearing.Listener;
        }

        if (_mixer is not null)
        {
            _mixer.HearingLimitM = null;
        }

        var camera = GetViewport()?.GetCamera3D();
        return camera is null ? new Position(0, 0) : new Position(camera.GlobalPosition.X, camera.GlobalPosition.Z);
    }

    /// <summary>
    /// Sets the bus volumes: the player's choice from the settings (B6 R4), otherwise the default of the
    /// mix data. Buses that do not exist yet (no world audio) are skipped.
    /// </summary>
    public void ApplyVolumes(IReadOnlyDictionary<string, double> playerDb)
    {
        if (_mixer is not null)
        {
            ApplyVolumes(_mixer.Mix, playerDb);
        }
    }

    /// <summary>Sets the bus volumes of a mix (see the instance method).</summary>
    /// <param name="mix">The mix data.</param>
    /// <param name="playerDb">The player's volumes by bus key.</param>
    public static void ApplyVolumes(SoundMix mix, IReadOnlyDictionary<string, double> playerDb)
    {
        ArgumentNullException.ThrowIfNull(mix);
        ArgumentNullException.ThrowIfNull(playerDb);
        foreach (var bus in mix.Buses)
        {
            var index = AudioServer.GetBusIndex(BusName(bus.Id));
            if (index >= 0)
            {
                var db = playerDb.TryGetValue(Ui.Screens.SettingsWindow.BusKey(bus.Id), out var chosen) ? chosen : bus.VolumeDb;
                AudioServer.SetBusVolumeDb(index, (float)db);

                // The slider at its minimum means off (test feedback F5286: music off by default); a bus the
                // data switches off stays silent until its sounds are replaced (W1699: music, noise, phantom animals).
                AudioServer.SetBusMute(index, bus.Off == true || db <= mix.PlayerVolumeDb.Min);
            }
        }
    }

    /// <summary>A made invention sound from disk (D471 D7), cached; null (and a warning) if it cannot be read.</summary>
    private AudioStreamWav? MadeStream(string path)
    {
        if (_fileStreams.TryGetValue(path, out var cached))
        {
            return cached;
        }

        AudioStreamWav? stream = null;
        try
        {
            var sound = Pcm.ReadWav(System.IO.File.ReadAllBytes(path));
            var bytes = new byte[sound.Samples.Length * 2];
            for (var i = 0; i < sound.Samples.Length; i++)
            {
                var value = (short)Math.Round(Math.Clamp(sound.Samples[i], -1f, 1f) * short.MaxValue);
                bytes[i * 2] = (byte)(value & 0xff);
                bytes[(i * 2) + 1] = (byte)((value >> 8) & 0xff);
            }

            stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = sound.SampleRate, Stereo = false, Data = bytes };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"audio: invention sound {System.IO.Path.GetFileName(path)} not readable ({e.Message}); the action sound plays");
        }

        _fileStreams[path] = stream;
        return stream;
    }

    /// <summary>
    /// The sound to play: a file of the base library if the id has one (recorded or generated, B8-4),
    /// otherwise the retro synth. Event sounds play once; loops of the library repeat only where an
    /// ambience player asks for it (A1350).
    /// </summary>
    private AudioStreamWav Stream(string soundId, int variant)
    {
        var file = _baseSounds?.File(soundId, variant);
        if (file is not null)
        {
            if (!_fileStreams.TryGetValue(file, out var stream))
            {
                // A3256: taken from the load started at setup (it waits only if that is not done yet).
                var path = BaseFolder + file;
                stream = _loading.Remove(path) ? ResourceLoader.LoadThreadedGet(path) as AudioStreamWav : GD.Load<AudioStreamWav>(path);
                _fileStreams[file] = stream;
            }

            if (stream is not null)
            {
                return stream;
            }
        }

        return RetroAudio.Stream(soundId, variant, _worldSeed);
    }

    /// <summary>
    /// A3256 (A1544 D4749): a sound was loaded or rendered in the frame it first played (18-20 ms, a synth-only use sound at
    /// 97 s of the bench's camera path). At setup every file of the base library is requested as a threaded load and every
    /// synth-only sound the map can play is rendered on a worker, so the first play only takes what is ready.
    /// </summary>
    private void LoadAhead()
    {
        if (_baseSounds is { } library)
        {
            foreach (var path in library.Library.Sounds.SelectMany(s => s.Files).Select(f => BaseFolder + f.File).Distinct(StringComparer.Ordinal))
            {
                if (!_fileStreams.ContainsKey(path[BaseFolder.Length..]) && !_loading.Contains(path)
                    && ResourceLoader.LoadThreadedRequest(path) == Error.Ok)
                {
                    _loading.Add(path);
                }
            }
        }

        var synth = RetroAudio.Library!;
        var synthOnly = synth.UsedSoundIds().Where(id => _baseSounds?.File(id, 0) is null)
            .SelectMany(id => Enumerable.Range(0, Math.Max(1, synth.Recipe(id).Variants)).Select(v => (id, v)));
        _ = RetroAudio.Prewarm(synthOnly, _worldSeed);
    }

    /// <summary>
    /// A3256: the loads started at setup are taken into the cache as soon as they are done, a few per frame (asking costs
    /// nothing), so none is left in the loader - a load never taken leaks at exit.
    /// </summary>
    private void TakeLoaded()
    {
        if (_loading.Count == 0)
        {
            return;
        }

        foreach (var path in _loading.Take(8).ToList())
        {
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                continue;
            }

            _loading.Remove(path);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                _fileStreams[path[BaseFolder.Length..]] = ResourceLoader.LoadThreadedGet(path) as AudioStreamWav;
            }
        }
    }

    /// <summary>Smoke run only: every sound of the base library plays from its file, not from the synth.</summary>
    /// <returns>Empty if fine, otherwise the problem.</returns>
    public string BaseSelfCheck()
    {
        if (_baseSounds is null)
        {
            return "base library not loaded";
        }

        foreach (var sound in _baseSounds.Library.Sounds)
        {
            for (var variant = 0; variant < sound.Files.Count; variant++)
            {
                var stream = Stream(sound.Id, variant);
                if (stream.ResourcePath != BaseFolder + _baseSounds.File(sound.Id, variant) || stream.GetLength() <= 0)
                {
                    return $"{sound.Id} variant {variant} does not play its file";
                }
            }
        }

        return string.Empty;
    }

    /// <summary>Reads the base library data; without it every sound comes from the retro synth.</summary>
    private static BaseSounds? LoadBaseSounds()
    {
        try
        {
            return new BaseSounds(GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<BaseSoundLibrary>(Read("content.sound.library.json")));
        }
        catch (Exception e) when (e is InvalidDataException or GlassWorld.Contracts.Validation.ContractViolationException)
        {
            GD.PushWarning($"audio: base library not loaded ({e.Message}); retro sounds only");
            return null;
        }
    }

    private static string BusName(MixBusId id) => id == MixBusId.Master ? "Master" : id.ToString();

    private static string Read(string name)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"'{name}' is not embedded");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }
}
