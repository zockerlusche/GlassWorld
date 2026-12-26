using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Inventions;

/// <summary>
/// A3269 (D4869, GWTL #55984/#57235): what an inhabitant made before for the same need goes with its next invention and plan job -
/// only what it found out itself about what it had expected of the thing. Never the core's measure, no cause and no advice.
/// </summary>
public sealed partial class InventionSystem
{
    /// <summary>The trigger of an invention made because of a lack (<see cref="PlanOccasion.Trigger"/>).</summary>
    private const string NeedOccasion = "need";

    /// <summary>
    /// The things it invented for this need that were built and of which it tried or saw something it had expected, newest first,
    /// at most the data's number; null when there is none, so such a job stays as it was.
    /// </summary>
    internal List<EarlierThing>? EarlierFor(Inhabitant inhabitant, string need)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (_rules.Settings.EarlierMax is not > 0)
        {
            return null;
        }

        var earlier = new List<EarlierThing>();
        foreach (var (build, record) in _builds.Values
            .Where(b => b.BuiltObjectId is not null && b.Occasion is { Trigger: NeedOccasion } occasion && string.Equals(occasion.Want, need, StringComparison.Ordinal))
            .Select(b => (Build: b, Record: _inventions[b.TypeId]))
            .Where(x => string.Equals(x.Record.InhabitantId, inhabitant.Id, StringComparison.Ordinal))
            .OrderByDescending(x => x.Record.Tick)
            .ThenBy(x => x.Record.TypeId, StringComparer.Ordinal))
        {
            var invention = Parse(record);
            var noticed = NoticedOf(inhabitant, record.TypeId, invention);
            if (noticed.Count == 0)
            {
                continue;
            }

            earlier.Add(new EarlierThing
            {
                Type = record.TypeId,
                Label = invention.Name,
                MadeOf = [.. invention.Materials
                    .Select(m => build.Substitutes is { } taken && taken.TryGetValue(m, out var other) ? other : m)
                    .Distinct(StringComparer.Ordinal)
                    .Select(m => new NamedKind { Type = m, Label = NameKnownTo(inhabitant, m) })],
                Noticed = noticed,
            });
            if (earlier.Count >= _rules.Settings.EarlierMax)
            {
                break;
            }
        }

        return earlier.Count > 0 ? earlier : null;
    }

    /// <summary>What it expected of its invention and found out by trying or looking; what every made thing is says nothing.</summary>
    private List<NoticedProperty> NoticedOf(Inhabitant inhabitant, string typeId, Invention invention)
    {
        var noticed = new List<NoticedProperty>();
        foreach (var property in invention.Introduces.Except(_rules.Settings.ImpliedProperties, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (inhabitant.Beliefs.TryGet(typeId, property, out var belief) && belief.Source is (KnowledgeSources.Experienced or KnowledgeSources.Seen))
            {
                noticed.Add(new NoticedProperty { Property = property, Value = belief.Value, Source = Enum.Parse<KnowledgeSource>(belief.Source, ignoreCase: true) });
            }
        }

        return noticed;
    }
}
