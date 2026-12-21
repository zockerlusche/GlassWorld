using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Game.Localization;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>
/// Check runs only (GWTL #51900: one window run, several pieces of evidence): the moments of content/look/moment_shots.json
/// one after the other - a gift sinking from the sky (A3114, B2502), the animal nearest to an inhabitant by day (A1383), an
/// animal of a tameable species fed by an inhabitant until it is kept by it (A2806), someone lying asleep (A3117). The world
/// runs fast until a moment's hour, then at normal speed while the camera looks at the subject. Prints
/// <c>MOMENT_SHOT id … file=…</c> per picture, <c>MOMENT_MISSED id reason=…</c> when a subject did not come in time, and
/// <c>MOMENT_SHOTS_OK n</c> or <c>MOMENT_SHOTS_FAIL …</c>, then quits.
/// </summary>
public partial class Main
{
    private const string MomentShotsArgument = "--moment-shots=";

    private bool _momentShots;

    /// <summary>Reads the moment picture argument; true when the argument was it.</summary>
    private bool ReadMomentShotsArgument(string arg)
    {
        if (arg.StartsWith(MomentShotsArgument, StringComparison.Ordinal))
        {
            _shotsFolder = arg[MomentShotsArgument.Length..];
            _momentShots = true;
            return true;
        }

        return false;
    }

    private async Task MomentShotsAsync()
    {
        var (ok, count, missed) = (false, 0, 0);
        try
        {
            TextCatalogs.SetLanguage("de");
            DirAccess.MakeDirRecursiveAbsolute(_shotsFolder!);
            await Frames(30);
            if (_world?.Host is not { } host || _screen is null)
            {
                GD.PushError("MOMENT_SHOTS_FAIL world or game screen missing");
                return;
            }

            var data = ContractSerializer.Deserialize<LookMomentShots>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "look", "moment_shots.json")));
            var fast = ScreenModel.TimeChoices(host.World.Calendar.Settings).Max(c => c.Speed);
            _screen.Visible = false;
            GD.Print($"MOMENT_SHOTS_START moments={data.Moments.Count} world={_world.Mode}");
            foreach (var moment in data.Moments)
            {
                // An earlier moment (dying) may have started the world anew: the hour is waited for on the running world.
                host = _world.Host ?? host;
                var started = Time.GetTicksMsec();
                bool Late() => (Time.GetTicksMsec() - started) / 1000.0 > (moment.WithinS ?? 300);
                while (moment.Hour is { } hour && host.World.Calendar.At(host.World.Tick).Hour != hour && !Late())
                {
                    _world.Speed = fast;
                    await Frames(1);
                }

                LogPeople(host, moment);
                var taken = moment.Subject switch
                {
                    MomentShotSubject.Gift => await GiftMomentAsync(host, moment),
                    MomentShotSubject.Creature => await CreatureMomentAsync(host, moment, fast, Late),
                    MomentShotSubject.Kept_creature => await KeptMomentAsync(host, moment, fast, Late),
                    MomentShotSubject.Hurt => await HurtMomentAsync(host, moment),
                    MomentShotSubject.Lineup => await LineupMomentAsync(host, moment),
                    MomentShotSubject.Voyage => await VoyageMomentAsync(host, moment),
                    MomentShotSubject.Growing => await GrowingMomentAsync(host, moment),
                    MomentShotSubject.Cradle => await CradleMomentAsync(host, moment),
                    MomentShotSubject.Birth => await BirthMomentAsync(host, moment, fast, Late),
                    MomentShotSubject.Dying => await DyingMomentAsync(host, moment, fast, Late),
                    MomentShotSubject.Grave => await GraveMomentAsync(host, moment),
                    MomentShotSubject.Marks => await MarksMomentAsync(host, moment),
                    MomentShotSubject.Courtship => await CourtshipMomentAsync(host, moment, Late),
                    MomentShotSubject.Mourning => await MourningMomentAsync(host, moment, fast, Late),
                    _ => await LyingMomentAsync(host, moment, fast, Late),
                };
                if (taken == 0)
                {
                    missed++;
                }

                count += taken;
            }

            ok = count > 0;
        }
        catch (Exception e)
        {
            GD.PushError($"MOMENT_SHOTS_FAIL {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            GD.Print(ok ? $"MOMENT_SHOTS_OK {count} missed={missed}" : $"MOMENT_SHOTS_FAIL pictures={count} missed={missed}");
            GetTree().Quit(ok ? 0 : 1);
        }
    }

    private async Task<int> MomentPictureAsync(MomentShot moment, string what, string log, int index = 0)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var size = GetWindow().Size;
        var file = $"{size.X}x{size.Y}_{moment.Id}{(index > 0 ? $"_{index:00}" : string.Empty)}_{what}.png";
        var taken = Shot(file);
        GD.Print($"MOMENT_SHOT {moment.Id} {log} hour={_world!.Host!.World.Calendar.At(_world.Host.World.Tick).Hour} {_world.LightForShots()} file={file} ok={taken}");
        return taken ? 1 : 0;
    }

    /// <summary>Points the camera at (x, z) for a moment: from the side at the data's pitch when it has one, else as the player's camera.</summary>
    private void Aim(double x, double z, MomentShot moment)
    {
        if (moment.PitchDeg is { } pitch)
        {
            _world!.LookFrom(x, z, moment.YawDeg ?? 30, moment.DistanceM, pitch);
        }
        else
        {
            _world!.LookAt(x, z, moment.DistanceM);
        }
    }

    private async Task WaitRealAsync(double seconds)
    {
        var until = Time.GetTicksMsec() + (ulong)(Math.Max(0, seconds) * 1000);
        while (Time.GetTicksMsec() < until)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private static double Apart(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    /// <summary>A3114: the hand lays a gift beside the first inhabitant; pictures while it sinks.</summary>
    private async Task<int> GiftMomentAsync(SimulationHost host, MomentShot moment)
    {
        var first = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First();
        var (x, z) = (first.Position.X + 2.5, first.Position.Z + 1.0);
        var type = host.Content.Objects.TypeIds.First();
        _world!.Speed = 0;
        Aim(x, z, moment);
        await WaitRealAsync(moment.SettleS ?? 2);
        if (!_screen!.PlaceGift(type, x, z))
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=core_refused_gift type={type}");
            return 0;
        }

        // One tick lets the core lay it (the event starts the fall); then the world stands still while it sinks.
        var start = host.World.Tick;
        _world.Speed = 1;
        for (var frame = 0; frame < 600 && host.World.Tick <= start; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        _world.Speed = 0;
        var laid = Time.GetTicksMsec();
        var taken = 0;
        IReadOnlyList<double> moments = moment.PicturesS is { Count: > 0 } list ? [.. list] : [moment.WaitS ?? 1];
        for (var i = 0; i < moments.Count; i++)
        {
            while ((Time.GetTicksMsec() - laid) / 1000.0 < moments[i])
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            var at = (Time.GetTicksMsec() - laid) / 1000.0;
            taken += await MomentPictureAsync(moment, System.FormattableString.Invariant($"{at:0.0}s_{type}"), System.FormattableString.Invariant($"type={type} x={x:0.0} z={z:0.0} after_s={at:0.0}"), i + 1);
        }

        _world.Speed = 1;
        return taken;
    }

    /// <summary>
    /// A3120: the first inhabitant awake feels the pain of the data's event (through the pain system's own door, as the
    /// event would); pictures while the stars circle, the ouch shows and it walks on - the camera follows it.
    /// </summary>
    private async Task<int> HurtMomentAsync(SimulationHost host, MomentShot moment)
    {
        var hurt = host.Content.Pain?.ByEvent.FirstOrDefault(e => string.Equals(e.Event, moment.Event, StringComparison.Ordinal));
        // Someone awake without a pain at that place yet - a pain already there would not begin anew (no ouch, L10737).
        var who = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal)
            .Where(i => i.Activity?.Action != "sleep")
            .OrderBy(i => host.Pain?.Of(i.Id).Any(p => p.Place == hurt?.Place) == true ? 1 : 0)
            .FirstOrDefault();
        if (host.Pain is not { } pain || hurt is null || who is null)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_pain_system_event_or_inhabitant event={moment.Event}");
            return 0;
        }

        _world!.Speed = 1;
        Aim(who.Position.X, who.Position.Z, moment);
        var settle = Time.GetTicksMsec();
        while ((Time.GetTicksMsec() - settle) / 1000.0 < (moment.SettleS ?? 2))
        {
            Aim(who.Position.X, who.Position.Z, moment); // the figure nearby loads while the camera follows it
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        var before = string.Join(",", pain.Of(who.Id).Select(p => System.FormattableString.Invariant($"{p.Place}:{p.Strength:0.00}")));
        pain.Hurt(host.World, who, hurt, cause: null, doing: null);
        GD.Print($"MOMENT_HURT {moment.Id} who={who.Id} event={hurt.Event} place={hurt.Place} strength={hurt.Strength} via=pain_system pains_before=[{before}]");
        var began = Time.GetTicksMsec();
        var taken = 0;
        IReadOnlyList<double> moments = moment.PicturesS is { Count: > 0 } list ? [.. list] : [moment.WaitS ?? 1];
        for (var i = 0; i < moments.Count; i++)
        {
            while ((Time.GetTicksMsec() - began) / 1000.0 < moments[i])
            {
                Aim(who.Position.X, who.Position.Z, moment);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            var at = (Time.GetTicksMsec() - began) / 1000.0;
            var figure = _world.FindChild(who.Id, true, false) as GlassWorld.Game.World.FigureView;
            taken += await MomentPictureAsync(moment, System.FormattableString.Invariant($"{at:0.0}s_{hurt.Place}"), System.FormattableString.Invariant($"who={who.Id} place={hurt.Place} after_s={at:0.0} action={who.Activity?.Action} ouch={figure?.OuchShown} {OuchOnScreen(figure)} stars={figure?.PainShown.Stars.Count}"), i + 1);
        }

        return taken;
    }

    /// <summary>Where the ouch label is on the screen, its text and colour - to tell a missing bubble from a hidden one (L10749).</summary>
    private string OuchOnScreen(GlassWorld.Game.World.FigureView? figure)
    {
        if (figure?.FindChild("Ouch", true, false) is not Label3D label || GetViewport().GetCamera3D() is not { } camera)
        {
            return "ouch_label=none";
        }

        var at = label.GlobalPosition;
        var px = camera.UnprojectPosition(at);
        return System.FormattableString.Invariant(
            $"ouch_text='{label.Text}' ouch_px=({px.X:0},{px.Y:0}) behind={camera.IsPositionBehind(at)} visible_tree={label.IsVisibleInTree()} alpha={label.Modulate.A:0.00} font={label.FontSize} pixel={label.PixelSize:0.0000} scale={label.GlobalTransform.Basis.Scale.Y:0.000} layers={label.Layers} cull={camera.CullMask}");
    }

    /// <summary>The single animal nearest to an inhabitant (of the moment's species), with that inhabitant - or null.</summary>
    private static (Simulation.Nature.Creature Animal, Inhabitant Near, double DistanceM)? NearestAnimal(SimulationHost host, MomentShot moment, Func<string, bool>? speciesOk = null)
    {
        if (host.Creatures is not { } creatures)
        {
            return null;
        }

        var wanted = moment.Species is { Count: > 0 } species ? species.ToHashSet(StringComparer.Ordinal) : null;
        (Simulation.Nature.Creature Animal, Inhabitant Near, double DistanceM)? best = null;
        foreach (var animal in creatures.All.Where(c => (wanted is null || wanted.Contains(c.Species)) && (speciesOk is null || speciesOk(c.Species))))
        {
            foreach (var near in host.Inhabitants.All)
            {
                var apart = Apart(creatures.PositionOf(animal), near.Position);
                if (best is null || apart < best.Value.DistanceM)
                {
                    best = (animal, near, apart);
                }
            }
        }

        return best;
    }

    /// <summary>
    /// A3125: every species of look/creatures.json in a row east of the first inhabitant (the tameable ones wearing their
    /// band), the world standing still - one picture per species, then the row from further away. Presentation only: the
    /// core's animals come back afterwards. For species that seldom come near anyone (L10772, L10780).
    /// </summary>
    private async Task<int> LineupMomentAsync(SimulationHost host, MomentShot moment)
    {
        var look = host.Content.Creatures?.Species ?? [];
        var shapes = ContractSerializer.Deserialize<LookCreatures>(System.IO.File.ReadAllText(System.IO.Path.Combine(_contentDirectory, "look", "creatures.json")));
        var who = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First();
        // An open, dry, flat place near the first inhabitant - L10788: the row stood in the sea; L10789: trees and a hill hid it.
        var total = shapes.Species.Sum(k => k.LengthM + 0.5) - 0.5;
        var (x, z, clearM) = OpenRow(host, who.Position.X, who.Position.Z, total);
        GD.Print(System.FormattableString.Invariant($"MOMENT_LINEUP_PLACE {moment.Id} west={x:0.0} z={z:0.0} tall_near={(clearM is { } c ? c.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "none")}"));
        var row = new List<(string Species, double X)>();
        var west = x;
        foreach (var kind in shapes.Species)
        {
            row.Add((kind.Id, x + (kind.LengthM / 2)));
            x += kind.LengthM + 0.5;
        }

        var lineup = row.Select(r => new GlassWorld.Simulation.View.CreatureSnapshot(
            "lineup-" + r.Species, r.Species, new GlassWorld.Simulation.Objects.Position(r.X, z), false, 10_000,
            look.FirstOrDefault(s => s.Id == r.Species)?.Tameable == true ? "lineup" : null)).ToList();
        _world!.Speed = 0;
        if (!_world.CreatureLineup(lineup))
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_creature_view");
            return 0;
        }

        _world.CoverForShots(false);

        var taken = 0;
        foreach (var (species, at) in row)
        {
            Aim(at, z, moment);
            await WaitRealAsync(moment.WaitS ?? 2);
            taken += await MomentPictureAsync(moment, species, System.FormattableString.Invariant($"species={species} x={at:0.0} z={z:0.0} band={lineup.Single(l => l.Species == species).KeptBy is not null}"), taken + 1);
        }

        // The whole row from the first animal's tail to the last one's head, a little room on both sides (D4527: the horse
        // touched the edge - the middle of the animals' middles is not the row's middle, and 3x the distance was nearer).
        var east = x - 0.5;
        _world.LookFrom((west + east) / 2, z, moment.YawDeg ?? 0, Math.Max(moment.DistanceM * 3, (east - west) * 1.9), moment.PitchDeg ?? 25);
        await WaitRealAsync(1);
        taken += await MomentPictureAsync(moment, "row", System.FormattableString.Invariant($"species={row.Count}"), taken + 1);
        _world.CreatureLineup(null);
        _world.CoverForShots(true);
        _world.Speed = 1;
        return taken;
    }

    /// <summary>
    /// A1394 (B9 R28, GWTL #52890): the first inhabitant of each sex at every age stage of the looks, side by side - the
    /// records the core gives it as it grows (Appearance.AtStage from its own stream), built as still figures; a picture
    /// per sex. The world stands still and is not changed.
    /// </summary>
    private async Task<int> GrowingMomentAsync(SimulationHost host, MomentShot moment)
    {
        if (host.Content.Appearance is not { } looks)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_looks");
            return 0;
        }

        var stages = looks.AgeStages.OrderBy(s => s.FromAgeDays).Select(s => s.Id).ToList();
        var taken = 0;
        foreach (var who in host.Inhabitants.All.Where(i => i.Appearance is not null).GroupBy(i => i.Sex, StringComparer.Ordinal).Select(g => g.OrderBy(i => i.Id, StringComparer.Ordinal).First()))
        {
            const double Gap = 1.4;
            var total = Gap * (stages.Count - 1);
            // D4593: a tree crown near the camera (12 m off) faded over the row - no trees up to where the camera stands.
            var (west, z, _) = OpenRow(host, who.Position.X, who.Position.Z, total, frontM: 15);
            var row = stages.Select((stage, n) => (
                who.Appearance!.AtStageOf(looks, stage, host.World.Seed, who.Id, who.Sex),
                who.Sex,
                west + (n * Gap),
                z)).ToList();
            _world!.Speed = 0;
            if (!_world.FigureLineup(row))
            {
                GD.Print($"MOMENT_MISSED {moment.Id} reason=no_figures");
                return taken;
            }

            _world.CoverForShots(false);
            // L11150: a low, near camera stood in the hill and cut the row - from above like the animal row, the whole row in view.
            _world.LookFrom(west + (total / 2), z, moment.YawDeg ?? 0, Math.Max(moment.DistanceM, total * 2.4), moment.PitchDeg ?? 25);
            await WaitRealAsync(moment.WaitS ?? 2);
            var shown = string.Join(",", row.Select(r => $"{r.Item1.AgeStage}:{r.Item1.HairColor}"));
            taken += await MomentPictureAsync(moment, who.Sex, $"who={who.Id} sex={who.Sex} stages={shown}", taken + 1);
        }

        if (moment.Skins == true && host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault() is { } near)
        {
            taken += await SkinsRowAsync(host, moment, looks, near, taken);
        }

        _world?.FigureLineup(null);
        _world?.CoverForShots(true);
        if (_world is not null)
        {
            _world.Speed = 1;
        }

        return taken;
    }

    /// <summary>
    /// A3174 (check runs only): an adult of each skin tone of the data side by side, each drawn as the core draws a newcomer
    /// (Appearance.Draw on a stream of its own; the first draw with that skin) - one sees that no garment reads as bare skin.
    /// </summary>
    private async Task<int> SkinsRowAsync(SimulationHost host, MomentShot moment, LookAppearance looks, Inhabitant near, int index)
    {
        const double Gap = 1.4;
        var skins = looks.SkinTones.ToList();
        var total = Gap * (skins.Count - 1);
        var (west, z, _) = OpenRow(host, near.Position.X, near.Position.Z, total, frontM: 15);
        var row = new List<(Appearance, string, double, double)>();
        for (var n = 0; n < skins.Count; n++)
        {
            var sex = n % 2 == 0 ? "female" : "male";
            for (var i = 0; i < 2000; i++)
            {
                var drawn = Appearance.Draw(looks, new Simulation.Random.RandomStreams(host.World.Seed).Get($"moment/skins/{i}"), looks.StartAgeDays, sex, ClothingContext.Unknown);
                if (drawn.SkinTone == skins[n])
                {
                    row.Add((drawn, sex, west + (n * Gap), z));
                    break;
                }
            }
        }

        _world!.Speed = 0;
        if (!_world.FigureLineup(row))
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_skin_figures");
            return 0;
        }

        _world.CoverForShots(false);
        _world.LookFrom(west + (total / 2), z, moment.YawDeg ?? 0, Math.Max(moment.DistanceM, total * 2.4), moment.PitchDeg ?? 25);
        await WaitRealAsync(moment.WaitS ?? 2);
        var shown = string.Join(",", row.Select(r => System.FormattableString.Invariant($"{r.Item1.SkinTone}:{r.Item1.TopColor}/{r.Item1.BottomColor}:{Appearance.ColorDistance(r.Item1.TopColor, r.Item1.SkinTone):0}")));
        return await MomentPictureAsync(moment, "skins", $"skins={shown}", index + 1);
    }

    /// <summary>
    /// A1394 part 5 (check runs only): a newborn beside the first inhabitant awake, its birth naming a cradle laid there as
    /// the core's birth does (A3157) - the view says it lies in it; a picture. Then the cradle is taken away: the child lies
    /// where it is; a second picture.
    /// </summary>
    private async Task<int> CradleMomentAsync(SimulationHost host, MomentShot moment)
    {
        if (host.Family is not { } family || host.Content.Family?.Child?.CradleType is not { } cradleType
            || host.Inhabitants.All.Where(i => !_world!.LiesNow(i.Id)).OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault() is not { } parent)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_family_or_parent");
            return 0;
        }

        // L11189: beside the parent stood a tree over the cradle - an open place near it (no trees up to the camera's side).
        var (west, line, _) = OpenRow(host, parent.Position.X, parent.Position.Z, 1.6, frontM: 6);
        var at = new Position(west + 0.8, line);
        var cradle = host.Objects.Spawn(cradleType, at);
        var child = host.Inhabitants.AddChild(host.World, "inh-009901", parent.Sex, parent.Group, at);
        var state = family.Capture();
        family.Restore(state with { Births = [.. state.Births ?? [], new Simulation.Family.SavedBirth(child.Id, parent.Id, parent.Id, host.World.Tick, cradle.Id)] });
        _world!.Speed = 1;
        await WaitRealAsync(moment.WaitS ?? 3);
        // The birth entry above is a birth to the presentation too: its soft night (A1394 part 5) dimmed the first picture
        // (GWTL #53633, sun 0.14 at 11 o'clock) - the picture waits until the light is back (at most a minute).
        var since = Time.GetTicksMsec();
        while (_world.BirthLook.Night > 0 && Time.GetTicksMsec() - since < 60_000)
        {
            await Frames(1);
        }

        Aim(at.X, at.Z, moment);
        await WaitRealAsync(1);
        string Where() => host.Snapshot().Inhabitants.FirstOrDefault(i => i.Id == child.Id) is { } c
            ? $"stage={c.LifeStage} cradle={c.Cradle ?? "none"} carried_by={c.CarriedBy ?? "none"} lies={_world!.LiesNow(child.Id)} {_world.FigureAt(child.Id)}"
            : "child=gone";
        var taken = await MomentPictureAsync(moment, "in_cradle", $"parent={parent.Id} child={child.Id} {Where()}", 1);
        host.Objects.Remove(cradle.Id);
        await WaitRealAsync(moment.WaitS ?? 3);
        taken += await MomentPictureAsync(moment, "no_cradle", $"child={child.Id} {Where()}", 2);
        return taken;
    }

    /// <summary>
    /// A3125/A3128: the west end and line of a row of the given length near (x, z): on dry land, in sight of the camera on
    /// the +z side, and with the fewest trees, bushes and rough cells around it - searched in rings of 4 m out to 200 m. The third value is that count (0: free);
    /// null when no place qualified and the row stands beside (x, z).
    /// </summary>
    private static (double X, double Z, double? ClearM) OpenRow(SimulationHost host, double x, double z, double length, double frontM = 8)
    {
        if (host.Map is not { } map)
        {
            return (x - (length / 2), z + 3, null);
        }

        var unitM = host.Content.WorldGen.Presets[map.Island.PresetId].Grid.HeightUnitMm / 1000.0;
        // L10829: unexplored land lies under the cloud cover - the lineup hides the cover (CoverForShots), so any land counts
        // (L10845: on the little land seen on day 1 no row with its line of sight fitted).
        double Height(double atX, double atZ) =>
            map.CellOf(new GlassWorld.Simulation.Objects.Position(atX, atZ)) is { } c ? map.Map.Cell(c.X, c.Z).Height * unitM : double.MaxValue;

        // L10827: the row stood behind a dune. The camera looks from the +z side (CameraModel, yaw 0) at up to 30 m;
        // the ground there must stay below a line rising at 20 degrees from the row's ground, so nothing hides it (15 m:
        // the single pictures' camera stands 6.5 m off; L10832 found no place on the little land seen on day 1 with 30 m).
        bool InSight(double west, double line)
        {
            var baseM = Height(west + (length / 2), line);
            var rise = Math.Tan(20 * Math.PI / 180);
            for (var at = west; at <= west + length; at += 2)
            {
                for (var away = 0.0; away <= 15; away += 1)
                {
                    if (Height(at, line + away) > baseM + 0.5 + (away * rise))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        // Only what stands tall hides an animal: trees and bushes (small finds on the ground do not).
        var tall = host.Objects.All
            .Where(o => o.TypeId.Contains("tree", StringComparison.Ordinal) || o.TypeId.Contains("bush", StringComparison.Ordinal))
            .Select(o => o.Position)
            .ToList();
        var (tried, wet, hidden) = (0, 0, 0);
        int Ground(double west, double line)
        {
            var rough = 0;
            for (var at = west - 1; at <= west + length + 1; at += 0.5)
            {
                for (var across = line - 1.5; across <= line + 1.5; across += 0.5)
                {
                    if (map.CellOf(new GlassWorld.Simulation.Objects.Position(at, across)) is not { } cell)
                    {
                        return -1;
                    }

                    var ground = map.Map.Cell(cell.X, cell.Z);
                    if (ground.Water != GlassWorld.Simulation.Map.WaterKind.None)
                    {
                        wet++;
                        return -1;
                    }

                    rough += ground.WalkCost > 1500 ? 1 : 0;
                }
            }

            if (!InSight(west, line))
            {
                hidden++;
                return -1;
            }

            return rough;
        }

        // L10834: on the little land seen on day 1 no place had even 1.5 m clear - so the best place wins: dry, seen and
        // in sight, with the fewest trees and bushes within 3 m behind the row and 8 m in front of it (camera side).
        (double X, double Z, double? ClearM)? best = null;
        var bestCount = int.MaxValue;
        for (var ring = 0; ring <= 50 && bestCount > 0; ring++)
        {
            for (var step = 0; step < Math.Max(1, ring * 8) && bestCount > 0; step++)
            {
                var angle = step * 2 * Math.PI / Math.Max(1, ring * 8);
                var (cx, cz) = (x + (Math.Cos(angle) * ring * 4), z + (Math.Sin(angle) * ring * 4));
                var west = cx - (length / 2);
                tried++;
                var rough = Ground(west, cz);
                if (rough < 0)
                {
                    continue;
                }

                // a rough cell (steep, rocky, thick) counts half a bush - the animals stand on it, but crooked
                var count = (rough / 2) + tall.Count(o => o.X >= west - 1.5 && o.X <= west + length + 1.5 && o.Z >= cz - 3 && o.Z <= cz + frontM);
                if (count < bestCount)
                {
                    (best, bestCount) = ((west, cz, count), count);
                }
            }
        }

        GD.Print(System.FormattableString.Invariant($"MOMENT_LINEUP_SEARCH tried={tried} wet={wet} hidden={hidden}"));
        if (best is { } found)
        {
            return found;
        }

        return (x - (length / 2), z + 3, null);
    }

    /// <summary>
    /// A3128 (finding D4512: an inhabitant lying see-through over a bush): before each moment, where every inhabitant is,
    /// what it does, how high the drawn ground is under it, and the three nearest objects with their distance - so a
    /// picture's oddity can be traced to the core's state.
    /// </summary>
    private void LogPeople(SimulationHost host, MomentShot moment)
    {
        var objects = host.Objects.All.ToList();
        foreach (var i in host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            var near = objects
                .Select(o => (o.TypeId, Apart: Math.Sqrt(Math.Pow(o.Position.X - i.Position.X, 2) + Math.Pow(o.Position.Z - i.Position.Z, 2))))
                .OrderBy(o => o.Apart)
                .Take(3)
                .Select(o => System.FormattableString.Invariant($"{o.TypeId}@{o.Apart:0.00}"));
            GD.Print(System.FormattableString.Invariant($"MOMENT_PEOPLE {moment.Id} who={i.Id} x={i.Position.X:0.00} z={i.Position.Z:0.00} ground_m={_world!.GroundHeight(i.Position.X, i.Position.Z):0.00} action={i.Activity?.Action ?? "-"} target={i.Activity?.TargetId ?? "-"} near={string.Join(',', near)}"));
        }
    }

    /// <summary>A1383: the animal nearest to an inhabitant, by day.</summary>
    private async Task<int> CreatureMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        while (NearestAnimal(host, moment) is null && !late())
        {
            _world!.Speed = fast;
            await Frames(1);
        }

        if (NearestAnimal(host, moment) is not { } found || host.Creatures is not { } creatures)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_animal");
            return 0;
        }

        _world!.Speed = 1;
        var at = creatures.PositionOf(found.Animal);
        Aim(at.X, at.Z, moment);
        await WaitRealAsync(moment.WaitS ?? 1);
        var now = creatures.Find(found.Animal.Id) is { } still ? creatures.PositionOf(still) : at;
        Aim(now.X, now.Z, moment);
        await Frames(4);
        return await MomentPictureAsync(moment, found.Animal.Species, System.FormattableString.Invariant($"animal={found.Animal.Id} species={found.Animal.Species} near={found.Near.Id} apart_m={found.DistanceM:0.0}"));
    }

    /// <summary>
    /// A2806: an animal of a tameable species is fed for the inhabitant nearest to it until it is kept by it (or the
    /// feedings run out); then it stays with it and follows.
    /// </summary>
    private async Task<int> KeptMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        var tameable = (host.Content.Creatures?.Species ?? []).Where(s => s.Tameable == true).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        while (NearestAnimal(host, moment, tameable.Contains) is null && !late())
        {
            _world!.Speed = fast;
            await Frames(1);
        }

        if (NearestAnimal(host, moment, tameable.Contains) is not { } found || host.Creatures is not { } creatures)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_tameable_animal");
            return 0;
        }

        // The decider is not offered feed yet (B3095, until GW2's prompt side is measured) and a check run cannot give an
        // inhabitant an action: the run feeds through the creature system's own door (as the action's end does), a feeding
        // a moment apart at normal speed, until the animal is kept or the feedings run out. Logged as such (via=creature_system).
        var who = found.Near;
        var finished = 0;
        _world!.Speed = 1;
        // Fed until it trusts enough to follow (the data's follows_at, above tame_at; L10737: kept at 600 it stayed where it was).
        var followsAt = host.Content.Creatures?.Taming?.FollowsAtPermille ?? 0;
        while (finished < (moment.Feedings ?? 10) && creatures.Find(found.Animal.Id) is not null
            && (creatures.Find(found.Animal.Id)!.KeptBy is null || creatures.TrustOf(who.Id, found.Animal.Species) < followsAt) && !late())
        {
            creatures.Fed(who.Id, found.Animal.Id);
            finished++;
            await WaitRealAsync(0.2);
        }

        var kept = creatures.Find(found.Animal.Id);
        GD.Print(System.FormattableString.Invariant($"MOMENT_FED {moment.Id} via=creature_system animal={found.Animal.Id} species={found.Animal.Species} by={who.Id} feedings={finished} trust={creatures.TrustOf(who.Id, found.Animal.Species)} kept_by={kept?.KeptBy ?? "-"}"));
        if (kept is null)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=animal_gone");
            return 0;
        }

        // It follows its friend: at normal speed the camera stays with the animal until it is near the inhabitant (or the
        // data's wait is over), then both in the picture.
        var followed = Time.GetTicksMsec();
        var now = kept;
        var at = creatures.PositionOf(now);
        var (startAt, startApart) = (at, Apart(at, who.Position));
        // The animal follows one cell per wander step (L10749: 2.6 m in 30 s at normal speed) - the world runs at its
        // fastest offered speed (the run's fast) until the animal is near, then back to normal for the picture.
        _world!.Speed = fast;
        while ((Time.GetTicksMsec() - followed) / 1000.0 < (moment.WaitS ?? 1) && Apart(at, who.Position) > 4)
        {
            now = creatures.Find(kept.Id) ?? now;
            at = creatures.PositionOf(now);
            Aim(at.X, at.Z, moment);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        _world.Speed = 1;
        GD.Print(System.FormattableString.Invariant($"MOMENT_FOLLOW {moment.Id} animal_moved_m={Apart(startAt, at):0.0} apart_start_m={startApart:0.0} apart_end_m={Apart(at, who.Position):0.0} who_action={who.Activity?.Action} kept_by={now.KeptBy ?? "-"} speed={fast} hour={_world!.Host!.World.Calendar.At(_world.Host.World.Tick).Hour}"));
        // The drawn animal walks after the core's cells (L10753: after the fast run it was still far behind) - wait at
        // normal speed until it has caught up.
        var settle = Time.GetTicksMsec();
        while ((Time.GetTicksMsec() - settle) / 1000.0 < (moment.SettleS ?? 2))
        {
            at = creatures.PositionOf(creatures.Find(kept.Id) ?? now);
            Aim((at.X + who.Position.X) / 2, (at.Z + who.Position.Z) / 2, moment);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        await Frames(10);
        return await MomentPictureAsync(moment, $"{now.Species}_{(now.KeptBy is null ? "fed" : "kept")}", System.FormattableString.Invariant($"animal={now.Id} species={now.Species} kept_by={now.KeptBy ?? "-"} trust={creatures.TrustOf(who.Id, now.Species)} apart_m={Apart(at, who.Position):0.0}"));
    }

    /// <summary>A3117: someone lying asleep - the lying body on land, not over water.</summary>
    private async Task<int> LyingMomentAsync(SimulationHost host, MomentShot moment, double fast, Func<bool> late)
    {
        Inhabitant? Lying() => host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault(i => _world!.LiesNow(i.Id));
        while (Lying() is null && !late())
        {
            _world!.Speed = fast;
            await Frames(1);
        }

        if (Lying() is not { } sleeper)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=nobody_lying");
            return 0;
        }

        _world!.Speed = 1;
        Aim(sleeper.Position.X, sleeper.Position.Z, moment);
        await WaitRealAsync(moment.WaitS ?? 1);
        return await MomentPictureAsync(moment, sleeper.Id, System.FormattableString.Invariant($"who={sleeper.Id} x={sleeper.Position.X:0.0} z={sleeper.Position.Z:0.0}"));
    }
}
