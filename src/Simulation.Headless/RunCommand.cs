using System.Diagnostics;
using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless;

/// <summary>Exit codes of the headless runner.</summary>
internal static class ExitCodes
{
    /// <summary>Done (condition reached or all days run) and acceptance OK; also REPLAY_OK.</summary>
    public const int Ok = 0;

    /// <summary>Bad arguments.</summary>
    public const int Usage = 1;

    /// <summary>Acceptance failed.</summary>
    public const int AcceptanceFailed = 2;

    /// <summary><c>--until</c> not reached within <c>--days</c>.</summary>
    public const int UntilNotReached = 3;

    /// <summary>The AI service could not be started, or a game's AI service is running (<c>--ai live</c>).</summary>
    public const int AiUnavailable = 4;

    /// <summary>Replay: REPLAY_DIFF (the replay departed from the saved run).</summary>
    public const int ReplayDiff = 5;

    /// <summary>Replay: REPLAY_CONTENT_CHANGED (the save was made with other content data; nothing replayed).</summary>
    public const int ContentChanged = 6;

    /// <summary>Perf: PERF_OVER_BUDGET (mean or p95 of the step is above <c>--budget-ms</c>).</summary>
    public const int OverBudget = 7;

    /// <summary>Stopped with Ctrl+C (the AI service is stopped, FINAL is printed).</summary>
    public const int Interrupted = 130;
}

/// <summary>
/// The run command: builds the placeholder world or the island of a preset, advances it day by day and
/// prints the acceptance lines; optionally with the live AI, event lines, a stop condition, a JSON log and
/// an autosave. Always ends with <c>FINAL hash=.. tick=..</c>.
/// </summary>
internal sealed class RunCommand
{
    /// <summary>Opens the AI connection for the options (tests pass a fake).</summary>
    public Func<HeadlessOptions, TextWriter, IAiConnection> Connect { get; init; } = DefaultConnect;

    /// <summary>Sleeps for pacing, rounded up to whole milliseconds (tests record instead).</summary>
    public Action<TimeSpan> Sleep { get; init; } = wait => Thread.Sleep(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)));

    /// <summary>Real time per tick while an AI call is running (null = the game's fastest speed from the data).</summary>
    public TimeSpan? BusyTickInterval { get; init; }

    /// <summary>Monotonic clock for pacing (tests pass a fake that only moves when they sleep).</summary>
    public Func<TimeSpan> Clock { get; init; } = () => Stopwatch.GetElapsedTime(0);

    /// <summary>Runs; returns the exit code (<see cref="ExitCodes"/>).</summary>
    public int Run(HeadlessOptions options, TextWriter output, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        IAiConnection connection;
        try
        {
            connection = Connect(options, output);
        }
        catch (AiUnavailableException ex)
        {
            output.WriteLine($"AI_SERVICE_UNAVAILABLE {ex.Message.ReplaceLineEndings(" ")}");
            return ExitCodes.AiUnavailable;
        }

        SimulationHost? host = null;
        var finalPrinted = false;
        JsonLogWriter? json = null;
        GlassWorld.Simulation.Data.RunTraceWriter? trace = null;
        try
        {
            // A2843: the data switches travel in the world's specification (save, load, replay).
            var spec = options.Switches.Count > 0 ? new WorldSpec(Switches: options.Switches) : null;
            var created = options.LoadPath is { } load ? Load(options, load, connection, output)
                : options.Preset is null
                ? SimulationHost.CreatePlaceholderWorld(options.ContentDirectory, options.Seed, connection.Decisions, "de", connection.Jobs, new SimulationHostOptions { Spec = spec })
                : SimulationHost.CreateGeneratedWorld(options.ContentDirectory, options.Seed, connection.Decisions, "de", options.Preset, connection.Jobs, new SimulationHostOptions { Climate = options.Climate, Spec = spec });
            CheckKinds(options, created);

            // From here on the run counts: FINAL is printed even if it ends with an exception.
            host = created;
            json = options.LogJsonPath is null ? null : new JsonLogWriter(options.LogJsonPath);
            trace = options.RunTraceFolder is null ? null : GlassWorld.Simulation.Data.RunTraceWriter.Start(host, options.RunTraceFolder, options.ContentDirectory, force: true);
            var result = Loop(options, host, connection, json, output, stop);
            json?.WriteNew(host.Decisions.Log, host.Inventions.Log);
            output.WriteLine(Final(host));
            finalPrinted = true;
            return result;
        }
        finally
        {
            trace?.Dispose();
            json?.Dispose();
            connection.Dispose();
            if (host is not null && !finalPrinted)
            {
                output.WriteLine(Final(host));
            }
        }
    }

    /// <summary><c>FINAL hash=.. tick=..</c></summary>
    public static string Final(SimulationHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return string.Create(CultureInfo.InvariantCulture, $"FINAL hash={host.World.StateHash()} tick={host.World.Tick}");
    }

    /// <summary>
    /// A1591 (B10 K1): restores a save game the way the game does (WorldPresenter.Load): the current content and
    /// decider settings, the run's ports; questions and night jobs that were out when it was saved go out again. Prints
    /// <c>LOADED</c> with the tick and the hash (the same as at saving, ADR-0003) and, if the data changed since, a
    /// <c>LOAD_CONTENT_CHANGED</c> line - the world is continued anyway, as the game would.
    /// </summary>
    private static SimulationHost Load(HeadlessOptions options, string path, IAiConnection connection, TextWriter output)
    {
        if (!File.Exists(path))
        {
            throw new ArgumentException($"--load: no save game at '{path}'.");
        }

        var saved = SaveGameStore.Load(path);
        var content = Simulation.Content.ContentSet.Load(options.ContentDirectory);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(options.ContentDirectory, "decider", "settings.json")));
        var host = StateCodec.Restore(new SimulationHostFactory(content, settings, connection.Decisions, "de", connection.Jobs), saved);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"LOADED {path} seed={host.World.Seed} tick={host.World.Tick} hash={host.World.StateHash()}"));
        if (saved.ContentFingerprint is { } then && ContentFingerprint.Compute(options.ContentDirectory) is var now && now != then)
        {
            output.WriteLine($"LOAD_CONTENT_CHANGED saved={then} now={now}");
        }

        host.ResendPendingAfterLoad();
        return host;
    }

    private static IAiConnection DefaultConnect(HeadlessOptions options, TextWriter output)
    {
        if (options.Ai == AiMode.Mock)
        {
            return new MockConnection(options.ContentDirectory);
        }

        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(options.ContentDirectory, "decider", "settings.json")));
        var live = LiveConnection.Start(options.ContentDirectory, settings.DeadlineMs, output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"AI_SERVICE live on port {live.Port}"));
        return live;
    }

    private static void CheckKinds(HeadlessOptions options, SimulationHost host)
    {
        var known = host.Content.EventKinds;
        var named = new List<string>(options.Events?.Kinds ?? Enumerable.Empty<string>());
        if (options.Until is { } until)
        {
            named.Add(until.Kind);
        }

        foreach (var kind in named)
        {
            if (known.Count > 0 && !known.Contains(kind))
            {
                throw new ArgumentException($"Unknown event kind '{kind}' (content/vocabulary/events.json).");
            }
        }
    }

    private int Loop(HeadlessOptions options, SimulationHost host, IAiConnection connection, JsonLogWriter? json, TextWriter output, CancellationToken stop)
    {
        var ticksPerDay = host.World.Calendar.TicksPerDay;
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        var fingerprint = options.SavePath is null ? null : ContentFingerprint.Compute(options.ContentDirectory);
        if (options.SavePath is not null)
        {
            _ = new AutoSaver(host, options.SavePath, fingerprint);
        }

        var calendar = host.World.Calendar;
        var fastest = calendar.Settings.FastForwardFactors.DefaultIfEmpty(1).Max();

        // A1587 (B2804): the speed the run plays reaches the core as the game's logged command, and AI calls take
        // the real time they would take at that speed.
        if (options.Speed is { } speed && !host.Decisions.Submit(new PlayerCommand(AiPace.SetSpeed, null) { Amount = speed }).Accepted)
        {
            throw new ArgumentException($"--speed must be 1 or a fast-forward factor of time.json ({string.Join(", ", calendar.Settings.FastForwardFactors)}), not {speed}.");
        }

        var pacer = new Pacer(
            TimeSpan.FromMilliseconds(options.TickMs),
            BusyTickInterval ?? TimeSpan.FromSeconds(calendar.RealSecondsPerTickAtNormalSpeed / Math.Max(1, options.Speed ?? fastest)),
            Clock,
            Sleep);

        // Event lines and the stop condition read every reported event in report order (no buffer limit);
        // the chronicle (read through IChronicle, like the game's book) observes the same events first, so its
        // new entries follow their event line.
        var chronicle = host.Chronicle;
        var chronicleSeen = chronicle.LastSeq;
        var untilSeen = 0;
        host.Inhabitants.Reported += e =>
        {
            if (options.Events is { } events)
            {
                if (events.Includes(e.Kind))
                {
                    output.WriteLine(EventLines.Event(e));
                }

                foreach (var record in ((IChronicle)chronicle).Since(chronicleSeen))
                {
                    output.WriteLine(EventLines.Chronicle(record));
                    chronicleSeen = record.Seq;
                }
            }

            if (options.Until is { } until && e.Kind == until.Kind)
            {
                untilSeen++;
            }
        };

        var stopwatch = Stopwatch.StartNew();
        var longestNeglect = new Dictionary<string, long>(StringComparer.Ordinal);
        var lowestNeeds = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var reached = false;
        var interrupted = false;
        for (var day = 1; day <= options.Days && !reached && !interrupted; day++)
        {
            for (var t = 0; t < ticksPerDay; t++)
            {
                if (stop.IsCancellationRequested)
                {
                    interrupted = true;
                    break;
                }

                pacer.BeforeTick(connection.Busy);
                host.World.Step();
                if (options.Trace is not null && day <= options.TraceDays)
                {
                    foreach (var e in host.Inhabitants.Events.Where(e => e.InhabitantId == options.Trace && e.Tick == host.World.Tick - 1))
                    {
                        var tr = host.Inhabitants.Get(options.Trace);
                        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"   t{e.Tick,6} {e.Kind,-17} {e.Action,-8} {e.TargetId,-11} hunger {tr.Needs["hunger"]:F2} thirst {tr.Needs["thirst"]:F2} sleep {tr.Needs["sleep"]:F2}"));
                    }
                }

                foreach (var i in host.Inhabitants.All)
                {
                    longestNeglect[i.Id] = Math.Max(longestNeglect.GetValueOrDefault(i.Id), i.NeglectTicks);
                    if (!lowestNeeds.TryGetValue(i.Id, out var lowest))
                    {
                        lowestNeeds[i.Id] = lowest = new Dictionary<string, double>(StringComparer.Ordinal);
                    }

                    foreach (var (need, value) in i.Needs)
                    {
                        lowest[need] = Math.Min(lowest.GetValueOrDefault(need, 1.0), value);
                    }
                }

                json?.WriteNew(host.Decisions.Log, host.Inventions.Log);
                if (options.Until is { } until && untilSeen >= until.Count)
                {
                    reached = true;
                    break;
                }
            }

            if (!options.Quiet && !reached && !interrupted)
            {
                WriteDay(host, day, output);
            }

            // A1620: the learning log's finished days, as the game writes them next to its save.
            if (options.LearningLogFolder is { } learning)
            {
                GlassWorld.Simulation.Data.LearningLogWriter.WriteFinishedDays(host, learning, options.ContentDirectory);
            }
        }

        stopwatch.Stop();
        var ticks = host.World.Tick;
        var limitHours = host.Content.InhabitantModel.WillToLive.NeglectHoursBeforeDecline;
        var worstHours = longestNeglect.Count == 0 ? 0 : longestNeglect.Values.Max() / ticksPerHour;
        var fading = host.Inhabitants.All.Count(host.Inhabitants.IsFading);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"done  seed {host.World.Seed}  days {options.Days}  inhabitants {host.Inhabitants.All.Count()}  ticks {ticks}  hash {host.World.StateHash()}"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"neglect  longest {worstHours} h (limit {limitHours} h)  fading {fading}"));
        // What went to the AI, and how many requests the service refused as invalid (ADR-0009; it should be 0).
        var asked = host.Decisions.Log.Entries.Count(e => e.Kind == DecisionLogKind.Request);
        var jobs = host.Inventions.Log.Entries.Count(e => e.Kind == DecisionLogKind.JobRequest);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"requests  decisions {asked}  jobs {jobs}  conversations {host.Conversation.Log.Count(e => e.Kind == Simulation.Player.ConversationLogKind.Request)}  rejected {host.RejectedRequests}"));
        foreach (var (requestId, tick, message) in host.Rejections)
        {
            // What the service said was wrong with the request: nothing else tells (ADR-0009).
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"REQUEST_REJECTED tick={tick} request={EventLines.Escape(requestId)} message={EventLines.Escape(message)}"));
        }

        WriteNeeds(host, lowestNeeds, output);
        WriteSocial(host, output);
        WriteKnowledge(host, output);
        if (host.Exploration is { } exploration && host.Map is { } island)
        {
            // Cloud cover (B2-6 R14): how much of the land (cells without water) the player's view shows.
            var (land, shown) = (0, 0);
            for (var z = 0; z < exploration.Depth; z++)
            {
                for (var x = 0; x < exploration.Width; x++)
                {
                    if (island.Map.Cell(x, z).Water == Simulation.Map.WaterKind.None)
                    {
                        land++;
                        shown += exploration.IsRevealed(x, z) ? 1 : 0;
                    }
                }
            }

            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"explored  land {shown}/{land} cells ({100.0 * shown / Math.Max(1, land):F1} %)  view {exploration.Version}/{exploration.Width * exploration.Depth} cells"));
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"time  {stopwatch.Elapsed.TotalSeconds:F2} s  ({stopwatch.Elapsed.TotalMicroseconds / Math.Max(1, ticks):F1} us/tick)"));
        if (options.Until is { } wanted)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"UNTIL kind={wanted.Kind} count={untilSeen}/{wanted.Count} {(reached ? "reached" : "not_reached")} tick={ticks}"));
        }

        var ok = worstHours <= limitHours && fading == 0;
        if (options.SavePath is not null)
        {
            // Save also a partial last day (stopped by --until or Ctrl+C), so a replay covers the whole run.
            if (ticks % ticksPerDay != 0)
            {
                SaveGameStore.Save(options.SavePath, StateCodec.Capture(host) with { ContentFingerprint = fingerprint });
            }

            var loaded = StateCodec.Restore(
                new SimulationHostFactory(host.Content, host.DeciderSettings, MockDecisionPort.FromContent(options.ContentDirectory), "de"),
                SaveGameStore.Load(options.SavePath));
            var same = loaded.World.StateHash() == host.World.StateHash();
            output.WriteLine($"save  {options.SavePath}  hash after load {(same ? "identical" : "DIFFERENT")}");
            if (!same)
            {
                // A2843 (D3723 B10): which parts of the state the load did not bring back.
                output.WriteLine("DIFF parts=" + string.Join(',', World.DifferentParts(host.World.StateHashes(), loaded.World.StateHashes())));
            }
            ok &= same;
        }

        output.WriteLine(ok ? "ACCEPTANCE_OK" : "ACCEPTANCE_FAIL");
        return interrupted ? ExitCodes.Interrupted
            : !ok ? ExitCodes.AcceptanceFailed
            : options.Until is not null && !reached ? ExitCodes.UntilNotReached
            : ExitCodes.Ok;
    }

    /// <summary>
    /// The needs at the end of a run: per inhabitant every need's value now and the lowest value it had at
    /// the end of any tick of the run (e.g. how cold the winter got, W1745).
    /// </summary>
    private static void WriteNeeds(SimulationHost host, Dictionary<string, Dictionary<string, double>> lowestNeeds, TextWriter output)
    {
        foreach (var i in host.Inhabitants.All)
        {
            var lowest = lowestNeeds.GetValueOrDefault(i.Id);
            var needs = i.Needs.Select(n => string.Create(CultureInfo.InvariantCulture, $"{n.Key} {n.Value:F2} (low {lowest?.GetValueOrDefault(n.Key, n.Value) ?? n.Value:F2})"));
            output.WriteLine($"needs  {i.Id}  {string.Join("  ", needs)}");
        }
    }

    /// <summary>
    /// B4a R6–R8 at the end of a run: per inhabitant whom it has met, its relationships to the other
    /// inhabitants (affection/trust/respect) and how many habits it has.
    /// </summary>
    private static void WriteSocial(SimulationHost host, TextWriter output)
    {
        var knowledge = host.Content.Knowledge;
        foreach (var i in host.Inhabitants.All)
        {
            var relations = i.Relationships.All.Where(r => i.Met.Contains(r.Other))
                .Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Other} {r.Relation.Affection:F2}/{r.Relation.Trust:F2}/{r.Relation.Respect:F2}"));
            var habits = knowledge is null ? 0 : Simulation.Inhabitants.InhabitantsSystem.Habits(knowledge, i).Count;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"social  {i.Id} g{i.Group}  habits {habits} (counters {i.Imprints.Count})  met: {string.Join(", ", relations)}"));
        }
    }

    /// <summary>
    /// A1391 PR5 (B9 R20) at the end of a run: knowledge over generations - different things the living believe, heard beliefs
    /// the world's truth contradicts (only here, never back to an inhabitant or the AI, B2585), the deepest generation depth,
    /// and what died with the last who knew it (over the census days kept, and since the last of them).
    /// </summary>
    private static void WriteKnowledge(SimulationHost host, TextWriter output)
    {
        var now = Simulation.Inhabitants.CensusSystem.Count(0, host.Inhabitants.All, 0, host.Types.HasProperty);
        var lost = (host.Census?.Days.Sum(d => d.KnowledgeLost) ?? 0) + (host.Census?.LostToday ?? 0);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"knowledge  living {now.KnowledgeLiving}  lost {lost}  false {now.KnowledgeFalse}  max_depth {now.KnowledgeDepth}"));
    }

    private static void WriteDay(SimulationHost host, int day, TextWriter output)
    {
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"day {day,4}  hash {host.World.StateHash()[..12]}  objects {host.Objects.Count,4}"));
        foreach (var i in host.Inhabitants.All)
        {
            var lowest = i.Needs.OrderBy(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).Take(2).Select(n => string.Create(CultureInfo.InvariantCulture, $"{n.Key}={n.Value:F2}"));
            var food = host.Objects.All.Where(o => o.TypeId == "apple").Select(o => Math.Sqrt(((o.Position.X - i.Position.X) * (o.Position.X - i.Position.X)) + ((o.Position.Z - i.Position.Z) * (o.Position.Z - i.Position.Z)))).DefaultIfEmpty(-1).Min();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"      pos ({i.Position.X:F0},{i.Position.Z:F0}) apple {food:F0} m  edible-belief {(i.Beliefs.TryGet("apple", "edible", out var b) ? b.Value + "/" + b.Confidence.ToString("F2", CultureInfo.InvariantCulture) : "none")}"));
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"      {i.Id} {i.Sex,-6} will {i.WillToLive:F2}  neglect {i.NeglectTicks / ticksPerHour,4} h  low: {string.Join(", ", lowest)}  doing {i.Activity?.Action ?? "-"}"));
        }

        WriteNature(host, output);
    }

    /// <summary>
    /// A1386 (B5 R27): what the living world did that day, for the acceptance - the season (only in this protocol, never to
    /// the AI), felt temperature and warmth over the inhabitants, complaints, the places used up and grown back by type,
    /// still water frozen, the animal stocks and the skill levels. Parts the world does not have are left out.
    /// </summary>
    private static void WriteNature(SimulationHost host, TextWriter output)
    {
        var world = host.World;
        var people = host.Inhabitants.All.ToList();
        var felt = people.Select(i => host.Inhabitants.FeltTenthC(world, i)).OfType<int>().ToList();
        var warmth = people.Where(i => i.Needs.ContainsKey("warmth")).Select(i => i.Needs["warmth"]).DefaultIfEmpty(double.NaN).Min();
        var clean = people.Where(i => i.Needs.ContainsKey("cleanliness")).Select(i => i.Needs["cleanliness"]).DefaultIfEmpty(double.NaN).Min();
        var feltText = felt.Count == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{felt.Min() / 10.0:F1}/{felt.Average() / 10.0:F1} C");
        var ice = host.Nature?.IceOnStillWater(world.Tick) == true ? "ice" : "open";
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"      b5 season {world.Now.SeasonId}  felt min/mean {feltText}  warmth min {warmth:F2}  cleanliness min {clean:F2}  still water {ice}"));

        var complaints = host.Conditions is { } conditions
            ? people.SelectMany(i => conditions.Felt(i.Id).Select(c => i.Id + ":" + c.Condition)).ToList()
            : [];
        output.WriteLine($"      b5 complaints {(complaints.Count == 0 ? "-" : string.Join(", ", complaints))}");

        if (host.Map is { } map)
        {
            var places = map.Occurrences.GroupBy(o => o.TypeId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key} {g.Count(o => o.GoneSinceTick is null)}/{g.Count()}"));
            output.WriteLine($"      b5 places standing/all {string.Join(", ", places)}");
        }

        if (host.Animals is { } animals)
        {
            var stocks = animals.Capture().Stock.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key} {s.Value / 1000}"));
            output.WriteLine($"      b5 animals {string.Join(", ", stocks)}");
        }

        foreach (var i in people)
        {
            var skills = host.Skills.All.Select(k => string.Create(CultureInfo.InvariantCulture, $"{k.Id} {host.SkillLevels.Level(i.Id, k.Id):F2}"));
            output.WriteLine($"      b5 skills {i.Id} {string.Join(", ", skills)}");
        }
    }
}
