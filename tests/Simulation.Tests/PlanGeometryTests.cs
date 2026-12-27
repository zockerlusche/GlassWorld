using System.Collections.Frozen;
using System.Diagnostics;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inventions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3206 (D4694 Nr. 2, GWTL #54200/#54204): what a built thing can do comes from its plan's geometry, mass and materials,
/// measured by the core - never from a shape name or from what the AI says it is for. The base-function data of the
/// repository with test materials: wood (light, burnable), stone (heavy, hard), sealed stone (heavy, hard, waterproof),
/// grass (light, soft, fibrous), flax (fibrous, neither soft nor burnable) and one without a density.
/// </summary>
[Collection(MeasuringTime.Name)]
public sealed class PlanGeometryTests
{
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(TestData.Root, "content")));

    [Fact]
    public void TheReachMatchesTheContractsTestVectors()
    {
        // A3267 (GWTL #55667): the plan check measures what is rastered and drawn; the AI service gives the same spans.
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "testvectors", "plan-extent.json")));
        var vectors = file.RootElement.GetProperty("vectors").EnumerateArray().ToList();
        Assert.NotEmpty(vectors);
        foreach (var vector in vectors)
        {
            var reaches = vector.GetProperty("parts").EnumerateArray()
                .Select(p => PlanGeometry.ReachMm(System.Text.Json.JsonSerializer.Deserialize<BuildPart>(p.GetRawText())!)).ToList();
            var span = vector.GetProperty("span_mm");
            var description = vector.GetProperty("description").GetString();
            Assert.True(span.GetProperty("x").GetInt64() == reaches.Max(r => r.X + r.ReachX) - reaches.Min(r => r.X - r.ReachX), description);
            Assert.True(span.GetProperty("y").GetInt64() == reaches.Max(r => r.Y + r.ReachY) - reaches.Min(r => r.Y - r.ReachY), description);
            Assert.True(span.GetProperty("z").GetInt64() == reaches.Max(r => r.Z + r.ReachZ) - reaches.Min(r => r.Z - r.ReachZ), description);
        }
    }

    [Fact]
    public void TheLoosePartsMatchTheContractsTestVectors()
    {
        // A3320 (D4916): the AI service tells the builder which parts hang in the air; never about a plan this finds all joined.
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "testvectors", "loose-parts.json")));
        var settings = Derivation.Settings;
        var types = Content.Value.Objects;
        var vectors = file.RootElement.GetProperty("vectors").EnumerateArray().ToList();
        Assert.NotEmpty(vectors);
        foreach (var vector in vectors)
        {
            var parts = vector.GetProperty("parts").EnumerateArray().Select(p => System.Text.Json.JsonSerializer.Deserialize<BuildPart>(p.GetRawText())!).ToList();
            var (_, loose, _, _) = PlanGeometry.Of(new BuildPlan { Parts = parts }, settings)
                .Bearing(i => types.Contains(parts[i].Material) && types.Params(parts[i].Material).Fluid == true, settings.ContactMm);
            Assert.True(vector.GetProperty("core_loose").GetInt32() == loose, vector.GetProperty("description").GetString() + ": " + loose);
            Assert.True(loose > 0 || vector.GetProperty("service_names").GetArrayLength() == 0, vector.GetProperty("description").GetString());
        }
    }

    private static readonly Dictionary<string, (string[] Properties, int? Density)> Materials = new(StringComparer.Ordinal)
    {
        ["wood"] = (["burnable", "building_material"], 600),
        ["stone"] = (["stone", "hard"], 2600),
        ["sealed_stone"] = (["stone", "hard", "waterproof"], 2600),
        ["grass"] = (["soft", "fibrous", "burnable"], 300),
        ["flax"] = (["fibrous", "braidable"], 500),
        ["mystery"] = (["hard"], null),
        ["water"] = (["water", "drinkable"], null),
    };

    // A3206 2b: of the test materials only water flows.
    private static bool Flowing(string material) => material == "water";

    private static FunctionDerivation Derivation => Content.Value.Inventions.Derivation!;

    [Fact]
    public void AMassiveBlockIsNoShelterAHutWithADoorIsOneAndNotWithoutItOrWithOnlyAGap()
    {
        Assert.DoesNotContain("sheltering", Give(new BuildPlan { Parts = [Part("box", "stone", 2, 1.5, 2, 0, 0.75, 0)] }));
        Assert.Contains("sheltering", Give(Hut(doorM: 0.7)));
        Assert.DoesNotContain("sheltering", Give(Hut(doorM: 0)));
        Assert.DoesNotContain("sheltering", Give(Hut(doorM: 0.03)));
    }

    [Fact]
    public void ARingFloatsOnlyByItsOwnDensityAHollowWoodenHullFloatsAndCarriesAMassiveStoneHullDoesNot()
    {
        // A ring has no bottom: its inside displaces nothing and holds nothing.
        Assert.Contains("floats", Give(new BuildPlan { Parts = [Part("ring", "wood", 1.2, 0.2, 1.2, 0, 0.1, 0)] }));
        Assert.DoesNotContain("floats", Give(new BuildPlan { Parts = [Part("ring", "sealed_stone", 1.2, 0.2, 1.2, 0, 0.1, 0)] }));
        Assert.DoesNotContain("container", Give(new BuildPlan { Parts = [Part("ring", "sealed_stone", 1.2, 0.2, 1.2, 0, 0.1, 0)] }));

        var raft = Give(new BuildPlan { Parts = [Part("box", "wood", 2, 0.4, 1.2, 0, 0.2, 0)] });
        Assert.Contains("floats", raft);
        Assert.Contains("carries", raft);
        Assert.DoesNotContain("floats", Give(new BuildPlan { Parts = [Part("box", "stone", 2, 0.4, 1.2, 0, 0.2, 0)] }));

        // A thin-walled stone hull floats when it is tight (its hollow counts), not when it lets water in.
        Assert.Contains("floats", Give(Box("sealed_stone", 1.6, 0.6, 1.2, 0.03, top: false)));
        Assert.DoesNotContain("floats", Give(Box("stone", 1.6, 0.6, 1.2, 0.03, top: false)));
    }

    [Fact]
    public void ALowLeanToOpenInFrontShelters_TheSameMeasureSolidDoesNot()
    {
        // GWTL #54287 (3): the lying room (0.45 m high) is reached through an opening lower than itself.
        Assert.Contains("sheltering", Give(new BuildPlan
        {
            Parts =
            [
                Part("plank", "wood", 2.0, 0.02, 1.0, 0, 0.59, 0),
                Part("plank", "wood", 2.0, 0.58, 0.02, 0, 0.29, 0.49),
                Part("plank", "wood", 0.02, 0.58, 1.0, -0.99, 0.29, 0),
                Part("plank", "wood", 0.02, 0.58, 1.0, 0.99, 0.29, 0),
            ],
        }));
        Assert.DoesNotContain("sheltering", Give(new BuildPlan { Parts = [Part("box", "wood", 2.0, 0.6, 1.0, 0, 0.3, 0)] }));
    }

    [Fact]
    public void ARoomSmallerThanTheEntranceIsADataError()
    {
        var path = Path.Combine(TestData.Root, "content", "invention", "base_functions.json");
        var data = System.Text.Json.JsonSerializer.Deserialize<InventionBaseFunctions>(File.ReadAllText(path))!;
        data.Derive!.EntranceMm = [500, 500];
        var error = Assert.Throws<InvalidDataException>(() => FunctionDerivation.Of(data, Content.Value.Objects.PropertyVocabulary));
        Assert.Contains("room_lying_mm", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AThinWidePlateDoesNotCarryAThickRaftDoes()
    {
        // GWTL #54287 (4): 3 x 3 m wood 1 cm thick lifts 36 kg over its weight, less than one inhabitant.
        Assert.DoesNotContain("carries", Give(new BuildPlan { Parts = [Part("plank", "wood", 3.0, 0.01, 3.0, 0, 0.005, 0)] }));
        Assert.Contains("carries", Give(new BuildPlan { Parts = [Part("box", "wood", 2, 0.4, 1.2, 0, 0.2, 0)] }));
    }

    [Fact]
    public void ABoxClosedAllRoundIsNoContainerButFloatsByItsHollow()
    {
        // GWTL #54287 (5): nothing can be put in; its tight hollow still displaces water.
        var closed = Give(Box("sealed_stone", 0.5, 0.3, 0.4, 0.01, top: true));
        Assert.DoesNotContain("container", closed);
        Assert.Contains("floats", closed);
    }

    [Fact]
    public void ACupOfPlanksAndASmallBowlHoldWater()
    {
        // GWTL #54287 (2): a drinking cup of 8 x 10 cm with 1 cm walls and an open hemisphere of 12 x 6 cm.
        Assert.Contains("container", Give(Box("wood", 0.08, 0.10, 0.08, 0.01, top: false)));
        Assert.Contains("container", Give(new BuildPlan { Parts = [Part("hemisphere_open", "wood", 0.12, 0.06, 0.12, 0, 0.03, 0)] }));
    }

    [Fact]
    public void AFlaxMatDoesNotDigAndAFlaxRingEnclosesNoFire()
    {
        // GWTL #54287 (1): fibrous is neither soft nor burnable - the data name it for tips and fire walls.
        Assert.DoesNotContain("digs", Give(new BuildPlan { Parts = [Part("plank", "flax", 0.25, 0.02, 0.35, 0, 0.01, 0)] }));
        Assert.DoesNotContain("encloses_fire", Give(new BuildPlan { Parts = [Part("ring", "flax", 0.8, 0.3, 0.8, 0, 0.15, 0)] }));
    }

    [Fact]
    public void TwoOverlappingWoodenPlanksFloat()
    {
        // GWTL #54204 point 2: mass and displacement on the same basis - a cell two parts share counts once in both.
        var plan = new BuildPlan { Parts = [Part("plank", "wood", 1.0, 0.1, 0.4, 0, 0.05, 0), Part("plank", "wood", 1.0, 0.1, 0.4, 0.2, 0.05, 0)] };
        Assert.Contains("floats", Give(plan));
    }

    [Fact]
    public void ABoxOfFivePlanksAndABasketHoldSomethingABoxOpenAtTheBottomDoesNot()
    {
        Assert.Contains("container", Give(Box("wood", 0.5, 0.3, 0.4, 0.02, top: false)));
        Assert.Contains("container", Give(new BuildPlan { Parts = [Part("hemisphere_open", "grass", 0.4, 0.2, 0.4, 0, 0.1, 0)] }));
        Assert.DoesNotContain("container", Give(Box("wood", 0.5, 0.3, 0.4, 0.02, top: true, bottom: false)));
    }

    [Fact]
    public void AHollowTowerOpenAtTheBottomAndTheTopDrawsAirAClosedOneDoesNotAStoneRingEnclosesFireAWoodenOneDoesNot()
    {
        Assert.Contains("draws_air", Give(Tower("stone", raised: true, cap: false)));
        Assert.DoesNotContain("draws_air", Give(Tower("stone", raised: false, cap: false)));
        Assert.DoesNotContain("draws_air", Give(Tower("stone", raised: true, cap: true)));
        Assert.Contains("encloses_fire", Give(Tower("stone", raised: false, cap: false)));

        Assert.Contains("encloses_fire", Give(new BuildPlan { Parts = [Part("ring", "stone", 0.8, 0.3, 0.8, 0, 0.15, 0)] }));
        Assert.DoesNotContain("encloses_fire", Give(new BuildPlan { Parts = [Part("ring", "wood", 0.8, 0.3, 0.8, 0, 0.15, 0)] }));
    }

    [Fact]
    public void APointedStickAndASharpPlateDigWithoutAHandlePartAThickLogAndAGrassBundleDoNot()
    {
        Assert.Contains("digs", Give(new BuildPlan { Parts = [Part("cone", "wood", 0.05, 1.0, 0.05, 0, 0.5, 0)] }));
        Assert.Contains("digs", Give(new BuildPlan { Parts = [Part("plank", "stone", 0.25, 0.02, 0.35, 0, 0.01, 0)] }));
        Assert.DoesNotContain("digs", Give(new BuildPlan { Parts = [Part("cylinder", "wood", 0.3, 1.0, 0.3, 0, 0.5, 0)] }));
        Assert.DoesNotContain("digs", Give(new BuildPlan { Parts = [Part("cone", "grass", 0.05, 1.0, 0.05, 0, 0.5, 0)] }));
    }

    [Fact]
    public void ALongWoodenPoleReachesUpAShortAThickAndAGrassOneDoNot()
    {
        // A3321 (GWTL #58373): inventions count by their measure and material, no list of things.
        Assert.Contains("reaches_up", Give(new BuildPlan { Parts = [Part("cylinder", "wood", 0.05, 2.0, 0.05, 0, 1.0, 0)] }));
        Assert.DoesNotContain("reaches_up", Give(new BuildPlan { Parts = [Part("cylinder", "wood", 0.05, 0.5, 0.05, 0, 0.25, 0)] }));
        Assert.DoesNotContain("reaches_up", Give(new BuildPlan { Parts = [Part("cylinder", "wood", 0.3, 2.0, 0.3, 0, 1.0, 0)] }));
        Assert.DoesNotContain("reaches_up", Give(new BuildPlan { Parts = [Part("cylinder", "grass", 0.05, 2.0, 0.05, 0, 1.0, 0)] }));
    }

    [Fact]
    public void WithoutADensityThereIsNoStatementAboutFloatingAndTheNoteSaysWhy()
    {
        var derived = Derive(new BuildPlan { Parts = [Part("box", "mystery", 1, 0.3, 1, 0, 0.15, 0)] });
        Assert.DoesNotContain("floats", derived.Granted);
        Assert.Null(derived.DensityPermille);
        Assert.Contains("carry_on_water:no_density", derived.Notes);
    }

    [Fact]
    public void ATurnAboutYGivesTheSameRasterOnTheTableAndAQuarterTurnSwapsTheSides()
    {
        var settings = Derivation.Settings;
        var straight = PlanGeometry.Of(new BuildPlan { Parts = [Part("plank", "wood", 1.0, 0.1, 0.3, 0, 0.05, 0)] }, settings);
        var quarter = PlanGeometry.Of(new BuildPlan { Parts = [Part("plank", "wood", 1.0, 0.1, 0.3, 0, 0.05, 0, turn: 90)] }, settings);
        Assert.Equal(straight.SolidCells, quarter.SolidCells);
        Assert.Equal((straight.Nx, straight.Nz), (quarter.Nz, quarter.Nx));

        // An odd angle twice gives the same cells (integers and a table, no platform rounding).
        var odd = PlanGeometry.Of(new BuildPlan { Parts = [Part("plank", "wood", 1.0, 0.1, 0.3, 0, 0.05, 0, turn: 37)] }, settings);
        var again = PlanGeometry.Of(new BuildPlan { Parts = [Part("plank", "wood", 1.0, 0.1, 0.3, 0, 0.05, 0, turn: 37.2)] }, settings);
        Assert.Equal(odd.SolidCells, again.SolidCells);
        Assert.InRange(odd.SolidCells, straight.SolidCells * 9 / 10, straight.SolidCells * 11 / 10);
    }

    [Fact]
    public void TheLargestAllowedPlanIsMeasuredQuickly()
    {
        // GWTL #54204: time per plan for the largest allowed plan (max size, max parts) - every measure at once.
        var limits = Content.Value.Inventions.Settings.Limits;
        var size = limits.MaxSizeM;
        var parts = Enumerable.Range(0, Math.Min(limits.MaxParts, Content.Value.Inventions.Build.Kit.MaxParts))
            .Select(i => Part(i % 2 == 0 ? "plank" : "ring", "wood", size, 0.05, size, 0, (0.05 * i) + 0.025, 0, turn: 15 * i))
            .ToList();
        parts.Add(Part("box", "stone", size, size, size / 10, 0, size / 2, (size / 2) - (size / 20)));
        var plan = new BuildPlan { Parts = parts };
        Derive(plan);
        var (watch, cpu) = Timed(() => Derive(plan));
        // Once per accepted plan, so a few seconds on a slow debug build are still far below a building's hours. The limit is
        // on the processor time of this process (the class runs alone, GWTL #55583): the work, not the machine's load.
        Assert.True(cpu < 5000, $"measuring took {cpu:0} ms of processor time ({watch:0} ms on the clock)");

        // A thing of half a metre: the smallest cell (5 mm) at its most cells per edge (GWTL #54287 (2)).
        var half = new BuildPlan { Parts = [.. parts.Take(parts.Count - 1).Select(p => Part(p.Shape, "wood", 0.5, 0.01, 0.5, 0, p.PositionM.Y / 10, 0, p.RotationYDeg)), Part("box", "stone", 0.5, 0.5, 0.05, 0, 0.25, 0.225)] };
        Derive(half);
        var (halfWatch, halfCpu) = Timed(() => Derive(half));
        Assert.True(halfCpu < 5000, $"measuring took {halfCpu:0} ms of processor time ({halfWatch:0} ms on the clock)");
        if (Environment.GetEnvironmentVariable("GLASSWORLD_PLAN_REPORT") is { Length: > 0 } spec)
        {
            File.WriteAllText(spec.Split(';')[1] + ".largest.txt", $"largest plan: {parts.Count} parts, {size} m, {watch:0.0} ms clock, {cpu:0.0} ms processor; 0.5 m plan: {half.Parts.Count} parts, cell {PlanGeometry.Of(half, Derivation.Settings).CellMm} mm, {halfWatch:0.0} ms clock, {halfCpu:0.0} ms processor\n");
        }
    }

    [Fact]
    public void AReportOfWhatGivenPlansGetIsWrittenWhenAskedFor()
    {
        // For the review (GWTL #54204): with GLASSWORLD_PLAN_REPORT=in.json;out.md the plans of in.json (world, type, name,
        // purpose, plan) are measured with the repository's data and a table written; without it this test does nothing.
        if (Environment.GetEnvironmentVariable("GLASSWORLD_PLAN_REPORT") is not { Length: > 0 } spec)
        {
            return;
        }

        var files = spec.Split(';');
        var objects = Content.Value.Objects;
        var times = new List<double>();
        var lines = new List<string> { "| Welt | Ding (Zweck) | Teile | Formen | Stoffe | gegeben | Dichte ‰ | Hinweis | ms |", "|---|---|---|---|---|---|---|---|---|" };
        foreach (var entry in System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(files[0]))!.AsArray())
        {
            // A failed answer (no valid plan after its tries, L12085, GWTL #55661): a row 'kein Plan' - it counts as not met.
            if (entry!["plan"] is not { } given)
            {
                lines.Add($"| {entry["world"]} | {entry["name"]} ({entry["purpose"]}) | – | – | – | kein Plan | – | {entry["error"]} | – |");
                continue;
            }

            var plan = System.Text.Json.JsonSerializer.Deserialize<BuildPlan>(given.ToJsonString())!;
            var watch = Stopwatch.StartNew();
            var derived = Derivation.Derive(
                plan,
                t => objects.Contains(t) ? objects.TrueProperties(t) : FrozenSet<string>.Empty,
                t => objects.Contains(t) ? objects.Params(t).DensityPermille : null,
                t => objects.Contains(t) && objects.Params(t).Fluid == true);
            watch.Stop();
            var shapes = string.Join(" ", plan.Parts.Select(p => p.Shape).Distinct().Order(StringComparer.Ordinal));
            var stuff = string.Join(" ", plan.Parts.Select(p => p.Material).Distinct().Order(StringComparer.Ordinal));
            lines.Add($"| {entry["world"]} | {entry["name"]} ({entry["purpose"]}) | {plan.Parts.Count} | {shapes} | {stuff} | {(derived.Granted.Count > 0 ? string.Join(" ", derived.Granted) : "–")} | {derived.DensityPermille?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "–"} | {string.Join(" ", derived.Notes)} | {watch.Elapsed.TotalMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} |");
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        // GWTL #55583: how long measuring an ordinary plan takes (the first plan pays for the warm-up and is left out).
        var sorted = times.Skip(1).Order().ToList();
        if (sorted.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Messzeit je Plan ohne den ersten ({sorted.Count}): Median {sorted[sorted.Count / 2]:0.0} ms, p95 {sorted[(int)(sorted.Count * 0.95)]:0.0} ms, groesster {sorted[^1]:0.0} ms."));
        }

        File.WriteAllLines(files[1], lines);
    }

    [Fact]
    public void AnOpenTubeAndAnOpenBoxHoldWaterAndTurnedDownTheyHoldNothing()
    {
        // A3206 (D4714): the kit's open shapes are measured like any shape - from the raster, never from their names.
        Assert.Contains("container", Give(new BuildPlan { Parts = [Part("tube_open", "wood", 0.1, 0.12, 0.1, 0, 0.06, 0)] }));
        Assert.Contains("container", Give(new BuildPlan { Parts = [Part("box_open", "wood", 0.3, 0.2, 0.3, 0, 0.1, 0)] }));
        Assert.DoesNotContain("container", Give(new BuildPlan { Parts = [Opened(Part("tube_open", "wood", 0.1, 0.12, 0.1, 0, 0.06, 0), BuildPartOpenTo.Down)] }));
        Assert.DoesNotContain("container", Give(new BuildPlan { Parts = [Opened(Part("box_open", "wood", 0.3, 0.2, 0.3, 0, 0.1, 0), BuildPartOpenTo.Side)] }));
    }

    [Fact]
    public void AnOpenBoxOpenToTheSideIsAShelterTurnedDownItIsNot()
    {
        // GWTL #54606 (1): floor, roof and three walls - the simplest shelter; the same box open below has no way in.
        Assert.Contains("sheltering", Give(new BuildPlan { Parts = [Opened(Part("box_open", "wood", 1.4, 1.2, 1.4, 0, 0.6, 0), BuildPartOpenTo.Side)] }));
        Assert.DoesNotContain("sheltering", Give(new BuildPlan { Parts = [Opened(Part("box_open", "wood", 1.4, 1.2, 1.4, 0, 0.6, 0), BuildPartOpenTo.Down)] }));
    }

    [Fact]
    public void AThinWallNeverBecomesAHoleInALargeBuild()
    {
        // GWTL #54606 (5): the raster draws a wall at least two cells thick (about 6 cm at 3 m) though the plan says
        // 5 mm, so the wall holds; mass and volume take the true wall.
        var thin = Opened(Part("tube_open", "wood", 1.2, 3, 1.2, 0, 1.5, 0), BuildPartOpenTo.Up);
        thin.WallM = 0.005;
        var geometry = PlanGeometry.Of(new BuildPlan { Parts = [thin] }, Derivation.Settings);
        Assert.Contains(geometry.Held(_ => true), h => h.OpenTop);
        var thick = Opened(Part("tube_open", "wood", 1.2, 3, 1.2, 0, 1.5, 0), BuildPartOpenTo.Up);
        thick.WallM = 0.1;
        Assert.True(PlanGeometry.Of(new BuildPlan { Parts = [thick] }, Derivation.Settings).SolidMm3 > geometry.SolidMm3);
    }

    [Fact]
    public void ARoofHangingAboveTheWallsDoesNothingOneTouchingThemWithinTheGapShelters()
    {
        // A3206 2b (GWTL #54907 Nr. 3): a part counts only where touching parts join it to the ground - the roof rests on
        // the walls, the walls on the ground. The plan stays valid; the thing just has no roof.
        var hanging = Derive(Hut(doorM: 0.7, roofGapM: 0.3));
        Assert.DoesNotContain("sheltering", hanging.Granted);
        Assert.Contains("parts:loose=1", hanging.Notes);
        var resting = Derive(Hut(doorM: 0.7, roofGapM: 0.01));
        Assert.Contains("sheltering", resting.Granted);
        Assert.DoesNotContain(resting.Notes, n => n.StartsWith("parts:", StringComparison.Ordinal));

        // A whole hut planned half a metre above the ground rests on its lowest part: nothing hangs.
        var lifted = Hut(doorM: 0.7);
        foreach (var part in lifted.Parts)
        {
            part.PositionM = new PositionM { X = part.PositionM.X, Y = part.PositionM.Y + 0.5, Z = part.PositionM.Z };
        }

        Assert.Contains("sheltering", Give(lifted));
    }

    [Fact]
    public void AStickHeldInTheAirBesideABlockIsLeftOutOneLeaningOnTheBlockCounts()
    {
        // A pole half a metre above the ground and away from the block touches nothing; the same pole against the block's
        // side, off the ground, rests on it.
        static BuildPlan Plan(double poleX, double poleBottomM) => new()
        {
            Parts = [Part("box", "stone", 0.4, 0.4, 0.4, 0, 0.2, 0), Part("cylinder", "wood", 0.03, 1.2, 0.03, poleX, poleBottomM + 0.6, 0)],
        };
        Assert.Contains("parts:loose=1", Derive(Plan(1.0, 0.5)).Notes);
        Assert.DoesNotContain(Derive(Plan(0.215, 0.1)).Notes, n => n.StartsWith("parts:", StringComparison.Ordinal));
    }

    [Fact]
    public void APartInsideAnotherStillCountsWithItsMaterial()
    {
        // A stone wrapped in grass has no cell of its own (the grass, first in the plan, owns them) - it is not left out,
        // so the bundle is not all soft and not worn.
        Assert.Contains("wearable", Give(new BuildPlan { Parts = [Part("box", "grass", 0.3, 0.05, 0.3, 0, 0.025, 0), Part("box", "grass", 0.1, 0.02, 0.1, 0, 0.025, 0)] }));
        Assert.DoesNotContain("wearable", Give(new BuildPlan { Parts = [Part("box", "grass", 0.3, 0.05, 0.3, 0, 0.025, 0), Part("box", "stone", 0.1, 0.02, 0.1, 0, 0.025, 0)] }));
    }

    [Fact]
    public void WaterInAPlanBearsNothingABowlOfWaterHoldsNothingAWoodenBowlWithWaterInItStillHoldsAndFloats()
    {
        // A3206 2b (GWTL #54910, #54915): a flowing part is no wall and bears nothing - it is left out, mass included.
        var water = Derive(new BuildPlan { Parts = [Part("box_open", "water", 0.3, 0.2, 0.3, 0, 0.1, 0)] });
        Assert.Empty(water.Granted);
        Assert.Contains("parts:fluid=1", water.Notes);

        // The water inside a wooden bowl: the bowl still holds, and the water (no density) no longer hides its floating.
        var filled = Derive(new BuildPlan { Parts = [Part("box_open", "wood", 0.3, 0.2, 0.3, 0, 0.1, 0), Part("box", "water", 0.2, 0.1, 0.2, 0, 0.1, 0)] });
        Assert.Contains("container", filled.Granted);
        Assert.Contains("floats", filled.Granted);
        Assert.Contains("parts:fluid=1", filled.Notes);
        Assert.DoesNotContain(filled.Notes, n => n.EndsWith(":no_density", StringComparison.Ordinal));

        // A roof on walls of water hangs once the water is left out.
        var watery = Hut(doorM: 0.7);
        foreach (var wall in watery.Parts.Take(watery.Parts.Count - 1))
        {
            wall.Material = "water";
        }

        var hut = Derive(watery);
        Assert.DoesNotContain("sheltering", hut.Granted);
        Assert.Contains("parts:fluid=5", hut.Notes);
    }

    [Fact]
    public void AMaterialFlowsByItsDataAChangedThingLikeWhatItWasMadeFromAnInventedOneOnlyWhenAllItIsMadeOfFlows()
    {
        // GWTL #54915: a physical value next to the density, never a property in the vocabulary.
        var data = new Dictionary<string, bool>(StringComparer.Ordinal) { ["spring_water"] = true, ["milk"] = true, ["clay"] = false };
        var made = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["broth"] = ["spring_water", "milk"],
            ["mud"] = ["spring_water", "clay"],
            ["soup"] = ["broth", "milk"],
        };
        var roots = new Dictionary<string, string>(StringComparer.Ordinal) { ["warm_water"] = "spring_water" };
        bool Flows(string type) => FunctionDerivation.Flows(
            type,
            t => made.TryGetValue(t, out var m) ? m : null,
            t => data.TryGetValue(t, out var f) ? f : null,
            t => roots.GetValueOrDefault(t));
        Assert.True(Flows("spring_water"));
        Assert.False(Flows("clay"));
        Assert.True(Flows("warm_water"));
        Assert.True(Flows("broth"));
        Assert.False(Flows("mud"));
        Assert.True(Flows("soup"));
        Assert.False(Flows("unknown"));

        // The repository's water and milk flow; what is scooped into a container still does; clay and stone do not.
        var objects = Content.Value.Objects;
        foreach (var type in new[] { "spring_water", "waterhole", "sea_water", "milk", "scooped_water", "scooped_sea_water" })
        {
            Assert.True(objects.Params(type).Fluid == true, type);
        }

        Assert.NotEqual(true, objects.Params("clay").Fluid);
        Assert.NotEqual(true, objects.Params("flint").Fluid);
    }

    private static BuildPart Opened(BuildPart part, BuildPartOpenTo side)
    {
        part.OpenTo = side;
        return part;
    }

    /// <summary>The time an action takes: on the clock and in processor time of this process (ms).</summary>
    private static (double Clock, double Processor) Timed(Action action)
    {
        using var self = Process.GetCurrentProcess();
        var before = self.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        action();
        watch.Stop();
        self.Refresh();
        return (watch.Elapsed.TotalMilliseconds, (self.TotalProcessorTime - before).TotalMilliseconds);
    }

    [Fact]
    public void WhatAThingHoldsIsMeasuredInMillilitresAndTheSameWhenMeasuredAlone()
    {
        // A3232: inside 8 x 8 cm and 9 cm high above the bottom; with a lid, without a bottom or as a slab nothing goes in.
        var cup = Box("wood", 0.10, 0.10, 0.10, 0.01, top: false);
        Assert.Equal(576, Derive(cup).HoldMl);
        var thimble = Box("wood", 0.04, 0.04, 0.04, 0.01, top: false);
        Assert.InRange(Derive(thimble).HoldMl!.Value, 1, 20);
        Assert.Equal(0, Derive(Box("wood", 0.10, 0.10, 0.10, 0.01, top: true)).HoldMl);
        Assert.Equal(0, Derive(Box("wood", 0.10, 0.10, 0.10, 0.01, top: false, bottom: false)).HoldMl);
        Assert.Equal(0, Derive(new BuildPlan { Parts = [Part("plank", "wood", 0.3, 0.05, 0.3, 0, 0.025, 0)] }).HoldMl);

        foreach (var plan in new[] { cup, thimble, Box("wood", 0.10, 0.10, 0.10, 0.01, top: true) })
        {
            Assert.Equal(Derive(plan).HoldMl, Derivation.HoldMl(plan, Flowing));
        }
    }

    [Fact]
    public void ACupForACuppedHandIsAContainerAThimbleIsNot()
    {
        // A3232 (GWTL): 0.1 l, about a cupped hand - since a small vessel gives a small sip, it need not hold a whole portion.
        var cup = Box("wood", 0.07, 0.07, 0.07, 0.01, top: false);
        Assert.InRange(Derive(cup).HoldMl!.Value, 100, 199);
        Assert.Contains("container", Give(cup));
        var thimble = Box("wood", 0.05, 0.05, 0.05, 0.01, top: false);
        Assert.InRange(Derive(thimble).HoldMl!.Value, 1, 99);
        Assert.DoesNotContain("container", Give(thimble));
    }

    private static Derived Derive(BuildPlan plan) =>
        Derivation.Derive(plan, t => Materials[t].Properties.ToFrozenSet(StringComparer.Ordinal), t => Materials[t].Density, Flowing);

    private static IReadOnlyList<string> Give(BuildPlan plan) => Derive(plan).Granted;

    private static BuildPart Part(string shape, string material, double x, double y, double z, double px, double py, double pz, double turn = 0) => new()
    {
        Shape = shape,
        SizeM = new SizeM2 { X = x, Y = y, Z = z },
        PositionM = new PositionM { X = px, Y = py, Z = pz },
        RotationYDeg = turn,
        Material = material,
        Color = "wood_light",
        Step = 1,
    };

    /// <summary>A box of planks: bottom, four walls, a lid if asked; walls of <paramref name="wall"/> metres.</summary>
    private static BuildPlan Box(string material, double x, double y, double z, double wall, bool top, bool bottom = true)
    {
        var parts = new List<BuildPart>
        {
            Part("plank", material, wall, y, z, (-x / 2) + (wall / 2), y / 2, 0),
            Part("plank", material, wall, y, z, (x / 2) - (wall / 2), y / 2, 0),
            Part("plank", material, x, y, wall, 0, y / 2, (-z / 2) + (wall / 2)),
            Part("plank", material, x, y, wall, 0, y / 2, (z / 2) - (wall / 2)),
        };
        if (bottom)
        {
            parts.Add(Part("plank", material, x, wall, z, 0, wall / 2, 0));
        }

        if (top)
        {
            parts.Add(Part("plank", material, x, wall, z, 0, y - (wall / 2), 0));
        }

        return new BuildPlan { Parts = parts };
    }

    /// <summary>
    /// A hut 2 x 1.4 x 2 m of wooden planks: four walls and a roof, a door of <paramref name="doorM"/> in the front; the roof
    /// <paramref name="roofGapM"/> above the walls.
    /// </summary>
    private static BuildPlan Hut(double doorM, double roofGapM = 0)
    {
        const double X = 2, Y = 1.4, Z = 2, W = 0.06;
        var front = doorM <= 0
            ? [Part("plank", "wood", X, Y, W, 0, Y / 2, (-Z / 2) + (W / 2))]
            : new[]
            {
                Part("plank", "wood", (X - doorM) / 2, Y, W, (-X / 2) + ((X - doorM) / 4), Y / 2, (-Z / 2) + (W / 2)),
                Part("plank", "wood", (X - doorM) / 2, Y, W, (X / 2) - ((X - doorM) / 4), Y / 2, (-Z / 2) + (W / 2)),
            };
        return new BuildPlan
        {
            Parts =
            [
                .. front,
                Part("plank", "wood", X, Y, W, 0, Y / 2, (Z / 2) - (W / 2)),
                Part("plank", "wood", W, Y, Z, (-X / 2) + (W / 2), Y / 2, 0),
                Part("plank", "wood", W, Y, Z, (X / 2) - (W / 2), Y / 2, 0),
                Part("plank", "wood", X, W, Z, 0, Y + roofGapM + (W / 2), 0),
            ],
        };
    }

    /// <summary>A square stone tower 0.6 x 1.2 x 0.6 m, open; raised on two sills (air comes in below) or on the ground; a cap or not.</summary>
    private static BuildPlan Tower(string material, bool raised, bool cap)
    {
        const double X = 0.6, H = 1.2, W = 0.08;
        var lift = raised ? 0.2 : 0;
        var parts = new List<BuildPart>
        {
            Part("plank", material, W, H, X, (-X / 2) + (W / 2), lift + (H / 2), 0),
            Part("plank", material, W, H, X, (X / 2) - (W / 2), lift + (H / 2), 0),
            Part("plank", material, X, H, W, 0, lift + (H / 2), (-X / 2) + (W / 2)),
            Part("plank", material, X, H, W, 0, lift + (H / 2), (X / 2) - (W / 2)),
        };
        if (raised)
        {
            parts.Add(Part("plank", material, W, lift, X, (-X / 2) + (W / 2), lift / 2, 0));
            parts.Add(Part("plank", material, W, lift, X, (X / 2) - (W / 2), lift / 2, 0));
        }

        if (cap)
        {
            parts.Add(Part("plank", material, X, W, X, 0, lift + H + (W / 2), 0));
        }

        return new BuildPlan { Parts = parts };
    }
}

/// <summary>
/// Tests that measure time run alone, after the parallel ones, so they measure the code and not the machine (A3208 PR B: the
/// largest plan took 9.2 s under the whole local suite and a GPU run, limit 5 s).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MeasuringTime
{
    /// <summary>The collection's name.</summary>
    public const string Name = "timing";
}
