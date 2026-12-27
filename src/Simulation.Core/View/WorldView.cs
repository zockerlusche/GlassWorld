using System.Collections.Frozen;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Time;

namespace GlassWorld.Simulation.View;

/// <summary>Read-only picture of one inhabitant for the UI (no Godot types, ids only, texts via keys).</summary>
/// <param name="Id">Inhabitant id.</param>
/// <param name="Sex">female or male.</param>
/// <param name="Position">Position in metres.</param>
/// <param name="Needs">Needs 0..1 by id.</param>
/// <param name="Moods">Feelings 0..1 by id.</param>
/// <param name="Traits">Character traits 0..1 by id.</param>
/// <param name="WillToLive">Will to live 0..1.</param>
/// <param name="Fading">True below the fading threshold.</param>
/// <param name="Action">Current action id or null.</param>
/// <param name="TargetId">Current target object id or null.</param>
/// <param name="OpenQuestionIds">Open questions (ids only: the question window shows that, not what, B2487).</param>
public sealed record InhabitantSnapshot(
    string Id,
    string Sex,
    Position Position,
    FrozenDictionary<string, double> Needs,
    FrozenDictionary<string, double> Moods,
    FrozenDictionary<string, double> Traits,
    double WillToLive,
    bool Fading,
    string? Action,
    string? TargetId,
    IReadOnlyList<string> OpenQuestionIds)
{
    /// <summary>How the inhabitant looks (B2 R27): the game draws the figure from it, B8 voices read the body values.</summary>
    public Appearance? Appearance { get; init; }

    /// <summary>
    /// Gait id while the inhabitant walks (content/behaviour/gaits.json: stroll, walk, hurry, run …), null while
    /// it stands or performs its action; the presentation plays the animation gait of the same id (F5264).
    /// </summary>
    public string? Gait { get; init; }

    /// <summary>
    /// A1795: the inhabitant stepped back this tick to give way on a narrow path (W1726); its figure keeps facing the
    /// way it goes. Any other step backwards turns the figure round. Read-only view, not part of the state hash.
    /// </summary>
    public bool GivingWay { get; init; }

    /// <summary>
    /// What an action aimed at another inhabitant is about (object type id of the belief it would pass on),
    /// null otherwise; the inhabitant list says "shows Toma the spring water" with it (W1687).
    /// </summary>
    public string? Topic { get; init; }

    /// <summary>Id of the inhabitant this one turns its whole body to (B2528, W1691), or null; see InhabitantsSystem.FacingOf.</summary>
    public string? Facing { get; init; }

    /// <summary>
    /// The open questions that still puzzle the inhabitant (TL #19921): after it has looked at a thing, a
    /// question about it leaves only the effect open and no longer counts for the question mark.
    /// </summary>
    public IReadOnlyList<string> PuzzlingQuestionIds { get; init; } = [];

    /// <summary>
    /// The inhabitant's own name (content/inhabitants/names.json, PR #171), shown by the list, card and logs
    /// (W1698); null only if it has none. Read-only copy for the presentation, not part of the state hash.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// A3239 (GWTL #55085 b): whether the inhabitant sleeps now (the core's sleep, InhabitantsSystem.IsAsleep) - the figure's eyes
    /// follow it, not the clip it lies in. Read-only view, not part of the state hash.
    /// </summary>
    public bool Asleep { get; init; }

    /// <summary>The thing it holds in its hand (AK1a), or null - for the look (hand point, carrying while walking).</summary>
    public string? Held { get; init; }

    /// <summary>A3352: the things in the container it holds (the core keeps them where it stands); empty without - they are not drawn beside it.</summary>
    public IReadOnlyList<string> Carried { get; init; } = [];

    /// <summary>
    /// A3157 (B9 R28, GWTL #52962): the cradle a small child lies in (family data cradle_stages, cradle_reach_m), or null. With
    /// neither this nor <see cref="CarriedBy"/> - its cradle gone, or it lies elsewhere - the child lies where it is (its position).
    /// </summary>
    public string? Cradle { get; init; }

    /// <summary>A3157: who carries the small child now (aboard a craft: a parent with it, else another aboard), or null.</summary>
    public string? CarriedBy { get; init; }

    /// <summary>Its life phase (B9 R1, vocabulary life_stage), or null.</summary>
    public string? LifeStage { get; init; }

    /// <summary>Its age in life years (B9 R1), or null.</summary>
    public int? AgeYears { get; init; }

    /// <summary>The thing it wears on its body (K4), or null - for the look.</summary>
    public string? Worn { get; init; }

    /// <summary>A1392 PR4 (R14): where it hurts and how much, for the look (stars, an ouch bubble, limping - never blood); empty without.</summary>
    public IReadOnlyList<Inhabitants.FeltPain> Pains { get; init; } = [];

    /// <summary>How warm it feels now (A1730, vocabulary comfort_level: cold .. hot), or null without comfort data - for the look (A1729).</summary>
    public string? ComfortLevel { get; init; }

    /// <summary>How wet it is (B5-11, 0..1000), or null without a body system (no weather or map) - for the look (A1385).</summary>
    public int? WetPermille { get; init; }

    /// <summary>How high it is up in what it climbed (D1105 H3b, centimetres; 0 = on the ground), or null without a body system - for the look (A1385).</summary>
    public int? ClimbedCm { get; init; }

    /// <summary>
    /// How long a need of it has been below its neglect line, in game hours (Inhabitant.NeglectTicks; A1752, GW1 #27065):
    /// the portrait's worry mark reads it against its own threshold. A read-only copy for the presentation, not part of
    /// the state hash.
    /// </summary>
    public double NeglectHours { get; init; }
}

/// <summary>A2805 PR4: one single animal as the presentation sees it (a copy, R15a).</summary>
/// <param name="Id">Core id (cre-...).</param>
/// <param name="Species">Species.</param>
/// <param name="Position">Where it is, in metres.</param>
/// <param name="Fleeing">Whether it moved away from an inhabitant on its last step.</param>
/// <param name="AgeDays">How old it is, in whole game days.</param>
/// <param name="KeptBy">A2806 PR4: the inhabitant who keeps it (a tame farm animal), or null - the presentation draws its band.</param>
public sealed record CreatureSnapshot(string Id, string Species, Position Position, bool Fleeing, long AgeDays, string? KeptBy = null);

/// <summary>
/// A3160 (B9 R28): a body or a grave as the presentation reads it - a copy of the core's remains (no new world state).
/// </summary>
/// <param name="Thing">The id of the body or grave thing (in <see cref="WorldSnapshot.Objects"/>).</param>
/// <param name="Who">The inhabitant who died.</param>
/// <param name="Name">Its name, or null if it had none.</param>
/// <param name="Covered">Whether the body is covered.</param>
/// <param name="Stones">How many stones mark it (set_stone) - the presentation draws them at the grave.</param>
public sealed record RemainsSnapshot(string Thing, string Who, string? Name, bool Covered, int Stones);

/// <summary>A3161 (B9 R28): a mark on a thing as the presentation reads it - a copy of the core's marks.</summary>
/// <param name="Thing">The id of the marked thing (in <see cref="WorldSnapshot.Objects"/>).</param>
/// <param name="Mark">The mark (mark vocabulary, e.g. carved, painted).</param>
/// <param name="By">The inhabitant who made it.</param>
public sealed record MarkSnapshot(string Thing, string Mark, string By);

/// <summary>Read-only picture of the world at one tick.</summary>
/// <param name="Time">World time.</param>
/// <param name="Inhabitants">Inhabitants in id order.</param>
/// <param name="Objects">Objects in id order.</param>
/// <param name="Events">Events of the most recent tick with events.</param>
public sealed record WorldSnapshot(WorldTime Time, IReadOnlyList<InhabitantSnapshot> Inhabitants, IReadOnlyList<WorldObject> Objects, IReadOnlyList<WorldEvent> Events)
{
    /// <summary>A2805 PR4: the single animals near the inhabitants (empty without any), for the presentation to draw.</summary>
    public IReadOnlyList<CreatureSnapshot> Creatures { get; init; } = [];

    /// <summary>A3160 (B9 R28): the bodies and graves with their stones (empty without any), for the presentation to draw.</summary>
    public IReadOnlyList<RemainsSnapshot> Remains { get; init; } = [];

    /// <summary>A3161 (B9 R28): the marks on things (carved, painted ...; empty without any), for the presentation to draw.</summary>
    public IReadOnlyList<MarkSnapshot> Marks { get; init; } = [];

    /// <summary>The weather now (B2 R13), or null without a weather system.</summary>
    public Weather.WeatherReading? Weather { get; init; }

    /// <summary>
    /// The tide now (B2-5 R15): water level against the mean sea level, for the water of the presentation;
    /// null on worlds without an island. With amplitude 0 the level is always 0.
    /// </summary>
    public Map.TideReading? Tide { get; init; }

    /// <summary>
    /// The look epoch of the world (id of content/look/epochs.json, B2-5 R16); the presentation blends palette
    /// and details to it. Null only in snapshots taken without a host.
    /// </summary>
    public string? LookEpoch { get; init; }

    /// <summary>
    /// The compute night of the AI service runs (B7, content/jobs/phases.json night phases): the screen may
    /// dim and show the night scene. A signal only, not in the state hash; world time keeps running. Null
    /// until the first tick of a new or loaded world has decided it (a start at night is no fresh night).
    /// </summary>
    public bool? ComputeNight { get; init; }

    /// <summary>
    /// Version of the player's view (B2-6 R14): the number of cells any inhabitant has seen so far. It only
    /// grows; the presentation compares it with the version it has drawn and reads the cells that came
    /// after from <see cref="Exploration.ExplorationSystem.RevealedSince"/>. Null on worlds without an island.
    /// </summary>
    public int? ExploredVersion { get; init; }

    /// <summary>
    /// A1393 PR2a2 (GW3 #52278): the version of the player's view of each reached region, by region index in ascending order (the
    /// order of <see cref="Map.WorldMapSystem.RegionViews"/>); a longer list means a region was reached. The cells come from
    /// <see cref="Exploration.ExplorationSystem.RegionRevealedSince"/>. Empty without reached regions, null on worlds without an island.
    /// </summary>
    public IReadOnlyList<int>? ExploredRegionVersions { get; init; }
}

/// <summary>
/// The UI's read port (R15a): copies of the core state that the presentation can keep and compare without
/// ever touching live simulation objects. Commands go the other way through
/// <see cref="DecisionsSystem.Submit"/>.
/// </summary>
public static class WorldView
{
    /// <summary>Takes a snapshot.</summary>
    public static WorldSnapshot Snapshot(World world, InhabitantsSystem inhabitants, WorldObjects objects, DecisionsSystem decisions, BodySystem? body = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitants);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(decisions);
        return new WorldSnapshot(
            world.Now,
            [.. inhabitants.All.Select(i => new InhabitantSnapshot(
                i.Id,
                i.Sex,
                i.Position,
                i.Needs.ToFrozenDictionary(StringComparer.Ordinal),
                i.Moods.ToFrozenDictionary(StringComparer.Ordinal),
                i.Traits.ToFrozenDictionary(StringComparer.Ordinal),
                i.WillToLive,
                inhabitants.IsFading(i),
                i.Activity?.Action,
                i.Activity?.TargetId,
                decisions.OpenQuestionIds(i.Id))
            {
                Appearance = i.Appearance,
                Gait = inhabitants.GaitOf(i),
                GivingWay = inhabitants.GaveWay(i),
                Topic = inhabitants.TopicOf(i),
                Facing = inhabitants.FacingOf(i),
                PuzzlingQuestionIds = decisions.PuzzlingQuestionIds(i),
                Name = i.Name,
                Held = i.Held,
                Carried = i.Carried.Count == 0 ? [] : [.. i.Carried],
                Asleep = inhabitants.IsAsleep(i),
                LifeStage = i.LifeStage,
                AgeYears = i.AgeYears,
                Worn = i.Worn,
                // A1730 (review GW4): fresh per tick, not from the felt cache of the inhabitant loop (#435), and once per tick (#467).
                ComfortLevel = inhabitants.ComfortLevelForView(world, i),
                // A1385 (GW3): wet look and the height when up in a tree, from the body (islands only).
                WetPermille = body?.WetPermille(i.Id),
                ClimbedCm = body?.ClimbedCm(i.Id),
                NeglectHours = (double)i.NeglectTicks / world.Calendar.Settings.TicksPerHour,
            })],
            [.. objects.All],
            [.. inhabitants.Events]);
    }
}
