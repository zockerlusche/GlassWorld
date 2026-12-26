using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3206 (D4694 Nr. 2, GWTL #54200): an accepted plan is measured once - a hut with a door shelters, so its building reaches
/// the first shelter; what was measured is kept, so changed limits do not change a loaded world; a world of the old laws
/// measures nothing.
/// </summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void AnAcceptedHutPlanIsMeasuredToShelterItsBuildingReachesTheFirstShelterAndALoadedWorldKeepsWhatWasMeasured()
    {
        var (host, port, typeId) = Invented(31);
        var events = Record(host);
        Assert.False(host.Types.HasProperty(typeId, "sheltering"));
        AnswerPlan(port, HutPlan());
        RunUntil(host, () => events.Any(e => e.Kind == InventionSystem.FunctionsDerived), 200);

        var measured = Assert.Single(events, e => e.Kind == InventionSystem.FunctionsDerived);
        Assert.Equal(typeId, measured.TargetId);
        Assert.Contains("sheltering", measured.Detail!.Split(';')[0].Split(','));
        Assert.True(host.Types.HasProperty(typeId, "sheltering"));
        Assert.Contains("sheltering", host.Inventions.Records.Single(r => r.TypeId == typeId).Derived!.Granted);

        // Saved and loaded with limits under which the hut would not shelter: the world keeps what was measured.
        var path = Path.Combine(_directory, "measured.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var strict = StrictContent();
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(strict, "decider", "settings.json")));
        var factory = new SimulationHostFactory(ContentSet.Load(strict), settings, new ReplayDecisionPort(host.Decisions.Log), "de", new ReplayJobPort(host.Inventions.Log));
        var loaded = StateCodec.Restore(factory, SaveGameStore.Load(path));
        Assert.True(loaded.Types.HasProperty(typeId, "sheltering"));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        // Building it is making the first sheltering thing.
        RunUntil(host, () => host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);
        Assert.True(host.Milestones.IsReached("first_shelter"), "first_shelter not reached: " + string.Join(",", host.Milestones.Reached.Select(m => m.Id)));
    }

    [Fact]
    public void WhatAThingHoldsIsKeptAndASaveFromBeforeIsMeasuredFromItsPlan()
    {
        // A3232 (GWTL #54711 (1)): else every vessel of an old save would stay the same size for ever.
        var (host, port, typeId) = Invented(33);
        var events = Record(host);
        AnswerPlan(port, BoxPlan());
        RunUntil(host, () => events.Any(e => e.Kind == InventionSystem.FunctionsDerived), 200);
        var holds = host.Inventions.HoldMlOf(typeId);
        Assert.InRange(holds!.Value, 1000, 12000);
        Assert.Null(host.Inventions.HoldMlOf("flint"));
        Assert.Equal(holds, host.Inhabitants.Containers!.HoldMlOf!(typeId)); // the container rules ask the measured hollow

        var path = Path.Combine(_directory, "holds.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var state = SaveGameStore.Load(path);
        SimulationHost Load(SaveState from) => StateCodec.Restore(
            new SimulationHostFactory(ContentSet.Load(EagerContent.Value), ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "decider", "settings.json"))), new ReplayDecisionPort(host.Decisions.Log), "de", new ReplayJobPort(host.Inventions.Log)),
            from);
        Assert.Equal(host.World.StateHash(), Load(state).World.StateHash());

        var before = state.Inventions! with { Inventions = [.. state.Inventions.Inventions.Select(r => r with { Derived = r.Derived! with { HoldMl = null } })] };
        var old = Load(state with { Inventions = before });
        Assert.Equal(holds, old.Inventions.HoldMlOf(typeId));
        Assert.Equal(host.World.StateHash(), old.World.StateHash());

        // Without its plan nothing can be measured, and nothing is made up.
        var lost = Load(state with { Inventions = before with { Builds = [] } });
        Assert.Null(lost.Inventions.HoldMlOf(typeId));
    }

    [Fact]
    public void AWorldOfTheOldLawsMeasuresNoPlan()
    {
        var (host, port, typeId) = Invented(32);
        host.UseLaws(0);
        var events = Record(host);
        AnswerPlan(port, HutPlan());
        RunUntil(host, () => events.Any(e => e.Kind == InventionSystem.BuildPlanned), 200);
        Assert.DoesNotContain(events, e => e.Kind == InventionSystem.FunctionsDerived);
        Assert.False(host.Types.HasProperty(typeId, "sheltering"));
        Assert.Null(host.Inventions.Records.Single(r => r.TypeId == typeId).Derived);
    }

    /// <summary>An open box 0.3 x 0.2 x 0.3 m with walls of 3 cm.</summary>
    private static BuildPlan BoxPlan()
    {
        const double X = 0.3, Y = 0.2, W = 0.03;
        var kit = Content.Value.Inventions.Build.Kit;
        BuildPart Part(double x, double y, double z, double px, double py, double pz, int step) => new()
        {
            Shape = "plank",
            SizeM = new SizeM2 { X = x, Y = y, Z = z },
            PositionM = new PositionM { X = px, Y = py, Z = pz },
            RotationYDeg = 0,
            Material = step == 1 ? NearbyTypes[0] : NearbyTypes[^1],
            Color = kit.Colors.First().Id,
            Step = step,
        };
        return new BuildPlan
        {
            Parts =
            [
                Part(X, W, X, 0, W / 2, 0, 1),
                Part(X, Y, W, 0, Y / 2, (-X / 2) + (W / 2), 1),
                Part(X, Y, W, 0, Y / 2, (X / 2) - (W / 2), 1),
                Part(W, Y, X, (-X / 2) + (W / 2), Y / 2, 0, 2),
                Part(W, Y, X, (X / 2) - (W / 2), Y / 2, 0, 2),
            ],
        };
    }

    /// <summary>A hut 1.4 x 1.2 x 1.4 m: four walls of the invention's material with a door in front (step 1), a roof of its step material (step 2).</summary>
    private static BuildPlan HutPlan()
    {
        const double X = 1.4, Y = 1.2, Z = 1.4, W = 0.06, Door = 0.6;
        var kit = Content.Value.Inventions.Build.Kit;
        BuildPart Part(double x, double y, double z, double px, double py, double pz, int step) => new()
        {
            Shape = "plank",
            SizeM = new SizeM2 { X = x, Y = y, Z = z },
            PositionM = new PositionM { X = px, Y = py, Z = pz },
            RotationYDeg = 0,
            Material = step == 1 ? NearbyTypes[0] : NearbyTypes[^1],
            Color = kit.Colors.First().Id,
            Step = step,
        };
        var side = (X - Door) / 2;
        return new BuildPlan
        {
            Parts =
            [
                Part(side, Y, W, (-X / 2) + (side / 2), Y / 2, (-Z / 2) + (W / 2), 1),
                Part(side, Y, W, (X / 2) - (side / 2), Y / 2, (-Z / 2) + (W / 2), 1),
                Part(X, Y, W, 0, Y / 2, (Z / 2) - (W / 2), 1),
                Part(W, Y, Z, (-X / 2) + (W / 2), Y / 2, 0, 1),
                Part(W, Y, Z, (X / 2) - (W / 2), Y / 2, 0, 1),
                Part(X, W, Z, 0, Y + (W / 2), 0, 2),
            ],
        };
    }

    /// <summary>A copy of the building content whose shelter needs far more room than the hut has (limits changed after the save).</summary>
    private string StrictContent()
    {
        var target = Path.Combine(_directory, "strict-content");
        foreach (var file in Directory.EnumerateFiles(EagerContent.Value, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(EagerContent.Value, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(target, "invention", "base_functions.json");
        var data = JsonNode.Parse(File.ReadAllText(path))!;
        data["derive"]!["room_sitting_mm"] = new JsonArray(3000, 3000, 3000);
        data["derive"]!["room_lying_mm"] = new JsonArray(3000, 3000, 3000);
        File.WriteAllText(path, data.ToJsonString());
        return target;
    }
}
