using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2816 PR3 (TH145, B2585, GWTL #51824): talking passes on the attitude towards the player - weighted by how much
/// the hearer trusts the teller, so doubt and mockery stay possible; a teller without an attitude of its own tells
/// nothing; no belief value of its own (B3057).
/// </summary>
public sealed class AttitudeRetellTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AHearerWhoTrustsTheTellerTakesOverPartOfItsAttitude()
    {
        var (host, teller, hearer) = World();
        var share = Content.Value.Conversation.VoiceMemory!.AttitudeShare!.Value;
        teller.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.9, 0.8));
        hearer.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.3, 0.2));
        hearer.Relationships.Set(teller.Id, new Relation(0.5, 1.0, 0.5));

        Talk(host, teller, hearer);
        var after = hearer.Relationships.Get(ConversationSystem.PlayerId, default);
        Assert.Equal(0.3 + (0.6 * share), after.Trust, 9);
        Assert.Equal(0.2 + (0.6 * share), after.Respect, 9);
        Assert.Equal(0.5, after.Affection, 9); // affection is its own
    }

    [Fact]
    public void AHearerWhoHardlyTrustsTheTellerHardlyChanges()
    {
        static double TrustAfter(double trustInTeller)
        {
            var (host, teller, hearer) = World();
            teller.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.9, 0.8));
            hearer.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.3, 0.2));
            hearer.Relationships.Set(teller.Id, new Relation(0.5, trustInTeller, 0.5));
            Talk(host, teller, hearer);
            return hearer.Relationships.Get(ConversationSystem.PlayerId, default).Trust;
        }

        var trusting = TrustAfter(1.0) - 0.3;
        var doubting = TrustAfter(0.1) - 0.3;
        Assert.True(doubting > 0 && doubting < trusting / 5, $"doubting {doubting:0.0000}, trusting {trusting:0.0000}");
        Assert.Equal(0.3, TrustAfter(0.0), 9); // no trust in the teller: nothing taken over
    }

    [Fact]
    public void ATellerWithoutAnAttitudeOfItsOwnPassesNothingOn()
    {
        var (host, teller, hearer) = World();
        hearer.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.3, 0.2));
        hearer.Relationships.Set(teller.Id, new Relation(0.5, 1.0, 0.5));
        Talk(host, teller, hearer);
        Assert.Equal(0.3, hearer.Relationships.Get(ConversationSystem.PlayerId, default).Trust, 9);
    }

    [Fact]
    public void OnlyTheDataRetellActionsPassItOn()
    {
        var (host, teller, hearer) = World();
        teller.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.9, 0.8));
        hearer.Relationships.Set(ConversationSystem.PlayerId, new Relation(0.5, 0.3, 0.2));
        hearer.Relationships.Set(teller.Id, new Relation(0.5, 1.0, 0.5));
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, teller.Id, "approach", hearer.Id));
        Assert.Equal(0.3, hearer.Relationships.Get(ConversationSystem.PlayerId, default).Trust, 9);
    }

    private static void Talk(SimulationHost host, Inhabitant from, Inhabitant to) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, from.Id, "talk_to", to.Id));

    private static (SimulationHost Host, Inhabitant Teller, Inhabitant Hearer) World()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 1, new MockDecisionPort(), "de");
        var all = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
        return (host, all[0], all[1]);
    }
}
