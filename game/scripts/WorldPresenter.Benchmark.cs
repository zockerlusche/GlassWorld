using GlassWorld.Presentation.World;
using GlassWorld.Simulation.View;
using GlassWorld.Simulation.Weather;
using Godot;

namespace GlassWorld.Game;

/// <summary>
/// A3134 (B6 R18, GWTL #52304): the FPS benchmark in the game scene. Drawn bystanders - the benchmark's crowd, no
/// inhabitants of the core - join the snapshot the island draws from, so they are built, moved, labelled and marked
/// through the same figure path as the inhabitants; and a pass's look (day phase, season, weather) can be held.
/// Only Main sets these, and only for <c>--benchmark</c> with <c>crowd.game_screen</c>; the game never does, and
/// nothing here writes into the core.
/// </summary>
public partial class WorldPresenter
{
    private (string Season, WeatherReading Weather, string? Epoch)? _heldLook;

    /// <summary>
    /// Benchmark only: figures that are only drawn, listed after the core's inhabitants (null in the game). The game
    /// screen's feed reads the same source, so list, card and question marks see them as well.
    /// </summary>
    public Func<IReadOnlyList<InhabitantSnapshot>>? Bystanders { get; set; }

    /// <summary>The core's snapshot with the bystanders after its inhabitants (the core's own without any).</summary>
    private WorldSnapshot DrawnSnapshot()
    {
        var snapshot = _host!.Snapshot();
        return Bystanders is { } more ? snapshot with { Inhabitants = [.. snapshot.Inhabitants, .. more()] } : snapshot;
    }

    /// <summary>Benchmark only: the id of the quality level the island renders with (null before it was read).</summary>
    public string? QualityLevel => _quality?.Level.Id;

    /// <summary>Benchmark only: whether a spot is dry ground of the island (inside the map, above the sea).</summary>
    public bool OnLand(double x, double z) =>
        Mode == WorldLookMode.Island && _host?.Map is { } map && x > 0 && z > 0
        && x < map.Map.WidthCells * _cellM && z < map.Map.DepthCells * _cellM && GroundHeight(x, z) > _seaLevelM;

    /// <summary>
    /// Benchmark only (A1559, review GW3 #52343): shows at least this share of the land as seen, as the island benchmark
    /// does, and returns the share the cover really shows (permille), or null without a cloud cover.
    /// </summary>
    public int? RevealShare(int permille)
    {
        if (_cover is null)
        {
            return null;
        }

        _cover.ShowShare(permille);
        return (int)(_cover.Map.SeenShare * 1000);
    }

    /// <summary>
    /// Benchmark only: shows a pass's look at once and keeps it - the day phase instead of the clock, the season, the
    /// weather and wind instead of the core's (the core world runs on unchanged). False on the placeholder world.
    /// </summary>
    public bool HoldLook(string phase, string season, string weather, int windPermille, string? epoch)
    {
        if (_daylight is not { } d || _nature is null || _rig is null)
        {
            return false;
        }

        var reading = new WeatherReading(weather, [weather], windPermille, 0, 0, 0, 0, 0, 0) { Wind = windPermille / 1000.0 };
        _heldLook = (season, reading, epoch ?? _epochSeen);
        (_seasonSeen, _weatherSeen, _epochSeen) = (season, reading, epoch ?? _epochSeen);
        _daylight = d with { Fixed = DaylightMix.Of(d.Data, phase) };
        var (x, z) = _rig.Model.Target;
        _nature.Show(season, weather, new Vector3((float)x, Math.Max(GroundHeight(x, z), (float)_seaLevelM), (float)z), _epochSeen);
        FollowTheClock();
        return true;
    }
}
