using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Family;

/// <summary>A1390 PR2: an open proposal - who asked whom, when, and when the one asked was last asked.</summary>
public sealed record SavedProposal(string From, string To, long Tick, long? AskedTick);

/// <summary>A1390 PR2: two who are not offered a proposal again before a tick (ordered pair a &lt; b).</summary>
public sealed record SavedCooldown(string A, string B, long Until);

/// <summary>A1390 PR2: the family system's saved state.</summary>
public sealed record FamilyState(IReadOnlyList<SavedProposal> Proposals, IReadOnlyList<SavedCooldown> Cooldowns);

/// <summary>
/// A1390 PR2 (B9-4 R7): consent to a partnership. Proposing is the first consent - when the proposing has been carried out,
/// the core asks the other one in its own question (occasion partnership_proposed, accept or decline towards the one who
/// asked). Both consents within the data's window and the rules still met: both are partners (event partnered). A declined
/// or lapsed proposal, or a parting (end_partnership, event partnership_ended), rests the pair for the data's hours.
/// Frame, not outcome: who proposes and who says yes is the decider's choice; the core only keeps the rules and the time.
/// </summary>
public sealed class FamilySystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>The action that proposes (the first consent).</summary>
    public const string Propose = "propose_partnership";

    /// <summary>The action that parts.</summary>
    public const string End = "end_partnership";

    /// <summary>The answer that says yes.</summary>
    public const string Accept = "accept_partnership";

    /// <summary>The answer that says no.</summary>
    public const string Decline = "decline_partnership";

    /// <summary>Event: two became partners (target = the other).</summary>
    public const string Partnered = "partnered";

    /// <summary>Event: two partners parted (target = the other).</summary>
    public const string PartnershipEnded = "partnership_ended";

    private readonly FamilyRules _rules;
    private readonly InhabitantsSystem _inhabitants;
    private readonly DecisionsSystem _decisions;
    private readonly long _ticksPerHour;
    private readonly List<SavedProposal> _proposals = [];
    private readonly SortedDictionary<(string, string), long> _cooldowns = [];

    // The tick of the last step (offers between steps are asked in it).
    private long _now;

    /// <summary>Creates the system; it listens to finished actions (proposing, parting) and answers the decisions' question.</summary>
    public FamilySystem(FamilyRules rules, InhabitantsSystem inhabitants, DecisionsSystem decisions, long ticksPerHour)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _ticksPerHour = Math.Max(1, ticksPerHour);
        _inhabitants.Reported += OnReported;
        _decisions.ProposalOptions = (_, proposer) => [(Accept, proposer), (Decline, proposer)];
        _decisions.ProposalAnswered = Answered;
        _decisions.FamilyOffers = Offers;
        _decisions.IsFamilyAction = action => action is Propose or End;
    }

    /// <inheritdoc/>
    public string Name => "family";

    /// <inheritdoc/>
    public bool HasState => _proposals.Count > 0 || _cooldowns.Count > 0;

    /// <summary>The open proposals, oldest first.</summary>
    public IReadOnlyList<SavedProposal> Proposals => _proposals;

    /// <summary>
    /// Whether the decider may be offered a family action towards another: proposing when the two may become partners,
    /// neither has asked the other yet and the pair does not rest; parting only from one's partner.
    /// </summary>
    public bool Offers(Inhabitant asker, string action, Inhabitant other) => action switch
    {
        Propose => _rules.MayPartner(asker, other) && !Pending(asker.Id, other.Id) && !Rests(asker.Id, other.Id, _now),
        End => asker.Partners.Contains(other.Id),
        _ => false,
    };

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _now = world.Tick;
        foreach (var key in _cooldowns.Where(c => c.Value <= world.Tick).Select(c => c.Key).ToList())
        {
            _cooldowns.Remove(key);
        }

        var window = (_rules.Partnership?.WindowHours ?? 0) * _ticksPerHour;
        var again = (_rules.Partnership?.AskAgainHours ?? 2) * _ticksPerHour;
        for (var i = 0; i < _proposals.Count; i++)
        {
            var proposal = _proposals[i];
            if (world.Tick - proposal.Tick > window)
            {
                // Not answered within the window: the proposal lapses - never a silent yes.
                _proposals.RemoveAt(i--);
                Rest(proposal.From, proposal.To, world.Tick);
                continue;
            }

            if (_decisions.IsAskingPartnership(proposal.To, proposal.From)
                || (proposal.AskedTick is { } asked && world.Tick - asked < again)
                || !_inhabitants.TryGet(proposal.To, out var askedOne) || _inhabitants.IsAsleep(askedOne))
            {
                continue;
            }

            if (_decisions.AskPartnership(world, proposal.To, proposal.From))
            {
                _proposals[i] = proposal with { AskedTick = world.Tick };
            }
        }
    }

    /// <summary>The decider answered the question of a proposal: yes and the rules still met - partners; otherwise the pair rests.</summary>
    public void Answered(string askedId, string proposerId, string action, long tick)
    {
        var at = _proposals.FindIndex(p => p.From == proposerId && p.To == askedId);
        if (at < 0)
        {
            return;
        }

        _proposals.RemoveAt(at);
        if (action == Accept && _inhabitants.TryGet(proposerId, out var proposer) && _inhabitants.TryGet(askedId, out var asked)
            && _rules.MayPartner(proposer, asked))
        {
            proposer.Partners.Add(asked.Id);
            asked.Partners.Add(proposer.Id);
            _inhabitants.Report(new WorldEvent(Partnered, tick, proposer.Id, null, asked.Id));
            return;
        }

        Rest(proposerId, askedId, tick);
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        if (!HasState)
        {
            return;
        }

        hasher.Write("family").Write(_proposals.Count);
        foreach (var p in _proposals)
        {
            hasher.Write(p.From).Write(p.To).Write(p.Tick).Write(p.AskedTick ?? -1);
        }

        hasher.Write(_cooldowns.Count);
        foreach (var ((a, b), until) in _cooldowns)
        {
            hasher.Write(a).Write(b).Write(until);
        }
    }

    /// <summary>The state to save.</summary>
    public FamilyState Capture() => new([.. _proposals], [.. _cooldowns.Select(c => new SavedCooldown(c.Key.Item1, c.Key.Item2, c.Value))]);

    /// <summary>Restores a saved state (null: none).</summary>
    public void Restore(FamilyState? state)
    {
        _proposals.Clear();
        _cooldowns.Clear();
        foreach (var p in state?.Proposals ?? [])
        {
            _proposals.Add(p);
        }

        foreach (var c in state?.Cooldowns ?? [])
        {
            _cooldowns[(c.A, c.B)] = c.Until;
        }
    }

    private void OnReported(WorldEvent worldEvent)
    {
        if (worldEvent.Kind != InhabitantsSystem.ActionFinished || worldEvent.TargetId is not { } targetId
            || !_inhabitants.TryGet(worldEvent.InhabitantId, out var actor) || !_inhabitants.TryGet(targetId, out var other))
        {
            return;
        }

        if (worldEvent.Action == Propose && _rules.MayPartner(actor, other) && !Pending(actor.Id, other.Id) && !Rests(actor.Id, other.Id, worldEvent.Tick))
        {
            // The first consent: carried out, the other one is asked (Advance).
            _proposals.Add(new SavedProposal(actor.Id, other.Id, worldEvent.Tick, null));
        }
        else if (worldEvent.Action == End && actor.Partners.Remove(other.Id))
        {
            other.Partners.Remove(actor.Id);
            _inhabitants.Report(new WorldEvent(PartnershipEnded, worldEvent.Tick, actor.Id, null, other.Id));
            Rest(actor.Id, other.Id, worldEvent.Tick);
        }
    }

    private bool Pending(string a, string b) => _proposals.Exists(p => (p.From == a && p.To == b) || (p.From == b && p.To == a));

    private bool Rests(string a, string b, long tick) => _cooldowns.TryGetValue(Pair(a, b), out var until) && tick < until;

    private void Rest(string a, string b, long tick)
    {
        var hours = _rules.Partnership?.CooldownHours ?? 0;
        if (hours > 0)
        {
            _cooldowns[Pair(a, b)] = tick + (hours * _ticksPerHour);
        }
    }

    private static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
}
