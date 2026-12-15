using System.Text.Json;
using System.Text.Json.Serialization;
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
        Assert.Equal(0, quality.GetProperty("ParentRiverCycleCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("InvalidParentLinkCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("AsymmetricTributaryLinkCount").GetInt32());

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
                OceanEvaporation = 1.50
            }
        };

        var aridOptions = new MapGenerationOptions
        {
            Seed = 409,
            Climate = new ClimateGenerationOptions
            {
                BaseRainfallEfficiency = 0.05,
                ContinentalDrying = 0.78,
                OceanEvaporation = 0.14,
                MonsoonRainStrength = 0.08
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

    [Fact]
    public void RiverHierarchyIsAcyclicSymmetricUsesVariantAMouthsAndPopulatesMaritimeAndElevationMetadata()
    {
        var mask = CreateContinentMask(112, 64);
        var session = RunHydrology(mask, new MapGenerationOptions { Seed = 613 });
        var hydrology = session.Hydrology!;
        var maritime = session.MaritimeZones!;

        Assert.NotEmpty(hydrology.Rivers);
        Assert.NotEmpty(hydrology.Mouths);
        Assert.Contains(hydrology.Rivers, r => r.ParentRiverId.HasValue);

        var byId = hydrology.Rivers.ToDictionary(r => r.Id);
        var mouthByRiverId = hydrology.Mouths.ToDictionary(m => m.RiverId);

        foreach (var river in hydrology.Rivers)
        {
            // Elevation metadata: source must be at or above mouth, and ocean roots end at sea level (0 m).
            Assert.True(
                river.SourceElevationMeters >= river.MouthElevationMeters - 0.01,
                $"River {river.Id} source elevation ({river.SourceElevationMeters}) should be >= mouth elevation ({river.MouthElevationMeters}).");

            if (river.ParentRiverId.HasValue)
            {
                var parentId = river.ParentRiverId.Value;
                Assert.NotEqual(river.Id, parentId);
                Assert.True(byId.TryGetValue(parentId, out var parent), $"River {river.Id} references missing parent {parentId}.");
                Assert.NotNull(parent!.TributaryIds);
                Assert.Contains(river.Id, parent.TributaryIds!);

                // Variant A: tributaries end at confluences, not water mouths.
                Assert.Null(river.MouthKind);
                Assert.NotNull(river.TributarySide);
                Assert.False(mouthByRiverId.ContainsKey(river.Id), $"Tributary {river.Id} should not appear in HydrologyMap.Mouths.");

                // Basin target metadata must match parent cleanly.
                Assert.Equal(parent.DrainageTerminal, river.DrainageTerminal);
                Assert.Equal(parent.TargetKind, river.TargetKind);
                Assert.Equal(parent.TargetId, river.TargetId);
                Assert.Equal(parent.TargetMaritimeZoneId, river.TargetMaritimeZoneId);
            }
            else
            {
                Assert.NotNull(river.MouthKind);
                Assert.Null(river.TributarySide);
                Assert.True(mouthByRiverId.TryGetValue(river.Id, out var mouth), $"Root river {river.Id} must have a RiverMouth entry.");
                Assert.Equal(river.Mouth, mouth!.Cell);
                Assert.Equal(river.TargetKind, mouth.TargetKind);
                Assert.Equal(river.TargetId, mouth.TargetId);
                Assert.Equal(river.TargetMaritimeZoneId, mouth.TargetMaritimeZoneId);
                Assert.Equal(river.MouthKind, mouth.Kind);

                if (river.TargetKind == DrainageTargetKind.Ocean && river.Mouth == river.DrainageTerminal)
                    Assert.Equal(0.0, river.MouthElevationMeters, 2);
            }

            if (river.TributaryIds is not null)
            {
                foreach (var childId in river.TributaryIds)
                {
                    Assert.True(byId.TryGetValue(childId, out var child), $"River {river.Id} lists missing tributary {childId}.");
                    Assert.Equal(river.Id, child!.ParentRiverId);
                }
            }

            // Explicit maritime zone ID for ocean drainage terminals.
            if (river.TargetKind == DrainageTargetKind.Ocean)
            {
                Assert.NotNull(river.TargetMaritimeZoneId);
                Assert.NotNull(maritime.GetZone(river.TargetMaritimeZoneId!.Value));
            }
            else
            {
                Assert.Null(river.TargetMaritimeZoneId);
            }

            // Cycle check along parent chain.
            var seen = new HashSet<int> { river.Id };
            var curr = river.ParentRiverId;
            while (curr.HasValue)
            {
                Assert.True(seen.Add(curr.Value), $"Cycle detected in ParentRiverId chain for river {river.Id}.");
                curr = byId[curr.Value].ParentRiverId;
            }
        }

        foreach (var basin in hydrology.Basins)
        {
            if (basin.TargetKind == DrainageTargetKind.Ocean)
                Assert.NotNull(basin.TargetMaritimeZoneId);
            else
                Assert.Null(basin.TargetMaritimeZoneId);
        }

        // Verify JSON export exposes all new fields and reports zero hierarchy integrity errors.
        using var doc = JsonDocument.Parse(RiverJsonWriter.Write(hydrology));
        var quality = doc.RootElement.GetProperty("Quality");
        Assert.Equal(0, quality.GetProperty("ParentRiverCycleCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("InvalidParentLinkCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("AsymmetricTributaryLinkCount").GetInt32());

        var jsonRivers = doc.RootElement.GetProperty("Rivers").EnumerateArray().ToList();
        Assert.Contains(jsonRivers, r => r.TryGetProperty("TargetMaritimeZoneId", out var z) && z.GetInt32() > 0);
        Assert.Contains(jsonRivers, r => r.TryGetProperty("TributarySide", out var s) && s.GetString() is "Left" or "Right");
        Assert.All(jsonRivers, r =>
        {
            Assert.True(r.TryGetProperty("SourceElevationMeters", out _));
            Assert.True(r.TryGetProperty("MouthElevationMeters", out _));
        });
    }

    [Fact]
    public void TributarySideDistinguishesLeftAndRightBanksForEastAndSouthFlowingRivers()
    {
        // Case 1: Mainstem flows East along y = 24 into ocean at x >= 66.
        // North tributary valley (y < 24) approaches from the left bank; South valley (y > 24) from the right bank.
        const int width = 72;
        const int height = 48;
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < 66; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var heights = new double[width * height];
        var classes = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x >= 66)
                {
                    heights[idx] = -20.0;
                    classes[idx] = (byte)TerrainClassKind.Ocean;
                    continue;
                }

                // Broad valley sloping east with deep central channel along y = 24
                // and two pronounced side canyons feeding into (x = 40, y = 24) from North (y=6..24) and South (y=42..24).
                var baseZ = 10.0 + (65 - x) * 2.2 + Math.Abs(y - 24) * 5.0;
                var northChannelDist = Math.Abs((x - 40) + (24 - y) * 0.5);
                var southChannelDist = Math.Abs((x - 40) + (y - 24) * 0.5);
                if (y < 23)
                    baseZ -= Math.Max(0.0, 22.0 - northChannelDist * 4.5);
                if (y > 25)
                    baseZ -= Math.Max(0.0, 22.0 - southChannelDist * 4.5);

                heights[idx] = Math.Max(2.0, baseZ);
                classes[idx] = (byte)TerrainClassKind.AlluvialPlain;
            }
        }

        var hydro = RunSyntheticHydrology(mask, heights, classes, meanderStrength: 0.3);
        var main = hydro.Rivers.Where(r => !r.ParentRiverId.HasValue).OrderByDescending(r => r.Discharge).First();
        var tributaries = hydro.Rivers.Where(r => r.ParentRiverId == main.Id).ToList();
        Assert.NotEmpty(tributaries);

        var northTribs = tributaries.Where(t => t.Source.Y < main.Mouth.Y - 4).ToList();
        var southTribs = tributaries.Where(t => t.Source.Y > main.Mouth.Y + 4).ToList();
        Assert.NotEmpty(northTribs);
        Assert.NotEmpty(southTribs);
        Assert.All(northTribs, t => Assert.Equal(RiverTributarySide.Left, t.TributarySide));
        Assert.All(southTribs, t => Assert.Equal(RiverTributarySide.Right, t.TributarySide));

        // Case 2: Mainstem flows South along x = 24 into ocean at y >= 66.
        // Facing South, East (x > 24) is the Left bank and West (x < 24) is the Right bank.
        const int sWidth = 48;
        const int sHeight = 72;
        var sLand = new HashSet<GridPoint>();
        for (var y = 0; y < 66; y++)
        {
            for (var x = 0; x < sWidth; x++)
                sLand.Add(new GridPoint(x, y));
        }

        var sMask = new MapMask(sWidth, sHeight, sLand);
        var sHeights = new double[sWidth * sHeight];
        var sClasses = new byte[sWidth * sHeight];
        for (var y = 0; y < sHeight; y++)
        {
            for (var x = 0; x < sWidth; x++)
            {
                var idx = y * sWidth + x;
                if (y >= 66)
                {
                    sHeights[idx] = -20.0;
                    sClasses[idx] = (byte)TerrainClassKind.Ocean;
                    continue;
                }

                var baseZ = 10.0 + (65 - y) * 2.2 + Math.Abs(x - 24) * 5.0;
                var eastChannelDist = Math.Abs((y - 40) + (x - 24) * 0.5);
                var westChannelDist = Math.Abs((y - 40) + (24 - x) * 0.5);
                if (x > 25)
                    baseZ -= Math.Max(0.0, 22.0 - eastChannelDist * 4.5);
                if (x < 23)
                    baseZ -= Math.Max(0.0, 22.0 - westChannelDist * 4.5);

                sHeights[idx] = Math.Max(2.0, baseZ);
                sClasses[idx] = (byte)TerrainClassKind.AlluvialPlain;
            }
        }

        var sHydro = RunSyntheticHydrology(sMask, sHeights, sClasses, meanderStrength: 0.3);
        var sMain = sHydro.Rivers.Where(r => !r.ParentRiverId.HasValue).OrderByDescending(r => r.Discharge).First();
        var sTribs = sHydro.Rivers.Where(r => r.ParentRiverId == sMain.Id).ToList();
        var eastTribs = sTribs.Where(t => t.Source.X > sMain.Mouth.X + 4).ToList();
        var westTribs = sTribs.Where(t => t.Source.X < sMain.Mouth.X - 4).ToList();
        Assert.NotEmpty(eastTribs);
        Assert.NotEmpty(westTribs);
        Assert.All(eastTribs, t => Assert.Equal(RiverTributarySide.Left, t.TributarySide));
        Assert.All(westTribs, t => Assert.Equal(RiverTributarySide.Right, t.TributarySide));
    }

    [Fact]
    public void LakeOutflowRiversRecordExplicitSourceLakeId()
    {
        // Build a continent with a distinct inland lake inside it so the lake gets an outlet and drains to the ocean.
        const int width = 96;
        const int height = 56;
        var baseMask = CreateContinentMask(width, height);
        var land = new HashSet<GridPoint>(baseMask.LandPoints);
        for (var y = 24; y <= 31; y++)
        {
            for (var x = 44; x <= 51; x++)
                land.Remove(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var options = new MapGenerationOptions
        {
            Seed = 733,
            Elevation = new ElevationGenerationOptions { GenerateSmallLakes = false },
            Hydrology = new HydrologyGenerationOptions
            {
                LakeOutletStrictness = 0.0,
                EndorheicBasinChance = 0.0,
                RiverDensity = 1.4
            }
        };

        var session = RunHydrology(mask, options);
        var hydrology = session.Hydrology!;
        var openLakeOutlets = hydrology.LakeOutlets.Where(o => o.HasOutlet).ToList();
        Assert.NotEmpty(openLakeOutlets);

        var openLakeIds = openLakeOutlets.Select(o => o.LakeId).ToHashSet();
        var lakeFedRivers = hydrology.Rivers.Where(r => r.SourceLakeId.HasValue).ToList();
        Assert.NotEmpty(lakeFedRivers);
        Assert.All(lakeFedRivers, r =>
        {
            Assert.Contains(r.SourceLakeId!.Value, openLakeIds);
            // Open lake catchment includes the lake's own water footprint (8x8 = 64 cells) plus upstream land.
            Assert.True(r.CatchmentCellCount >= 64, $"Expected lake-fed river {r.Id} catchment cells ({r.CatchmentCellCount}) to include the open lake footprint.");
            Assert.True(r.CatchmentAreaKm2 > 0.0);
        });
    }

    [Fact]
    public void CroppedRegionalHydrologyMaintainsValidParentAndTributaryLinks()
    {
        var fullMask = CreateContinentMask(120, 72);
        var requested = new RequestedDomain(new GridWindow(28, 16, 64, 40));
        var working = WorkingDomain.ForRequested(requested, finiteHaloCells: 12);
        var options = new MapGenerationOptions
        {
            Seed = 821,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(-40, 40, -25, 25),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.OpenRectangular,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var request = MapGenerationRequest.Automatic(requested, working, new InMemoryMaskSource(fullMask), options);

        var session = MapGenerationSession.Create(request);
        session.RunUntil(MapDataKeys.Hydrology);
        var map = session.CurrentMap;
        var hydro = map.Hydrology!;

        Assert.NotEmpty(hydro.Rivers);
        var ids = hydro.Rivers.Select(r => r.Id).ToHashSet();
        foreach (var river in hydro.Rivers)
        {
            if (river.ParentRiverId.HasValue)
            {
                Assert.Contains(river.ParentRiverId.Value, ids);
                Assert.NotNull(river.TributarySide);
            }
            else
            {
                Assert.Null(river.TributarySide);
            }

            if (river.TributaryIds is not null)
                Assert.All(river.TributaryIds, childId => Assert.Contains(childId, ids));
        }

        Assert.All(hydro.Mouths, mouth => Assert.Contains(mouth.RiverId, ids));

        using var doc = JsonDocument.Parse(RiverJsonWriter.Write(hydro));
        var quality = doc.RootElement.GetProperty("Quality");
        Assert.Equal(0, quality.GetProperty("ParentRiverCycleCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("InvalidParentLinkCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("AsymmetricTributaryLinkCount").GetInt32());
    }

    [Fact]
    public void ChannelWidthAndDepthScalePhysicallyWithDischargeTerrainAndSpatialScale()
    {
        var mask = CreateContinentMask(112, 64);

        var earthOptions = new MapGenerationOptions
        {
            Seed = 919,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Spherical(6371.0),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        };

        var smallPlanetOptions = new MapGenerationOptions
        {
            Seed = 919,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Spherical(1800.0),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        };

        var earthHydro = RunHydrology(mask, earthOptions).Hydrology!;
        var smallPlanetHydro = RunHydrology(mask, smallPlanetOptions).Hydrology!;

        Assert.NotEmpty(earthHydro.Rivers);
        foreach (var river in earthHydro.Rivers)
        {
            Assert.True(double.IsFinite(river.EstimatedWidthMeters) && river.EstimatedWidthMeters >= 1.0);
            Assert.True(double.IsFinite(river.EstimatedDepthMeters) && river.EstimatedDepthMeters >= 0.2);
            Assert.True(
                river.EstimatedWidthMeters >= river.EstimatedDepthMeters * 2.0 - 0.01,
                $"Expected natural width-to-depth ratio >= 2 for river {river.Id} (W={river.EstimatedWidthMeters}, D={river.EstimatedDepthMeters}).");
        }

        // Larger discharge trunks must be wider and deeper than the smallest streams.
        var strongest = earthHydro.Rivers.OrderByDescending(r => r.Discharge).First();
        var weakest = earthHydro.Rivers.OrderBy(r => r.Discharge).First();
        Assert.True(strongest.EstimatedWidthMeters > weakest.EstimatedWidthMeters);
        Assert.True(strongest.EstimatedDepthMeters > weakest.EstimatedDepthMeters);

        // Smaller planet radius shrinks physical cell area and therefore channel dimensions.
        var smallStrongest = smallPlanetHydro.Rivers.OrderByDescending(r => r.Discharge).First();
        Assert.True(
            strongest.EstimatedWidthMeters > smallStrongest.EstimatedWidthMeters * 1.8,
            $"Expected Earth-scale river width ({strongest.EstimatedWidthMeters} m) to exceed small-planet scale ({smallStrongest.EstimatedWidthMeters} m).");
        Assert.True(
            strongest.EstimatedDepthMeters > smallStrongest.EstimatedDepthMeters * 1.4,
            $"Expected Earth-scale river depth ({strongest.EstimatedDepthMeters} m) to exceed small-planet scale ({smallStrongest.EstimatedDepthMeters} m).");

        // Flat alluvial plain channel should be wider than a steep confined mountain canyon of the same geometry.
        const int width = 72;
        const int height = 36;
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < 66; x++)
                land.Add(new GridPoint(x, y));
        }

        var syntheticMask = new MapMask(width, height, land);
        var plainHeights = new double[width * height];
        var plainClasses = new byte[width * height];
        var canyonHeights = new double[width * height];
        var canyonClasses = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x >= 66)
                {
                    plainHeights[idx] = -20.0;
                    plainClasses[idx] = (byte)TerrainClassKind.Ocean;
                    canyonHeights[idx] = -20.0;
                    canyonClasses[idx] = (byte)TerrainClassKind.Ocean;
                }
                else
                {
                    plainHeights[idx] = 8.0 + (65 - x) * 1.4 + Math.Abs(y - 18) * 0.45;
                    plainClasses[idx] = (byte)TerrainClassKind.AlluvialPlain;
                    canyonHeights[idx] = 40.0 + (65 - x) * 35.0 + Math.Abs(y - 18) * 95.0;
                    canyonClasses[idx] = (byte)TerrainClassKind.Mountain;
                }
            }
        }

        var plainMain = RunSyntheticHydrology(syntheticMask, plainHeights, plainClasses, meanderStrength: 0.2)
            .Rivers.OrderByDescending(r => r.Discharge).First();
        var canyonMain = RunSyntheticHydrology(syntheticMask, canyonHeights, canyonClasses, meanderStrength: 0.2)
            .Rivers.OrderByDescending(r => r.Discharge).First();
        Assert.True(
            plainMain.EstimatedWidthMeters > canyonMain.EstimatedWidthMeters,
            $"Expected flat alluvial plain river ({plainMain.EstimatedWidthMeters} m) to be wider than steep mountain canyon ({canyonMain.EstimatedWidthMeters} m).");

        // Verify JSON export includes channel dimensions on every river.
        using var doc = JsonDocument.Parse(RiverJsonWriter.Write(earthHydro));
        var jsonRivers = doc.RootElement.GetProperty("Rivers").EnumerateArray().ToList();
        Assert.All(jsonRivers, r =>
        {
            Assert.True(r.GetProperty("EstimatedWidthMeters").GetDouble() >= 1.0);
            Assert.True(r.GetProperty("EstimatedDepthMeters").GetDouble() >= 0.2);
            Assert.True(r.GetProperty("CatchmentAreaKm2").GetDouble() > 0.0);
            Assert.True(r.GetProperty("CatchmentCellCount").GetInt32() > 0);
        });
    }

    [Fact]
    public void PlanetRadiusMetersAndKilometersProduceIdenticalHydrologyMetricsAndRoundTripJson()
    {
        var kmDescriptor = WorldModelDescriptor.Spherical(6371.0);
        var metersDescriptor = WorldModelDescriptor.SphericalMeters(6_371_000.0);

        Assert.Equal(PlanetRadiusUnit.Kilometers, kmDescriptor.PlanetRadiusUnit);
        Assert.Equal(PlanetRadiusUnit.Meters, metersDescriptor.PlanetRadiusUnit);
        Assert.Equal(6371.0, kmDescriptor.PlanetRadiusKilometers);
        Assert.Equal(6_371_000.0, kmDescriptor.PlanetRadiusMeters);
        Assert.Equal(6371.0, metersDescriptor.PlanetRadiusKilometers);
        Assert.Equal(6_371_000.0, metersDescriptor.PlanetRadiusMeters);

        var mask = CreateContinentMask(104, 60);
        var kmOptions = new MapGenerationOptions
        {
            Seed = 937,
            Spatial = new MapSpatialOptions
            {
                WorldModel = kmDescriptor,
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        };
        var metersOptions = new MapGenerationOptions
        {
            Seed = 937,
            Spatial = new MapSpatialOptions
            {
                WorldModel = metersDescriptor,
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        };

        var kmSession = RunHydrology(mask, kmOptions);
        var metersSession = RunHydrology(mask, metersOptions);
        var kmHydro = kmSession.Hydrology!;
        var metersHydro = metersSession.Hydrology!;

        Assert.Equal(kmHydro.Rivers.Count, metersHydro.Rivers.Count);
        for (var i = 0; i < kmHydro.Rivers.Count; i++)
        {
            var a = kmHydro.Rivers[i];
            var b = metersHydro.Rivers[i];
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.CatchmentCellCount, b.CatchmentCellCount);
            Assert.Equal(a.CatchmentAreaKm2, b.CatchmentAreaKm2, 2);
            Assert.Equal(a.EstimatedWidthMeters, b.EstimatedWidthMeters, 2);
            Assert.Equal(a.EstimatedDepthMeters, b.EstimatedDepthMeters, 2);
        }

        Assert.Equal(kmHydro.Basins.Count, metersHydro.Basins.Count);
        for (var i = 0; i < kmHydro.Basins.Count; i++)
            Assert.Equal(kmHydro.Basins[i].AreaKm2, metersHydro.Basins[i].AreaKm2, 2);

        // Verify JSON export preserves PlanetRadiusUnit and reads legacy documents without it as Kilometers.
        var jsonOptions = new JsonSerializerOptions
        {
            Converters = { new MapSpatialReferenceJsonConverter(), new JsonStringEnumConverter() }
        };
        var serializedRef = JsonSerializer.Serialize(metersSession.CurrentMap.SpatialReference!, jsonOptions);
        var roundTripped = JsonSerializer.Deserialize<MapSpatialReference>(serializedRef, jsonOptions)!;
        Assert.Equal(PlanetRadiusUnit.Meters, roundTripped.WorldModel.PlanetRadiusUnit);
        Assert.Equal(6_371_000.0, roundTripped.WorldModel.PlanetRadius);
        Assert.Equal(6371.0, roundTripped.WorldModel.PlanetRadiusKilometers);

        var riverJson = RiverJsonWriter.Write(metersSession.CurrentMap, new MapOutputOptions { CoordinateSystem = OutputCoordinateSystem.GridMapUnits });
        using var doc = JsonDocument.Parse(riverJson);
        Assert.Equal(
            nameof(PlanetRadiusUnit.Meters),
            doc.RootElement.GetProperty("spatialReference").GetProperty("worldModel").GetProperty("planetRadiusUnit").GetString());
    }

    [Fact]
    public void NativeCatchmentAreasAreConsistentWithoutDoubleCountingAndExportedInJson()
    {
        var mask = CreateContinentMask(128, 72);
        var options = new MapGenerationOptions
        {
            Seed = 941,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Spherical(6371.0),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        };

        var session = RunHydrology(mask, options);
        var hydro = session.Hydrology!;
        Assert.NotEmpty(hydro.Rivers);

        var byId = hydro.Rivers.ToDictionary(r => r.Id);
        foreach (var river in hydro.Rivers)
        {
            Assert.True(river.CatchmentCellCount > 0, $"River {river.Id} must have positive catchment cell count.");
            Assert.True(river.CatchmentAreaKm2 > 0.0, $"River {river.Id} must have positive catchment area.");

            if (river.TributaryIds is { Count: > 0 })
            {
                var directChildCells = river.TributaryIds.Sum(id => byId[id].CatchmentCellCount);
                var directChildArea = river.TributaryIds.Sum(id => byId[id].CatchmentAreaKm2);
                Assert.True(
                    river.CatchmentCellCount >= directChildCells,
                    $"Parent river {river.Id} catchment cells ({river.CatchmentCellCount}) must be >= direct tributaries sum ({directChildCells}).");
                Assert.True(
                    river.CatchmentAreaKm2 + 0.05 >= directChildArea,
                    $"Parent river {river.Id} catchment area ({river.CatchmentAreaKm2}) must be >= direct tributaries sum ({directChildArea}).");
            }
        }

        // Root rivers drain disjoint basins (no double counting across roots).
        var rootCellSum = hydro.Rivers.Where(r => !r.ParentRiverId.HasValue).Sum(r => r.CatchmentCellCount);
        Assert.True(rootCellSum <= mask.Width * mask.Height);

        Assert.NotEmpty(hydro.Basins);
        Assert.All(hydro.Basins, b => Assert.True(b.AreaKm2 > 0.0));

        using var doc = JsonDocument.Parse(RiverJsonWriter.Write(hydro));
        var jsonBasins = doc.RootElement.GetProperty("Basins").EnumerateArray().ToList();
        Assert.NotEmpty(jsonBasins);
        Assert.All(jsonBasins, b => Assert.True(b.GetProperty("AreaKm2").GetDouble() > 0.0));
    }

    [Fact]
    public void HysteresisHeadwaterTracingAvoidsMidPlainTruncationOnBroadBasin()
    {
        // Broad continental basin sloping gently east into the ocean. Without two-threshold hysteresis,
        // high initiation thresholds truncate the river mid-plain leaving most of the catchment above Source.
        const int width = 96;
        const int height = 56;
        var land = new HashSet<GridPoint>();
        for (var y = 4; y < height - 4; y++)
        {
            for (var x = 4; x < width - 8; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var heights = new double[width * height];
        var classes = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (!mask.IsLand(new GridPoint(x, y)))
                {
                    heights[idx] = -20.0;
                    classes[idx] = (byte)TerrainClassKind.Ocean;
                    continue;
                }

                var distFromMouth = (width - 8) - x;
                var valleyOffset = Math.Abs(y - height / 2.0);
                heights[idx] = 2.0 + distFromMouth * 4.5 + valleyOffset * 2.2;
                classes[idx] = (byte)(distFromMouth > 55 ? TerrainClassKind.Highland : TerrainClassKind.AlluvialPlain);
            }
        }

        var hydro = RunSyntheticHydrology(mask, heights, classes, meanderStrength: 0.35);
        var main = hydro.Rivers.Where(r => !r.ParentRiverId.HasValue).OrderByDescending(r => r.CatchmentCellCount).First();

        // Mainstem should trace well back into the upper highlands (far west) rather than starting mid-plain.
        Assert.True(
            main.Source.X <= 22,
            $"Expected hysteresis headwater back-tracing to reach upper basin (Source.X={main.Source.X}, expected <= 22).");
        Assert.True(
            main.SourceElevationMeters > 200.0,
            $"Expected river source to sit in highlands (SourceElevationMeters={main.SourceElevationMeters}).");
    }

    [Fact]
    public void ClimateOceanBathymetryDoesNotCreateSubmarineRainAndCirculationHasNoHardWindSeams()
    {
        const int width = 96;
        const int height = 48;
        var flatOcean = new double[width * height];
        var trenchOcean = new double[width * height];
        var classes = new byte[width * height];
        var waterIds = new int[width * height];
        var waterKinds = new byte[width * height];
        var waterSurface = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                flatOcean[idx] = -200.0;
                // Dramatic -8800 m trench wall stepping up to -120 m continental shelf in the middle of the ocean.
                trenchOcean[idx] = x is >= 36 and <= 44 ? -8800.0 : x is >= 45 and <= 54 ? -120.0 : -4200.0;
                classes[idx] = (byte)TerrainClassKind.Ocean;
                waterIds[idx] = 1;
                waterKinds[idx] = (byte)WaterBodyKind.Ocean;
                waterSurface[idx] = 0.0;
            }
        }

        var mask = new MapMask(width, height, new HashSet<GridPoint>());
        var waterSurfaces = new WaterSurfaceMap(width, height, waterSurface, []);
        var waterTopology = new WaterBodyTopology(
            width,
            height,
            waterIds,
            waterKinds,
            [new WaterBodyClassification(new WaterBodyId(1), WaterBodyKind.Ocean, width * height, true, 1.0)]);
        var spatial = MapSpatialContext.Create(width, height, MapSpatialOptions.LegacyDefault());
        var emptyHydro = new HydrologyMap(
            width,
            height,
            new double[width * height],
            Enumerable.Repeat(-1, width * height).ToArray(),
            new double[width * height],
            new int[width * height],
            new byte[width * height],
            [],
            [],
            [],
            []);
        var climateOptions = new ClimateGenerationOptions();

        ElevationMap MakeElevation(double[] bed) => new(
            width,
            height,
            bed.ToArray(),
            bed.ToArray(),
            new double[width * height],
            new double[width * height],
            new double[width * height],
            classes.ToArray(),
            new double[width * height],
            new double[width * height],
            new double[width * height],
            new double[width * height],
            bed.ToArray(),
            waterSurface.ToArray(),
            waterSurfaces);

        var flatClimate = new Core.Climate.ClimateGenerator(42)
            .Generate(mask, MakeElevation(flatOcean), waterTopology, waterSurfaces, emptyHydro, spatial, climateOptions);
        var trenchClimate = new Core.Climate.ClimateGenerator(42)
            .Generate(mask, MakeElevation(trenchOcean), waterTopology, waterSurfaces, emptyHydro, spatial, climateOptions);

        // Submarine trenches and continental slopes must have zero effect on atmospheric precipitation or rain shadow.
        Assert.Equal(flatClimate.PrecipitationSpan.ToArray(), trenchClimate.PrecipitationSpan.ToArray());
        Assert.Equal(flatClimate.RainShadowSpan.ToArray(), trenchClimate.RainShadowSpan.ToArray());
        Assert.All(trenchClimate.RainShadowSpan.ToArray(), shadow => Assert.Equal(0.0, shadow, 6));

        // Smooth cylindrical X-wrap: X=0 and X=width-1 must match seamlessly, and wind-belt transition rows
        // around +/-30 deg and +/-60 deg must have no discontinuous step jump.
        for (var y = 0; y < height; y++)
        {
            var seamDelta = Math.Abs(flatClimate.GetPrecipitation(0, y) - flatClimate.GetPrecipitation(width - 1, y));
            Assert.True(seamDelta < 0.015, $"Expected seamless cylindrical wrap at row {y}, got delta {seamDelta:F4}.");
        }

        for (var y = 1; y < height; y++)
        {
            var latA = Math.Abs(spatial.GridToGeographic(new GridCoordinate(0.5, y - 0.5)).LatitudeDegrees);
            var latB = Math.Abs(spatial.GridToGeographic(new GridCoordinate(0.5, y + 0.5)).LatitudeDegrees);
            var rowDelta = Math.Abs(flatClimate.GetPrecipitation(width / 2, y) - flatClimate.GetPrecipitation(width / 2, y - 1));
            var maxAllowed = (Math.Min(latA, latB) <= 32.0 && Math.Max(latA, latB) >= 28.0) ||
                             (Math.Min(latA, latB) <= 62.0 && Math.Max(latA, latB) >= 58.0)
                ? 0.055
                : 0.11;
            Assert.True(rowDelta < maxAllowed, $"Expected smooth meridional precipitation transition between rows {y - 1} and {y}, got delta {rowDelta:F4} (limit {maxAllowed:F3}).");
        }
    }

    [Fact]
    public void PhysicalScaleClimateAndHydrologyRemainConsistentAcrossDoubledResolution()
    {
        var coarseMask = CreateContinentMask(160, 80);
        var fineMask = CreateContinentMask(320, 160);
        var options = new MapGenerationOptions
        {
            Seed = 701,
            Spatial = new MapSpatialOptions
            {
                Coverage = MapCoverage.Regional(new LongitudeInterval(-45, 45), -22.5, 22.5),
                Topology = GridTopologyKind.OpenRectangular
            }
        };

        var coarseSession = MapGenerationSession.Create(coarseMask, options);
        coarseSession.RunUntil(MapDataKeys.Climate);
        var fineSession = MapGenerationSession.Create(fineMask, options);
        fineSession.RunUntil(MapDataKeys.Climate);

        var coarseClimate = coarseSession.Climate!;
        var fineClimate = fineSession.Climate!;

        double MedianLandMoisture(MapMask mask, ClimateMap climate)
        {
            var values = new List<double>();
            for (var y = 0; y < mask.Height; y++)
            {
                for (var x = 0; x < mask.Width; x++)
                {
                    if (mask.IsLand(new GridPoint(x, y)))
                        values.Add(climate.GetMoisture(x, y));
                }
            }

            values.Sort();
            return values[values.Count / 2];
        }

        var coarseMedianMoisture = MedianLandMoisture(coarseMask, coarseClimate);
        var fineMedianMoisture = MedianLandMoisture(fineMask, fineClimate);
        Assert.InRange(Math.Abs(coarseMedianMoisture - fineMedianMoisture), 0.0, 0.12);

        var coarseHydro = coarseSession.Hydrology!;
        var fineHydro = fineSession.Hydrology!;
        Assert.NotEmpty(coarseHydro.Rivers);
        Assert.NotEmpty(fineHydro.Rivers);

        // Doubling resolution (4x cell count) in the physical regime must keep river count well-bounded.
        Assert.True(
            fineHydro.Rivers.Count <= Math.Max(coarseHydro.Rivers.Count * 1.9, coarseHydro.Rivers.Count + 12),
            $"Expected river count to stay bounded across 2x resolution (coarse={coarseHydro.Rivers.Count}, fine={fineHydro.Rivers.Count}).");

        using var fineJson = JsonDocument.Parse(RiverJsonWriter.Write(fineHydro));
        var quality = fineJson.RootElement.GetProperty("Quality");
        Assert.Equal(0, quality.GetProperty("SelfCrossingPolylineCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("PolylineCrossingCount").GetInt32());
        Assert.Equal(0, quality.GetProperty("ParentRiverCycleCount").GetInt32());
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
            MapDataKeys.MaritimeZones,
            MapDataKeys.GeneratedLakes
        };

        public void Execute(MapGenerationContext context)
        {
            var length = width * height;
            var waterIds = new int[length];
            var waterKinds = new byte[length];
            var oceanIds = new int[length];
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
                        oceanIds[idx] = 1;
                        waterSurface[idx] = 0.0;
                        waterCount++;
                    }
                }
            }

            var waterSurfaces = new WaterSurfaceMap(width, height, waterSurface, []);
            context.WaterBodyTopology = new WaterBodyTopology(width, height, waterIds, waterKinds, [new WaterBodyClassification(new WaterBodyId(1), WaterBodyKind.Ocean, waterCount, true, waterCount / (double)length)]);
            IReadOnlyList<MaritimeZone> oceans = waterCount > 0
                ? [new MaritimeZone(new MaritimeZoneId(1), MaritimeZoneKind.Ocean, new WaterBodyId(1), context.GeometryFactory.CreatePolygon(), waterCount, 1.0, 1.0, 0.0, new MapPoint(0.5, 0.5), false, [])]
                : [];
            context.MaritimeZones = new MaritimeZoneMap(width, height, oceanIds, new int[length], new byte[length], oceans, [], [], []);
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

    private sealed class InMemoryMaskSource(MapMask worldMask) : IMapMaskSource
    {
        public MapMask GetMask(GridWindow window) => worldMask.Crop(window);
    }
}
