using System.Text.Json;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Generation.Stages;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.GeoJson;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class HydrologySimulationContractTests
{
    private static readonly (int Dx, int Dy)[] Directions8 =
    [
        (1, 0), (1, 1), (0, 1), (-1, 1),
        (-1, 0), (-1, -1), (0, -1), (1, -1)
    ];

    [Fact]
    public void PriorityFloodFlowGraphIsAcyclicAndDeterministic()
    {
        var mask = CreateContinentMask(80, 48);
        var options = new MapGenerationOptions { Seed = 107 };

        var first = RunHydrology(mask, options);
        var second = RunHydrology(mask, options);

        var h1 = first.Hydrology!;
        var h2 = second.Hydrology!;

        Assert.Equal(h1.FlowDirectionsSpan.ToArray(), h2.FlowDirectionsSpan.ToArray());
        Assert.Equal(h1.HydroSurfaceMetersSpan.ToArray(), h2.HydroSurfaceMetersSpan.ToArray());
        Assert.Equal(h1.FlowAccumulationSpan.ToArray(), h2.FlowAccumulationSpan.ToArray());
        Assert.Equal(h1.Rivers.Count, h2.Rivers.Count);

        for (var i = 0; i < h1.Rivers.Count; i++)
            Assert.Equal(h1.Rivers[i].Polyline, h2.Rivers[i].Polyline);

        // Verify every cell terminates cleanly with zero cycles in the flow graph.
        var topology = first.SpatialContext.GridTopology;
        var directions = h1.FlowDirectionsSpan;
        var length = h1.Width * h1.Height;
        for (var start = 0; start < length; start++)
        {
            var current = start;
            var steps = 0;
            while (current >= 0)
            {
                var next = DownstreamIndex(current, directions[current], h1.Width, topology);
                if (next < 0)
                    break;
                current = next;
                steps++;
                Assert.True(steps < length, $"Cycle detected in flow graph starting at cell {start}.");
            }
        }
    }

    [Fact]
    public void FluvialCarvingUpdatesLandElevationSafelyAndIsIdempotentOnRegenerate()
    {
        var mask = CreateContinentMask(80, 48);
        var optionsCarving = new MapGenerationOptions
        {
            Seed = 211,
            Hydrology = new HydrologyGenerationOptions { AllowRiverCarving = true }
        };
        var optionsNoCarving = new MapGenerationOptions
        {
            Seed = 211,
            Hydrology = new HydrologyGenerationOptions { AllowRiverCarving = false }
        };

        var sessionCarved = RunHydrology(mask, optionsCarving);
        var sessionUncarved = RunHydrology(mask, optionsNoCarving);

        var carvedElevation = sessionCarved.Elevation!;
        var uncarvedElevation = sessionUncarved.Elevation!;

        var carvedLandCells = 0;
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var pt = new GridPoint(x, y);
                var zCarved = carvedElevation.GetElevation(x, y);
                var zOriginal = uncarvedElevation.GetElevation(x, y);
                if (!mask.IsLand(pt) || uncarvedElevation.HasWaterSurface(x, y))
                {
                    // Ocean and lakes must not be altered by fluvial valley carving.
                    Assert.Equal(zOriginal, zCarved);
                    continue;
                }

                // Pure valley incision: land never rises above pre-carving elevation and stays above sea level.
                Assert.True(zCarved <= zOriginal + 1e-6);
                Assert.True(zCarved >= 0.99);
                if (zOriginal - zCarved > 1.0)
                    carvedLandCells++;
            }
        }

        Assert.True(carvedLandCells > 0, "Expected fluvial erosion to carve visible valleys into land elevation.");

        // Re-running GenerateHydrologyStage on the same session must be strictly idempotent (no double carving).
        var firstCarvedSnapshot = carvedElevation.ElevationMetersSpan.ToArray();
        sessionCarved.Regenerate(MapDataKeys.Hydrology);
        Assert.Equal(firstCarvedSnapshot, sessionCarved.Elevation!.ElevationMetersSpan.ToArray());
    }

    [Fact]
    public void ExportedRiverPolylinesAreSelfSimpleSmoothAndFreeOfSawtoothSpikes()
    {
        var mask = CreateContinentMask(96, 56);
        var session = RunHydrology(mask, new MapGenerationOptions { Seed = 307 });
        var hydrology = session.Hydrology!;
        var topology = session.SpatialContext.GridTopology;

        Assert.NotEmpty(hydrology.Rivers);

        using var json = JsonDocument.Parse(RiverJsonWriter.Write(hydrology));
        var quality = json.RootElement.GetProperty("Quality");
        Assert.Equal(0, quality.GetProperty("SelfCrossingRiverCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("SelfCrossingPolylineCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("DuplicateRiverCellCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("CrossingRiverEdgeCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("PolylineCrossingCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("DetachedRiverCount").GetInt32());

        foreach (var river in hydrology.Rivers)
        {
            Assert.True(river.Cells.Count >= 2);
            Assert.True(river.Polyline.Count >= 2);

            // Check that consecutive turning angles along the polyline are smooth (no >75 deg sawtooth teeth).
            var severeSharpTurns = 0;
            for (var i = 1; i < river.Polyline.Count - 1; i++)
            {
                var a = river.Polyline[i - 1];
                var b = river.Polyline[i];
                var c = river.Polyline[i + 1];
                var ax = GridTopologyMath.WrappedDeltaX(topology, b.X - a.X);
                var ay = b.Y - a.Y;
                var bx = GridTopologyMath.WrappedDeltaX(topology, c.X - b.X);
                var by = c.Y - b.Y;
                var la = Math.Sqrt(ax * ax + ay * ay);
                var lb = Math.Sqrt(bx * bx + by * by);
                if (la <= 1e-6 || lb <= 1e-6)
                    continue;

                var cos = Math.Clamp((ax * bx + ay * by) / (la * lb), -1.0, 1.0);
                var angleDeg = Math.Acos(cos) * 180.0 / Math.PI;
                if (angleDeg > 75.0)
                    severeSharpTurns++;
            }

            Assert.Equal(0, severeSharpTurns);
        }

        // Parent-child links must form an acyclic forest (no mutual parent cycles).
        var parentById = hydrology.Rivers.ToDictionary(r => r.Id, r => r.ParentRiverId);
        foreach (var river in hydrology.Rivers)
        {
            var seen = new HashSet<int> { river.Id };
            var curr = river.ParentRiverId;
            while (curr.HasValue)
            {
                Assert.True(seen.Add(curr.Value), $"Cycle detected in ParentRiverId chain for river {river.Id}.");
                curr = parentById.GetValueOrDefault(curr.Value);
            }
        }
    }

    [Fact]
    public void MeanderStrengthProducesMoreSinuousPlainRiversWhileStayingBoundedInSteepCanyons()
    {
        const int width = 72;
        const int height = 36;

        // Build a synthetic peninsula sloping east into an ocean strip on the right edge (x >= 66).
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < 66; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);

        // Flat alluvial plain sloping gently east into the ocean.
        var plainHeights = new double[width * height];
        var plainClasses = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x >= 66)
                {
                    plainHeights[idx] = -20.0;
                    plainClasses[idx] = (byte)TerrainClassKind.Ocean;
                }
                else
                {
                    // Gentle alluvial trough along y = 18 sloping east at ~1.4 m/cell.
                    plainHeights[idx] = 8.0 + (65 - x) * 1.4 + Math.Abs(y - 18) * 0.45;
                    plainClasses[idx] = (byte)TerrainClassKind.AlluvialPlain;
                }
            }
        }

        // Steep confined mountain canyon along y = 18 sloping east at 35 m/cell with 95 m/cell walls.
        var canyonHeights = new double[width * height];
        var canyonClasses = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x >= 66)
                {
                    canyonHeights[idx] = -20.0;
                    canyonClasses[idx] = (byte)TerrainClassKind.Ocean;
                }
                else
                {
                    canyonHeights[idx] = 40.0 + (65 - x) * 35.0 + Math.Abs(y - 18) * 95.0;
                    canyonClasses[idx] = (byte)TerrainClassKind.Mountain;
                }
            }
        }

        var plainZero = RunSyntheticHydrology(mask, plainHeights, plainClasses, meanderStrength: 0.0);
        var plainActive = RunSyntheticHydrology(mask, plainHeights, plainClasses, meanderStrength: 0.85);
        var canyonZero = RunSyntheticHydrology(mask, canyonHeights, canyonClasses, meanderStrength: 0.0);
        var canyonActive = RunSyntheticHydrology(mask, canyonHeights, canyonClasses, meanderStrength: 0.85);

        var mainPlainZero = plainZero.Rivers.OrderByDescending(r => r.Cells.Count).First();
        var mainPlainActive = plainActive.Rivers.OrderByDescending(r => r.Cells.Count).First();
        var mainCanyonZero = canyonZero.Rivers.OrderByDescending(r => r.Cells.Count).First();
        var mainCanyonActive = canyonActive.Rivers.OrderByDescending(r => r.Cells.Count).First();

        var sinPlainZero = ComputeSinuosity(mainPlainZero.Polyline);
        var sinPlainActive = ComputeSinuosity(mainPlainActive.Polyline);
        var plainLateralMigration = ComputeMeanDistanceToBaseline(mainPlainActive.Polyline, mainPlainZero.Polyline);
        var canyonLateralMigration = ComputeMeanDistanceToBaseline(mainCanyonActive.Polyline, mainCanyonZero.Polyline);

        Assert.True(sinPlainActive > sinPlainZero, $"Expected active plain meander sinuosity ({sinPlainActive:F3}) to exceed zero-meander baseline ({sinPlainZero:F3}).");
        Assert.True(plainLateralMigration > 0.15, $"Expected measurable alluvial plain meander migration ({plainLateralMigration:F3} cells).");
        Assert.True(plainLateralMigration > canyonLateralMigration * 5.0, $"Expected alluvial plain migration ({plainLateralMigration:F3}) to greatly exceed steep confined mountain canyon ({canyonLateralMigration:F3}).");

        using var plainJson = JsonDocument.Parse(RiverJsonWriter.Write(plainActive));
        Assert.Equal(0, plainJson.RootElement.GetProperty("Quality").GetProperty("SelfCrossingPolylineCount").GetInt32());
    }

    [Fact]
    public void ClimatePrecipitationDrivesRiverDischargeAndAriditySuppressesRunoff()
    {
        var mask = CreateContinentMask(88, 52);

        var humidOptions = new MapGenerationOptions
        {
            Seed = 409,
            Climate = new ClimateGenerationOptions
            {
                BaseRainfallEfficiency = 0.30,
                ContinentalDrying = 0.08,
                OceanEvaporation = 0.65
            }
        };

        var aridOptions = new MapGenerationOptions
        {
            Seed = 409,
            Climate = new ClimateGenerationOptions
            {
                BaseRainfallEfficiency = 0.05,
                ContinentalDrying = 0.78,
                OceanEvaporation = 0.14
            }
        };

        var humidHydro = RunHydrology(mask, humidOptions).Hydrology!;
        var aridHydro = RunHydrology(mask, aridOptions).Hydrology!;

        var humidTotalAcc = humidHydro.FlowAccumulationSpan.ToArray().Sum();
        var aridTotalAcc = aridHydro.FlowAccumulationSpan.ToArray().Sum();

        Assert.True(
            humidTotalAcc > aridTotalAcc * 1.45,
            $"Expected humid climate total drainage accumulation ({humidTotalAcc:F1}) to substantially exceed arid climate ({aridTotalAcc:F1}).");
    }

    [Fact]
    public void NaturalRiverNetworkScalesCleanlyWithRiverDensity()
    {
        var mask = CreateContinentMask(96, 56);

        var zero = RunHydrology(mask, new MapGenerationOptions { Seed = 521, Hydrology = new HydrologyGenerationOptions { RiverDensity = 0.0 } }).Hydrology!;
        var sparse = RunHydrology(mask, new MapGenerationOptions { Seed = 521, Hydrology = new HydrologyGenerationOptions { RiverDensity = 0.6 } }).Hydrology!;
        var dense = RunHydrology(mask, new MapGenerationOptions { Seed = 521, Hydrology = new HydrologyGenerationOptions { RiverDensity = 1.6 } }).Hydrology!;

        Assert.Empty(zero.Rivers);
        var sparseCells = sparse.Rivers.Sum(r => r.Cells.Count);
        var denseCells = dense.Rivers.Sum(r => r.Cells.Count);
        Assert.True(denseCells > sparseCells, $"Expected dense river network ({denseCells} cells) to exceed sparse ({sparseCells} cells).");

        using var denseJson = JsonDocument.Parse(RiverJsonWriter.Write(dense));
        var quality = denseJson.RootElement.GetProperty("Quality");
        Assert.Equal(0, quality.GetProperty("SelfCrossingPolylineCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("PolylineCrossingCount").GetInt32());
    }

    private static MapGenerationSession RunHydrology(MapMask mask, MapGenerationOptions options)
    {
        var session = MapGenerationSession.Create(mask, options);
        session.RunUntil(MapDataKeys.Hydrology);
        return session;
    }

    private static HydrologyMap RunSyntheticHydrology(MapMask mask, double[] heights, byte[] classes, double meanderStrength)
    {
        var options = new MapGenerationOptions
        {
            Seed = 42,
            Spatial = new MapSpatialOptions { Topology = GridTopologyKind.OpenRectangular },
            Hydrology = new HydrologyGenerationOptions
            {
                MeanderStrength = meanderStrength,
                AllowRiverCarving = false,
                LongRiverCountMultiplier = 1.5
            }
        };

        var pipeline = new MapGenerationPipeline(
        [
            new SyntheticTerrainFixtureStage(mask.Width, mask.Height, heights, classes),
            new GenerateHydrologyStage()
        ]);

        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.Hydrology);
        return session.Hydrology!;
    }

    private static int DownstreamIndex(int index, int direction, int width, IGridTopology topology)
    {
        if (direction < 0 || direction >= Directions8.Length)
            return -1;
        var pt = new GridPoint(index % width, index / width);
        var move = Directions8[direction];
        return topology.TryResolve(pt, move.Dx, move.Dy, out var next)
            ? next.Y * width + next.X
            : -1;
    }

    private static MapMask CreateContinentMask(int width, int height)
    {
        var land = new HashSet<GridPoint>();
        var cx = width * 0.5;
        var cy = height * 0.5;
        var rx = width * 0.36;
        var ry = height * 0.36;

        for (var y = 3; y < height - 3; y++)
        {
            for (var x = 3; x < width - 3; x++)
            {
                var nx = (x - cx) / rx;
                var ny = (y - cy) / ry;
                var wobble = Math.Sin(x * 0.14) * 0.12 + Math.Cos(y * 0.17) * 0.10;
                if (nx * nx + ny * ny <= 1.0 + wobble)
                    land.Add(new GridPoint(x, y));
            }
        }

        return new MapMask(width, height, land);
    }

    private static double ComputeMeanDistanceToBaseline(IReadOnlyList<MapPoint> polyline, IReadOnlyList<MapPoint> baseline)
    {
        if (polyline.Count == 0 || baseline.Count < 2)
            return 0.0;

        var total = 0.0;
        foreach (var pt in polyline)
        {
            var bestSq = double.PositiveInfinity;
            for (var i = 0; i < baseline.Count - 1; i++)
            {
                var a = baseline[i];
                var b = baseline[i + 1];
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var lenSq = dx * dx + dy * dy;
                var t = lenSq <= 1e-12 ? 0.0 : Math.Clamp(((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
                var px = a.X + dx * t;
                var py = a.Y + dy * t;
                var ex = pt.X - px;
                var ey = pt.Y - py;
                var dSq = ex * ex + ey * ey;
                if (dSq < bestSq)
                    bestSq = dSq;
            }

            total += Math.Sqrt(bestSq);
        }

        return total / polyline.Count;
    }

    private static double ComputeSinuosity(IReadOnlyList<MapPoint> polyline)
    {
        if (polyline.Count < 2)
            return 1.0;

        var arc = 0.0;
        for (var i = 0; i < polyline.Count - 1; i++)
        {
            var dx = polyline[i + 1].X - polyline[i].X;
            var dy = polyline[i + 1].Y - polyline[i].Y;
            arc += Math.Sqrt(dx * dx + dy * dy);
        }

        var cdx = polyline[^1].X - polyline[0].X;
        var cdy = polyline[^1].Y - polyline[0].Y;
        var chord = Math.Sqrt(cdx * cdx + cdy * cdy);
        return chord <= 1e-6 ? 1.0 : arc / chord;
    }

    private sealed class SyntheticTerrainFixtureStage(int width, int height, double[] heights, byte[] classes) : IMapGenerationStage
    {
        public string Id => "syntheticTerrainFixture";
        public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Mask };
        public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey>
        {
            MapDataKeys.Elevation,
            MapDataKeys.WaterSurfaces,
            MapDataKeys.WaterBodyTopology,
            MapDataKeys.GeneratedLakes
        };

        public void Execute(MapGenerationContext context)
        {
            var length = width * height;
            var waterIds = new int[length];
            var waterKinds = new byte[length];
            var waterSurface = Enumerable.Repeat(double.NaN, length).ToArray();
            var waterCount = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var idx = y * width + x;
                    if (!context.Mask.IsLand(new GridPoint(x, y)))
                    {
                        waterIds[idx] = 1;
                        waterKinds[idx] = (byte)WaterBodyKind.Ocean;
                        waterSurface[idx] = 0.0;
                        waterCount++;
                    }
                }
            }

            var waterSurfaces = new WaterSurfaceMap(width, height, waterSurface, []);
            context.WaterBodyTopology = new WaterBodyTopology(width, height, waterIds, waterKinds, [new WaterBodyClassification(new WaterBodyId(1), WaterBodyKind.Ocean, waterCount, true, waterCount / (double)length)]);
            context.WaterSurfaces = waterSurfaces;
            context.GeneratedLakes = GeneratedLakeMap.Empty(width, height);
            context.Elevation = new ElevationMap(
                width,
                height,
                heights.ToArray(),
                heights.ToArray(),
                new double[length],
                new double[length],
                new double[length],
                classes.ToArray(),
                new double[length],
                new double[length],
                new double[length],
                new double[length],
                heights.ToArray(),
                waterSurface,
                waterSurfaces);
        }
    }
}
