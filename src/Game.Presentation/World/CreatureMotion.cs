using GlassWorld.Contracts;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>One animal to draw this frame.</summary>
/// <param name="Id">Core id.</param>
/// <param name="Species">Species.</param>
/// <param name="X">East, metres.</param>
/// <param name="Z">South, metres.</param>
/// <param name="Yaw">Facing around the vertical (radians, 0 = towards +Z), the way it last moved.</param>
/// <param name="Scale">Size factor: young or grown, times the fade (0..1).</param>
/// <param name="Kept">A2806 PR4: whether an inhabitant keeps it (it wears its band).</param>
public readonly record struct CreatureShown(string Id, string Species, double X, double Z, double Yaw, double Scale, bool Kept = false);

/// <summary>
/// A2805 PR4: how the single animals move on the screen between the core's steps. The core places an animal in a cell and
/// lets it step cell by cell; here it glides to its new place (move_s, flee_move_s when it moved away from someone),
/// fades in where it appears and fades out where it goes - never a sudden pop and never a visible death (B2536). Real
/// seconds: a paused world (no new seconds) holds everything. Presentation only, nothing goes back to the core.
/// </summary>
public sealed class CreatureMotion(LookCreatures look)
{
    private sealed class Tracked
    {
        public required string Species { get; init; }

        public double FromX { get; set; }

        public double FromZ { get; set; }

        public double ToX { get; set; }

        public double ToZ { get; set; }

        public double MovedAt { get; set; }

        public double MoveS { get; set; }

        public double Yaw { get; set; }

        public double AppearedAt { get; init; }

        public double? LeftAt { get; set; }

        public bool Young { get; set; }

        public bool Kept { get; set; }
    }

    private readonly LookCreatures _look = look ?? throw new ArgumentNullException(nameof(look));
    private readonly Dictionary<string, Tracked> _tracked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CreatureLook> _species = (look?.Species ?? []).ToDictionary(s => s.Id, StringComparer.Ordinal);

    /// <summary>The core's animals now (after a tick), at the presentation's clock in seconds.</summary>
    public void Update(IReadOnlyList<CreatureSnapshot> now, double seconds)
    {
        ArgumentNullException.ThrowIfNull(now);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in now)
        {
            present.Add(c.Id);
            var young = _species.TryGetValue(c.Species, out var kind) && c.AgeDays < kind.YoungDays;
            if (!_tracked.TryGetValue(c.Id, out var t) || t.LeftAt is not null)
            {
                _tracked[c.Id] = new Tracked
                {
                    Species = c.Species,
                    FromX = c.Position.X,
                    FromZ = c.Position.Z,
                    ToX = c.Position.X,
                    ToZ = c.Position.Z,
                    MovedAt = seconds,
                    MoveS = _look.MoveS,
                    AppearedAt = seconds,
                    Young = young,
                    Kept = c.KeptBy is not null,
                    Yaw = StartYaw(c.Id),
                };
                continue;
            }

            t.Young = young;
            t.Kept = c.KeptBy is not null;
            if (t.ToX == c.Position.X && t.ToZ == c.Position.Z)
            {
                continue;
            }

            var (x, z) = Where(t, seconds);
            (t.FromX, t.FromZ, t.ToX, t.ToZ) = (x, z, c.Position.X, c.Position.Z);
            t.MovedAt = seconds;
            t.MoveS = c.Fleeing ? _look.FleeMoveS : _look.MoveS;
            t.Yaw = Math.Atan2(c.Position.X - x, c.Position.Z - z);
        }

        foreach (var (id, t) in _tracked)
        {
            if (!present.Contains(id) && t.LeftAt is null)
            {
                t.LeftAt = seconds;
            }
        }
    }

    /// <summary>The animals to draw at a moment, in id order; those faded out are forgotten.</summary>
    public IReadOnlyList<CreatureShown> Frame(double seconds)
    {
        foreach (var gone in _tracked.Where(p => p.Value.LeftAt is { } left && seconds - left >= _look.FadeS).Select(p => p.Key).ToList())
        {
            _tracked.Remove(gone);
        }

        var shown = new List<CreatureShown>(_tracked.Count);
        foreach (var (id, t) in _tracked.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var fadeIn = Math.Clamp((seconds - t.AppearedAt) / _look.FadeS, 0, 1);
            var fadeOut = t.LeftAt is { } left ? Math.Clamp(1 - ((seconds - left) / _look.FadeS), 0, 1) : 1;
            var size = t.Young && _species.TryGetValue(t.Species, out var kind) ? kind.YoungScale : 1;
            var (x, z) = Where(t, seconds);
            shown.Add(new CreatureShown(id, t.Species, x, z, t.Yaw, size * Math.Min(fadeIn, fadeOut), t.Kept));
        }

        return shown;
    }

    /// <summary>A fixed facing for a new animal from its id (review GW1 #51141: not all looking the same way), FNV-1a.</summary>
    private static double StartYaw(string id)
    {
        var hash = 2166136261u;
        foreach (var ch in id)
        {
            hash = unchecked((hash ^ ch) * 16777619u);
        }

        return hash % 360 * Math.PI / 180;
    }

    private static (double X, double Z) Where(Tracked t, double seconds)
    {
        var p = t.MoveS <= 0 ? 1 : Math.Clamp((seconds - t.MovedAt) / t.MoveS, 0, 1);
        var eased = p * p * (3 - (2 * p));
        return (t.FromX + ((t.ToX - t.FromX) * eased), t.FromZ + ((t.ToZ - t.FromZ) * eased));
    }
}
