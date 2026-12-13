namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// One game day of the census (A1343 8c): how many lived, their will to live (mean and lowest, thousandths), how much they
/// knew together (beliefs) and how many inventions the world had, at the end of that day.
/// </summary>
/// <param name="Day">The game day (0 = the first).</param>
/// <param name="Inhabitants">Inhabitants living at the end of the day.</param>
/// <param name="WillToLiveMean">Mean will to live, thousandths (0 without inhabitants).</param>
/// <param name="WillToLiveLowest">Lowest will to live, thousandths (0 without inhabitants).</param>
/// <param name="Knowledge">Beliefs of all inhabitants together.</param>
/// <param name="Inventions">Inventions of the world.</param>
public sealed record CensusDay(long Day, int Inhabitants, int WillToLiveMean, int WillToLiveLowest, int Knowledge, int Inventions);

/// <summary>
/// A1343 8c (B6-11 R17, D957 section 8): the daily census for the statistics tab. At the end of each game day it counts
/// the world as it is then and keeps the last <c>days_kept</c> days (world/population.json). It is saved with the game.
/// Everything it holds was counted from state the world hash covered on that day (review GW1 #653: the kept days are history,
/// deterministic for a run, a replay and a load alike), so it stays out of the hash: adding it does not change any golden
/// hash, and a world that diverges shows that in its inhabitants first.
/// </summary>
public sealed class CensusSystem(InhabitantsSystem inhabitants, Func<int> inventions, long ticksPerDay, int daysKept) : IWorldSystem, IOptionalWorldState
{
    private readonly List<CensusDay> _days = [];

    /// <inheritdoc/>
    public string Name => "census";

    /// <summary>Derived from hashed state (see the class): never part of the hash.</summary>
    public bool HasState => false;

    /// <summary>The kept days, oldest first.</summary>
    public IReadOnlyList<CensusDay> Days => _days;

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (world.Tick == 0 || world.Tick % ticksPerDay != 0)
        {
            return;
        }

        _days.Add(Count((world.Tick / ticksPerDay) - 1, inhabitants.All, inventions()));
        if (_days.Count > daysKept)
        {
            _days.RemoveRange(0, _days.Count - daysKept);
        }
    }

    /// <summary>One day's figures, counted from the inhabitants as they are.</summary>
    public static CensusDay Count(long day, IEnumerable<Inhabitant> all, int inventions)
    {
        ArgumentNullException.ThrowIfNull(all);
        var living = all.ToList();
        var will = living.Select(i => (int)Math.Round(Math.Clamp(i.WillToLive, 0, 1) * 1000, MidpointRounding.AwayFromZero)).ToList();
        return new CensusDay(
            day,
            living.Count,
            will.Count == 0 ? 0 : (int)Math.Round(will.Average(), MidpointRounding.AwayFromZero),
            will.Count == 0 ? 0 : will.Min(),
            living.Sum(i => i.Beliefs.Count),
            inventions);
    }

    /// <inheritdoc/>
    public void WriteState(GlassWorld.Simulation.State.StateHasher hasher)
    {
        // Derived from hashed state (see the class); HasState is false, so the world never asks.
    }

    /// <summary>The days for the save game.</summary>
    public IReadOnlyList<CensusDay> Capture() => [.. _days];

    /// <summary>Takes the days of a save game back (null or empty = none yet).</summary>
    public void Restore(IReadOnlyList<CensusDay>? days)
    {
        _days.Clear();
        _days.AddRange((days ?? []).TakeLast(daysKept));
    }
}
