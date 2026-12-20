using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Game.Ui.Screens;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.View;
using Godot;
using AnimationLibrary = GlassWorld.Contracts.AnimationLibrary;

namespace GlassWorld.Game.World;

/// <summary>
/// A3134 (B6 R18, GWTL #52304): the FPS benchmark in the game scene - the world as the game shows it, with the game
/// screen open (inhabitant list, one card, the question marks) and the data's crowd as drawn bystanders through the
/// presenter's own figure path. It runs the same schedule, camera path and recorder as the island benchmark
/// (<see cref="IslandScene"/>) and prints the same lines (<c>BENCH_START</c> with <c>screen=on</c>, <c>BENCH_ENV</c>,
/// <c>BENCH_PASS</c>, <c>BENCH_DONE</c>), writes the CSV and quits. Only Main adds it, for <c>--benchmark</c> with
/// <c>crowd.game_screen</c>; nothing of it reaches the core.
/// </summary>
public partial class GameBenchmark : Node
{
    private readonly BenchmarkRecorder _recorder = new();
    private readonly BenchmarkClock _clock = new();
    private LookBenchmark _data = null!;
    private BenchmarkSchedule _schedule = null!;
    private WorldPresenter _world = null!;
    private (double X, double Z) _centre;
    private string _csv = string.Empty;
    private string _driver = string.Empty;
    private string _build = "dev";
    private double _elapsed;
    private int _pass = -1;
    private int _warmupFrames;
    private bool _envShown;
    private string? _shot;
    private ProfileTable? _profile;
    private bool _animationOff;
    private bool _marksOff;
    private double? _farOffM;
    private List<Node3D> _crowdFigures = [];
    private int _switchFrame;
    private double _distanceM;

    /// <summary>The name of the question mark node the game screen hangs at a head (GameScreen.UpdateMark).</summary>
    private const string MarkName = "QuestionMark";

    /// <summary>The bystanders of the run, set before the world's game screen is built.</summary>
    public BenchmarkBystanders Crowd { get; init; } = null!;

    /// <summary>The benchmark's data (content/look/benchmark.json), read before the world starts.</summary>
    public static LookBenchmark Read(string content) =>
        ContractSerializer.Deserialize<LookBenchmark>(File.ReadAllText(Path.Combine(content, "look", "benchmark.json")));

    /// <summary>
    /// Whether this run is the game-screen benchmark: <c>--benchmark=</c> given, <c>crowd.game_screen</c> set, and
    /// neither the late game nor the sound run asked for (those keep the island scene).
    /// </summary>
    public static bool Wanted(string[] args, string content)
    {
        if (!args.Any(a => a.StartsWith("--benchmark=", StringComparison.Ordinal)))
        {
            return false;
        }

        var reason = args.Any(a => a.StartsWith("--bench-scenario=", StringComparison.Ordinal)) ? "late"
            : args.Contains("--bench-sound=on") ? "sound"
            : Read(content).Crowd.GameScreen != true ? "data" : null;
        if (reason is not null)
        {
            GD.Print($"BENCH_SCREEN off reason={reason}");
        }

        return reason is null;
    }

    /// <summary>
    /// The bystanders for a started world: the crowd plan around the first inhabitant, on land, borrowing the
    /// inhabitants' looks. Main hands them to the presenter before the game screen is built.
    /// </summary>
    public static BenchmarkBystanders Bystanders(LookBenchmark data, WorldPresenter world, string content)
    {
        var host = world.Host ?? throw new InvalidOperationException("world not started");
        var templates = host.Snapshot().Inhabitants.Where(i => i.Appearance is not null).OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
        if (templates.Count == 0)
        {
            throw new InvalidDataException("The benchmark world has no inhabitant with an appearance to lend the crowd its look.");
        }

        var library = ContractSerializer.Deserialize<AnimationLibrary>(File.ReadAllText(Path.Combine(content, "animation", "library.json")));
        var actions = library.Mappings.Where(m => m.Kind == AnimationMappingKind.Action).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var plan = BenchmarkCrowdPlan.Build(data.Crowd, host.World.Seed, (templates[0].Position.X, templates[0].Position.Z), templates.Count, world.OnLand, actions);
        return new BenchmarkBystanders(plan, templates, data.Crowd);
    }

    /// <summary>Prepares the run (passes, window, camera, the open windows of the screen) and prints <c>BENCH_START</c>.</summary>
    public void Setup(LookBenchmark data, WorldPresenter world, GameScreen screen, string[] args, string quality)
    {
        string? Arg(string name) => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
        double? Seconds(string name) => Arg(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : null;
        (_data, _world) = (data, world);

        // A3144 (GWTL #52683): every switch below - the profile, the screen off and the experiments that stop animation,
        // hide marks or far figures - is read here only. Main adds this driver only for --benchmark= (Wanted); a game
        // without it never reaches this code, and the guard makes sure no other caller does.
        if (!args.Any(a => a.StartsWith("--benchmark=", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("GameBenchmark.Setup outside a --benchmark run: its switches must never act in the game.");
        }
        _schedule = BenchmarkSchedule.From(data, Arg("--bench-pass"), Seconds("--bench-seconds"), Seconds("--bench-warmup"));
        BenchmarkCameraPath.Check([.. data.Camera], Crowd.Plan.Walkers.Count);
        // The crowd's centre, as the island benchmark has it: the first inhabitant with a look (the plan was laid around it).
        var first = world.Host!.Snapshot().Inhabitants.Where(i => i.Appearance is not null).OrderBy(i => i.Id, StringComparer.Ordinal).First();
        _centre = (first.Position.X, first.Position.Z);

        if (DisplayServer.GetName() != "headless")
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            if (Arg("--resolution") is { } size)
            {
                var (width, height) = BenchmarkSchedule.ParseSize(size);
                DisplayServer.WindowSetSize(new Vector2I(width, height));
            }

            if (args.Contains("--fullscreen"))
            {
                DisplayServer.WindowSetMode(DisplayServer.WindowMode.ExclusiveFullscreen);
            }
        }

        Engine.MaxFps = 0;
        world.CameraHeld = true;
        if (args.Contains("--bench-profile"))
        {
            // A3144: first in every frame, so one row holds the whole frame before it (scripts, render times, sections).
            ProcessPriority = int.MinValue;
            FrameProbe.On = true;
            RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
            _profile = new ProfileTable();
        }

        // A3144: an experiment for the profile only - the figures' animation trees stand still from the first measured frame.
        _animationOff = Arg("--bench-anim") == "off";

        // A3144 (GWTL #52661): two more experiments - the question marks not drawn (render layers 0, the screen still sets
        // them), and the bystanders farther from the camera than the given metres hidden and not processed.
        _marksOff = Arg("--bench-marks") == "off";
        _farOffM = Arg("--bench-far-off") is { } far ? double.Parse(far, CultureInfo.InvariantCulture) : null;

        // A3144: the same run without the game screen (hidden and not processed), for the profile's comparison.
        var screenOn = Arg("--bench-screen") != "off";
        if (!screenOn)
        {
            screen.Visible = false;
            screen.ProcessMode = ProcessModeEnum.Disabled;
        }

        // The game screen as a player has it open: the inhabitant list, and the card of the first inhabitant.
        screen.OpenPanelForShots("inhabitants");
        if (world.Host!.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault() is { } inhabitant)
        {
            screen.ShowCardForShots(inhabitant.Id, expand: false);
        }

        // The island explored as the data say (A1559, review GW3 #52343): the heavy case, as in the island benchmark.
        var revealed = data.RevealedPermille is { } share ? world.RevealShare(share) : null;
        var rows = new WorldFeed(world.Host, () => Crowd.At(0)).Inhabitants();
        _csv = Path.GetFullPath(Arg("--benchmark")!);
        _shot = Arg("--bench-shot") is { } picture ? Path.GetFullPath(picture) : null;
        GD.Print(string.Create(CultureInfo.InvariantCulture, $"BENCH_START seed={world.Host.World.Seed} scenario=start sound=game placed=0 quality={quality} passes={string.Join(",", _schedule.Passes.Select(p => p.Id))} warmup_s={_schedule.WarmupS} duration_s={_schedule.DurationS} figures={rows.Count} revealed_permille={(revealed is { } seen ? seen.ToString(CultureInfo.InvariantCulture) : "none")} size={Size()} csv={_csv} screen={(screenOn ? "on" : "off")} questions={(data.Crowd.OpenQuestions == true ? "on" : "off")} rows={rows.Count} marks={rows.Count(r => r.PuzzlingQuestions > 0)}"));
        _driver = string.Join(' ', OS.GetVideoAdapterDriverInfo());
        var beside = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? string.Empty, "build.txt");
        _build = OS.HasFeature("editor") || !File.Exists(beside) ? "dev" : File.ReadAllText(beside);
    }

    /// <summary>The bystanders at the run's current moment (the presenter's and the feed's source).</summary>
    public IReadOnlyList<InhabitantSnapshot> Now() => Crowd.At(_elapsed);

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_schedule is null)
        {
            return;
        }

        var frameMs = _clock.Step(Time.GetTicksUsec());
        _elapsed = _clock.ElapsedS;
        var moment = _schedule.At(_elapsed);
        if (moment.Pass != _pass)
        {
            if (_pass >= 0)
            {
                GD.Print(_recorder.Summary(_schedule.Passes[_pass].Id).Line(_data.TargetMeanFps, _data.TargetP95FrameMs) + string.Create(CultureInfo.InvariantCulture, $" size={Size()} warmup_frames={_warmupFrames}"));
            }

            _pass = moment.Pass;
            _warmupFrames = 0;
            if (moment.Stage == BenchmarkStage.Done)
            {
                Finish();
                return;
            }

            var shown = _schedule.Passes[moment.Pass];
            if (!_world.HoldLook(shown.Phase, shown.Season, shown.Weather, shown.WindPermille, shown.Epoch))
            {
                throw new InvalidDataException($"Benchmark pass '{shown.Id}': the game scene has no island look to show it (GLASSWORLD_WORLD=island).");
            }
        }

        var pass = _schedule.Passes[moment.Pass];
        if (moment.Stage == BenchmarkStage.Measure)
        {
            if (!_envShown)
            {
                _envShown = true;
                Drawn();
                if (_animationOff)
                {
                    var trees = _world.FindChildren("*", "AnimationTree", true, false).OfType<AnimationTree>().ToList();
                    trees.ForEach(t => t.Active = false);
                    GD.Print(string.Create(CultureInfo.InvariantCulture, $"BENCH_ANIMATION off trees={trees.Count}"));
                }

                _crowdFigures = [.. _world.GetChildren().OfType<Node3D>().Where(n => n.Name.ToString().StartsWith(BenchmarkCrowdPlan.IdPrefix, StringComparison.Ordinal))];
                if (_marksOff || _farOffM is not null)
                {
                    GD.Print(string.Create(CultureInfo.InvariantCulture, $"BENCH_SWITCHES marks={(_marksOff ? "off" : "on")} far_off_m={_farOffM?.ToString(CultureInfo.InvariantCulture) ?? "-"} figures={_crowdFigures.Count}"));
                }
                GD.Print(new BenchmarkEnvironment(Size(), DisplayServer.WindowGetMode().ToString(), DisplayServer.WindowGetVsyncMode().ToString(), Engine.MaxFps, RenderingServer.GetVideoAdapterName(), _driver, RenderingServer.GetVideoAdapterApiVersion(), _build).Line());
            }

            Switches();
            if (frameMs > 0)
            {
                _recorder.Add(pass.Id, moment.MeasureS, frameMs);
                _profile?.Add(pass.Id, moment.MeasureS, frameMs, _distanceM, GetViewport().GetViewportRid());
            }
        }
        else
        {
            _warmupFrames++;
            _profile?.Skip();
        }

        var pose = BenchmarkCameraPath.At([.. _data.Camera], moment.MeasureS, _schedule.DurationS / _data.DurationS, Target);
        _distanceM = pose.DistanceM;
        _world.LookFrom(pose.X, pose.Z, pose.YawDeg, pose.DistanceM, pose.PitchDeg);
    }

    /// <summary>
    /// What the scene really draws when measuring begins: the bystander figures among the presenter's nodes and how many
    /// of them show their question mark (<c>BENCH_DRAWN</c>); with <c>--bench-shot=PNG</c> also a picture of the frame.
    /// </summary>
    private void Drawn()
    {
        var figures = _world.GetChildren().OfType<Node3D>().Where(n => n.Name.ToString().StartsWith(BenchmarkCrowdPlan.IdPrefix, StringComparison.Ordinal)).ToList();
        var marks = figures.Count(f => f.FindChild(MarkName, recursive: true, owned: false) is Node3D { Visible: true } mark && mark.IsVisibleInTree());
        GD.Print(string.Create(CultureInfo.InvariantCulture, $"BENCH_DRAWN figures={figures.Count} marks={marks}"));
        if (_shot is { Length: > 0 } shot)
        {
            var error = GetViewport().GetTexture().GetImage().SavePng(shot);
            GD.Print($"BENCH_SHOT {shot} {(error == Error.Ok ? "ok" : error.ToString())}");
        }
    }

    /// <summary>A3144: the experiments of the profile, applied while measuring (marks once a second, far figures every frame).</summary>
    private void Switches()
    {
        if (_marksOff && _switchFrame++ % 60 == 0)
        {
            foreach (var mark in _crowdFigures.Select(f => f.FindChild(MarkName, recursive: true, owned: false)).OfType<VisualInstance3D>())
            {
                mark.Layers = 0;
            }
        }

        if (_farOffM is not { } far || GetViewport().GetCamera3D() is not { } camera)
        {
            return;
        }

        var eye = camera.GlobalPosition;
        foreach (var figure in _crowdFigures)
        {
            var near = figure.GlobalPosition.DistanceTo(eye) <= far;
            if (figure.Visible != near)
            {
                figure.Visible = near;
                figure.ProcessMode = near ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
            }
        }
    }

    private (double X, double Z) Target(int? follow) =>
        follow is { } index ? Crowd.Plan.Position(Crowd.Plan.Walkers[index], _elapsed) : _centre;

    private void Finish()
    {
        if (Path.GetDirectoryName(_csv) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }

        using (var writer = new StreamWriter(_csv))
        {
            _recorder.WriteCsv(writer);
        }

        if (_profile is not null)
        {
            var profileCsv = Path.ChangeExtension(_csv, ".profile.csv");
            using (var writer = new StreamWriter(profileCsv))
            {
                _profile.Write(writer);
            }

            FrameProbe.On = false;
            GD.Print(string.Create(CultureInfo.InvariantCulture, $"BENCH_PROFILE rows={_profile.Count} csv={profileCsv}"));
        }

        var ok = _schedule.Passes.All(p => _recorder.Summary(p.Id).Meets(_data.TargetMeanFps, _data.TargetP95FrameMs));
        GD.Print($"BENCH_DONE passes={_schedule.Passes.Count} rows={_recorder.Count} ok={(ok ? "yes" : "no")} csv={_csv}");
        _schedule = null!;
        GetTree().Quit();
    }

    private static string Size()
    {
        var size = DisplayServer.WindowGetSize();
        return string.Create(CultureInfo.InvariantCulture, $"{size.X}x{size.Y}");
    }

    /// <summary>
    /// A3144: one row per measured frame - Godot's own times and counts of the frame before (scripts, physics, render
    /// time on CPU and GPU, draw calls, objects, primitives), the garbage collections and bytes allocated on the main
    /// thread, the core ticks and the <see cref="FrameProbe"/> sections. Kept in memory; written once at the end.
    /// </summary>
    private sealed class ProfileTable
    {
        private readonly List<string> _rows = [];
        private readonly double[] _sections = new double[FrameProbe.Names.Count * 2];
        private readonly int[] _collections = new int[3];
        private long _allocated = GC.GetAllocatedBytesForCurrentThread();

        public int Count => _rows.Count;

        /// <summary>A warm-up frame: the sums and counters start again, nothing is kept.</summary>
        public void Skip()
        {
            FrameProbe.Take(_sections);
            Collections();
            _allocated = GC.GetAllocatedBytesForCurrentThread();
        }

        public void Add(string pass, double timeS, double frameMs, double distanceM, Rid viewport)
        {
            var ticks = FrameProbe.Take(_sections);
            var gc = Collections();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var row = new List<string>
            {
                pass,
                F(timeS),
                F(frameMs),
                F(distanceM),
                F(Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000),
                F(Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000),
                F(RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport) + RenderingServer.GetFrameSetupTimeCpu()),
                F(RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport)),
                F(Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame)),
                F(Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame)),
                F(Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame)),
                gc,
                (allocated - _allocated).ToString(CultureInfo.InvariantCulture),
                ticks.ToString(CultureInfo.InvariantCulture),
            };
            _allocated = allocated;
            row.AddRange(_sections.Select(F));
            _rows.Add(string.Join(',', row));
        }

        public void Write(TextWriter writer)
        {
            writer.WriteLine("pass,time_s,frame_ms,distance_m,process_ms,physics_ms,render_cpu_ms,render_gpu_ms,draw_calls,objects,primitives,gc,alloc_bytes,ticks," + string.Join(',', FrameProbe.Names.Select(n => n + "_ms").Concat(FrameProbe.Names.Select(n => n + "_kb"))));
            foreach (var row in _rows)
            {
                writer.WriteLine(row);
            }
        }

        private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>The collections since the last call, as generations collected (e.g. "0", "01", "" for none).</summary>
        private string Collections()
        {
            var seen = string.Empty;
            for (var generation = 0; generation < _collections.Length; generation++)
            {
                var count = GC.CollectionCount(generation);
                if (count != _collections[generation])
                {
                    seen += generation.ToString(CultureInfo.InvariantCulture);
                    _collections[generation] = count;
                }
            }

            return seen;
        }
    }
}
