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
/// <param name="KnowledgeLiving">A1391 PR5 (B9 R20): different things (type and property) some living one believes.</param>
/// <param name="KnowledgeLost">A1391 PR5: things only the ones who died that day believed - gone with them.</param>
/// <param name="KnowledgeFalse">A1391 PR5: heard beliefs the world's truth contradicts (passed on wrongly).</param>
/// <param name="KnowledgeDepth">A1391 PR5: the deepest generation depth of a belief of the living.</param>
public sealed record CensusDay(long Day, int Inhabitants, int WillToLiveMean, int WillToLiveLowest, int Knowledge, int Inventions, int KnowledgeLiving = 0, int KnowledgeLost = 0, int KnowledgeFalse = 0, int KnowledgeDepth = 0);

/// <summary>
/// A1343 8c (B6-11 R17, D957 section 8): the daily census for the statistics tab. At the end of each game day it counts
/// the world as it is then and keeps the last <c>days_kept</c> days (world/population.json). It is saved with the game.
/// Everything it holds was counted from state the world hash covered on that day (review GW1 #653: the kept days are history,
/// deterministic for a run, a replay and a load alike), so it stays out of the hash: adding it does not change any golden
/// hash, and a world that diverges shows that in its inhabitants first.
/// </summary>
public sealed class CensusSystem(InhabitantsSystem inhabitants, Func<int> inventions, long ticksPerDay, int daysKept, Func<string, string, bool>? truth = null) : IWorldSystem, IOptionalWorldState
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

        _days.Add(Count((world.Tick / ticksPerDay) - 1, inhabitants.All, inventions(), truth, LostToday));
        LostToday = 0;
        if (_days.Count > daysKept)
        {
            _days.RemoveRange(0, _days.Count - daysKept);
        }
    }

    /// <summary>One day's figures, counted from the inhabitants as they are.</summary>
    public static CensusDay Count(long day, IEnumerable<Inhabitant> all, int inventions, Func<string, string, bool>? truth = null, int lost = 0)
    {
        ArgumentNullException.ThrowIfNull(all);
        var living = all.ToList();
        var known = new HashSet<(string, string)>();
        var wrong = 0;
        var depth = 0;
        foreach (var inhabitant in living)
        {
            foreach (var (typeId, propertyId, belief) in inhabitant.Beliefs.All)
            {
                known.Add((typeId, propertyId));
                depth = Math.Max(depth, belief.Depth);

                // The world's truth is read here only for this figure of the run report - never back to an inhabitant or the
                // AI (B2585: the world knows the truth, an inhabitant only believes).
                if (truth is not null && belief.Source == Objects.KnowledgeSources.Heard && belief.Value != truth(typeId, propertyId))
                {
                    wrong++;
                }
            }
        }

        var will = living.Select(i => (int)Math.Round(Math.Clamp(i.WillToLive, 0, 1) * 1000, MidpointRounding.AwayFromZero)).ToList();
        return new CensusDay(
            day,
            living.Count,
            will.Count == 0 ? 0 : (int)Math.Round(will.Average(), MidpointRounding.AwayFromZero),
            will.Count == 0 ? 0 : will.Min(),
            living.Sum(i => i.Beliefs.Count),
            inventions,
            known.Count,
            lost,
            wrong,
            depth);
    }

    /// <inheritdoc/>
    public void WriteState(GlassWorld.Simulation.State.StateHasher hasher)
    {
        // Derived from hashed state (see the class); HasState is false, so the world never asks.
    }

    /// <summary>The days for the save game.</summary>
    public IReadOnlyList<CensusDay> Capture() => [.. _days];

    /// <summary>Takes the days of a save game back (null or empty = none yet) and what was lost since the last of them.</summary>
    public void Restore(IReadOnlyList<CensusDay>? days, int lostToday = 0)
    {
        _days.Clear();
        _days.AddRange((days ?? []).TakeLast(daysKept));
        LostToday = lostToday;
    }

    /// <summary>A1391 PR5 (B9 R20): things lost by deaths since the last census day (saved with the days).</summary>
    public int LostToday { get; private set; }

    /// <summary>A1391 PR5: what only the one who dies believes is gone with it (TH172: the last who knew takes it along).</summary>
    public void NoteDeparting(Inhabitant leaving)
    {
        ArgumentNullException.ThrowIfNull(leaving);
        foreach (var (typeId, propertyId, _) in leaving.Beliefs.All)
        {
            if (!inhabitants.All.Any(i => !ReferenceEquals(i, leaving) && i.Beliefs.TryGet(typeId, propertyId, out _)))
            {
                LostToday++;
            }
        }
    }
}
