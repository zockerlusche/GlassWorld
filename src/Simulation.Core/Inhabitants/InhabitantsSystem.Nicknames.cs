using System.Globalization;
using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// A3176 (B2572, B9 R11.3): what an inhabitant calls another whose name it does not know - a feature it saw (or heard of
/// from someone else), kept from then on. Saved and hashed.
/// </summary>
/// <param name="Feature">Vocabulary id of kind feature.</param>
/// <param name="Heard">Heard from someone else (gossip) rather than seen.</param>
/// <param name="Tick">When it gave or heard the nickname.</param>
public sealed record HeldNickname(string Feature, bool Heard, long Tick);

public sealed partial class InhabitantsSystem
{
    /// <summary>A3176: the feature list of the family data (null = nobody gets a nickname, the world keeps its hashes).</summary>
    public NicknameSettings? NicknameRules { get; set; }

    /// <summary>A3176: the pains an inhabitant feels now (by id), for a limp one can see; null = none known.</summary>
    public Func<string, IReadOnlyList<HeldPain>>? PainsOf { get; set; }

    /// <summary>
    /// A3176: the first feature of the data list that fits <paramref name="other"/> as one sees it now, or null. The clothing
    /// colour rules count as one group at the place of the first: the nearest reference colour to the worn top wins.
    /// </summary>
    public string? FeatureOf(Inhabitant other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (NicknameRules is not { } rules)
        {
            return null;
        }

        var coloursDone = false;
        foreach (var rule in rules.Features)
        {
            if (rule.TopColor is not null)
            {
                if (!coloursDone && NearestTop(rules, other) is { } colour)
                {
                    return colour;
                }

                coloursDone = true;
                continue;
            }

            if (Fits(rule, other))
            {
                return rule.Feature;
            }
        }

        return null;
    }

    /// <summary>
    /// A3176 (R11.3, gossip cut GWTL #53274): <paramref name="hearer"/> hears that someone calls <paramref name="about"/> by
    /// <paramref name="feature"/> and takes it over - only while it knows neither the name nor a nickname of its own, and only a
    /// feature of the data list. The place R6 (gossip) calls; R6 itself is not built yet. True if it took it over.
    /// </summary>
    public bool HearNickname(World world, string hearer, string about, string feature)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (NicknameRules is not { } rules || string.Equals(hearer, about, StringComparison.Ordinal)
            || !_inhabitants.TryGetValue(hearer, out var listener) || !_inhabitants.ContainsKey(about)
            || listener.KnownNames.Contains(about) || listener.Nicknames.ContainsKey(about)
            || !rules.Features.Any(r => string.Equals(r.Feature, feature, StringComparison.Ordinal)))
        {
            return false;
        }

        listener.Nicknames[about] = new HeldNickname(feature, true, world.Tick);
        return true;
    }

    /// <summary>A3176: at first sight of someone whose name it does not know, the observer names them by a feature - once.</summary>
    private void GiveNickname(World world, Inhabitant observer, Inhabitant other)
    {
        if (NicknameRules is null || observer.KnownNames.Contains(other.Id) || observer.Nicknames.ContainsKey(other.Id))
        {
            return;
        }

        if (FeatureOf(other) is { } feature)
        {
            observer.Nicknames[other.Id] = new HeldNickname(feature, false, world.Tick);
        }
    }

    private bool Fits(NicknameRule rule, Inhabitant other)
    {
        if (rule.PainPlaces is { Count: > 0 } places)
        {
            var least = rule.PainFrom ?? 0;
            return PainsOf?.Invoke(other.Id) is { } pains
                && pains.Any(p => p.Strength >= least && places.Contains(p.Place, StringComparer.Ordinal));
        }

        if (rule.LifeStages is { Count: > 0 } stages)
        {
            return other.LifeStage is { } stage && stages.Contains(stage, StringComparer.Ordinal);
        }

        if (rule.HeightFromCm is { } height)
        {
            return other.Appearance is { } looks && looks.HeightCm >= height;
        }

        return false;
    }

    private static string? NearestTop(NicknameSettings rules, Inhabitant other)
    {
        if (other.Appearance?.TopColor is not { } worn || Rgb(worn) is not { } top)
        {
            return null;
        }

        // Whole numbers only (deterministic core): squared distance in RGB.
        string? nearest = null;
        var best = int.MaxValue;
        foreach (var rule in rules.Features)
        {
            if (rule.TopColor is { } reference && Rgb(reference) is { } c)
            {
                var (dr, dg, db) = (c.R - top.R, c.G - top.G, c.B - top.B);
                var d = (dr * dr) + (dg * dg) + (db * db);
                if (d < best)
                {
                    (best, nearest) = (d, rule.Feature);
                }
            }
        }

        return nearest;
    }

    private static (int R, int G, int B)? Rgb(string hex) =>
        hex.Length == 7 && hex[0] == '#'
        && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? ((v >> 16) & 0xff, (v >> 8) & 0xff, v & 0xff)
            : null;
}
