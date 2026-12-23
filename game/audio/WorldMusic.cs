using System.Reflection;
using GlassWorld.Contracts;
using GlassWorld.Game.World;
using GlassWorld.Presentation.Audio;
using GlassWorld.Simulation;
using Godot;

namespace GlassWorld.Game.Audio;

/// <summary>
/// Background music (B8 R6): <see cref="MusicDirector"/> picks the mood from the world's time of day,
/// season and epoch; two players on the music bus cross-fade when the mood changes. A mood with recordings plays
/// one of them (A1517: the pieces Marcel chose); otherwise pieces are rendered off the main thread (generative, from
/// content/music/music.json). Real seconds drive it, so pausing
/// the world does not stop the music. Calm: no alarm, no time pressure (B2466).
/// </summary>
public partial class WorldMusic : Node
{
    /// <summary>Epoch until the core keeps one (B9/B10): the first epoch of the look data.</summary>
    public const string DefaultEpoch = "gathering";

    private readonly AudioStreamPlayer[] _players = new AudioStreamPlayer[2];
    private readonly (double From, double To, double Start, double Length)[] _fades = new (double, double, double, double)[2];
    private MusicSettings? _settings;
    private MusicDirector? _director;
    private SimulationHost? _host;
    private Task<(AudioStreamWav Stream, MusicCue Cue)>? _rendering;
    private (string File, double FadeInS)? _loading; // A3256: a recorded piece loading beside the game
    private int _active;
    private readonly bool[] _rendered = new bool[2]; // A1517: a rendered stream is freed, a loaded recording is not
    private double _clock;

    /// <summary>Loads the data and creates the two players; false if the data is broken.</summary>
    public bool Setup(SimulationHost host, ulong worldSeed, string bus)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        try
        {
            _settings = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<MusicSettings>(Read("content.music.music.json"));
        }
        catch (Exception e) when (e is InvalidDataException or GlassWorld.Contracts.Validation.ContractViolationException)
        {
            GD.PushError($"music: {e.Message}");
            return false;
        }

        try
        {
            _director = new MusicDirector(_settings, worldSeed);
        }
        catch (InvalidDataException e)
        {
            GD.PushError($"music: {e.Message}");
            return false;
        }

        for (var i = 0; i < _players.Length; i++)
        {
            _players[i] = new AudioStreamPlayer { Bus = bus, VolumeDb = -80 };
            AddChild(_players[i]);
            _fades[i] = (0, 0, 0, 0);
        }

        return true;
    }

    /// <summary>The mood that should play now.</summary>
    public string? WantedMood => _host is null || _director is null ? null : _director.MoodAt(_host.World.Calendar.At(_host.World.Tick), DefaultEpoch);

    public override void _Process(double delta)
    {
        var begun = FrameProbe.Begin();
        FrameWork(delta);
        FrameProbe.End(FrameProbe.Section.Audio, begun);
    }

    /// <summary>A3144: the work of <see cref="_Process"/>, timed in the benchmark's profile (<see cref="FrameProbe"/>).</summary>
    private void FrameWork(double delta)
    {
        if (_director is null || _settings is null || WantedMood is not { } wanted)
        {
            return;
        }

        _clock += delta;
        for (var i = 0; i < _players.Length; i++)
        {
            var gain = Gain(i);
            _players[i].VolumeDb = gain <= 0.0001 ? -80 : (float)(20 * Math.Log10(gain));
        }

        if (_rendering is { IsCompleted: true } done)
        {
            _rendering = null;
            if (!done.IsCompletedSuccessfully)
            {
                GD.PushError($"music: a piece could not be rendered ({done.Exception?.GetBaseException().Message})");
            }
            else
            {
                var (stream, cue) = done.Result;
                StartOn(stream, rendered: true, cue.FadeInS);
            }
        }

        if (_rendering is not null)
        {
            return;
        }

        if (_loading is { } loading)
        {
            // A3256: the recording is taken once its threaded load is done (it cost 13-16 ms in one frame when loaded here).
            var status = ResourceLoader.LoadThreadedGetStatus(loading.File);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                return;
            }

            _loading = null;
            if (status == ResourceLoader.ThreadLoadStatus.Loaded && ResourceLoader.LoadThreadedGet(loading.File) is AudioStream loaded)
            {
                StartOn(loaded, rendered: false, loading.FadeInS);
            }
            else
            {
                GD.PushError($"music: recording {loading.File} could not be loaded");
            }

            return;
        }

        var step = _director.Update(_clock, wanted);
        if (step.FadeOutS > 0)
        {
            _fades[_active] = (Gain(_active), 0, _clock, step.FadeOutS);
        }

        if (step.Start is { Recording: { } file } recorded)
        {
            // A1517: a recorded piece (imported, compressed); A3256: loaded beside the game and started when it is ready.
            if (ResourceLoader.Exists(file) && ResourceLoader.LoadThreadedRequest(file) == Error.Ok)
            {
                _loading = (file, recorded.FadeInS);
            }
            else
            {
                GD.PushError($"music: recording {file} is missing");
            }

            return;
        }

        if (step.Start is { } next)
        {
            var settings = _settings;
            var mood = _director.Mood(next.Variant);
            _rendering = Task.Run(() => (Stream(MusicComposer.Render(settings, mood, next.Seed, next.Seconds), (int)settings.SampleRate), next));
        }
    }

    /// <inheritdoc/>
    public override void _ExitTree() => Silence();

    /// <summary>Starts a stream on the other player, fading in; the stream it replaces is freed only if it was rendered.</summary>
    private void StartOn(AudioStream stream, bool rendered, double fadeInS)
    {
        _active = 1 - _active;
        var old = _players[_active].Stream;
        _players[_active].Stop();
        _players[_active].Stream = stream;
        if (_rendered[_active])
        {
            old?.Dispose();
        }

        _rendered[_active] = rendered;
        _players[_active].Play();
        _fades[_active] = (0, 1, _clock, fadeInS);
    }

    /// <summary>
    /// Stops the players, frees their streams and drops a piece still rendering, so nothing is left at
    /// exit (review #92). Call it a frame before quitting: the audio server lets go of a stopped
    /// playback only in its next mix step.
    /// </summary>
    public void Silence()
    {
        if (_rendering is { } pending)
        {
            // A piece still rendering is dropped; its stream is freed as soon as it is done.
            _ = pending.ContinueWith(t => t.Result.Stream.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
            _rendering = null;
        }

        if (_loading is { } loading)
        {
            // A3256: a recording still loading is collected, so nothing is left in the loader at exit.
            _ = ResourceLoader.LoadThreadedGet(loading.File);
            _loading = null;
        }

        for (var i = 0; i < _players.Length; i++)
        {
            if (_players[i] is not { } player)
            {
                continue;
            }

            player.Stop();
            var stream = player.Stream;
            player.Stream = null;
            if (_rendered[i])
            {
                stream?.Dispose(); // a loaded recording stays with the resource cache
            }
        }
    }

    /// <summary>
    /// Smoke run only: a piece of every mood renders to the planned length, and a change of the phase
    /// of the day changes the mood with a cross-fade.
    /// </summary>
    /// <returns>Empty if fine, otherwise the first problem.</returns>
    public string SelfCheck()
    {
        if (_settings is null || _director is null)
        {
            return "music not set up";
        }

        foreach (var mood in _settings.Moods)
        {
            using var stream = Stream(MusicComposer.Render(_settings, mood, 1, 4), (int)_settings.SampleRate);
            if (Math.Abs(stream.GetLength() - 4) > 0.01)
            {
                return $"piece of '{mood.Id}' is {stream.GetLength():0.00} s";
            }
        }

        foreach (var recording in _settings.Recordings ?? [])
        {
            if (!ResourceLoader.Exists(recording.File) || GD.Load<AudioStream>(recording.File) is not { } stream)
            {
                return $"recording '{recording.Id}' ({recording.File}) does not load";
            }

            if (Math.Abs(stream.GetLength() - recording.Seconds) > 0.5)
            {
                return $"recording '{recording.Id}' is {stream.GetLength():0.0} s, the data say {recording.Seconds} s";
            }
        }

        var check = new MusicDirector(_settings, 1);
        var day = check.MoodFor("day", "spring", DefaultEpoch);
        var night = check.MoodFor("night", "spring", DefaultEpoch);
        check.Update(0, day);
        var held = check.Update(1, night);
        var change = check.Update(_settings.MinMoodS, night);
        return day != night && held.Start is null && change.Start?.Mood == night && change.FadeOutS == _settings.FadeS
            ? string.Empty
            : $"no cross-fade from '{day}' to '{night}'";
    }

    private static AudioStreamWav Stream(short[] pcm, int rate)
    {
        var bytes = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Stereo = false, Data = bytes };
    }

    private static string Read(string name)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"'{name}' is not embedded");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }

    private double Gain(int i)
    {
        var (from, to, start, length) = _fades[i];
        return length <= 0 ? to : from + ((to - from) * Math.Clamp((_clock - start) / length, 0, 1));
    }
}
