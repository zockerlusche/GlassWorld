using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Map;

/// <summary>A route in world positions (metres): cell centres, the last one the exact destination.</summary>
/// <param name="Status">Whether a route was found.</param>
/// <param name="Waypoints">Positions to walk to in order (empty unless found).</param>
public sealed record Route(PathStatus Status, IReadOnlyList<Position> Waypoints);

/// <summary>
/// Walking on a map for the inhabitants (B2 R10): routes around obstacles and deep water, and how fast
/// one walks at a place (shallow water and slopes are slower). Worlds without a map walk straight.
/// </summary>
public interface IRouteFinder
{
    /// <summary>Finds a route from <paramref name="start"/> to <paramref name="destination"/>.</summary>
    Route Find(Position start, Position destination);

    /// <summary>Speed factor at a position (1 = flat meadow).</summary>
    double SpeedFactor(Position at);

    /// <summary>
    /// Whether two positions lie in the same walkable area (cheap, no search): what lies beyond deep water
    /// or cliffs is not a goal for walking.
    /// </summary>
    bool Connected(Position a, Position b);

    /// <summary>
    /// A1502 (B2611): whether a short step (giving way, keeping apart, stepping back) from <paramref name="origin"/> to
    /// <paramref name="target"/> keeps out of the things nobody walks through - it does not end within a trunk's or a
    /// rock's clearance, unless it starts there and comes no closer to it. Without such things always true.
    /// </summary>
    bool KeepsOut(Position origin, Position target) => true;

    /// <summary>
    /// A3148: whether one can stand at <paramref name="at"/> - a cell of a walkable area, not a blocked one (a rock, the covered cells
    /// of a niche). Without a map always true.
    /// </summary>
    bool Standable(Position at) => true;

    /// <summary>
    /// A3185: whether <paramref name="at"/> lies out of every clearance of the things nobody walks through - strictly, without
    /// the leave to step out that one already within has (a thing laid down there lies beside the rock, not in it). Without such
    /// things always true.
    /// </summary>
    bool Clear(Position at) => true;
}
