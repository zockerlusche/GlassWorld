using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Game.Audio;
using GlassWorld.Game.Localization;
using GlassWorld.Game.Ui;
using GlassWorld.Game.Ui.Components;
using GlassWorld.Game.Ui.Screens;
using GlassWorld.Presentation.Ui;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Safety;
using Godot;

namespace GlassWorld.Game;

/// <summary>
/// Root of the start scene: main menu (B6 R3), the running world with its screen and pause menu, and
/// the player settings (R4). Development and check runs skip the menu and start the placeholder world
/// at once: <c>--smoke-frames=N</c> (headless smoke, prints marker lines and quits after N frames),
/// <c>--ui-shots=&lt;dir&gt;</c> (screenshots) and <c>--seed=N</c> (world seed, default 1).
/// <c>--debug</c> lets the core accept debug commands (the debug jumps of the debug view, B2-6 R31);
/// without it they are refused. <c>--benchmark=CSV</c> or <c>--island</c> hand over to the island scene
/// (world/island.tscn: benchmark, shot tool, checks) with the same arguments: an exported build takes no
/// scene path on the command line, so this is the way in for it. These two are for measurements and
/// checks only, not a feature for players: the island scene has no menu and saves nothing.
/// </summary>
public partial class Main : Node3D
{
    private const string SmokeArgument = "--smoke-frames=";
    private const string SeedArgument = "--seed=";
    private const string DebugArgument = "--debug";

    private const string TourArgument = "--ui-tour=";
    private const string TourRunArgument = "--tour-run-s=";
    private const string TourLocaleArgument = "--tour-locale=";
    private const string NightShotsArgument = "--night-shots=";
    private const string NightLimitArgument = "--night-limit=";
    private const string BenchmarkArgument = "--benchmark=";
    private const string IslandArgument = "--island";
    private const string LoadSaveArgument = "--load-save=";
    private const string CloseCheckArgument = "--close-check";
    private const string LookAtArgument = "--look-at=";
    private const string NewWorldArgument = "--new-world=";
    private const string RunSecondsArgument = "--run-s=";
    private const string FilmFireArgument = "--film-fire"; // A1543: check runs only - a burning fire beside the first inhabitant
    private const string SpeedArgument = "--speed=";

    // A1749 (Marcel W2271): the speed a world starts with, from the command line only (the menu has no such option).
    private double? _speedArgument;
    private const string IslandScene = "res://world/island.tscn";
    private string? _shotsFolder;

    // A save game a check run starts from (debug builds only, A1375): pictures of a world that has come far.
    private string? _loadSave;
    private bool _closeCheck;

    // Where a check run's camera looks (x, z, distance in m; debug builds only, A1375).
    private (double X, double Z, double Distance)? _lookAt;
    // A run like a player's (B2768): a new world made as the menu's form makes it, and how long it runs at the
    // fastest speed before it quits saved (0 = until the window is closed).
    private NewWorldChoice? _newWorld;
    private double _runS;
    private bool _filmFire;
    private bool _quitting;
    private bool _tour;
    private string _tourLocale = "de";
    private double _tourRunS;
    private bool _nightShots;
    private double _nightLimitS = 900;
    private string _contentDirectory = string.Empty;
    private GlassWorld.Presentation.World.MadeObjectStore? _collection;
    private int _smokeFrames;
    private int _frame;
    private ulong _seed = 1;
    private bool _seedGiven;

    /// <summary>Debug commands of the core (debug jumps, B2-6 R31): only with <c>--debug</c>, off otherwise.</summary>
    private bool _debugCommands;
    private UiStyle? _baseStyle;
    private UiStyle? _style;
    private SoundMix? _mix;
    private SettingsLimits? _limits;
    private PlayerSettings _settings = new();
    private string _settingsPath = string.Empty;
    private WorldLibrary? _library;
    private MainMenu? _menu;
    private WorldPresenter? _world;

    // A3145: the open settings window (hears the name check's verdicts) and the name being checked now.
    private SettingsWindow? _settingsWindow;
    private string? _nameChecking;
    private WorldAudio? _audio;
    private FeelingSymbols? _symbols;
    private GameScreen? _screen;
    private WorldMeta? _meta;
    private GwWindow? _pause;

    /// <summary>Whether the autosave notice was shown in this session (once is enough).</summary>
    private bool _autosaveNoticeShown;

    /// <summary>A3134: this run is the FPS benchmark in the game scene (<c>--benchmark=</c> with <c>crowd.game_screen</c>).</summary>
    private bool _gameBenchmark;
    private double _speedBeforePause = 1;
    private bool _settingsDirty;
    private MenuData? _menuData;

    /// <inheritdoc/>
    public override void _Ready()
    {
        // A3134 (B6 R18): the benchmark with crowd.game_screen runs in this scene, with the game screen open.
        _gameBenchmark = GlassWorld.Game.World.GameBenchmark.Wanted(OS.GetCmdlineUserArgs(), ContentLocator.ContentDirectory());
        if (!_gameBenchmark && OS.GetCmdlineUserArgs().Any(a => a == IslandArgument || a.StartsWith(BenchmarkArgument, StringComparison.Ordinal)))
        {
            // The export templates refuse a scene path on the command line ("compiled without support for
            // path overrides"), so the island scene's runs start here; it reads the same arguments itself.
            GD.Print($"MAIN_TO_ISLAND {IslandScene}");
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, IslandScene);
            return;
        }

        if (TimedShots.FromEnvironment() is { } shots)
        {
            AddChild(shots);
        }

        GD.Print($"GlassWorld started, core: {CoreInfo.AssemblyName}");

        // Closing the window always saves first (B2469); the quit happens in _Notification.
        GetTree().AutoAcceptQuit = false;
        var textsLoaded = TextCatalogs.Install();
        ReadArguments();
        _contentDirectory = ContentLocator.ContentDirectory();
        var audioLoaded = RetroAudio.Load() & MurmurAudio.Load();
        _baseStyle = UiSetup.Load();
        _mix = ContractSerializer.Deserialize<SoundMix>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "sound", "mix.json")));
        _library = new WorldLibrary(GameData.At("worlds"));
        ArchiveGoneWorldLogs(_library.Root);
        if (_baseStyle is not null)
        {
            _menuData = LoadMenuData(_library);
            // A1815: the camera and time keys exist from the start - the settings lay them anew also in the main menu.
            InputDefaults.Ensure(ScreenModel.TimeChoices(Simulation.Time.WorldCalendar.FromJson(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "world", "time.json"))).Settings).Count);
            var quality = ContractSerializer.Deserialize<LookQuality>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "look", "quality.json")));
            _limits = new SettingsLimits(_baseStyle.Tokens, TextCatalogs.SupportedLocales, _mix.PlayerVolumeDb, _menuData.Options.PlayerNameMaxLength, _menuData.Guard, _mix.DefaultsVersion)
            {
                // B3051: a new default reaches only its bus; the volumes players set stay.
                MixKeepFrom = _mix.DefaultsKeepFrom ?? 0,
                BusDefaultSince = _mix.Buses.Where(b => b.DefaultSince is not null).ToDictionary(b => SettingsWindow.BusKey(b.Id), b => b.DefaultSince!.Value, StringComparer.Ordinal),
                QualityLevels = [.. quality.Levels.Select(l => l.Id)],
                QualityDefault = quality.DefaultLevel,
                KeyActions = [.. SettingsWindow.KeyActions()],
            };

            // Check runs use the defaults, so a player's settings file never changes a smoke result.
            _settingsPath = SettingsStore.DefaultPath;
            _settings = CheckRun ? PlayerSettings.Parse(null, _limits) : SettingsStore.Load(_settingsPath, _limits);

            // A1789 (B2826): a moved window is kept in the settings (written with them when the game quits or settings close).
            GwWindow.PlaceChosen += (key, place) =>
            {
                if (_limits is not null)
                {
                    _settings = (_settings with { WindowPlaces = new Dictionary<string, string>(_settings.WindowPlaces, StringComparer.Ordinal) { [key] = WindowPlacement.Format((place.X, place.Y)) } }).Clamp(_limits);
                    _settingsDirty = true;
                }
            };

            ApplySettings(_settings);
        }

        // A check run's save that is not there ends the run with a clear line (review GW3 #292), not a stack trace.
        if (_loadSave is { } missing && !System.IO.File.Exists(missing))
        {
            GD.PushError($"LOAD_SAVE_FAIL no save game at '{missing}'");
            GetTree().Quit(1);
            return;
        }

        if (_gameBenchmark)
        {
            StartGameBenchmark();
            return;
        }

        // B2768: a night run with a window, as Marcel plays it (new world from the menu, save after every day,
        // learning log), but without anyone at the menu.
        if (_newWorld is { } choice && _smokeFrames == 0 && _shotsFolder is null && _loadSave is null)
        {
            StartNewWorldRun(choice);
            return;
        }

        if (_smokeFrames > 0 || _shotsFolder is not null || _seedGiven || _loadSave is not null || _baseStyle is null)
        {
            var spatialReady = StartWorld(_loadSave is { } save ? presenter => presenter.Load(_contentDirectory, CheckCopy(save)) : presenter => presenter.Start(_contentDirectory, _seed), null);
            if (_lookAt is { } look && _world is not null)
            {
                GD.Print($"LOOK_AT x={look.X} z={look.Z} distance={look.Distance} ok={_world.LookAt(look.X, look.Z, look.Distance)}");
            }

            if (_closeCheck && _loadSave is not null)
            {
                CloseCheckLoaded();
                return;
            }

            if (_shotsFolder is not null && _style is not null)
            {
                _ = _nightShots ? NightShotsAsync() : _momentShots ? MomentShotsAsync() : _actionShots ? ActionShotsAsync() : _coverShots ? CoverShotsAsync() : _expressShots ? ExpressShotsAsync() : _tour ? TourAsync(_style) : TakeShotsAsync(_style);
            }
            else if (_tour || _nightShots)
            {
                // Without the UI style there is nothing to tour: say so and end the run (review GW1 #214),
                // instead of an open window that prints nothing.
                GD.PushError($"{(_nightShots ? "NIGHT_SHOTS_FAIL" : "UI_TOUR_FAIL")} the UI style did not load");
                GetTree().Quit(1);
            }

            if (_smokeFrames > 0)
            {
                StartChecks(textsLoaded, audioLoaded, spatialReady);
            }

            return;
        }

        ShowMenu();
    }

    /// <inheritdoc/>
    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
        {
            SaveAndQuit();
        }
    }

    private void ReadArguments()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith(SmokeArgument, StringComparison.Ordinal)
                && int.TryParse(arg.AsSpan(SmokeArgument.Length), out var frames)
                && frames > 0)
            {
                _smokeFrames = frames;
            }

            if (arg.StartsWith(UiShots.Argument, StringComparison.Ordinal))
            {
                _shotsFolder = arg[UiShots.Argument.Length..];
            }

            // A1394 part 8 (Spec 34 A13): the family fixture the core made (Simulation.Headless fixture) for the smoke check.
            if (arg.StartsWith(FixtureArgument, StringComparison.Ordinal))
            {
                _fixturePath = arg[FixtureArgument.Length..];
            }

            // The compute night in pictures (B7-S8/S10): one picture per stage of the night scene.
            if (arg.StartsWith(NightShotsArgument, StringComparison.Ordinal))
            {
                _shotsFolder = arg[NightShotsArgument.Length..];
                _nightShots = true;
            }

            if (arg.StartsWith(NightLimitArgument, StringComparison.Ordinal)
                && double.TryParse(arg[NightLimitArgument.Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var limit) && limit > 0)
            {
                _nightLimitS = limit;
            }

            if (arg.StartsWith(TourRunArgument, StringComparison.Ordinal)
                && double.TryParse(arg[TourRunArgument.Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var run) && run > 0)
            {
                _tourRunS = run;
            }

            // Pictures at look/pick moments (W1936), check runs only.
            if (OS.IsDebugBuild() && ReadActionShotsArgument(arg))
            {
                continue;
            }

            // Pictures of moments from look/moment_shots.json (gift, animal, tame animal, sleeper; GWTL #51900), check runs only.
            if (OS.IsDebugBuild() && ReadMomentShotsArgument(arg))
            {
                continue;
            }

            // Pictures of a figure showing an expression (A1542 knock, A1732 cheer), check runs only.
            if (OS.IsDebugBuild() && ReadExpressShotsArgument(arg))
            {
                continue;
            }

            // Pictures of a figure behind a rock (A1712), check runs only.
            if (OS.IsDebugBuild() && ReadCoverShotsArgument(arg))
            {
                continue;
            }

            // The full tour (TL #24631): after the normal tour, one step deeper into every window.
            if (ReadTourFullArgument(arg))
            {
                continue;
            }

            // A1343: the tour's language (default German); the pictures then carry it in their name, e.g. 1920x1080_en_….
            if (arg.StartsWith(TourLocaleArgument, StringComparison.Ordinal))
            {
                _tourLocale = arg[TourLocaleArgument.Length..];
                continue;
            }

            // The UI tour (W1757): every menu and window, in both layouts, one picture each.
            if (arg.StartsWith(TourArgument, StringComparison.Ordinal))
            {
                _shotsFolder = arg[TourArgument.Length..];
                _tour = true;
            }

            if (arg.StartsWith(SeedArgument, StringComparison.Ordinal)
                && ulong.TryParse(arg.AsSpan(SeedArgument.Length), out var seed))
            {
                _seed = seed;
                _seedGiven = true;
            }

            // Check runs only (A1375): never in an exported game, so a player's world list stays the only way in.
            if (arg.StartsWith(LookAtArgument, StringComparison.Ordinal) && OS.IsDebugBuild())
            {
                var parts = arg[LookAtArgument.Length..].Split(',');
                var numbers = parts.Select(p => double.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToList();
                if (numbers.Count is 2 or 3 && numbers.All(double.IsFinite))
                {
                    _lookAt = (numbers[0], numbers[1], numbers.Count == 3 ? numbers[2] : 12);
                }
                else
                {
                    GD.PushWarning($"LOOK_AT ignored '{arg}' (expected --look-at=X,Z[,DISTANCE])");
                }
            }

            if (arg.StartsWith(LoadSaveArgument, StringComparison.Ordinal) && OS.IsDebugBuild())
            {
                _loadSave = arg[LoadSaveArgument.Length..];
            }

            if (arg == CloseCheckArgument && OS.IsDebugBuild())
            {
                _closeCheck = true;
            }

            if (arg.StartsWith(NewWorldArgument, StringComparison.Ordinal))
            {
                _newWorld = ParseNewWorld(arg[NewWorldArgument.Length..]);
            }

            if (arg == FilmFireArgument)
            {
                _filmFire = true;
            }

            if (arg.StartsWith(RunSecondsArgument, StringComparison.Ordinal)
                && double.TryParse(arg[RunSecondsArgument.Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var runS) && runS > 0)
            {
                _runS = runS;
            }

            if (arg.StartsWith(SpeedArgument, StringComparison.Ordinal)
                && double.TryParse(arg[SpeedArgument.Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var speedArg) && speedArg >= 0)
            {
                _speedArgument = speedArg;
            }

            if (arg == DebugArgument)
            {
                _debugCommands = true;
            }
        }
    }

    /// <summary>Applies settings at once (R4): language, UI and text size, contrast, hints, volumes.</summary>
    private void ApplySettings(PlayerSettings settings)
    {
        if (_baseStyle is null || _mix is null)
        {
            return;
        }

        if (settings.Language is not null)
        {
            TextCatalogs.SetLanguage(settings.Language);
        }

        _style = _baseStyle.With(settings.ToUiSettings());
        UiSetup.Apply(GetTree().Root, _style);
        if (_symbols is not null)
        {
            _symbols.Style = _style;
        }
        _screen?.ApplySettings(settings, _style);
        WorldAudio.ApplyVolumes(_mix, settings.BusVolumesDb);

        // A1748: the graphics - window, V-Sync, frame rate now; the quality level when the next world is built.
        DisplaySettings.Apply(settings);
        WorldPresenter.QualityChoice = settings.Quality;

        // A1749: when the world saves itself.
        WorldPresenter.AutoSaveMode = settings.AutoSave;

        // A1815: the player's keys.
        if (_limits is not null)
        {
            InputDefaults.Apply(_limits.KeyActions, settings.KeyBindings);
        }

        // A1789 (B2826): where the player put the windows.
        GwWindow.Remembered.Clear();
        foreach (var (key, text) in settings.WindowPlaces)
        {
            if (WindowPlacement.Parse(text) is { } place)
            {
                GwWindow.Remembered[key] = new Vector2(place.X, place.Y);
            }
        }

        // A1749 (B2825): the mouse axes of the camera.
        GlassWorld.Game.World.CameraRig.Axes = settings.ToMouseAxes();
    }

    /// <summary>
    /// A copy of a check run's save game in the user folder: the world saves into the file it was loaded from
    /// (autosave, closing), and a check must not change its input.
    /// </summary>
    private static string CheckCopy(string save)
    {
        var copy = GameData.At("check-load.db");
        System.IO.File.Copy(save, copy, overwrite: true);
        GD.Print($"LOAD_SAVE {save} -> {copy}");
        return copy;
    }

    private void ShowMenu()
    {
        if (_style is null || _library is null)
        {
            return;
        }

        _menu = new MainMenu { Name = "MainMenu" };
        AddChild(_menu);
        _menu.Setup(LoadMenuData(_library), _style);
        _menu.NewWorldRequested += (choice, shown) =>
        {
            var meta = _library.Create(choice, DateTimeOffset.UtcNow);

            // A1771 (B2805): the start takes over the island the preview showed; the host checks that it is still this
            // choice's island (seed, preset, grid, resources, pairs) and generates otherwise.
            Enter(presenter => presenter.CreateWorld(_contentDirectory, choice.Seed, choice.StartFavor, _library.SavePath(meta.Id), choice.Climate, SpecOf(choice), shown?.Island), meta, created: true);
        };
        _menu.LoadRequested += meta => Enter(presenter => presenter.Load(_contentDirectory, _library.SavePath(meta.Id)), meta);
        _menu.SettingsRequested += () => OpenSettings(_menu.ShowWindow);
        _menu.QuitRequested += () =>
        {
            SaveSettings();
            GetTree().Quit(0);
        };
    }

    /// <summary>
    /// Saves and writes the world as one shareable local file (F5234 C) into the data folder's shared/ (GameData, A1787); the hint names
    /// the folder and says the file holds the whole world, conversations and names included.
    /// </summary>
    private void ShareWorld()
    {
        if (_meta is null || _library is null || _screen is null)
        {
            return;
        }

        TrySave();
        try
        {
            var sharing = ContractSerializer.Deserialize<WorldSharing>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "player", "sharing.json")));
            var meta = _library.List().FirstOrDefault(w => w.Id == _meta.Id) ?? _meta;
            var folder = GameData.At("shared");
            var file = WorldShare.Export(_library, meta, _screen.ChronicleHtml(), folder, sharing, DateTimeOffset.UtcNow);
            _screen.ShowHint(new ToastMessage("msg.share.saved", new Dictionary<string, string> { ["folder"] = folder, ["file"] = System.IO.Path.GetFileName(file) }, null));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning($"sharing the world failed: {e.Message}");
            _screen.ShowHint(new ToastMessage("msg.share.failed", new Dictionary<string, string>(), null));
        }
    }

    private MenuData LoadMenuData(WorldLibrary library)
    {
        var player = System.IO.Path.Combine(_contentDirectory, "player");
        return new MenuData(
            library,
            ContractSerializer.Deserialize<WorldOptions>(System.IO.File.ReadAllText(System.IO.Path.Combine(player, "world_options.json"))),
            ContractSerializer.Deserialize<FavorSettings>(System.IO.File.ReadAllText(System.IO.Path.Combine(player, "favor.json"))),
            TextGuard.FromJson(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "safety", "rules.json"))))
        {
            Sharing = ContractSerializer.Deserialize<WorldSharing>(System.IO.File.ReadAllText(System.IO.Path.Combine(player, "sharing.json"))),
            Preview = PreviewMaker(),
            Traits = [.. ContractSerializer.Deserialize<InhabitantModel>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "inhabitants", "model.json"))).Start.Traits.Select(t => t.Id)],
        };
    }

    /// <summary>
    /// A1771 (B2805): the new-world window's preview - the content is loaded once, on the first preview (off the main
    /// thread), and every preview generates exactly the island the start would.
    /// </summary>
    private Func<NewWorldChoice, (Simulation.Map.PreviewIsland Island, Presentation.World.PreviewImage Image)> PreviewMaker()
    {
        var directory = _contentDirectory;
        var maker = new Lazy<Presentation.World.NewWorldPreview>(
            () =>
            {
                var content = Simulation.Content.ContentSet.Load(directory);
                T Read<T>(string file)
                    where T : class => ContractSerializer.Deserialize<T>(System.IO.File.ReadAllText(System.IO.Path.Combine(directory, "look", file)));
                return new Presentation.World.NewWorldPreview(content.WorldGen, content.Objects, Read<LookWorld>("world.json").IslandPreset, Read<LookTerrain>("terrain.json"), Read<LookPalette>("palette.json"));
            },
            System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
        return choice => maker.Value.Make(choice.Seed, SpecOf(choice));
    }

    /// <summary>Leaves the menu for a world; if the world cannot be built, the menu stays with a message.</summary>
    private void Enter(Action<WorldPresenter> begin, WorldMeta meta, bool created = false)
    {
        // Loading takes a moment and blocks the frame: say so first, then load once that has been drawn (W1688).
        if (_menu is null)
        {
            EnterNow(begin, meta, created);
            return;
        }

        _menu.ShowLoading(meta.Name);
        GetTree().CreateTimer(0.05).Timeout += () => EnterNow(begin, meta, created);
    }

    private void EnterNow(Action<WorldPresenter> begin, WorldMeta meta, bool created)
    {
        try
        {
            StartWorld(begin, meta);
            _menu?.QueueFree();
            _menu = null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"LOAD_FAILED {meta.Id} {e.GetType().Name}: {e.Message}");
            CloseWorld();
            if (created)
            {
                // A new world that failed before its first save leaves no empty entry behind.
                _library?.Discard(meta.Id);
            }

            if (_menu is not null && _style is not null)
            {
                var message = new GwWindow();
                message.Setup("ui.worlds.title", _style);
                message.Content.AddChild(new Label { Text = "msg.load.failed", AutowrapMode = TextServer.AutowrapMode.WordSmart });
                _menu.Rebuild();
                _menu.ShowWindow(message);
            }
        }
    }

    /// <summary>
    /// <c>--new-world=SEED[,SIZE[,CLIMATE[,FAVOR]]]</c>; a missing size or climate is the data's default (empty here,
    /// filled and checked in <see cref="StartNewWorldRun"/>), a missing favour 50. Null with a warning when the seed is
    /// no number.
    /// </summary>
    private static NewWorldChoice? ParseNewWorld(string value)
    {
        var parts = value.Split(',');
        if (!ulong.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seed))
        {
            GD.PushWarning($"NEW_WORLD ignored '{value}' (expected --new-world=SEED[,SIZE[,CLIMATE[,FAVOR[,RESOURCES[,PAIRS[,TERRAIN[,DISTRIBUTION[,CONTROL:OPTION+...]]]]]]]])");
            return null;
        }

        var favor = parts.Length > 3 && int.TryParse(parts[3], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 50;
        return new NewWorldChoice(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"run-{seed}"),
            seed,
            parts.Length > 1 ? parts[1] : string.Empty,
            parts.Length > 2 ? parts[2] : string.Empty,
            favor,
            parts.Length > 4 && parts[4].Length > 0 ? parts[4] : null,
            parts.Length > 5 && parts[5].Length > 0
                ? (int.TryParse(parts[5], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pairs) ? pairs : 0)
                : null,
            parts.Length > 6 && parts[6].Length > 0 ? parts[6] : null,
            parts.Length > 7 && parts[7].Length > 0 ? parts[7] : null,
            Extended: parts.Length > 8 && parts[8].Length > 0
                ? parts[8].Split('+').Select(p => p.Split(':')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal)
                : null);
    }

    /// <summary>
    /// A run like a player's (B2768): creates the world in the world list exactly as the menu's "new world" does
    /// (saved at once and after every game day, learning log beside it) and enters it; with <c>--run-s</c> it runs
    /// at the fastest speed of the data (or the one of <c>--speed=</c>, A1588) for that many real seconds, prints the frame
    /// rate of the run (<c>RUN_FPS</c>) and then quits saved, as closing the window does.
    /// </summary>
    private void StartNewWorldRun(NewWorldChoice choice)
    {
        if (_library is null)
        {
            GD.PushError("NEW_WORLD_FAIL no world list");
            GetTree().Quit(1);
            return;
        }

        // Size, climate, resources and pairs are options of the data (review GW3 #442, #578): a typo fails here, clearly,
        // not mid-start and not as a silent default.
        if (_menuData?.Options is { } options)
        {
            choice = choice with
            {
                Size = choice.Size.Length > 0 ? choice.Size : options.DefaultSize,
                Climate = choice.Climate.Length > 0 ? choice.Climate : options.DefaultClimate,
                Resources = choice.Resources ?? options.DefaultResources,
                StartPairs = choice.StartPairs ?? options.DefaultStartPairs,
                Terrain = choice.Terrain ?? options.DefaultTerrain,
                Distribution = choice.Distribution ?? options.DefaultDistribution,
            };
            var terrainOk = choice.Terrain is null || (options.Terrains?.Any(o => o.Id == choice.Terrain) ?? false);
            var distributionOk = choice.Distribution is null || (options.Distributions?.Any(o => o.Id == choice.Distribution) ?? false);
            // A1773: every named control and option must be one of the data's.
            var extendedOk = choice.Extended is null || choice.Extended.All(e => (options.Extended ?? []).Any(c => c.Id == e.Key && c.Options.Any(o => o.Id == e.Value)));
            var resourcesOk = choice.Resources is null || (options.Resources?.Any(o => o.Id == choice.Resources) ?? false);
            var pairsOk = choice.StartPairs is null || (options.StartPairs?.Contains(choice.StartPairs.Value) ?? false);
            if (!options.Sizes.Any(o => o.Id == choice.Size) || !options.Climates.Any(o => o.Id == choice.Climate) || !resourcesOk || !pairsOk || !terrainOk || !distributionOk || !extendedOk)
            {
                GD.PushError($"NEW_WORLD_FAIL size '{choice.Size}', climate '{choice.Climate}', resources '{choice.Resources}', pairs '{choice.StartPairs}', terrain '{choice.Terrain}', distribution '{choice.Distribution}' or controls '{Extended(choice)}' is not an option of content/player/world_options.json");
                GetTree().Quit(1);
                return;
            }
        }

        var meta = _library.Create(choice, DateTimeOffset.UtcNow);
        GD.Print($"NEW_WORLD id={meta.Id} seed={choice.Seed} size={choice.Size} climate={choice.Climate} favor={choice.StartFavor} resources={choice.Resources} pairs={choice.StartPairs} terrain={choice.Terrain} distribution={choice.Distribution} controls={Extended(choice)} save={_library.SavePath(meta.Id)}");
        EnterNow(presenter => presenter.CreateWorld(_contentDirectory, choice.Seed, choice.StartFavor, _library.SavePath(meta.Id), choice.Climate, SpecOf(choice)), meta, created: true);
        if (_world?.Host is null)
        {
            GD.PushError("NEW_WORLD_FAIL the world did not start");
            GetTree().Quit(1);
            return;
        }

        if (_filmFire && _world.Host.Inhabitants.All.FirstOrDefault() is { } near)
        {
            // A1543 (check runs only, hearing sample): a burning fire one and a half metres from the first inhabitant,
            // which the camera follows - so the film has a fire to hear. The game itself never does this.
            var fire = _world.Host.Objects.Spawn("fire", new Simulation.Objects.Position(near.Position.X + 1.5, near.Position.Z));
            _world.ChooseFigure(near.Id);
            GD.Print($"FILM_FIRE {fire.Id} beside {near.Id}");
        }

        if (_runS > 0)
        {
            _ = RunThenQuitAsync(_runS);
        }

        if (_closeCheck)
        {
            _ = CloseCheckAsync();
        }
    }

    /// <summary>A1768 (B2805): the world specification of a filled-in form, with the grid size of its size option (none known = the preset's grid).</summary>
    private Simulation.State.WorldSpec SpecOf(NewWorldChoice choice) =>
        new(
            choice.Size,
            _menuData?.Options?.Sizes.FirstOrDefault(o => string.Equals(o.Id, choice.Size, StringComparison.Ordinal)) is { } option ? option.GridCells : null,
            choice.Climate,
            choice.StartFavor,
            choice.Resources,
            _menuData?.Options?.Resources?.FirstOrDefault(r => string.Equals(r.Id, choice.Resources, StringComparison.Ordinal)) is { } resources ? resources.Factor : null,
            choice.StartPairs,
            choice.Terrain,
            _menuData?.Options?.Terrains?.FirstOrDefault(t => string.Equals(t.Id, choice.Terrain, StringComparison.Ordinal)) is { } terrain ? terrain.HeightFactor : null,
            choice.Distribution,
            _menuData?.Options?.Distributions?.FirstOrDefault(t => string.Equals(t.Id, choice.Distribution, StringComparison.Ordinal)) is { } distribution ? distribution.ClusterFactor : null,
            Inhabitants: choice.Inhabitants,
            Extended: choice.Extended,
            Tweaks: choice.Extended is { Count: > 0 } chosen ? Simulation.Map.WorldTweaks.Of(ExtendedOptions(chosen)) : null);

    /// <summary>A1773: the further controls of a choice as <c>control:option+...</c> (empty = none).</summary>
    private static string Extended(NewWorldChoice choice) =>
        string.Join('+', (choice.Extended ?? new Dictionary<string, string>()).OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Key + ":" + e.Value));

    /// <summary>A1773: the chosen option of each further control (unknown ids are left out; the form only offers data ids).</summary>
    private IEnumerable<ExtendedOption> ExtendedOptions(IReadOnlyDictionary<string, string> chosen) =>
        (_menuData?.Options?.Extended ?? [])
            .Select(c => chosen.TryGetValue(c.Id, out var id) ? c.Options.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.Ordinal)) : null)
            .OfType<ExtendedOption>();

    private async Task RunThenQuitAsync(double seconds)
    {
        // A1588 (B7 M1): --speed= picks one of the data's time choices for the run, else the fastest as before.
        var choices = ScreenModel.TimeChoices(_world!.Host!.World.Calendar.Settings);
        var speed = _speedArgument is { } chosen && choices.Any(c => c.Speed == chosen) ? chosen : choices.Max(c => c.Speed);
        _world.Speed = speed;
        GD.Print($"RUN_START speed={speed.ToString(System.Globalization.CultureInfo.InvariantCulture)} seconds={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        var until = Time.GetTicksMsec() + (ulong)(seconds * 1000);

        // The frame times after a short settling (the first seconds load the world's looks), for RUN_FPS.
        var settle = Time.GetTicksMsec() + (ulong)(Math.Min(15, seconds / 4) * 1000);
        var frames = new List<double>();
        var last = Time.GetTicksUsec();
        while (Time.GetTicksMsec() < until && _world is not null && !_quitting)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var now = Time.GetTicksUsec();
            if (Time.GetTicksMsec() >= settle && now > last)
            {
                frames.Add((now - last) / 1000.0);
            }

            last = now;
        }

        GD.Print($"RUN_END tick={_world?.Host?.World.Tick.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
        GD.Print(RunFpsLine(speed, frames));
        SaveAndQuit();
    }

    /// <summary>A1588: mean frame rate, nearest-rank p95 and longest frame of a run (after its settling).</summary>
    private static string RunFpsLine(double speed, List<double> frames)
    {
        var sorted = frames.Order().ToList();
        var mean = frames.Count > 0 ? 1000.0 * frames.Count / frames.Sum() : 0;
        var p95 = sorted.Count > 0 ? sorted[Math.Max(0, (int)Math.Ceiling(0.95 * sorted.Count) - 1)] : 0;
        var max = sorted.Count > 0 ? sorted[^1] : 0;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RUN_FPS speed={speed} frames={frames.Count} mean_fps={mean:0.0} p95_ms={p95:0.00} max_ms={max:0.00}");
    }

    /// <summary>Builds presenter, audio and screen around a world; returns whether spatial audio is ready.</summary>
    private bool StartWorld(Action<WorldPresenter> begin, WorldMeta? meta)
    {
        _meta = meta;
        _world = new WorldPresenter { Name = "World", DebugCommands = _debugCommands, AiEnvironment = AiStart.Environment(_settings, CheckRun) };
        AddChild(_world);
        begin(_world);
        var host = _world.Host!;
        GD.Print($"WORLD_OK seed={host.World.Seed} inhabitants={host.Inhabitants.All.Count()} objects={host.Objects.Count} hash={host.World.StateHash()[..12]}");

        _world.ReduceMotion = () => _settings.ReduceMotion; // A3114: a laid gift sinks down, or simply appears
        _symbols = new FeelingSymbols { Name = "FeelingSymbols", Style = _style };
        _world.AddChild(_symbols);
        if (!_symbols.Setup(host, _world, () => _settings.FeelingSymbols, () => _settings.ReduceMotion))
        {
            _symbols.QueueFree();
            _symbols = null;
        }

        _audio = new WorldAudio { Name = "WorldAudio" };
        var presenter = _world;
        _audio.Trace = () => presenter?.Trace;
        AddChild(_audio);
        if (_world.Mode == WorldLookMode.Island)
        {
            _audio.GroundHeight = _world.GroundHeight;
            _audio.Hearing = _world.Hearing;
        }

        var soundFolder = GlassWorld.Presentation.Audio.InventionSounds.DefaultFolder(_contentDirectory, System.Environment.GetEnvironmentVariable("GW_AI_SOUND_OUTPUT_DIR"), OS.GetEnvironment("GLASSWORLD_AI_ROOT"));
        var spatialReady = _audio.Setup(host, host.World.Seed, soundFolder);
        if (_mix is not null)
        {
            WorldAudio.ApplyVolumes(_mix, _settings.BusVolumesDb);
        }

        // Once per session is enough to know the game saves by itself; every day would be every ~75 s
        // at the fastest speed (review GW1 #139, calm world).
        _world.AutoSaved += () =>
        {
            if (!_autosaveNoticeShown)
            {
                _autosaveNoticeShown = true;
                _screen?.ShowHint(new ToastMessage("msg.hint.autosaved", new Dictionary<string, string>(), null));
            }
        };
        _world.Saved += _ =>
        {
            if (_meta is not null && _library is not null)
            {
                _meta = _meta with { Day = (host.World.Tick / host.World.Calendar.TicksPerDay) + 1, LastPlayedUtc = DateTimeOffset.UtcNow };
                _library.Write(_meta);
            }

            CollectObjects(host, soundFolder);
        };

        if (_style is not null)
        {
            _screen = new GameScreen { Name = "GameScreen" };
            AddChild(_screen);
            _screen.Setup(_world, _style);
            _screen.NightSound = breath => _audio?.PlayScene(breath);

            // The debug view (B2-6 R31): its own control on the screen's layer, hidden until F12.
            var debug = new GwDebugOverlay { Name = DebugOverlayName };
            _screen.AddChild(debug);
            debug.Setup(_world, _style);
            HintIfAnAiNeedsThePlayer();
            CheckPlayerNameAtStart();
            SendAiRateAtStart();
            _screen.ApplySettings(_settings, _style);
            _screen.SetupChronicle(ContractSerializer.Deserialize<ChronicleKinds>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "chronicle", "kinds.json"))));
            _world.SaveFailed += _ => _screen?.ShowHint(SaveFailedHint());
            _world.Faulted += (_, _) => _screen?.ShowHint(new ToastMessage("msg.world.faulted", new Dictionary<string, string>(), null));
            _screen.PauseRequested += OpenPause;

            // A1749 (Marcel W2270/W2271): a world always starts at normal speed - only the command line may choose another
            // (--speed=N, one of the time choices), e.g. for long runs with a window.
            if (_speedArgument is { } speed && ScreenModel.TimeChoices(host.World.Calendar.Settings).Any(c => c.Speed == speed))
            {
                _world.Speed = speed;
                GD.Print($"START_SPEED {speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }
        }

        return spatialReady;
    }

    private void OpenPause()
    {
        if (_pause is not null || _world is null || _screen is null || _style is null)
        {
            return;
        }

        _speedBeforePause = _world.Speed;
        _world.Speed = 0;
        _screen.SetTimeControlsEnabled(false);
        _pause = PauseMenu.Create(_style, new PauseActions(
            Resume: () =>
            {
                _pause = null;
                _screen?.SetTimeControlsEnabled(true);
                if (_world is not null)
                {
                    _world.Speed = _speedBeforePause;
                }
            },
            Save: () => SaveAsked(),
            Settings: () => OpenSettings(window => _screen?.ShowWindow(window)),
            MainMenu: () =>
            {
                _pause = null;
                LeaveWorld();
            },
            Quit: () =>
            {
                _pause = null;
                SaveAndQuit();
            })
        {
            Share = _meta is null || _library is null ? null : ShareWorld,
            Help = () => _screen?.OpenHelp(),

            // A world without a save place (screenshot runs) never claims "saved" (W1689b).
            SaveNow = () => _world?.SavePath is not null && SaveAsked(),
            Load = _library is null ? null : () =>
            {
                _pause = null;
                LeaveWorld();
                if (_world is null)
                {
                    _menu?.OpenWorlds();
                }
            },
        });
        _screen.ShowWindow(_pause, modal: true);
    }

    private void OpenSettings(Action<GwWindow> show)
    {
        if (_limits is null || _mix is null || _style is null)
        {
            return;
        }

        var window = new SettingsWindow();
        window.Build(_settings, _limits, _mix, _style, (_menuData ?? LoadMenuData(_library!)).Guard);
        window.Changed += settings =>
        {
            // Applied at once (also audible for volumes); written when the window closes or the game quits.
            var before = _settings;
            _settings = settings.Clamp(_limits);
            _settingsDirty = true;
            ApplySettings(_settings);

            // A3102: a new image AI choice reaches a running world's service at once (no restart); the next start gets it anyway.
            if (!string.Equals(before.ImageAi, _settings.ImageAi, StringComparison.Ordinal) && !CheckRun && _world?.SetupPort is { } imageSetup)
            {
                _ = SendImageChoice(imageSetup, _settings.ImageAi);
            }

            // A1748: a new window mode or size asks 'Behalten?' and falls back without an answer (D957 v4 section 10).
            if (DisplayChoices.NeedsKeep(before, _settings))
            {
                AskKeep(window, before);
            }

            // UI and text size change the logical screen; fit the window again after the change.
            Callable.From(() =>
            {
                if (IsInstanceValid(window) && window.IsInsideTree())
                {
                    window.FitInto(window.GetViewport().GetVisibleRect().Size);
                }
            }).CallDeferred();
        };
        window.Closed += SaveSettings;
        window.LicensesRequested += () =>
        {
            // A1426 (B10 S6): the licence window, from Settings > Game.
            if (_style is { } style)
            {
                show(LicensesWindow.Build(LicenseIndex.Folder(ContentLocator.RealContentDirectory()), style));
            }
        };

        // A3145: the player's name through the AI text check - only with a running world's service; the window shows
        // 'wird geprüft …' or 'later' and hears every verdict, also one of the check at the start.
        _settingsWindow = window;
        window.Closed += () =>
        {
            if (_settingsWindow == window)
            {
                _settingsWindow = null;
            }
        };
        window.AddNameCheck(_world?.CanCheckPlayerName == true ? name => _ = CheckPlayerName(name) : null);

        // The AI self-check (W1703): with a running world's service; in the main menu the calm "not running" text.
        var setup = _world?.SetupPort;
        window.AddAi(
            setup is null ? null : () => setup.CheckAsync(),
            setup is null ? null : () => setup.DiagnosticsAsync(),
            DiagnosticsFolder(),
            _world?.Host is null ? null : () => _world?.Host?.Decisions.LearnByDay == true,
            _world?.Host is null ? null : SetLearnByDay,
            _world?.Host is null ? null : () => _world?.Host?.NightQueue.NightOnly != true,
            _world?.Host is null ? null : SetAiByDay,
            setup is null ? null : () => StartOllama(setup));
        show(window);
    }

    /// <summary>
    /// A1748 (D957 v4 section 10): after a change of window mode or size, 'Behalten?' with the seconds left; 'Behalten' keeps
    /// it, 'Zurück' or no answer within the data's seconds puts the window part of <paramref name="before"/> back.
    /// </summary>
    private void AskKeep(SettingsWindow settingsWindow, PlayerSettings before)
    {
        if (_style is null || _limits is null)
        {
            return;
        }

        var countdown = new KeepCountdown(_style.Tokens.Graphics.KeepSeconds);
        var ask = new GwWindow { Name = "KeepDisplay" };
        ask.Setup("ui.settings.keep.title", _style);
        var line = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, AutoTranslateMode = AutoTranslateModeEnum.Disabled };
        void Show() => line.Text = TextFill.Fill(Tr("ui.settings.keep.text"), new Dictionary<string, string> { ["seconds"] = countdown.SecondsLeft.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        Show();
        ask.Content.AddChild(line);
        var done = false;
        void FallBack()
        {
            if (done)
            {
                return;
            }

            done = true;
            _settings = DisplayChoices.FallBack(_settings, before).Clamp(_limits);
            ApplySettings(_settings);
            if (IsInstanceValid(settingsWindow))
            {
                settingsWindow.Show(_settings);
            }

            ask.Close();
        }

        ask.AddAction("ui.settings.keep.back").Pressed += FallBack;
        ask.AddAction("ui.settings.keep.keep").Pressed += () =>
        {
            done = true;
            ask.Close();
        };
        var timer = new Godot.Timer { WaitTime = 0.25, Autostart = true };
        timer.Timeout += () =>
        {
            if (done)
            {
                timer.QueueFree();
                return;
            }

            if (countdown.Tick(timer.WaitTime))
            {
                FallBack();
                return;
            }

            Show();
        };
        ask.AddChild(timer);
        if (_screen is not null)
        {
            _screen.ShowWindow(ask, modal: true);
        }
        else
        {
            _menu?.ShowWindow(ask);
        }
    }

    /// <summary>Where the player's copies of diagnostics reports lie (W1703): the game's own folder, which it can open.</summary>
    private static string DiagnosticsFolder() => GameData.At("diagnostics");

    /// <summary>
    /// A1787 part 2 (Marcel W2246): the logs of worlds that are gone (a world folder removed by hand) move to the log
    /// folder's archive - never deleted. A failure here is no reason not to start: it is tried again next time.
    /// </summary>
    private static void ArchiveGoneWorldLogs(string worldsRoot)
    {
        try
        {
            foreach (var moved in WorldLogArchive.ArchiveOrphans(worldsRoot, GameData.Logs, DateTimeOffset.Now))
            {
                GD.Print($"WORLD_LOGS_ARCHIVED {moved}");
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"WORLD_LOGS_ARCHIVE_FAILED {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Once per world (W1703 rule 2): if an AI needs the player, one calm hint that points to the settings.
    /// The world runs on either way (rule 3).
    /// </summary>
    private async void HintIfAnAiNeedsThePlayer()
    {
        if (_world?.SetupPort is not { } setup)
        {
            return;
        }

        var world = _world;
        var answer = await setup.CheckAsync();
        if (OllamaStart.ShouldAsk(answer.Check, _settings.OllamaStart) && !CheckRun && IsInstanceValid(this) && _world == world)
        {
            // A3108 (GWTL #53868): Ollama is installed but not running and the player never chose - ask once instead of
            // the general hint. Never in a check run (smoke, pictures, benchmark: a modal window would wait for a click and
            // lie over every picture, review GWTL #54132).
            AskOllamaStart(setup);
        }
        else if (answer.Check is { } check && SelfCheckView.NeedsPlayer(check) && IsInstanceValid(this) && _world == world)
        {
            _screen?.ShowHint(new ToastMessage("msg.hint.selfcheck", new Dictionary<string, string>(), "selfcheck"));
        }

        // A3102 (review GWTL #54195): a choice changed while the service was still starting reaches it now that it answers.
        if (answer.Check is not null && !CheckRun && IsInstanceValid(this) && _world == world && ImageAi.NeedsResend(world?.AiEnvironment, _settings.ImageAi))
        {
            _ = SendImageChoice(setup, _settings.ImageAi);
        }

        // A world that learned by day on a PC that no longer offers it (other card, new measurement) learns at night
        // again from the start (A1568, review GW2 #288).
        if (answer.Check?.LearnByDay is { Offered: false } && IsInstanceValid(this) && _world == world && world?.Host?.Decisions.LearnByDay == true)
        {
            SetLearnByDay(false);
        }
    }

    /// <summary>
    /// A3108 (GWTL #53868, #54123): 'Ollama ist installiert, läuft aber nicht. Soll GlassWorld es starten?' - always at game
    /// start (saved, the service is told at every start), only now (nothing saved) or no (saved: not asked again). The choice
    /// can be changed in Settings › AI. Closing the window without an answer changes nothing.
    /// </summary>
    private void AskOllamaStart(GlassWorld.AiClient.HttpSetupPort setup)
    {
        if (_style is null || _screen is null)
        {
            return;
        }

        _screen.ShowWindow(OllamaStartWindow(_style, key => AnswerOllamaStart(setup, OllamaStart.Answer(key, _settings.OllamaStart))), modal: true);
    }

    /// <summary>A3108: the question's window (also for the UI tour and the layout check); an answer closes it first.</summary>
    private static GwWindow OllamaStartWindow(UiStyle style, Action<string> answered)
    {
        var ask = new GwWindow { Name = "OllamaStart" };
        ask.Setup("ui.ollama_start.title", style);
        ask.Content.AddChild(new Label { Text = "ui.ollama_start.text", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        foreach (var key in new[] { OllamaStart.AnswerNo, OllamaStart.AnswerNow, OllamaStart.AnswerAlways })
        {
            ask.AddAction(key).Pressed += () =>
            {
                ask.Close();
                answered(key);
            };
        }

        return ask;
    }

    /// <summary>A3108: saves the choice and, if asked to, lets the service start Ollama; a failed start is said calmly.</summary>
    private async void AnswerOllamaStart(GlassWorld.AiClient.HttpSetupPort setup, OllamaStartChoice answer)
    {
        if (!string.Equals(_settings.OllamaStart, answer.Setting, StringComparison.Ordinal))
        {
            if (_limits is null)
            {
                // Review GW3 #54135 (b): never lost without a word.
                GD.Print($"OLLAMA_START_NOT_SAVED {answer.Setting} (settings limits missing)");
            }
            else
            {
                _settings = (_settings with { OllamaStart = answer.Setting }).Clamp(_limits);
                _settingsDirty = true;
                SaveSettings();
            }
        }

        if (answer.StartNow)
        {
            await StartOllama(setup);
        }
    }

    /// <summary>
    /// Check runs (smoke, every picture run - each sets the shots folder -, the game benchmark): the defaults instead of the
    /// player's settings, and no question that waits for a click (A3108, review GWTL #54132).
    /// </summary>
    private bool CheckRun => _smokeFrames > 0 || _shotsFolder is not null || _gameBenchmark;

    /// <summary>
    /// A3108: POST /setup/ollama/start with the player's consent, then the state until it is no longer 'starting' (review GWTL
    /// #54132: a start that fails after some seconds is not silent); a refusal or failure is one calm hint.
    /// </summary>
    private async Task StartOllama(GlassWorld.AiClient.HttpSetupPort setup)
    {
        // GWTL #54166: the wait takes up to 75 s - a world left meanwhile ends the questions with 'not reachable', which is no
        // failed start; only the world that asked hears the hint.
        var world = _world;
        var started = await setup.StartOllamaAndWaitAsync(GlassWorld.AiClient.HttpSetupPort.OllamaStartPoll, GlassWorld.AiClient.HttpSetupPort.OllamaStartLimit);
        GD.Print($"OLLAMA_START {started.Status?.State.ToString() ?? started.Problem}");
        if ((started.Status is null || started.Status.State == OllamaSetupStatusState.Failed) && IsInstanceValid(this) && _world == world)
        {
            _screen?.ShowHint(new ToastMessage("msg.selfcheck.language.runtime_failed", new Dictionary<string, string>(), "selfcheck"));
        }
    }

    /// <summary>
    /// A3102: <c>POST /setup/image</c> with the player's choice. A refusal (the image backend fixed by the configuration, an old
    /// service) only goes to the log: the next start of the service gets the choice with its settings.
    /// </summary>
    private static async Task SendImageChoice(GlassWorld.AiClient.HttpSetupPort setup, string choice)
    {
        var answer = await setup.SetImageChoiceAsync(ImageAi.Clean(choice));
        GD.Print($"IMAGE_CHOICE {(answer.Choice is { } c ? $"{c.Choice} comfyui_found={c.ComfyuiFound}" : answer.Problem)}");
    }

    /// <summary>Switches learning by day (A1568, B2652): a logged command, so a replay switches at the same tick.</summary>
    private void SetLearnByDay(bool on) =>
        _world?.Host?.Decisions.Submit(new Simulation.Decisions.PlayerCommand(Simulation.Decisions.DecisionsSystem.SetLearnByDay, null)
        {
            Text = on ? Simulation.Decisions.DecisionsSystem.LearnByDayOn : Simulation.Decisions.DecisionsSystem.LearnByDayOff,
        });

    /// <summary>A1568 (B2757): the AI by day on (day mode ai) or off (night_only: a day without AI) - the logged command.</summary>
    private void SetAiByDay(bool on) =>
        _world?.Host?.Decisions.Submit(new Simulation.Decisions.PlayerCommand(Simulation.Night.NightQueueSystem.DayModeCommand, null)
        {
            Text = on ? Simulation.Night.NightQueueSystem.DayModeAi : Simulation.Night.NightQueueSystem.DayModeNightOnly,
        });

    /// <summary>
    /// A3183 (follow-up to A2820): at a world's start the game asks the AI service for its measured job time and the
    /// core counts with it (set_ai_rate, logged). While the service still measures (first start) it asks again after
    /// the data's pause, at most the data's number of times (decider/settings.json throughput); without a measurement
    /// the core keeps its fallback. Never throws: the port answers problems as no status.
    /// </summary>
    private async void SendAiRateAtStart()
    {
        if (_world is not { } world || world.SetupPort is not { } setup || world.Host is not { } host)
        {
            return;
        }

        var throughput = host.DeciderSettings.Throughput;
        for (var asked = 0; ; asked++)
        {
            BenchmarkStatus? status;
            try
            {
                status = (await setup.BenchmarkAsync()).Status;
            }
            catch (ObjectDisposedException)
            {
                return; // the world ended during the question (its ports are disposed)
            }

            if (!IsInstanceValid(this) || _world != world)
            {
                return;
            }

            if (AiRate.JobMsOf(status) is { } jobMs)
            {
                world.SendAiRate(jobMs);
                return;
            }

            if (!AiRate.AskAgain(status, asked + 1, throughput))
            {
                return;
            }

            await ToSignal(GetTree().CreateTimer(throughput!.BenchmarkPollS!.Value), SceneTreeTimer.SignalName.Timeout);
            if (!IsInstanceValid(this) || _world != world)
            {
                return;
            }
        }
    }

    /// <summary>A3155: how often the self-check is asked whether the language AI is ready, after a start check without a verdict.</summary>
    private const double NameRetryPollSeconds = 10;

    /// <summary>A3155: the most self-checks before the name simply waits for the next start or the settings window (5 minutes).</summary>
    private const int NameRetryPolls = 30;

    /// <summary>
    /// A3145: at a world's start an unchecked name from the settings is checked as soon as the service runs. A3155 (GW3
    /// #52833): the model is often still loading then and the first check gets no verdict - the game then asks the
    /// self-check now and then and tries once more when the language AI is ready.
    /// </summary>
    private async void CheckPlayerNameAtStart()
    {
        if (!PlayerNameCheck.Needed(_settings) || _settings.PlayerName is not { } name || _world is not { } world)
        {
            return;
        }

        if (await CheckPlayerName(name) is not null || world.SetupPort is not { } setup)
        {
            return;
        }

        for (var poll = 0; poll < NameRetryPolls; poll++)
        {
            await ToSignal(GetTree().CreateTimer(NameRetryPollSeconds), SceneTreeTimer.SignalName.Timeout);
            if (!IsInstanceValid(this) || _world != world || !PlayerNameCheck.Needed(_settings) || !string.Equals(_settings.PlayerName, name, StringComparison.Ordinal))
            {
                return; // the world ended, or the name was settled or changed meanwhile
            }

            bool ready;
            try
            {
                ready = PlayerNameCheck.LanguageReady((await setup.CheckAsync()).Check);
            }
            catch (ObjectDisposedException)
            {
                return; // the world ended during the self-check (its ports are disposed)
            }

            if (ready)
            {
                if (IsInstanceValid(this) && _world == world)
                {
                    await CheckPlayerName(name);
                }

                return;
            }
        }
    }

    /// <summary>
    /// A3145 (plan D4567 A, GWTL #52681): asks the AI text check about the player's name without blocking anything; the
    /// verdict marks it checked, drops it (refused) or leaves it for a later try (no verdict), is saved, and reaches
    /// an open settings window. One check per name at a time. A3155: a refusal the window does not show gets one calm
    /// hint on screen; returns the verdict (null also when no check ran).
    /// </summary>
    private async Task<bool?> CheckPlayerName(string name)
    {
        if (_world is not { CanCheckPlayerName: true } world || _limits is null || _nameChecking == name)
        {
            return null;
        }

        _nameChecking = name;
        bool? allowed;
        try
        {
            allowed = await world.CheckPlayerNameAsync(name, CheckLocale());
        }
        finally
        {
            _nameChecking = null;
        }

        if (!IsInstanceValid(this))
        {
            return null;
        }

        var judged = PlayerNameCheck.Judged(_settings, name, allowed);
        if (!ReferenceEquals(judged, _settings))
        {
            _settings = judged.Clamp(_limits);
            _settingsDirty = true;
            ApplySettings(_settings);
            SaveSettings();
        }

        var open = false;
        if (_settingsWindow is { } window && IsInstanceValid(window))
        {
            window.NameJudged(name, allowed);
            open = true;
        }

        if (PlayerNameCheck.Hint(allowed, open) is { } hint)
        {
            _screen?.ShowHint(hint);
        }

        return allowed;
    }

    /// <summary>The language the name is judged in: the game's (the settings' choice or the system's).</summary>
    private GlassWorld.Contracts.Locale CheckLocale() =>
        (_settings.Language ?? TranslationServer.GetLocale()).StartsWith("de", StringComparison.Ordinal) ? GlassWorld.Contracts.Locale.De : GlassWorld.Contracts.Locale.En;

    private void SaveSettings()
    {
        if (_settingsDirty && _settingsPath.Length > 0)
        {
            _settingsDirty = !SettingsStore.Save(_settingsPath, _settings);
        }
    }

    /// <summary>Saves the running world; on failure a calm hint, and false (B6 R3).</summary>
    private bool TrySave()
    {
        try
        {
            _world?.Save();
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"SAVE_FAILED {e.GetType().Name}: {e.Message}");
            _screen?.ShowHint(SaveFailedHint());
            return false;
        }
    }

    /// <summary>
    /// A save the player asks for (pause menu). After a failed world step (B2712) nothing is written into the save
    /// game, so it never claims "saved": false, with the faulted notice again.
    /// </summary>
    private bool SaveAsked()
    {
        if (_world?.IsFaulted == true)
        {
            _screen?.ShowHint(new ToastMessage("msg.world.faulted", new Dictionary<string, string>(), null));
            return false;
        }

        return TrySave();
    }

    /// <summary>Quitting saves on every path (menu, window close, Alt+F4); a failed save keeps the game open.</summary>
    private void SaveAndQuit()
    {
        // Once is enough (review GW3 #442): a run that ends while the window is being closed must not save twice.
        if (_quitting)
        {
            return;
        }

        SaveSettings();
        if (TrySave())
        {
            _quitting = true;
            // Like the smoke: silence all sounds and quit a moment later, so the audio server lets go of
            // every playback first (no stream left at exit, #142).
            _audio?.Silence();
            GetTree().CreateTimer(0.1).Timeout += () => GetTree().Quit(0);
        }
    }

    private void LeaveWorld()
    {
        if (!TrySave())
        {
            if (_world is not null)
            {
                _world.Speed = _speedBeforePause;
            }

            return;
        }

        CloseWorld();
        ShowMenu();
    }

    /// <summary>Removes screen, audio and world; the presenter stops the AI service when it leaves the tree.</summary>
    private void CloseWorld()
    {
        _screen?.QueueFree();
        _audio?.QueueFree();
        _world?.QueueFree();
        _screen = null;
        _audio = null;
        _symbols = null;
        _world = null;
        _meta = null;
        _pause = null;
    }

    private static ToastMessage SaveFailedHint() => new("msg.save.failed", new Dictionary<string, string>(), null);

    /// <summary>
    /// A1776 (B2811, D1168 stage 0): after each save, what the AI made in this world - descriptions, building plans,
    /// icons, sounds - goes into the local collection beside the saves (<c>collection/</c> in the game's data folder),
    /// each once by its content hash. A failure to write it never stops the game; it is only logged.
    /// </summary>
    private void CollectObjects(SimulationHost host, string soundFolder)
    {
        try
        {
            _collection ??= new GlassWorld.Presentation.World.MadeObjectStore(GameData.At("collection"));
            var pictures = System.Environment.GetEnvironmentVariable("GW_AI_IMAGE_OUTPUT_DIR") is { Length: > 0 } images
                ? System.IO.Path.GetFullPath(images)
                : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(soundFolder) ?? string.Empty, "images");
            var world = GlassWorld.Presentation.World.MadeObjectStore.WorldOf(_meta?.Id ?? "world", host.World.Seed);
            var added = _collection.CollectFrom(host.Inventions, world, host.World.Calendar.TicksPerDay, pictures, soundFolder);
            if (added > 0)
            {
                GD.Print($"COLLECTION added={added} root={_collection.Root}");
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Object collection not written: {e.Message}");
        }
    }
}

