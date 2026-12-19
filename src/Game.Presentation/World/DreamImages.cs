using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>A dream image on screen now.</summary>
/// <param name="Key">Stable key of the image (job and whether it is the symbol or the picture).</param>
/// <param name="JobId">The night job it belongs to.</param>
/// <param name="ObjectType">The object type the job is about: its shape shows for the symbol, and for a picture that cannot be read.</param>
/// <param name="ImageFile">File name of the picture the job made, or null for the symbol.</param>
/// <param name="X">Centre on screen, 0..1 from the left.</param>
/// <param name="Y">Centre on screen, 0..1 from the top.</param>
/// <param name="Alpha">Opacity now, 0..brightness.</param>
public sealed record DreamImage(string Key, string JobId, string? ObjectType, string? ImageFile, double X, double Y, double Alpha)
{
    /// <summary>A1618 (B2683): a learned fact shown as text instead of a picture; null for an image.</summary>
    public DreamFact? Learned { get; init; }

    /// <summary>A1716 (B2683, B2776): a dream shown as text; null otherwise.</summary>
    public DreamText? Dream { get; init; }
}

/// <summary>A dream of the night (A1716): the words the service let through for the scene, and their tone.</summary>
/// <param name="InhabitantId">Who dreamed it, or null.</param>
/// <param name="Text">The dream in the language it was dreamed in.</param>
/// <param name="Tone">Its tone.</param>
public sealed record DreamText(string? InhabitantId, string Text, string Tone);

/// <summary>What an inhabitant took from a night job (A1618): ids only, the game words it (a guess, the core checks it later).</summary>
/// <param name="InhabitantId">Who learned it, or null.</param>
/// <param name="Subject">Object type.</param>
/// <param name="Property">Property id.</param>
/// <param name="Value">Whether the subject has it.</param>
public sealed record DreamFact(string? InhabitantId, string Subject, string Property, bool Value);

/// <summary>
/// The dream images of the night scene (B2579, D637 R11/R13) without Godot. They come only from the service's
/// night list (<c>GET /night/items</c>): a job about an object type shows that type's shape as soon as it is
/// seen, a job that made a picture shows the picture once it is done - which is also the progress. What a kind
/// shows is data. Images appear one after the other, softly: at most <c>max_at_once</c>, at least
/// <c>min_gap_s</c> apart, each fading in, standing and fading out. Their places come from a hash of the job
/// (presentation only, never the core's random streams). An empty list shows nothing. A new service session
/// starts the list over. <see cref="Shown"/> is the record for the acceptance (every image belongs to a job).
/// </summary>
public sealed class DreamImages(NightDreams data)
{
    private readonly NightDreams _data = data ?? throw new ArgumentNullException(nameof(data));
    private readonly Queue<(string Key, string JobId, string? Type, string? File, DreamFact? Fact, DreamText? Dream)> _waiting = new();
    private readonly List<(string Key, string JobId, string? Type, string? File, DreamFact? Fact, DreamText? Dream, double X, double Y, double Age)> _active = [];
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly List<string> _shown = [];
    private string? _session;
    private double _sinceStart = double.PositiveInfinity;

    /// <summary>The number to ask the service with next (<c>since</c>).</summary>
    public long Since { get; private set; }

    /// <summary>
    /// The language the screen shows now (A1716, review GW2 #456): a dream written in another one stays out (the
    /// player switched since the night's jobs went out). Null = every dream shows.
    /// </summary>
    public Locale? Language { get; set; }

    /// <summary>Images waiting their turn.</summary>
    public int Waiting => _waiting.Count;

    /// <summary>A3109: what the last <see cref="Take"/> did with its page - taken, and why anything was not (for check runs).</summary>
    public string LastTake { get; private set; } = string.Empty;

    /// <summary>The job ids of every image shown so far this night, in order (acceptance A6).</summary>
    public IReadOnlyList<string> Shown => _shown;

    /// <summary>
    /// Takes a page of the night list. Returns true if the caller should ask again at once with
    /// <see cref="Since"/>: a full page came (more may wait), or the service session changed.
    /// </summary>
    public bool Take(NightItems items, int pageSize = 512)
    {
        ArgumentNullException.ThrowIfNull(items);
        var before = _waiting.Count;
        var otherLanguage = 0;
        if (_session is not null && _session != items.Session)
        {
            LastTake = $"session changed ({items.Items.Count} items dropped, asked again)";
            // The service started anew: its numbers begin again, and so does the list. This page was asked
            // for with the old number, so it may lack the new session's first items: drop it and ask again
            // from the start (review GW1 #213).
            Clear();
            _session = items.Session;
            return true;
        }

        _session = items.Session;
        if (items.Phase != NightItemsPhase.Night)
        {
            // The service has not switched to the night yet: what it lists is last night's (review GW1 #213).
            LastTake = $"phase {items.Phase}: {items.Items.Count} items not taken";
            return false;
        }

        foreach (var item in items.Items)
        {
            Since = Math.Max(Since, item.Seq);

            // A1618: what was learned, as short texts, whatever the job's own appearance.
            if (_data.ShowLearned == true && item.State == JobState.Done && item.Learned is { Count: > 0 } facts)
            {
                var n = 0;
                foreach (var fact in facts)
                {
                    var key = $"{item.JobId}|learned|{n++}";
                    if (_taken.Add(key))
                    {
                        _waiting.Enqueue((key, item.JobId, null, null, new DreamFact(item.Inhabitant, fact.Subject, fact.Property, fact.Value), null));
                    }
                }
            }

            // A1716: the dream of a done look back, as the service let it through (B2776).
            if (item.Dream is { Text.Length: > 0 } other && Language is not null && other.Locale is not null && other.Locale != Language)
            {
                otherLanguage++;
            }

            if (_data.ShowDreams == true && item.State == JobState.Done && item.Dream is { Text.Length: > 0 } dream
                && (Language is null || dream.Locale is null || dream.Locale == Language) && _taken.Add(item.JobId + "|dream"))
            {
                _waiting.Enqueue((item.JobId + "|dream", item.JobId, null, null, null, new DreamText(item.Inhabitant, dream.Text, dream.Tone)));
            }

            var show = _data.Appearances.FirstOrDefault(a => a.Kind == item.Kind)?.Show ?? NightAppearanceShow.None;
            if (show == NightAppearanceShow.None)
            {
                continue;
            }

            if (item.ObjectType is { } type && _taken.Add(item.JobId + "|symbol"))
            {
                _waiting.Enqueue((item.JobId + "|symbol", item.JobId, type, null, null, null));
            }

            if (show == NightAppearanceShow.Image && item.State == JobState.Done && item.Image is { } file && _taken.Add(item.JobId + "|image"))
            {
                _waiting.Enqueue((item.JobId + "|image", item.JobId, item.ObjectType, file, null, null));
            }
        }

        LastTake = $"phase night: {items.Items.Count} items, {_waiting.Count - before} taken"
            + (otherLanguage > 0 ? $", {otherLanguage} dreams in another language left out" : string.Empty);
        return items.Items.Count >= pageSize;
    }

    /// <summary>A dream text stands longer than an image (a sentence to read, A1716); everything else holds as before.</summary>
    private double HoldOf(DreamText? dream, double hold) => dream is null ? hold : _data.DreamHoldS ?? hold;

    /// <summary>The night is over (or no scene shows): nothing waits, nothing stands.</summary>
    public void Clear()
    {
        _waiting.Clear();
        _active.Clear();
        _taken.Clear();
        _shown.Clear();
        _session = null;
        Since = 0;
        _sinceStart = double.PositiveInfinity;
    }

    /// <summary>One frame: ages the images, lets the next one appear when there is room and the gap has passed.</summary>
    public IReadOnlyList<DreamImage> Update(double realSeconds, bool reduceMotion)
    {
        var dt = Math.Max(0, realSeconds);
        var slow = reduceMotion ? Math.Max(1, _data.ReduceMotionFactor) : 1;
        var (fadeIn, hold, fadeOut) = (_data.FadeInS * slow, _data.HoldS, _data.FadeOutS * slow);
        _sinceStart += dt;
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            var a = _active[i];
            a.Age += dt;
            if (a.Age >= fadeIn + HoldOf(a.Dream, hold) + fadeOut)
            {
                _active.RemoveAt(i);
            }
            else
            {
                _active[i] = a;
            }
        }

        if (_waiting.Count > 0 && _active.Count < _data.MaxAtOnce && _sinceStart >= _data.MinGapS)
        {
            var next = _waiting.Dequeue();
            var (x, y) = FreePlace(next.Key);
            _active.Add((next.Key, next.JobId, next.Type, next.File, next.Fact, next.Dream, x, y, 0));
            _shown.Add(next.JobId);
            _sinceStart = 0;
        }

        return [.. _active.Select(a => new DreamImage(a.Key, a.JobId, a.Type, a.File, a.X, a.Y, _data.Brightness * Level(a.Age, fadeIn, HoldOf(a.Dream, hold), fadeOut)) { Learned = a.Fact, Dream = a.Dream })];
    }

    /// <summary>Opacity share 0..1 of an image of the given age: a soft rise, a stand, a soft fall.</summary>
    public static double Level(double age, double fadeIn, double hold, double fadeOut)
    {
        static double Smooth(double t) => t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - (2 * t));
        return age < fadeIn ? Smooth(age / fadeIn)
            : age < fadeIn + hold ? 1
            : Smooth(1 - ((age - fadeIn - hold) / fadeOut));
    }

    /// <summary>
    /// A3115: where a new image stands - on one of the data's places that nothing on screen holds now, the one its key's
    /// hash points to first, else the next free one (two never stand on one place); without places, or with all of them
    /// held, spread by the hash alone (<see cref="Place"/>).
    /// </summary>
    public (double X, double Y) FreePlace(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_data.Places is not { Count: > 0 } held)
        {
            return Place(key);
        }

        var places = held.ToList();
        var start = (int)(Hash(key) % (ulong)places.Count);
        for (var i = 0; i < places.Count; i++)
        {
            var place = places[(start + i) % places.Count];
            if (!_active.Exists(a => a.X == place.X && a.Y == place.Y))
            {
                return (place.X, place.Y);
            }
        }

        return Place(key);
    }

    /// <summary>A3115: what an image of this key shows - dream, learned, image (a made picture) or symbol (a shape).</summary>
    public static string KindOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.EndsWith("|dream", StringComparison.Ordinal) ? "dream"
            : key.Contains("|learned|", StringComparison.Ordinal) ? "learned"
            : key.EndsWith("|image", StringComparison.Ordinal) ? "picture"
            : "symbol";
    }

    private static ulong Hash(string key)
    {
        ulong h = 14695981039346656037UL;
        foreach (var c in key)
        {
            h = (h ^ c) * 1099511628211UL;
        }

        return h;
    }

    /// <summary>Where an image stands: spread over the screen by a hash of its key, clear of the edges and of the words in the middle.</summary>
    public static (double X, double Y) Place(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var h = Hash(key);

        var x = 0.12 + (0.76 * ((h & 0xFFFF) / 65535.0));
        var y = 0.18 + (0.62 * (((h >> 16) & 0xFFFF) / 65535.0));

        // The middle band carries "Die Welt träumt …": images keep above or below it.
        if (y is > 0.42 and < 0.58 && x is > 0.3 and < 0.7)
        {
            y = y < 0.5 ? 0.32 : 0.68;
        }

        return (x, y);
    }
}
