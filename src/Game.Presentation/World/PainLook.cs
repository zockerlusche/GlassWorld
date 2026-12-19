using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.World;

/// <summary>Stars circling one sore place of a figure.</summary>
/// <param name="Place">Body part.</param>
/// <param name="HeightM">Height above the feet for a figure of size 1, metres.</param>
/// <param name="Copies">How many stars (more for a stronger pain).</param>
public sealed record PainStars(string Place, double HeightM, int Copies);

/// <summary>What a figure shows of its pains now.</summary>
/// <param name="Stars">Stars per sore place (the strongest first, at most the data's number).</param>
/// <param name="Gesture">The gesture holding the strongest place that has one, or null.</param>
/// <param name="Limp">How much it limps while walking, 0 (not) to 1.</param>
public sealed record PainMarks(IReadOnlyList<PainStars> Stars, string? Gesture, double Limp)
{
    /// <summary>Nothing hurts (or nothing strong enough to show).</summary>
    public static PainMarks None { get; } = new([], null, 0);
}

/// <summary>
/// A3120 (TH171, TH141, B2501): how the pains of the snapshot show on a figure - comic and calm. Stars circle the place
/// that hurts, a short ouch bubble comes when a pain begins, a leg or foot makes it limp, a hand holds the head or belly.
/// Never blood. Which place shows what, and from which strength, is the data's (look/pain.json); the core only says where
/// and how strong. With reduce motion the stars stand still and the limp is off. Presentation only.
/// </summary>
public sealed class PainLook
{
    private readonly LookPain _data;
    private readonly Dictionary<string, PainPlaceLook> _places;

    /// <summary>Checks the data against the body parts and gestures; throws <see cref="InvalidDataException"/> when broken.</summary>
    /// <param name="data">look/pain.json.</param>
    /// <param name="bodyParts">Body part vocabulary ids.</param>
    /// <param name="gestures">Gesture ids of look/figures.json.</param>
    public PainLook(LookPain data, IReadOnlyCollection<string> bodyParts, IReadOnlyCollection<string> gestures)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        ArgumentNullException.ThrowIfNull(bodyParts);
        ArgumentNullException.ThrowIfNull(gestures);
        var problems = new List<string>();
        problems.AddRange(data.Places.GroupBy(p => p.Place, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"place '{g.Key}' twice"));
        problems.AddRange(data.Places.Where(p => !bodyParts.Contains(p.Place)).Select(p => $"place '{p.Place}' is no body part"));
        problems.AddRange(data.Places.Where(p => p.Gesture is { } g && !gestures.Contains(g)).Select(p => $"place '{p.Place}': unknown gesture '{p.Gesture}'"));
        problems.AddRange(bodyParts.Where(b => data.Places.All(p => p.Place != b)).Select(b => $"body part '{b}' has no place"));
        if (data.Stars.CopiesMin > data.Stars.CopiesMax)
        {
            problems.Add("stars: copies_min above copies_max");
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("look/pain.json: " + string.Join("; ", problems));
        }

        _places = data.Places.ToDictionary(p => p.Place, StringComparer.Ordinal);
    }

    /// <summary>The data.</summary>
    public LookPain Data => _data;

    /// <summary>What shows for these pains (from the snapshot).</summary>
    /// <param name="pains">The figure's pains, any order.</param>
    public PainMarks Marks(IReadOnlyList<FeltPain>? pains)
    {
        if (pains is not { Count: > 0 })
        {
            return PainMarks.None;
        }

        var known = pains.Where(p => _places.ContainsKey(p.Place)).OrderByDescending(p => p.Strength).ThenBy(p => p.Place, StringComparer.Ordinal).ToList();
        var stars = _data.Stars;
        var shown = known.Where(p => p.Strength >= stars.AtLeast).GroupBy(p => p.Place, StringComparer.Ordinal).Select(g => g.First()).Take(stars.MaxPlaces)
            .Select(p => new PainStars(p.Place, _places[p.Place].HeightM, Copies(stars, p.Strength))).ToList();
        var gesture = known.FirstOrDefault(p => p.Strength >= _data.Hold.AtLeast && _places[p.Place].Gesture is not null) is { } held ? _places[held.Place].Gesture : null;
        var limping = known.Where(p => _places[p.Place].Limp && p.Strength >= _data.Limp.AtLeast).Select(p => p.Strength).DefaultIfEmpty(0).Max();
        return new PainMarks(shown, gesture, Math.Clamp(limping, 0, 1));
    }

    /// <summary>How many stars a pain of this strength gets: from the fewest at the threshold to the most at full strength.</summary>
    public static int Copies(PainStarsLook stars, double strength)
    {
        ArgumentNullException.ThrowIfNull(stars);
        var share = stars.AtLeast >= 1 ? 1 : Math.Clamp((strength - stars.AtLeast) / (1 - stars.AtLeast), 0, 1);
        return stars.CopiesMin + (int)Math.Round((stars.CopiesMax - stars.CopiesMin) * share, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Where star <paramref name="index"/> of <paramref name="copies"/> is on its circle (x, z around the figure, metres for size
    /// 1) after <paramref name="seconds"/>; with reduce motion they stand still where they began.
    /// </summary>
    public static (double X, double Z) StarAt(PainStarsLook stars, int index, int copies, double seconds, bool reduceMotion)
    {
        ArgumentNullException.ThrowIfNull(stars);
        var turn = reduceMotion ? 0 : seconds / stars.PeriodS;
        var angle = 2 * Math.PI * (turn + ((double)index / Math.Max(1, copies)));
        return (stars.RadiusM * Math.Cos(angle), stars.RadiusM * Math.Sin(angle));
    }

    /// <summary>
    /// The limp while walking after <paramref name="seconds"/>: on each sore step the body sinks and leans to the sore side,
    /// growing with the limp (0..1); the other half of the step it walks straight. Nothing with reduce motion.
    /// </summary>
    public static (double DipM, double TiltDeg) LimpAt(PainLimpLook limp, double amount, double seconds, bool reduceMotion)
    {
        ArgumentNullException.ThrowIfNull(limp);
        if (reduceMotion || amount <= 0)
        {
            return (0, 0);
        }

        var sore = Math.Max(0, Math.Sin(2 * Math.PI * limp.StepHz * seconds));
        return (-limp.DipM * amount * sore, limp.TiltDeg * amount * sore);
    }

    /// <summary>A3123: whether a showing ouch hides an open question's mark above the same head (look/pain.json).</summary>
    public bool HidesQuestionMark => _data.Ouch.HidesQuestionMark;

    /// <summary>The ouch bubble's height above its start and its opacity, <paramref name="age"/> seconds after it began; null once it is over.</summary>
    public (double RiseM, double Alpha)? OuchAt(double age, bool reduceMotion)
    {
        var ouch = _data.Ouch;
        if (age < 0 || age >= ouch.Seconds)
        {
            return null;
        }

        var share = age / ouch.Seconds;
        var alpha = Math.Min(1, Math.Min(share / 0.15, (1 - share) / 0.3));
        return (reduceMotion ? 0 : ouch.RiseM * share, Math.Clamp(alpha, 0, 1));
    }

    /// <summary>Watches one figure's pains for the ouch bubble: true once when a pain begins or grows past the data's strength.</summary>
    public sealed class OuchWatch
    {
        private readonly PainLook _look;
        private readonly Dictionary<string, double> _last = new(StringComparer.Ordinal);
        private double _quietUntil = double.NegativeInfinity;

        /// <summary>Creates a watch for one figure.</summary>
        public OuchWatch(PainLook look) => _look = look ?? throw new ArgumentNullException(nameof(look));

        /// <summary>
        /// Reads the pains of a new snapshot; true when the bubble should begin now (a place newly at or above the threshold,
        /// outside the cooldown). The first reading only notes what already hurts (a loaded world does not say ouch).
        /// </summary>
        public bool Update(IReadOnlyList<FeltPain>? pains, double now, bool first = false)
        {
            var from = _look._data.Ouch.AtLeast;
            var began = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pain in pains ?? [])
            {
                seen.Add(pain.Place);
                var before = _last.GetValueOrDefault(pain.Place, 0);
                began |= pain.Strength >= from && before < from;
                _last[pain.Place] = pain.Strength;
            }

            foreach (var gone in _last.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _last.Remove(gone);
            }

            if (first || !began || now < _quietUntil)
            {
                return false;
            }

            _quietUntil = now + _look._data.Ouch.CooldownS;
            return true;
        }
    }
}
