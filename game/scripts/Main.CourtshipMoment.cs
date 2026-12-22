using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>A1394 A19 (B9 R28, GWTL #53633): photo mode - two become partners, the heart over both (check runs only).</summary>
public partial class Main
{
    /// <summary>Pairs asked at once: the decider answers each yes or no, one yes is enough for the picture.</summary>
    private const int CourtshipPairs = 4;

    /// <summary>How far behind the ones shown a picture of a symbol aims (metres), so heads and the symbol above sit mid-picture.</summary>
    private const double HeartAboveM = 1.2;

    /// <summary>Up to how far apart (metres) the two of a yes are shown in one heart picture; farther, one picture each.</summary>
    private const double HeartTogetherM = 10;

    /// <summary>
    /// Pairs of grown-up newcomers stand on a calm, level place near the inhabitant on the lowest ground, each fond of the
    /// other above the data's thresholds, and one of each pair has proposed - the same entry the core writes. The core asks
    /// the other one and the decider answers; nothing is set as partners here. A picture of the pairs; when the core has made
    /// a pair partners (event partnered), a picture close to them with the heart and one after it.
    /// </summary>
    private async Task<int> CourtshipMomentAsync(SimulationHost host, MomentShot moment, Func<bool> late)
    {
        host = _world!.Host ?? host; // an earlier moment (dying) may have started the world anew
        if (host.Family is not { } family || host.Content.Family?.Partnership is not { } rule)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_family_or_partnership");
            return 0;
        }

        var near = host.Inhabitants.All.OrderBy(i => _world.GroundHeight(i.Position.X, i.Position.Z)).ThenBy(i => i.Id, StringComparer.Ordinal).First();
        var (x, z, level) = CalmPlace(host, near.Position.X, near.Position.Z);
        var fond = new Relation(Math.Min(1, rule.MinAffection + 0.2), Math.Min(1, rule.MinTrust + 0.2), 0.5);
        var pairs = new List<(Inhabitant A, Inhabitant B)>();
        for (var n = 0; n < CourtshipPairs; n++)
        {
            var at = x + ((n - ((CourtshipPairs - 1) / 2.0)) * 3);
            var a = host.Inhabitants.AddNewcomer(host.World, $"inh-0099{11 + (2 * n)}", "female", near.Group, new Position(at - 0.45, z));
            var b = host.Inhabitants.AddNewcomer(host.World, $"inh-0099{12 + (2 * n)}", "male", near.Group, new Position(at + 0.45, z));
            a.Relationships.Set(b.Id, fond);
            b.Relationships.Set(a.Id, fond);
            pairs.Add((a, b));
        }

        var state = family.Capture();
        family.Restore(state with { Proposals = [.. state.Proposals, .. pairs.Select(p => new SavedProposal(p.B.Id, p.A.Id, host.World.Tick, null))] });
        _world.Speed = 1;
        _world.CoverForShots(false);
        _world.ShowCoverForShots(1000);
        _world.LookFrom(x, z, moment.YawDeg ?? 0, moment.DistanceM, moment.PitchDeg ?? 30);
        await WaitRealAsync(moment.WaitS ?? 3);
        string Look() => System.FormattableString.Invariant(
            $"level={level?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "none"} proposals={family.Proposals.Count} partners={string.Join(',', pairs.Where(p => p.A.Partners.Contains(p.B.Id)).Select(p => $"{p.A.Id}+{p.B.Id}"))} symbols={_symbols?.ShownForShots() ?? "-"}");
        var taken = await MomentPictureAsync(moment, "pairs", Look(), 1);

        // What the core did with the pairs while the world runs: the kinds of its events about them, counted for the log.
        var ids = pairs.SelectMany(p => new[] { p.A.Id, p.B.Id }).ToHashSet(StringComparer.Ordinal);
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Count(WorldEvent e)
        {
            if (ids.Contains(e.InhabitantId) || (e.TargetId is { } t && ids.Contains(t)))
            {
                seen[e.Kind] = seen.GetValueOrDefault(e.Kind) + 1;
            }
        }

        // And what the decider answered them (the core's own hook, passed on unchanged and put back after).
        var answers = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var asked = new HashSet<string>(StringComparer.Ordinal);
        var answered = host.Decisions.ProposalAnswered;
        host.Decisions.ProposalAnswered = (w, kind, askedId, proposerId, action, requestId) =>
        {
            if (ids.Contains(askedId))
            {
                answers[action] = answers.GetValueOrDefault(action) + 1;
            }

            answered?.Invoke(w, kind, askedId, proposerId, action, requestId);
        };
        var startTick = host.World.Tick;
        host.Inhabitants.Reported += Count;
        (Inhabitant A, Inhabitant B)? partnered = null;
        try
        {
            // At normal speed: fast, the AI budget (R26, decider settings levels_by_speed) asks only around the followed
            // inhabitant, and a picture follows nobody - the proposals would wait out their window unasked (L11461: asked=0).
            while (partnered is null && !late())
            {
                _world.Speed = 1;
                await Frames(1);
                partnered = pairs.Where(p => p.A.Partners.Contains(p.B.Id)).Select(p => ((Inhabitant, Inhabitant)?)p).FirstOrDefault();
                asked.UnionWith(family.Proposals.Where(p => p.AskedTick is not null && ids.Contains(p.To)).Select(p => p.To));
            }
        }
        finally
        {
            host.Inhabitants.Reported -= Count;
            host.Decisions.ProposalAnswered = answered;
        }

        _world.Speed = 1;
        var first = pairs[0];
        var why = System.FormattableString.Invariant(
            $"hours={(host.World.Tick - startTick) / (double)host.World.Calendar.Settings.TicksPerHour:0.0} events={string.Join(',', seen.Select(s => $"{s.Key}:{s.Value}"))} first={first.A.LifeStage ?? "-"}/{first.B.LifeStage ?? "-"} aff={first.A.Relationships.Get(first.B.Id, fond).Affection:0.00}/{first.B.Relationships.Get(first.A.Id, fond).Affection:0.00} trust={first.A.Relationships.Get(first.B.Id, fond).Trust:0.00}/{first.B.Relationships.Get(first.A.Id, fond).Trust:0.00} partners_a={first.A.Partners.Count} partners_b={first.B.Partners.Count} asked={asked.Count} answers={string.Join(',', answers.Select(a => $"{a.Key}:{a.Value}"))}");
        GD.Print($"MOMENT_COURTSHIP {why}");
        if (partnered is not { } pair)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_yes {Look()}");
            _world.CoverForShots(true);
            return taken;
        }

        // The yes needs no walk (a choice of the heart): the two may stand apart - the picture backs off to show both (L11462),
        // but no further than that: the heart (0.22 m) must read in the picture (GWTL #53809: not seen at 7.6 m).
        var apart = Math.Sqrt(Math.Pow(pair.A.Position.X - pair.B.Position.X, 2) + Math.Pow(pair.A.Position.Z - pair.B.Position.Z, 2));
        // The camera aims at the ground: a little behind the two (away from the camera, yaw 0 looks from +z), so their heads and
        // the heart above them sit in the middle of the picture, not cut at its top edge (L11475).
        var behind = (moment.YawDeg ?? 0) * Math.PI / 180;
        // From a little higher (40 degrees, 8 m and more): close and flat, a third one in front hid the heart (L11480).
        void FramePair(double more) => _world.LookFrom(((pair.A.Position.X + pair.B.Position.X) / 2) - (HeartAboveM * Math.Sin(behind)), ((pair.A.Position.Z + pair.B.Position.Z) / 2) - (HeartAboveM * Math.Cos(behind)), moment.YawDeg ?? 0, Math.Clamp((apart * 1.4) + 6, 8, 20) + more, 40);
        GD.Print(System.FormattableString.Invariant($"MOMENT_PAIR {moment.Id} a={pair.A.Id}@({pair.A.Position.X:0.0},{pair.A.Position.Z:0.0}) b={pair.B.Id}@({pair.B.Position.X:0.0},{pair.B.Position.Z:0.0}) apart={apart:0.0}"));
        if (apart > HeartTogetherM)
        {
            // L11629: the two stood 26 m apart - one picture of both was too far for either heart. Then one close picture
            // each, both within the heart's rise (2.2 s), so the heart over both is seen (GWTL #54091).
            foreach (var (one, name) in new[] { (pair.A, "heart_a"), (pair.B, "heart_b") })
            {
                _world.LookFrom(one.Position.X - (HeartAboveM * Math.Sin(behind)), one.Position.Z - (HeartAboveM * Math.Cos(behind)), moment.YawDeg ?? 0, 8, 40);
                await WaitRealAsync(0.3);
                taken += await MomentPictureAsync(moment, name, Look(), 2);
            }
        }
        else
        {
            FramePair(0);
            await WaitRealAsync(0.6);
            // GWTL #54091: the heart rises over both (emotion_symbols "over": "both") - L11482 showed one, the other was above the
            // picture. Back off while a heart of the two lies outside it (the heart rises 2.2 s; three steps take under one).
            string[] two = [pair.A.Id, pair.B.Id];
            for (var wider = 1; wider <= 3 && (_symbols?.OutOfViewForShots("heart", two) ?? 0) > 0; wider++)
            {
                FramePair(3 * wider);
                await WaitRealAsync(0.25);
            }

            taken += await MomentPictureAsync(moment, "heart", Look(), 2);
        }
        await WaitRealAsync(4);
        taken += await MomentPictureAsync(moment, "after", Look(), 3);
        _world.CoverForShots(true);
        return taken;
    }
}
