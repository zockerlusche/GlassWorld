using GlassWorld.Contracts;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using Godot;

namespace GlassWorld.Game;

/// <summary>A3141 (B9 R23): photo mode - someone out on the water on a thing that floats and carries (check runs only).</summary>
public partial class Main
{
    private const string VoyageCraft = "moment_craft";

    /// <summary>
    /// The inhabitant nearest to a shore sets out from there on a craft the core counts as one (the data's craft properties) -
    /// set up as the crossing tests do, the core decides the rest (where to, turning back). Pictures while it is on the water,
    /// the camera following it; the log shows the voyage's lines.
    /// </summary>
    /// <summary>
    /// The craft of the crossing picture is a type of this check run only: registered here, and again after a moment starts
    /// the world anew from a save game that holds it (L11467: the loaded world did not know it, a step failed, the world stood).
    /// </summary>
    private static void RegisterMomentCraft(SimulationHost host)
    {
        if (host.Content.Crossing is { } data && !host.Types.Contains(VoyageCraft))
        {
            host.Types.Register(VoyageCraft, [.. data.CraftProperties, "crafted", "portable"]);
        }
    }

    private async Task<int> VoyageMomentAsync(SimulationHost host, MomentShot moment)
    {
        if (host.Crossing is not { } crossing || host.Content.Crossing is not { } data || host.Map is not { } map || host.WeatherSystem is not { } weather)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_crossing_map_or_weather");
            return 0;
        }

        var shore = Shore(host, crossing, map);
        if (shore is not { } place)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=no_shore_near_an_inhabitant");
            return 0;
        }

        var (who, at) = place;
        RegisterMomentCraft(host);

        if (moment.LookAs is { } look)
        {
            _world!.LookLike(VoyageCraft, look);
        }

        if (moment.CraftPlan is { } plan)
        {
            // A1394 part 6c: under its rider the craft is the thing as it was built - here the moment's plan.
            _world!.CraftPlanForShots(VoyageCraft, System.Text.Json.JsonSerializer.Serialize(new { parts = plan }));
        }

        var craft = host.Objects.Spawn(VoyageCraft, at);
        string? childId = null;
        string ChildLog() => childId is null ? string.Empty
            : host.Snapshot().Inhabitants.FirstOrDefault(i => i.Id == childId) is { } c
                ? $" child={c.Id} stage={c.LifeStage} child_aboard={crossing.Aboard(c.Id)} carried_by={c.CarriedBy ?? "none"} child_at=({c.Position.X:0.0},{c.Position.Z:0.0}) child_{_world!.FigureAt(c.Id)}"
                : " child=gone";
        if (moment.WithChild == true && host.Family is { } family)
        {
            // A1394 part 5 (GWTL #53057): its newborn beside the craft - the core takes its small children along, carried.
            var child = host.Inhabitants.AddChild(host.World, "inh-009902", who.Sex, who.Group, new Position(at.X + 0.5, at.Z));
            var state = family.Capture();
            family.Restore(state with { Births = [.. state.Births ?? [], new Simulation.Family.SavedBirth(child.Id, who.Id, who.Id, host.World.Tick)] });
            host.Aging?.Refresh(host.World.Tick); // its life stage (baby) now, before it may be carried
            childId = child.Id;
            GD.Print($"MOMENT_CHILD {moment.Id} child={child.Id} stage={child.LifeStage} parent={who.Id} at=({child.Position.X:0.0},{child.Position.Z:0.0})");
        }
        foreach (var need in data.Needs)
        {
            who.Needs[need] = 1.0;
        }

        weather.Force(data.Weather.First(), host.World.Tick);

        // The core's rule decides (GW1 #52369): it boards at the craft's place and sets out after the data's boarding wait.
        var refused = crossing.TrySetOut(who, craft);
        GD.Print(System.FormattableString.Invariant($"MOMENT_VOYAGE {moment.Id} who={who.Id} shore=({at.X:0.0},{at.Z:0.0}) craft={craft.Id} refused={refused ?? "none"}"));
        if (refused is not null)
        {
            GD.Print($"MOMENT_MISSED {moment.Id} reason=core_refused_{refused}");
            return 0;
        }

        _world!.Speed = 1;
        // The camera follows the rider like a player's click on the figure - out over the water too (L11078: a fixed aim
        // stopped at the island's margin and lost it).
        Aim(who.Position.X, who.Position.Z, moment);
        _world.FollowInMoment(who.Id, moment.DistanceM);
        var began = Time.GetTicksMsec();
        var taken = 0;
        IReadOnlyList<double> moments = moment.PicturesS is { Count: > 0 } list ? [.. list] : [moment.WaitS ?? 4];
        for (var i = 0; i < moments.Count; i++)
        {
            while ((Time.GetTicksMsec() - began) / 1000.0 < moments[i])
            {
                if (!data.Weather.Contains(weather.Current))
                {
                    weather.Force(data.Weather.First(), host.World.Tick);
                }

                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            var after = (Time.GetTicksMsec() - began) / 1000.0;
            var thing = host.Objects.All.FirstOrDefault(o => o.Id == craft.Id);
            var ground = _world.GroundHeight(who.Position.X, who.Position.Z);
            taken += await MomentPictureAsync(
                moment,
                System.FormattableString.Invariant($"{after:0}s"),
                System.FormattableString.Invariant($"who={who.Id} aboard={crossing.Aboard(who.Id)} action={who.Activity?.Action} at=({who.Position.X:0.0},{who.Position.Z:0.0}) ground={ground:0.00} craft_at=({thing?.Position.X:0.0},{thing?.Position.Z:0.0}) after_s={after:0.0} {_world.FigureAt(who.Id)}{ChildLog()}"),
                i + 1);
        }

        return taken;
    }

    /// <summary>A dry, walkable place of the start island the core lets a voyage start from, nearest to an inhabitant awake.</summary>
    private static (Inhabitant Who, Position At)? Shore(SimulationHost host, CrossingSystem crossing, WorldMapSystem map)
    {
        var grid = map.Map;
        (Inhabitant Who, Position At, double D)? best = null;
        foreach (var who in host.Inhabitants.All.Where(i => i.Activity?.Action != "sleep").OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            var (cx, cz) = map.WorldCellOf(who.Position);
            for (var z = Math.Max(0, cz - 40); z < Math.Min(grid.DepthCells, cz + 40); z++)
            {
                for (var x = Math.Max(0, cx - 40); x < Math.Min(grid.WidthCells, cx + 40); x++)
                {
                    var cell = grid.Cell(x, z);
                    if (cell.Water != WaterKind.None || cell.WalkCost == MapCell.Blocked)
                    {
                        continue;
                    }

                    var at = map.CentreOf(x, z);
                    var d = Math.Pow(at.X - who.Position.X, 2) + Math.Pow(at.Z - who.Position.Z, 2);
                    if ((best is null || d < best.Value.D) && crossing.Departure(at) is not null)
                    {
                        best = (who, at, d);
                    }
                }
            }
        }

        return best is { } b ? (b.Who, b.At) : null;
    }
}
