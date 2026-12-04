using GlassWorld.Contracts;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>One day of an inhabitant's life record (A2405): its game day and the fields it did most, most first.</summary>
/// <param name="Day">Game day (tick / ticks per day).</param>
/// <param name="Fields">The day's top fields (activity fields that can become a calling), most first.</param>
public sealed record LifeDay(long Day, IReadOnlyList<string> Fields);

/// <summary>An inhabitant's counting as saved (A2405).</summary>
/// <param name="Id">Inhabitant id.</param>
/// <param name="Today">Today's count per field: tries and successes.</param>
/// <param name="Gliding">The gliding value per field (falls by the data's share each day, grows by what was done).</param>
/// <param name="Successes">Successes per field per day of the window, newest last (same length as the record's window).</param>
/// <param name="Life">The life record, oldest first, at most the data's days.</param>
/// <param name="Callings">The callings found, in the order they were found.</param>
/// <param name="Mood">A2410: per day of the window the sum and count of the mood at each try (today last); null in older saves.</param>
/// <param name="Names">A1651: the name the inhabitant gave a calling (field to name); null = none named.</param>
public sealed record CountedLife(
    string Id,
    IReadOnlyDictionary<string, int[]> Today,
    IReadOnlyDictionary<string, double> Gliding,
    IReadOnlyList<IReadOnlyDictionary<string, int>> Successes,
    IReadOnlyList<LifeDay> Life,
    IReadOnlyList<string> Callings,
    IReadOnlyList<double[]>? Mood = null,
    IReadOnlyDictionary<string, string>? Names = null);

/// <summary>
/// A2405 (D1077 G3, TH171, B2707): what an inhabitant does, counted per activity field (content/skills/fields.json) and game
/// day - each finished action as a try in its field, a success when it had an effect, a process that changed something as a
/// success in the process's field. At the end of a day the fields that can become a calling are ranked; the top ones go into
/// the life record (day_activities) and each field's gliding value falls by the data's share. A field becomes a calling when
/// the data's threshold holds over the window (days in the top, days in first place, successes, a mood of the data) -
/// calling_found, at most the data's number. Only counting: what a calling does (a base level, learning faster) and its name
/// (A1651) come later. Deterministic: inhabitants and fields in id order, ties by id; saved and hashed.
/// </summary>
public sealed class ActivitiesSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event kind: a day's top fields went into the life record (detail = fields, comma-separated, most first).</summary>
    public const string DayActivities = "day_activities";

    /// <summary>Event kind: a field became a calling of the inhabitant (detail = the field).</summary>
    public const string CallingFound = "calling_found";

    /// <summary>Event kind (A1651): the inhabitant named one of its callings (detail = the field, text = the name).</summary>
    public const string CallingNamed = "calling_named";

    /// <summary>A1651: the longest name of a calling (the look back's contract, ReviewCalling.name).</summary>
    public const int NameMaxLength = 40;

    private readonly Career _career;
    private readonly InhabitantsSystem _inhabitants;
    private readonly long _ticksPerDay;
    private readonly Dictionary<string, string> _fieldOfAction = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _fieldOfProcess = new(StringComparer.Ordinal);
    private readonly HashSet<string> _callingFields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _skillOfField = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, Counting> _lives = new(StringComparer.Ordinal);

    /// <summary>Creates the system from the fields data; it listens to the inhabitants' events.</summary>
    public ActivitiesSystem(ActivityFields fields, InhabitantsSystem inhabitants, long ticksPerDay)
    {
        ArgumentNullException.ThrowIfNull(fields);
        _career = fields.Career ?? throw new ArgumentException("The fields data have no career block.", nameof(fields));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _ticksPerDay = Math.Max(1, ticksPerDay);
        foreach (var field in fields.Fields)
        {
            foreach (var action in field.Actions)
            {
                _fieldOfAction[action] = field.Field;
            }

            foreach (var process in field.Processes)
            {
                _fieldOfProcess[process] = field.Field;
            }

            if (field.Calling ?? true)
            {
                _callingFields.Add(field.Field);
            }

            if (field.Skill is { } skill)
            {
                _skillOfField[field.Field] = skill;
            }
        }

        _inhabitants.Reported += Observe;
    }

    /// <summary>The process of a rule id (data or judged rule; set by the host); null = unknown.</summary>
    public Func<string, string?>? ProcessOfRule { get; init; }

    /// <inheritdoc/>
    public string Name => "activities";

    /// <inheritdoc/>
    public bool HasState => _lives.Count > 0;

    /// <summary>The life record of an inhabitant, oldest first.</summary>
    public IReadOnlyList<LifeDay> LifeOf(string inhabitantId) => _lives.TryGetValue(inhabitantId, out var l) ? l.Life : [];

    /// <summary>The callings of an inhabitant, in the order found.</summary>
    public IReadOnlyList<string> CallingsOf(string inhabitantId) => _lives.TryGetValue(inhabitantId, out var l) ? l.Callings : [];

    /// <summary>A1651: the name the inhabitant gave a calling; null = none yet (or no such calling).</summary>
    public string? NameOf(string inhabitantId, string field) =>
        _lives.TryGetValue(inhabitantId, out var l) && l.Names.TryGetValue(field, out var name) ? name : null;

    /// <summary>
    /// A1651 (B2707): the inhabitant names one of its callings. Taken only for a calling it has, once (the first name
    /// stays) and within the contract's length; the caller checked the text (content guard). Reports calling_named.
    /// </summary>
    /// <returns>Whether the name was taken.</returns>
    public bool NameCalling(World world, string inhabitantId, string field, string name)
    {
        ArgumentNullException.ThrowIfNull(world);
        var text = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0 || text.Length > NameMaxLength || !_lives.TryGetValue(inhabitantId, out var life)
            || !life.Callings.Contains(field) || life.Names.ContainsKey(field))
        {
            return false;
        }

        life.Names[field] = text;
        _inhabitants.Report(new WorldEvent(CallingNamed, world.Tick, inhabitantId, null, null) { Detail = field, Text = text });
        return true;
    }

    /// <summary>A2410: what a calling does (data career.effect); null = nothing.</summary>
    public CallingEffect? Effect => _career.Effect;

    /// <summary>A2410: whether one of the inhabitant's callings is a field that names this skill.</summary>
    public bool HasCallingFor(string inhabitantId, string skillId) =>
        _lives.TryGetValue(inhabitantId, out var life) && life.Callings.Any(f => _skillOfField.TryGetValue(f, out var s) && s == skillId);

    /// <summary>A2410: the mean of the threshold's mood over the window, sampled at each try (0 without samples).</summary>
    public double MoodOf(string inhabitantId)
    {
        if (!_lives.TryGetValue(inhabitantId, out var life))
        {
            return 0;
        }

        var sum = life.Mood.Sum(d => d[0]) + life.TodayMood[0];
        var count = life.Mood.Sum(d => d[1]) + life.TodayMood[1];
        return count > 0 ? sum / count : 0;
    }

    /// <summary>The gliding value of a field for an inhabitant (0 if never done).</summary>
    public double GlidingOf(string inhabitantId, string field) => _lives.TryGetValue(inhabitantId, out var l) ? l.Gliding.GetValueOrDefault(field) : 0;

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (world.Tick == 0 || world.Tick % _ticksPerDay != 0)
        {
            return;
        }

        var day = (world.Tick / _ticksPerDay) - 1;
        foreach (var (id, life) in _lives)
        {
            CloseDay(world, id, life, day);
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_lives.Count);
        foreach (var (id, life) in _lives)
        {
            hasher.Write(id).Write(life.Today.Count);
            foreach (var (field, n) in life.Today)
            {
                hasher.Write(field).Write(n[0]).Write(n[1]);
            }

            hasher.Write(life.Gliding.Count);
            foreach (var (field, value) in life.Gliding)
            {
                hasher.Write(field).Write(value);
            }

            hasher.Write(life.Successes.Count);
            foreach (var day in life.Successes)
            {
                hasher.Write(day.Count);
                foreach (var (field, n) in day)
                {
                    hasher.Write(field).Write(n);
                }
            }

            hasher.Write(life.Life.Count);
            foreach (var entry in life.Life)
            {
                hasher.Write(entry.Day).Write(string.Join(',', entry.Fields));
            }

            hasher.Write(string.Join(',', life.Callings));
            // A1651: names only once there are any - a world without names hashes as before.
            if (life.Names.Count > 0)
            {
                hasher.Write(life.Names.Count);
                foreach (var (field, name) in life.Names)
                {
                    hasher.Write(field).Write(name);
                }
            }

            // A2410: the mood samples - only once there are any, so worlds counted without them keep their hashes.
            if (life.Mood.Count > 0 || life.TodayMood[1] > 0)
            {
                hasher.Write("mood").Write(life.TodayMood[0]).Write(life.TodayMood[1]).Write(life.Mood.Count);
                foreach (var day in life.Mood)
                {
                    hasher.Write(day[0]).Write(day[1]);
                }
            }
        }
    }

    /// <summary>The counting for a save game.</summary>
    public IReadOnlyList<CountedLife> Capture() =>
        [.. _lives.Select(l => new CountedLife(
            l.Key,
            l.Value.Today.ToDictionary(t => t.Key, t => t.Value.ToArray(), StringComparer.Ordinal),
            new Dictionary<string, double>(l.Value.Gliding, StringComparer.Ordinal),
            [.. l.Value.Successes.Select(d => (IReadOnlyDictionary<string, int>)new Dictionary<string, int>(d, StringComparer.Ordinal))],
            [.. l.Value.Life],
            [.. l.Value.Callings],
            l.Value.Mood.Count > 0 || l.Value.TodayMood[1] > 0 ? [.. l.Value.Mood.Select(d => d.ToArray()), l.Value.TodayMood.ToArray()] : null,
            l.Value.Names.Count > 0 ? new Dictionary<string, string>(l.Value.Names, StringComparer.Ordinal) : null))];

    /// <summary>Restores the counting of a save game (absent = nothing counted yet).</summary>
    public void Restore(IReadOnlyList<CountedLife>? lives)
    {
        _lives.Clear();
        foreach (var saved in lives ?? [])
        {
            var life = new Counting();
            foreach (var (field, n) in saved.Today)
            {
                life.Today[field] = [n.ElementAtOrDefault(0), n.ElementAtOrDefault(1)];
            }

            foreach (var (field, value) in saved.Gliding)
            {
                life.Gliding[field] = value;
            }

            life.Successes.AddRange(saved.Successes.Select(d => new SortedDictionary<string, int>(d.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal), StringComparer.Ordinal)));
            life.Life.AddRange(saved.Life);
            life.Callings.AddRange(saved.Callings);
            foreach (var (field, name) in saved.Names ?? new Dictionary<string, string>())
            {
                life.Names[field] = name;
            }

            if (saved.Mood is { Count: > 0 } mood)
            {
                // The last entry is today's samples; the others are the closed days of the window.
                life.Mood.AddRange(mood.Take(mood.Count - 1).Select(d => new[] { d.ElementAtOrDefault(0), d.ElementAtOrDefault(1) }));
                life.TodayMood[0] = mood[^1].ElementAtOrDefault(0);
                life.TodayMood[1] = mood[^1].ElementAtOrDefault(1);
            }

            _lives[saved.Id] = life;
        }
    }

    private void Observe(WorldEvent e)
    {
        if (e.InhabitantId.Length == 0)
        {
            return;
        }

        if (e.Kind == InhabitantsSystem.ActionFinished && e.Action is { } action && _fieldOfAction.TryGetValue(action, out var field))
        {
            Count(e.InhabitantId, field, success: e.Outcome is { } outcome && !ActionOutcomes.WithoutEffect(outcome));
        }
        else if (e.Kind == InhabitantsSystem.Combined && e.Detail is { } rule && ProcessOfRule?.Invoke(rule) is { } process
            && _fieldOfProcess.TryGetValue(process, out var processField))
        {
            Count(e.InhabitantId, processField, success: true);
        }
    }

    private void Count(string inhabitantId, string field, bool success)
    {
        if (!_lives.TryGetValue(inhabitantId, out var life))
        {
            life = new Counting();
            _lives[inhabitantId] = life;
        }

        if (!life.Today.TryGetValue(field, out var n))
        {
            n = new int[2];
            life.Today[field] = n;
        }

        n[0]++;
        if (success)
        {
            n[1]++;
        }

        // A2410 (review #617): the threshold's mood as the mean while practising, not at the day's end (mostly asleep).
        if (_callingFields.Contains(field) && _career.Calling.Mood is { } mood && _inhabitants.TryGet(inhabitantId, out var who))
        {
            life.TodayMood[0] += who.Moods.GetValueOrDefault(mood);
            life.TodayMood[1] += 1;
        }
    }

    private void CloseDay(World world, string id, Counting life, long day)
    {
        // The gliding value: yesterday's share kept, today's tries added (every field, also everyday ones).
        foreach (var field in life.Gliding.Keys.Union(life.Today.Keys, StringComparer.Ordinal).ToList())
        {
            var tries = life.Today.TryGetValue(field, out var n) ? n[0] : 0;
            life.Gliding[field] = (life.Gliding.GetValueOrDefault(field) * (1 - _career.DecayPerDay)) + tries;
        }

        // The day's top fields that can become a calling: most tries first, then most successes, ties by id.
        var top = life.Today.Where(t => _callingFields.Contains(t.Key) && t.Value[0] > 0)
            .OrderByDescending(t => t.Value[0]).ThenByDescending(t => t.Value[1]).ThenBy(t => t.Key, StringComparer.Ordinal)
            .Take(_career.Top).Select(t => t.Key).ToList();
        var calling = _career.Calling;
        life.Successes.Add(new SortedDictionary<string, int>(life.Today.Where(t => t.Value[1] > 0).ToDictionary(t => t.Key, t => t.Value[1], StringComparer.Ordinal), StringComparer.Ordinal));
        while (life.Successes.Count > Math.Max(1, calling.WindowDays))
        {
            life.Successes.RemoveAt(0);
        }

        life.Today.Clear();
        if (life.TodayMood[1] > 0 || life.Mood.Count > 0)
        {
            life.Mood.Add([life.TodayMood[0], life.TodayMood[1]]);
            life.TodayMood[0] = 0;
            life.TodayMood[1] = 0;
            while (life.Mood.Count > Math.Max(1, calling.WindowDays))
            {
                life.Mood.RemoveAt(0);
            }
        }

        if (top.Count > 0)
        {
            life.Life.Add(new LifeDay(day, top));
            while (life.Life.Count > Math.Max(1, _career.LifeDaysMax))
            {
                life.Life.RemoveAt(0);
            }

            _inhabitants.Report(new WorldEvent(DayActivities, world.Tick, id, null, null) { Detail = string.Join(',', top) });
        }

        if (life.Callings.Count >= calling.MaxCallings || !_inhabitants.TryGet(id, out var inhabitant))
        {
            return;
        }

        // A calling: within the window, in the top on enough days, mostly first, with enough successes and the mood of the data.
        var window = life.Life.Where(d => d.Day > day - calling.WindowDays).ToList();
        foreach (var field in _callingFields.Order(StringComparer.Ordinal))
        {
            if (life.Callings.Contains(field))
            {
                continue;
            }

            var inTop = window.Count(d => d.Fields.Contains(field, StringComparer.Ordinal));
            var first = window.Count(d => d.Fields.Count > 0 && d.Fields[0] == field);
            var successes = life.Successes.Sum(d => d.GetValueOrDefault(field));
            var mood = calling.Mood is not null ? MoodOf(id) : 1.0;
            if (inTop >= calling.MinDaysInTop && first >= inTop * calling.MinShareFirst && successes >= calling.MinSuccesses && mood >= (calling.MoodAtLeast ?? 0))
            {
                life.Callings.Add(field);
                _inhabitants.Report(new WorldEvent(CallingFound, world.Tick, id, null, null) { Detail = field });
                if (life.Callings.Count >= calling.MaxCallings)
                {
                    return;
                }
            }
        }
    }

    private sealed class Counting
    {
        public SortedDictionary<string, int[]> Today { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, double> Gliding { get; } = new(StringComparer.Ordinal);

        public List<SortedDictionary<string, int>> Successes { get; } = [];

        public List<LifeDay> Life { get; } = [];

        public List<string> Callings { get; } = [];

        public SortedDictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

        public List<double[]> Mood { get; } = [];

        public double[] TodayMood { get; } = new double[2];
    }
}
