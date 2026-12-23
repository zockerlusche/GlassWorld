using GlassWorld.AiClient;
using GlassWorld.Game.World;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;
using Godot;

namespace GlassWorld.Game;

/// <summary>
/// Shows the core world (R15): builds it from the content folder, advances it with an accumulator at the
/// speed from content/world/time.json (normal: one game day in the configured real seconds, at most
/// max_ticks_per_frame ticks per frame) and draws it: as the placeholder (capsules and spheres on a flat
/// ground) or, in island mode (content/look/world.json, GLASSWORLD_WORLD), as the generated island with the
/// real figures and objects (WorldPresenter.Island.cs). No game logic here.
/// The decider is the mock by default (deterministic smoke and CI). With the environment variable
/// <c>GLASSWORLD_AI=live</c> the game starts the local AI service itself (ADR-0006, B3 S7) and stops it
/// when the scene ends. Thoughts from answers appear as a short bubble above the figure.
/// </summary>
public partial class WorldPresenter : Node3D
{
    /// <summary>How long a thought bubble stays visible (presentation only, real seconds).</summary>
    private const double ThoughtSeconds = 6.0;

    private readonly Dictionary<string, MeshInstance3D> _figures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (GlassWorld.Game.World.ScreenBubble Label, double Until)> _thoughts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _speechUntil = new(StringComparer.Ordinal);
    private AiServiceProcess? _service;
    private HttpDecisionPort? _livePort;

    // A1719 (B2767): the technical run trace next to the save, or null (data switched off, no save path).
    private RunTraceWriter? _trace;

    /// <summary>A1719: the run trace of the shown world, or null (e.g. for the sound director's sound lines, Note).</summary>
    public RunTraceWriter? Trace => _trace;
    private HttpConversationPort? _conversationPort;
    private HttpJobPort? _jobPort;
    private HttpHelpPort? _helpPort;
    private HttpSetupPort? _setupPort;

    // A3145: the AI text check of the player's name (null without the live service) and its deadline.
    private HttpTextCheckPort? _textCheckPort;
    private int _textCheckDeadlineMs;
    private string? _contentFingerprint;
    private long _seenEvents;

    /// <summary>A3114: the player's "reduce motion" setting (Main hands it over); a laid gift then simply appears.</summary>
    public Func<bool> ReduceMotion { get; set; } = () => false;
    private double _clock;
    private SimulationHost? _host;
    private MultiMeshInstance3D? _objects;
    private int _objectCount = -1;
    private double _accumulator;
    private string? _askedLocale;
    private int _sentSpeed = 1;
    private string? _sentFollowed;

    /// <summary>Help suggestions from the AI (A1341); null without the live service (the window uses the data).</summary>
    public HttpHelpPort? HelpPort => _helpPort;

    /// <summary>The content folder of the running world.</summary>
    public string ContentDirectory => _contentDirectory;

    /// <summary>
    /// A3183: hands the AI service's measured job time to the core as the logged command set_ai_rate - only when it
    /// differs from the time the core counts with (a loaded world already has its last). Main thread, like the speed.
    /// </summary>
    public void SendAiRate(int jobMs)
    {
        if (_host is null || IsFaulted)
        {
            return;
        }

        if (AiRate.CommandFor(jobMs, _host.Pace.JobMs) is { } command)
        {
            _host.Decisions.Submit(command);
        }
    }

    /// <summary>Self-check and diagnostics of the AI service (W1703); null without the live service.</summary>
    public HttpSetupPort? SetupPort => _setupPort;

    /// <summary>True when the player's name can be checked now (the live service runs, A3145).</summary>
    public bool CanCheckPlayerName => _textCheckPort is not null;

    /// <summary>
    /// A3145 (B6 R13): the AI text check's verdict on the player's name - true allowed, false refused, null no verdict
    /// (no live service, no answer in time, a broken answer); never throws for service problems.
    /// </summary>
    public async Task<bool?> CheckPlayerNameAsync(string name, Contracts.Locale locale)
    {
        if (_textCheckPort is not { } port)
        {
            return null;
        }

        try
        {
            var answer = await port.CheckAsync(new Contracts.TextCheckRequest
            {
                ContractVersion = Contracts.ContractInfo.Version,
                RequestId = System.Guid.NewGuid().ToString(),
                DeadlineMs = _textCheckDeadlineMs,
                Locale = locale,
                Kind = Contracts.TextCheckRequestKind.Player_name,
                Text = name,
            });
            return answer.Response?.Allowed;
        }
        catch (ObjectDisposedException)
        {
            // A3155 (GW3 #52833): the world ended during the check and _ExitTree disposed the port - no verdict.
            return null;
        }
    }

    /// <summary>The running simulation (null until <see cref="Start"/>).</summary>
    public SimulationHost? Host => _host;

    /// <summary>Whether the core accepts debug commands (debug jumps, B2-6 R31); set before the world starts, off by default.</summary>
    public bool DebugCommands { get; init; }

    /// <summary>
    /// The switches of the game's worlds. The running game does not validate the requests it sends against
    /// their schema (ADR-0009): that costs more than the rest of a simulation step, the service validates
    /// everything it receives, and every request form has its contract test. Answers are validated as ever.
    /// </summary>
    private SimulationHostOptions HostOptions() => new(DebugCommands) { ValidateRequests = false };

    /// <summary>Speed factor: 0 = pause, 1 = normal, 4/16 = fast forward (B6 adds the controls).</summary>
    public double Speed { get; set; } = 1.0;

    /// <summary>Save game of the running world (null = not saved, e.g. smoke runs).</summary>
    public string? SavePath { get; private set; }

    /// <summary>A1749: when the world saves itself (settings 'Spiel'); every game day by default.</summary>
    public static string AutoSaveMode { get; set; } = GlassWorld.Presentation.Ui.GameOptions.AutoSaveDay;

    /// <summary>Raised after a successful autosave at the day boundary (a calm notice, test feedback F5287).</summary>
    public event Action? AutoSaved;

    /// <summary>Raised after every save (autosave at the day boundary or explicit), e.g. to update meta data.</summary>
    public event Action<string>? Saved;

    /// <summary>
    /// Raised when an autosave fails (disk full, file locked by a virus scanner or cloud sync). The world
    /// runs on; the next game day tries again. The screen shows a calm hint (B6 R3).
    /// </summary>
    public event Action<Exception>? SaveFailed;

    /// <summary>
    /// Raised once when a world step failed (B2712): the world is stopped, the save game keeps its last good state,
    /// and the half advanced state went to <see cref="RescuePath"/> (null if that could not be written).
    /// </summary>
    public event Action<Exception, string?>? Faulted;

    /// <summary>True after a world step failed (B2712): the world no longer runs and is never saved into its save game.</summary>
    public bool IsFaulted { get; private set; }

    /// <summary>The rescue file next to the save game (B2712), or null for a world without one.</summary>
    public string? RescuePath => SavePath is null ? null : System.IO.Path.ChangeExtension(SavePath, null) + ".rescue.db";

    /// <summary>State hash right after restoring, before open questions are sent again (save/load check).</summary>
    public string? HashAtLoad { get; private set; }

    /// <summary>
    /// The start population for tours and measurements (<c>--inhabitants=N</c> after <c>--</c>; B2749: the click tour
    /// with 50 inhabitants; debug builds only, like <c>--load-save</c>, review GW3 #454); null = the data's start
    /// inhabitants, as every game starts.
    /// </summary>
    private static int? StartInhabitants()
    {
        const string prefix = "--inhabitants=";
        if (!OS.IsDebugBuild())
        {
            return null;
        }

        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(arg[prefix.Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) && count > 0)
            {
                return count;
            }
        }

        return null;
    }

    /// <summary>Builds the placeholder start world for a seed and creates the visuals (no save game).</summary>
    public void Start(string contentDirectory, ulong seed) => CreateWorld(contentDirectory, seed, null, null);

    /// <summary>
    /// Starts a new world: the placeholder start for the seed, or in island mode (content/look/world.json,
    /// overridden by GLASSWORLD_WORLD) the island generated from the seed and the data's preset. Size and
    /// climate of the new-world form are only stored by the caller. With a save path the world is saved at
    /// once and then after every game day (B2487, Leitbild: at most one game day lost).
    /// </summary>
    /// <param name="contentDirectory">Content folder.</param>
    /// <param name="seed">World seed.</param>
    /// <param name="startFavor">Start favour chosen in the new-world form (null = default of the data).</param>
    /// <param name="savePath">Save game, or null for an unsaved world.</param>
    /// <param name="climate">Climate chosen in the new-world form (B5 R1, B2676); null = the preset's climate.</param>
    /// <param name="spec">A1768 (B2805): every value of the new-world form, kept in the save; its grid size goes to the generator.</param>
    /// <param name="island">A1771: the island the new-world window's preview showed (taken over if it fits), or null.</param>
    public void CreateWorld(string contentDirectory, ulong seed, int? startFavor, string? savePath, string? climate = null, Simulation.State.WorldSpec? spec = null, Simulation.Map.PreviewIsland? island = null)
    {
        _contentDirectory = contentDirectory;
        var look = ReadLook(contentDirectory);
        var mode = WorldLookChoice.ForNewWorld(look, System.Environment.GetEnvironmentVariable(WorldLookChoice.EnvironmentVariable), out var problem);
        if (problem is not null)
        {
            GD.PushWarning($"WORLD_LOOK {problem}");
        }

        var port = CreatePort(contentDirectory);
        SimulationHost Make(WorldLookMode m)
        {
            var made = m == WorldLookMode.Island
                ? SimulationHost.CreateGeneratedWorld(contentDirectory, seed, port, UiLocale(), look.IslandPreset, _jobPort, HostOptions() with { Climate = climate, GridCells = spec?.GridCells, ResourceFactor = spec?.ResourceFactor, StartPairs = spec?.StartPairs, TerrainFactor = spec?.TerrainFactor, ClusterFactor = spec?.ClusterFactor, Tweaks = spec?.Tweaks, Spec = spec, Island = island }, StartInhabitants())
                : SimulationHost.CreatePlaceholderWorld(contentDirectory, seed, port, UiLocale(), _jobPort, HostOptions());
            if (startFavor is { } favor)
            {
                // Part of the start (GW1 review #67 S1/N1): as a command in the log, applied at the first
                // tick, so a replay from seed and log starts with the same favour.
                // Applied and logged at once: the world is saved right after creation, before the first tick
                // (GW1 #73 F1); a replay applies the logged command again at the first tick.
                made.Decisions.ApplySetup(made.World, new Simulation.Decisions.PlayerCommand(Simulation.Player.PlayerSystem.StartFavorCommand, null) { Amount = favor });
            }

            return made;
        }

        if (mode == WorldLookMode.Island)
        {
            try
            {
                Begin(Make(WorldLookMode.Island), savePath);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A new world must always start (GW3 #113, finding 3): if the island cannot be generated or
                // drawn, the placeholder world takes its place. A loaded island save still shows its error.
                GD.PushWarning($"WORLD_LOOK_FALLBACK island failed ({e.GetType().Name}: {e.Message}); building the placeholder world");
                UndoIsland();
                Begin(Make(WorldLookMode.Placeholder), savePath);
            }
        }
        else
        {
            Begin(Make(WorldLookMode.Placeholder), savePath);
        }

        if (savePath is not null)
        {
            Save();
        }
    }

    /// <summary>
    /// Loads a world from its save game (ADR-0003: same state hash as when saved). Questions that were
    /// open at saving go out again with the current port (mock or live), because the old answers are lost.
    /// </summary>
    /// <param name="contentDirectory">Content folder.</param>
    /// <param name="savePath">Save game to load.</param>
    /// <param name="port">Decider port; null = the usual one (mock, or the live service with GLASSWORLD_AI=live).</param>
    public void Load(string contentDirectory, string savePath, IDecisionPort? port = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(savePath);
        _contentDirectory = contentDirectory;
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(
            System.IO.File.ReadAllText(System.IO.Path.Combine(contentDirectory, "decider", "settings.json")));
        var decisions = port ?? CreatePort(contentDirectory);
        var factory = new SimulationHostFactory(ContentSet.Load(contentDirectory), settings, decisions, UiLocale(), _jobPort, HostOptions());
        var host = StateCodec.Restore(factory, SaveGameStore.Load(savePath));
        HashAtLoad = host.World.StateHash();
        // What was out with the AI service goes out again (decisions, night and chronicle jobs, A3066).
        host.ResendPendingAfterLoad();
        Begin(host, savePath);
    }

    /// <summary>Saves the running world into its save game (crash-safe: copy, then swap).</summary>
    public void Save()
    {
        if (_host is null || SavePath is null)
        {
            return;
        }

        // B2712: after a failed step the state may be half advanced - it never replaces the last good save game.
        if (IsFaulted)
        {
            return;
        }

        // The content fingerprint lets a replay tell changed data from lost determinism (once per world, ~1.5 MB).
        _contentFingerprint ??= ContentFingerprint.TryCompute(_contentDirectory);
        SaveGameStore.Save(SavePath, StateCodec.Capture(_host) with { ContentFingerprint = _contentFingerprint });
        Saved?.Invoke(SavePath);
    }

    /// <summary>
    /// B2712: a world step threw. The world stops (speed 0, no more steps), the state goes once to the rescue file
    /// (never over the save game), and the player is told calmly. The last good save game stays as it was.
    /// </summary>
    /// <summary>Runs ticks of the world unless it is faulted; an exception from a step faults it (B2712).</summary>
    internal void RunGuarded(long ticks)
    {
        if (_host is null || ticks <= 0 || IsFaulted)
        {
            return;
        }

        try
        {
            _host.World.Run(ticks);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Fault(e);
        }
    }

    /// <summary>The smoke's fault check (TL #24690): the expected failure is logged as a line, not as an error.</summary>
    internal bool QuietFaults { get; set; }

    private void Fault(Exception e)
    {
        IsFaulted = true;
        Speed = 0;
        _accumulator = 0;
        if (QuietFaults)
        {
            GD.Print($"WORLD_STEP_FAILED (expected by the check) {e.GetType().Name}: {e.Message}");
        }
        else
        {
            GD.PushError($"WORLD_STEP_FAILED {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
        }

        string? rescue = null;
        if (_host is not null && RescuePath is { } path)
        {
            try
            {
                SaveGameStore.Save(path, StateCodec.Capture(_host) with { ContentFingerprint = _contentFingerprint });
                rescue = path;
            }
            catch (Exception saveError) when (saveError is not OutOfMemoryException)
            {
                GD.PushWarning($"RESCUE_SAVE_FAILED {saveError.GetType().Name}: {saveError.Message}");
            }
        }

        Faulted?.Invoke(e, rescue);
    }

    private void Begin(SimulationHost host, string? savePath)
    {
        if (_host is not null)
        {
            throw new InvalidOperationException("The presenter already shows a world; create a new presenter for another world.");
        }

        _host = host;
        SavePath = savePath;
        _askedLocale = host.DisplayLocale;
        _sentSpeed = host.Pace.Speed;
        _sentFollowed = host.Pace.FollowedId;

        // Talking (B6 R13): only the live service answers. Without it (routine mode, or the service
        // failed to start) nothing answers and the core gives the calm "no answer" with the favour back
        // (R16, review GW1 #131) - never made-up mock words in front of the player.
        host.Conversation.Port = _conversationPort;
        // A1719 (B2767): the run trace reads along; one that cannot start is no reason to stop the game.
        // A1787 part 2 (Marcel W2246): in the game's log folder, one folder per world - it outlives the world folder.
        if (savePath is not null && Path.GetDirectoryName(savePath) is { Length: > 0 })
        {
            try
            {
                _trace = RunTraceWriter.Start(host, GameData.LogsFor(savePath), _contentDirectory);
                if (_trace is not null)
                {
                    _trace.Failed += e => GD.PushWarning($"RUN_TRACE_OFF {e.GetType().Name}: {e.Message}");
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GD.PushWarning($"RUN_TRACE_FAILED {e.GetType().Name}: {e.Message}");
            }
        }

        if (savePath is not null)
        {
            // Autosave every game day (B2487) - or when the compute night begins, or not at all (A1749, the player's
            // choice). Like AutoSaver, but a failure must not escape into World.Step: it would cost the remaining ticks
            // of the frame and the player would not know.
            var wasNight = host.Inventions.IsComputeNight == true;
            host.World.BoundaryReached += (_, boundary) =>
            {
                var night = host.Inventions.IsComputeNight == true;
                var nightBegan = night && !wasNight;
                wasNight = night;
                if (GlassWorld.Presentation.Ui.GameOptions.SavesNow(AutoSaveMode, boundary == TimeBoundary.Day, nightBegan))
                {
                    try
                    {
                        Save();
                        AutoSaved?.Invoke();
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        GD.PushWarning($"SAVE_FAILED autosave {e.GetType().Name}: {e.Message}");
                        SaveFailed?.Invoke(e);
                    }
                }

                // The learning log is written at every new game day, whatever the autosave mode (review GW3 #536).
                if (boundary != TimeBoundary.Day)
                {
                    return;
                }

                // A1620 (B2685): the learning log of the finished day, with the world's logs (A1787 part 2). Its own
                // try (review GW3 #353): a log that cannot be written is no failed save and never reaches World.Step.
                try
                {
                    if (SavePath is { Length: > 0 } save && Path.GetDirectoryName(save) is { Length: > 0 })
                    {
                        LearningLogWriter.WriteFinishedDays(host, GameData.LogsFor(save), _contentDirectory);
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    GD.PushWarning($"LEARNING_LOG_FAILED {e.GetType().Name}: {e.Message}");
                }
            };
        }

        if (WorldLookChoice.ForWorld(host.Map is not null) == WorldLookMode.Island)
        {
            BeginIsland();
            return;
        }

        foreach (var inhabitant in _host.Inhabitants.All)
        {
            var figure = new MeshInstance3D
            {
                Name = inhabitant.Id,
                Mesh = new CapsuleMesh { Radius = 0.6f, Height = 1.8f },
            };
            AddChild(figure);
            _figures[inhabitant.Id] = figure;
        }

        foreach (var (id, figure) in _figures)
        {
            var label = new GlassWorld.Game.World.ScreenBubble { Name = "Thought", Position = new Vector3(0, 1.6f, 0), Visible = false };
            figure.AddChild(label);
            _thoughts[id] = (label, 0);
        }

        _objects = new MultiMeshInstance3D { Name = "Objects" };
        AddChild(_objects);
        UpdateVisuals();
        BeginPlaceholderCamera();
        LightTheScene(_contentDirectory, ReadLook(_contentDirectory));
    }

    /// <summary>
    /// The language the UI shows (the TranslationServer locale the settings set), as the core knows it;
    /// another one falls back to the UI's fallback language (#20043: no fixed "de" any more).
    /// </summary>
    private static string UiLocale()
    {
        var shown = TranslationServer.GetLocale();
        return Localization.TextCatalogs.SupportedLocales.FirstOrDefault(l => shown.StartsWith(l, StringComparison.Ordinal))
            ?? Localization.TextCatalogs.SupportedLocales[0];
    }

    /// <summary>
    /// If the player switched the language, new requests use it from the next tick (a logged command, so
    /// replays stay identical); questions already asked are not asked again.
    /// </summary>
    private void FollowUiLanguage()
    {
        var locale = UiLocale();
        if (_host is null || locale == _askedLocale)
        {
            return;
        }

        _askedLocale = locale;
        _host.Decisions.Submit(new PlayerCommand(DecisionsSystem.SetDisplayLocale, null) { Text = locale });
    }

    /// <summary>
    /// A1587 (B2804): the core learns the game's speed and whom the camera follows as logged commands, so it can pace
    /// the AI by them and a replay does the same. Sent when they change; a pause and speeds the data do not offer
    /// (screenshot runs) are not sent - the core keeps the last speed.
    /// </summary>
    private void FollowPace()
    {
        if (_host is null)
        {
            return;
        }

        var speed = (int)Math.Round(Speed);
        if (speed != _sentSpeed && Math.Abs(Speed - speed) < 1e-9
            && (speed == 1 || _host.World.Calendar.Settings.FastForwardFactors.Contains(speed)))
        {
            _sentSpeed = speed;
            _host.Decisions.Submit(new PlayerCommand(AiPace.SetSpeed, null) { Amount = speed });
        }

        var followed = _rig?.FollowedId;
        if (!string.Equals(followed, _sentFollowed, StringComparison.Ordinal))
        {
            _sentFollowed = followed;
            _host.Decisions.Submit(new PlayerCommand(AiPace.SetFollowed, followed));
        }
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_host is null)
        {
            return;
        }

        FollowUiLanguage();
        FollowPace();
        var calendar = _host.World.Calendar;
        _accumulator += delta * Speed / calendar.RealSecondsPerTickAtNormalSpeed;
        var ticks = Math.Min((long)_accumulator, calendar.Settings.MaxTicksPerFrame);
        _accumulator -= ticks;
        _accumulator = Math.Min(_accumulator, calendar.Settings.MaxTicksPerFrame);
        var begun = FrameProbe.Begin();
        RunGuarded(ticks);
        FrameProbe.End(FrameProbe.Section.Core, begun);
        FrameProbe.Count(ticks);

        if (Mode == WorldLookMode.Island)
        {
            begun = FrameProbe.Begin();
            ProcessIsland(ticks);
            FrameProbe.End(FrameProbe.Section.Island, begun);
            begun = FrameProbe.Begin();
            FollowNature(delta);
            FrameProbe.End(FrameProbe.Section.Nature, begun);
            begun = FrameProbe.Begin();
            _birthNight?.Update(Speed > 0 ? delta : 0); // A1394 part 5: a pause holds the light of a birth
            FadeRestLights(); // A1394 part 4: the light of one who died fades out
            FollowTheClock();
            FrameProbe.End(FrameProbe.Section.Clock, begun);
            begun = FrameProbe.Begin();
            _clock += delta;
            ShowThoughts();
            ObserverCamera();
            KeepFiguresVisible();
            FrameProbe.End(FrameProbe.Section.Presenter, begun);
            return;
        }

        if (ticks > 0)
        {
            UpdateVisuals();
        }

        FollowTheClock();
        _clock += delta;
        ShowThoughts();
        LayPlaceholderGround();
        ObserverCamera();
    }

    /// <inheritdoc/>
    public override void _ExitTree()
    {
        RestoreScene();
        _trace?.Dispose();
        _trace = null;
        _livePort?.Dispose();
        _conversationPort?.Dispose();
        _jobPort?.Dispose();
        _helpPort?.Dispose();
        _setupPort?.Dispose();
        _setupPort = null;
        _textCheckPort?.Dispose();
        _textCheckPort = null;
        if (_service is not null)
        {
            // ADR-0006: shutdown endpoint unloads the model (frees VRAM), then the process is killed.
            // At least 20 s: the service unloads the model first (GW2 #30).
            _service.StopAsync(LocalAiService.StopTimeout).GetAwaiter().GetResult();
            _service.Dispose();
            GD.Print("AI_SERVICE stopped");
            _service = null;
        }
    }

    /// <summary>A3108: further settings for the AI service from the player's choices (the consent to start Ollama); set before the world starts.</summary>
    public IReadOnlyDictionary<string, string>? AiEnvironment { get; set; }

    private IDecisionPort CreatePort(string contentDirectory)
    {
        // A1421 (B10-S2): a release carries the service next to the game (embedded Python); then the AI is live unless
        // GLASSWORLD_AI says otherwise. Without a package only GLASSWORLD_AI=live starts it (development, test packages).
        var mode = System.Environment.GetEnvironmentVariable("GLASSWORLD_AI");
        var package = OS.HasFeature("editor") ? null : LocalAiService.PackagedService(Path.GetDirectoryName(OS.GetExecutablePath()) ?? string.Empty);
        if (package is null ? !string.Equals(mode, "live", StringComparison.Ordinal) : string.Equals(mode, "mock", StringComparison.Ordinal))
        {
            // A3255 (GWTL #56139, D4783): the game without AI does not check each request against the schema in the tick
            // (3-40 ms on the main thread); the core's requests are checked by the tests.
            return MockDecisionPort.FromContent(contentDirectory, validateRequests: false);
        }

        // The AI service runs from the repository (uv project). An exported build sits elsewhere, so
        // GLASSWORLD_AI_ROOT may name the folder that holds it (test package, until B10 packages the service).
        // A test variant of the data (GLASSWORLD_CONTENT) lies elsewhere; the service still starts from the real
        // repository (A1558), unless GLASSWORLD_AI_ROOT names another.
        var repository = LocalAiService.RepositoryRoot(ContentLocator.Variant is null ? contentDirectory : ContentLocator.RealContentDirectory(), System.Environment.GetEnvironmentVariable(LocalAiService.RootVariable));
        try
        {
            if (package is not null)
            {
                // The game looks for the made sounds and pictures where the packaged service writes them.
                foreach (var (name, folder) in LocalAiService.PackagedFolders(GameData.At("ai-service")))
                {
                    System.Environment.SetEnvironmentVariable(name, folder);
                }

                _service = LocalAiService.StartPackaged(package, GameData.At("ai-service"), Path.Combine(GameData.Logs, "ki"), AiEnvironment);
                GD.Print($"AI_SERVICE packaged {package}");
            }
            else
            {
                _service = LocalAiService.Start(repository, GameData.At("ai-service"), Path.Combine(GameData.Logs, "ki"), AiEnvironment);
            }

            if (_service.StaleKilled is { } stale)
            {
                GD.Print($"AI_SERVICE ended leftover service from an earlier session (pid {stale})");
            }

            var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(
                System.IO.File.ReadAllText(System.IO.Path.Combine(contentDirectory, "decider", "settings.json")));
            _livePort = HttpDecisionPort.ForService(_service, settings.DeadlineMs);

            // Generation jobs (inventions, D471): only with the live service; with the mock the system is dormant.
            _jobPort = HttpJobPort.ForService(_service);
            _helpPort = HttpHelpPort.ForService(_service, settings.DeadlineMs);
            _setupPort = HttpSetupPort.ForService(_service);
            _conversationPort = HttpConversationPort.ForService(_service, settings.DeadlineMs);
            _textCheckDeadlineMs = Math.Clamp(settings.DeadlineMs, 100, 60000); // the contract's range
            _textCheckPort = HttpTextCheckPort.ForService(_service, _textCheckDeadlineMs);
            GD.Print($"AI_SERVICE live on port {_service.Port}");
            return _livePort;
        }
        catch (Exception ex) when (LocalAiService.IsStartFailure(ex))
        {
            // B3 A3: without the service the world runs on in routine mode; questions simply stay open.
            GD.PushWarning($"AI service not started ({ex.Message}); inhabitants live in routine mode.");
            return new SilentPort();
        }
    }

    private bool _groundReady;
    private bool _cameraHeld;

    /// <summary>Picture runs only: the camera stays where the run puts it (the rig neither moves it nor reads input).</summary>
    public bool CameraHeld
    {
        get => _cameraHeld;
        set
        {
            _cameraHeld = value;
            if (_rig is not null)
            {
                _rig.Held = value;
            }
        }
    }

    /// <summary>On first use the B0 island placeholder is hidden and a plain ground is laid under the placeholder world.</summary>
    private void LayPlaceholderGround()
    {
        if (_groundReady || _host is null)
        {
            return;
        }

        _groundReady = true;
        if (GetParent()?.GetNodeOrNull<Node3D>("IslandPlaceholder") is { } island)
        {
            island.Visible = false;
        }

        AddChild(new MeshInstance3D
        {
            Name = "PlaceholderGround",
            Mesh = new PlaneMesh { Size = new Vector2(PlaceholderGroundM.Width, PlaceholderGroundM.Depth) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.86f, 0.78f, 0.55f) },
        });
    }

    /// <summary>Check runs only (A3239): "closed" or "open" for the inhabitant's figure (one who died too), "-" without one.</summary>
    internal string EyesForShots(string inhabitantId) =>
        (_islandNodes.TryGetValue(inhabitantId, out var node) ? node : DepartedFigure(inhabitantId)) is GlassWorld.Game.World.FigureView figure
            ? (figure.EyesClosed ? "closed" : "open")
            : "-";

    /// <summary>Check runs only (A3239): where the inhabitant's figure faces (degrees, camera yaw), null without one.</summary>
    internal double? FacingForShots(string inhabitantId) =>
        _islandNodes.TryGetValue(inhabitantId, out var node) && node is GlassWorld.Game.World.FigureView figure ? figure.FacingDeg : null;

    /// <summary>Check runs only (A3239): where the inhabitant's face points (world direction), null without one.</summary>
    internal Vector3? FaceForShots(string inhabitantId) =>
        _islandNodes.TryGetValue(inhabitantId, out var node) && node is GlassWorld.Game.World.FigureView figure ? figure.FaceDirection : null;

    /// <summary>Whether an inhabitant's figure lies now (island figures; the placeholder world has none lying).</summary>
    internal bool LiesNow(string inhabitantId) =>
        _islandNodes.TryGetValue(inhabitantId, out var node) && node is GlassWorld.Game.World.FigureView { Lying: true };

    /// <summary>A3123: whether an inhabitant's ouch bubble stands over its head now and hides the question mark there.</summary>
    internal bool OuchHidesQuestionMark(string inhabitantId) =>
        _islandNodes.TryGetValue(inhabitantId, out var node) && node is GlassWorld.Game.World.FigureView { OuchHidesQuestionMark: true };

    /// <summary>A1466 check runs: how far a figure sitting on the ground sits above it (m), or null when it does not sit there.</summary>
    internal double? GroundSeatClearance(string inhabitantId) =>
        _islandNodes.TryGetValue(inhabitantId, out var node) && node is GlassWorld.Game.World.FigureView figure ? figure.GroundSeatClearance : null;

    /// <summary>A1466 check runs: the first seated clip of the figure data, or null.</summary>
    internal string? SeatedClipForShots => _figuresLook?.Sitting.SeatedClips.FirstOrDefault();

    /// <summary>A1466 check runs: makes a figure show a library clip instead of its own (null = its own again).</summary>
    internal void ClipForShots(string inhabitantId, string? clipId)
    {
        if (_islandNodes.TryGetValue(inhabitantId, out var node) && node is GlassWorld.Game.World.FigureView figure)
        {
            figure.ClipForShots = clipId;
        }
    }

    private void ShowThoughts()
    {
        if (_host is null)
        {
            return;
        }

        foreach (var sequenced in _host.Inhabitants.EventsSince(_seenEvents))
        {
            _seenEvents = sequenced.Seq;
            var e = sequenced.Event;
            MarkThing(e); // A1796: a thing just built gets a calm place mark
            if (e.Kind == Simulation.Player.PlayerSystem.GiftPlaced && e.TargetId is { Length: > 0 } gift)
            {
                _objectsView?.Drop(gift); // A3114: the player's gift sinks down from the sky
            }

            if (LiesNow(e.InhabitantId))
            {
                // D1112 #8: a figure lying asleep neither speaks nor thinks on screen (the core keeps sleepers quiet too, A1710).
                continue;
            }

            // A1732 (B2716): the inhabitant's own moments may show on its body (cheering at an invention).
            if (_islandFigures.TryGetValue(e.InhabitantId, out var expressing) && expressing.Express(e.Kind, e.Detail, e.Outcome) is { } shown)
            {
                JoinInAround(e.InhabitantId, expressing, shown.Id);
            }

            if (TalkBubble.For(e.Kind, e.Text, _look?.Labels.SpeechS ?? (ThoughtSeconds + 2)) is { } talk)
            {
                // Talking (B6 R13): "..." while it thinks, then the answer or a question mark; the figures
                // show that they heard and the camera follows the one spoken to (W1688).
                if (_thoughts.TryGetValue(e.InhabitantId, out var said))
                {
                    said.Label.Text = talk.Text;
                    said.Label.Visible = talk.Seconds > 0;
                    _thoughts[e.InhabitantId] = (said.Label, _clock + Shorter(talk.Seconds));
                }

                _speechUntil[e.InhabitantId] = TalkBubble.IsSpeech(e.Kind, e.Text) ? _clock + Shorter(talk.Seconds) : 0;
                React(e);
                continue;
            }

            if (e.Kind == "thought" && e.Text is { Length: > 0 } text && _thoughts.TryGetValue(e.InhabitantId, out var bubble)
                && _clock >= _speechUntil.GetValueOrDefault(e.InhabitantId))
            {
                // A thought never covers a spoken answer still showing (W1688).
                bubble.Label.Text = text;
                bubble.Label.Visible = true;
                _thoughts[e.InhabitantId] = (bubble.Label, _clock + Shorter(_look?.Labels.ThoughtSeconds ?? ThoughtSeconds));
                ObserveThought(e.InhabitantId);
            }
        }

        foreach (var bubble in _thoughts.Values)
        {
            if (bubble.Label.Visible && _clock > bubble.Until)
            {
                bubble.Label.Visible = false;
            }
        }
    }

    /// <summary>
    /// How long a line stays: at high speed the data's shorter time, so lines do not pile up (W1687). A waiting
    /// "…" (much longer than any line) is kept.
    /// </summary>
    private double Shorter(double seconds)
    {
        if (_look?.Labels is not { } labels || seconds > 60)
        {
            return seconds;
        }

        return Speed >= labels.FastFromSpeed ? Math.Min(seconds, labels.ThoughtSecondsFast) : seconds;
    }

    /// <summary>
    /// The screen layer for thoughts and said sentences (W1687): one line per inhabitant, never on top of
    /// another, inside <paramref name="area"/> (below the top bar, beside the side panel).
    /// </summary>
    public void ShowBubbles(Func<Rect2?> area, Func<float> uiScale)
    {
        if (GetNodeOrNull<GlassWorld.Game.World.BubbleOverlay>("Bubbles") is { } old)
        {
            old.QueueFree();
        }

        var overlay = new GlassWorld.Game.World.BubbleOverlay
        {
            Name = "Bubbles",
            Bubbles = () => _thoughts.Select(t => (t.Key, t.Value.Label)),
            Area = area,
            WidthPx = () => (_look?.Labels.BubbleWidthPx ?? 440) * uiScale(),
            OrderHysteresisPx = () => (float)(_look?.Labels.BubbleOrderHysteresisPx ?? 0) * uiScale(),
        };
        AddChild(overlay);
    }

    /// <summary>Smoke only: the bubbles on screen now.</summary>
    public IReadOnlyList<(string Id, Rect2 Box)> BubblesShown() =>
        GetNodeOrNull<GlassWorld.Game.World.BubbleOverlay>("Bubbles")?.Shown() ?? [];

    /// <summary>Smoke only: makes an inhabitant say <paramref name="text"/> now.</summary>
    public void SayForCheck(string inhabitantId, string text)
    {
        if (_thoughts.TryGetValue(inhabitantId, out var bubble))
        {
            bubble.Label.Text = text;
            bubble.Label.Visible = true;
            _thoughts[inhabitantId] = (bubble.Label, _clock + 60);
        }
    }

    /// <summary>Decider that never answers (service could not be started): questions stay open (B2487).</summary>
    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    private void UpdateVisuals()
    {
        if (_host is null || _objects is null)
        {
            return;
        }

        foreach (var inhabitant in _host.Inhabitants.All)
        {
            _figures[inhabitant.Id].Position = new Vector3((float)inhabitant.Position.X, 0.9f, (float)inhabitant.Position.Z);
        }

        var objects = _host.Objects.All.ToList();
        if (objects.Count != _objectCount)
        {
            var multimesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = new SphereMesh { Radius = 0.25f, Height = 0.5f },
                InstanceCount = objects.Count,
            };
            for (var i = 0; i < objects.Count; i++)
            {
                multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3((float)objects[i].Position.X, 0.25f, (float)objects[i].Position.Z)));
            }

            _objects.Multimesh = multimesh;
            _objectCount = objects.Count;
        }
    }
}
