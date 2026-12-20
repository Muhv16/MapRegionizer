using System.Globalization;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Generation.Stages;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class TerrainAwareRegionGenerationTests
{
    [Fact]
    public void TargetDiameterKmProducesPhysicallyConsistentRegionsAcrossLatitudes()
    {
        // Two identical pixel-size rectangular continents on a global spherical Equirectangular grid:
        // one centered on the equator (large physical area) and one at 60°–75°N (much smaller physical area).
        const int width = 120;
        const int height = 60;
        var land = new HashSet<GridPoint>();
        for (var y = 24; y < 36; y++)
        {
            for (var x = 15; x < 45; x++)
                land.Add(new GridPoint(x, y));
        }

        for (var y = 4; y < 16; y++)
        {
            for (var x = 70; x < 100; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = new MapSpatialOptions
        {
            WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
            Coverage = MapCoverage.Global(),
            GridMapping = GridMappingKind.Equirectangular,
            Topology = GridTopologyKind.CylindricalX,
            UnitsPerCell = 1.0,
            LegacyCompatibility = LegacyCompatibilityProfile.None
        };

        var options = new MapGenerationOptions
        {
            Spatial = spatial,
            Seed = 42,
            ShapeExtraction = new ShapeExtractionOptions { SimplifyTolerance = 0 },
            Regions = new RegionGenerationOptions
            {
                TargetDiameterKm = 1200.0,
                PointsMultiplier = 3.0,
                MinAreaRatio = 0.65,
                MaxAreaRatio = 1.85
            },
            Boundaries = new BoundaryDistortionOptions { Enabled = false }
        };

        var request = MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options);
        var session = MapGenerationSession.Create(request);
        session.RunUntil(MapDataKeys.Regions);

        Assert.Empty(RegionGeometryContract.Validate(session.Landmasses, session.Regions));

        var metrics = PhysicalGridMetrics.Create(session.SpatialContext);
        var equatorialLandmass = session.Landmasses.Single(l => l.Shape.Centroid.Y > 20);
        var arcticLandmass = session.Landmasses.Single(l => l.Shape.Centroid.Y < 20);

        var equatorialRegions = session.Regions.Where(r => r.LandmassId == equatorialLandmass.Id).ToList();
        var arcticRegions = session.Regions.Where(r => r.LandmassId == arcticLandmass.Id).ToList();

        Assert.True(equatorialRegions.Count > arcticRegions.Count,
            $"Expected equatorial continent ({equatorialRegions.Count}) to have more regions than equal-pixel arctic continent ({arcticRegions.Count}).");

        var meanEqDia = equatorialRegions.Average(r => PhysicalGridMetrics.AreaKm2ToEquivalentDiameterKm(metrics.EstimatePolygonAreaKm2(r.Shape)));
        var meanArcDia = arcticRegions.Average(r => PhysicalGridMetrics.AreaKm2ToEquivalentDiameterKm(metrics.EstimatePolygonAreaKm2(r.Shape)));

        Assert.InRange(meanEqDia, 750.0, 1750.0);
        Assert.InRange(meanArcDia, 750.0, 1750.0);
    }

    [Theory]
    [InlineData(RegionTerrainDependencyMode.UseIfAvailable)]
    [InlineData(RegionTerrainDependencyMode.EnsureIfRegistered)]
    public void TerrainGuidanceSucceedsGracefullyOnRegionsOnlyPipelineWithoutElevationOrHydrology(RegionTerrainDependencyMode dependencyMode)
    {
        var mask = CreateRegionalMask(60, 40);
        var options = CreateRegionalOptions(targetDiameterKm: 80.0, terrainEnabled: true, dependencyMode: dependencyMode);
        var pipeline = new MapGenerationPipelineBuilder()
            .AddStage(new ExtractLandmassesStage())
            .AddStage(new GenerateRegionsStage())
            .AddStage(new CanonicalizeRegionDraftStage())
            .AddStage(new DistortRegionBoundariesStage())
            .Build();

        var request = MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options);
        var session = MapGenerationSession.Create(request, pipeline);
        session.RunUntil(MapDataKeys.Regions);

        Assert.Empty(RegionGeometryContract.Validate(session.Landmasses, session.Regions));
        Assert.True(session.Regions.Count > 1);
        Assert.Contains(session.RegionDiagnostics, d => d.Code == "terrain-guidance-unavailable");
    }

    [Fact]
    public void TerrainGuidanceConditionalDependencyAndInvalidationBehaveAccordingToMode()
    {
        var mask = CreateRegionalMask(48, 32);

        // 1) UseIfAvailable: RunUntil(Regions) must NOT run Elevation/Hydrology,
        //    but updating Elevation invalidates RegionDraft when enabled.
        var useIfAvailableOptions = CreateRegionalOptions(targetDiameterKm: 90.0, terrainEnabled: true, dependencyMode: RegionTerrainDependencyMode.UseIfAvailable);
        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, useIfAvailableOptions));
        session.RunUntil(MapDataKeys.Regions);

        Assert.False(session.IsAvailable(MapDataKeys.Elevation));
        Assert.False(session.IsAvailable(MapDataKeys.Hydrology));
        Assert.Contains(session.RegionDiagnostics, d => d.Code == "terrain-guidance-unavailable");

        // Now run Hydrology & Elevation, then regenerate regions: terrain guidance should be active.
        session.RunUntil(MapDataKeys.Hydrology);
        session.Regenerate(MapDataKeys.RegionDraft);
        session.RunUntil(MapDataKeys.Regions);

        Assert.True(session.Has(MapDataKeys.Elevation));
        Assert.True(session.Has(MapDataKeys.Hydrology));
        Assert.DoesNotContain(session.RegionDiagnostics, d => d.Code == "terrain-guidance-unavailable");
        Assert.Empty(RegionGeometryContract.Validate(session.Landmasses, session.Regions));

        // Dirtying Elevation must invalidate RegionDraft when terrain guidance is enabled.
        session.UpdateOptions(useIfAvailableOptions, [MapDataKeys.Elevation]);
        Assert.True(session.IsDirty(MapDataKeys.RegionDraft));
        Assert.True(session.IsDirty(MapDataKeys.Regions));

        // 2) EnsureIfRegistered: RunUntil(Regions) automatically materializes Elevation & Hydrology.
        var ensureOptions = CreateRegionalOptions(targetDiameterKm: 90.0, terrainEnabled: true, dependencyMode: RegionTerrainDependencyMode.EnsureIfRegistered);
        var ensureSession = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, ensureOptions));
        ensureSession.RunUntil(MapDataKeys.Regions);

        Assert.True(ensureSession.Has(MapDataKeys.Elevation));
        Assert.True(ensureSession.Has(MapDataKeys.Hydrology));
        Assert.DoesNotContain(ensureSession.RegionDiagnostics, d => d.Code == "terrain-guidance-unavailable");
        Assert.Empty(RegionGeometryContract.Validate(ensureSession.Landmasses, ensureSession.Regions));

        // 3) Disabled: dirtying Elevation must NOT invalidate RegionDraft.
        var disabledOptions = CreateRegionalOptions(targetDiameterKm: 90.0, terrainEnabled: false);
        var disabledSession = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, disabledOptions));
        disabledSession.RunFull();
        disabledSession.UpdateOptions(disabledOptions, [MapDataKeys.Elevation]);
        Assert.False(disabledSession.IsDirty(MapDataKeys.RegionDraft));
        Assert.False(disabledSession.IsDirty(MapDataKeys.Regions));
    }

    [Fact]
    public void TerrainGuidanceAlignsBordersToSyntheticRiverAndMountainTransition()
    {
        // Regional ~440 km x 330 km landmass (~5.5 km/cell) with target 65 km micro-regions:
        // - Major north-south river at x = 22.5
        // - Sharp lowland-to-mountain front at x = 48
        const int width = 80;
        const int height = 60;
        var mask = CreateRegionalMask(width, height, margin: 4);
        var (elevation, hydrology, riverPolyline) = CreateSyntheticRiverAndMountainTerrain(width, height, riverX: 22.5, mountainStartX: 48);

        var guidedOptions = CreateRegionalOptions(targetDiameterKm: 65.0, terrainEnabled: true, seed: 2026);
        var unguidedOptions = CreateRegionalOptions(targetDiameterKm: 65.0, terrainEnabled: false, seed: 2026);

        var guidedRegions = RunWithSyntheticTerrain(mask, guidedOptions, elevation, hydrology);
        var guidedRegionsRepeat = RunWithSyntheticTerrain(mask, guidedOptions, elevation, hydrology);
        var unguidedRegions = RunWithSyntheticTerrain(mask, unguidedOptions, elevation, hydrology);

        Assert.Equal(Signature(guidedRegions), Signature(guidedRegionsRepeat));
        Assert.True(guidedRegions.Count >= 12, $"Expected many micro-regions, got {guidedRegions.Count}.");

        // Metric 1: River alignment — measure share of interior river points within 1.25 cells of a region boundary.
        var guidedRiverAlignment = MeasureRiverBoundaryAlignment(guidedRegions, riverPolyline, tolerance: 1.25);
        var unguidedRiverAlignment = MeasureRiverBoundaryAlignment(unguidedRegions, riverPolyline, tolerance: 1.25);
        Assert.True(guidedRiverAlignment > 0.70,
            $"Expected terrain-guided regions to align along >=70% of the synthetic river, got {guidedRiverAlignment:P1} (unguided: {unguidedRiverAlignment:P1}).");
        Assert.True(guidedRiverAlignment > unguidedRiverAlignment + 0.25,
            $"Expected terrain-guided river alignment ({guidedRiverAlignment:P1}) to strongly beat unguided ({unguidedRiverAlignment:P1}).");

        // Metric 2: Mountain transition purity — regions should mostly stay either lowland (< 48) or mountain (>= 48).
        var guidedPurity = MeasureMountainSplitPurity(guidedRegions, mountainStartX: 48.0);
        var unguidedPurity = MeasureMountainSplitPurity(unguidedRegions, mountainStartX: 48.0);
        Assert.True(guidedPurity > 0.90,
            $"Expected high lowland/mountain purity for terrain-guided regions, got {guidedPurity:P1} (unguided: {unguidedPurity:P1}).");
        Assert.True(guidedPurity > unguidedPurity + 0.04,
            $"Expected terrain-guided mountain purity ({guidedPurity:P1}) to exceed unguided ({unguidedPurity:P1}).");
    }

    [Fact]
    public void OrganicBoundaryDistortionPreservesContractAndSupportsMaxOffsetKmOnMicroRegions()
    {
        var mask = CreateRegionalMask(80, 60, margin: 4);
        var options = CreateRegionalOptions(
            targetDiameterKm: 65.0,
            terrainEnabled: false,
            seed: 777,
            boundaries: new BoundaryDistortionOptions
            {
                Enabled = true,
                Algorithm = BoundaryDistortionAlgorithm.Organic,
                Detail = 0.45,
                MaxOffsetKm = 5.5,
                MinLineLengthToCurve = 2.0
            });

        var first = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        first.RunUntil(MapDataKeys.Regions);

        var second = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        second.RunUntil(MapDataKeys.Regions);

        Assert.Empty(RegionGeometryContract.Validate(first.Landmasses, first.Regions));
        Assert.Equal(Signature(first.Regions), Signature(second.Regions));
        Assert.NotEqual(Signature(first.RawRegions), Signature(first.Regions));
        Assert.DoesNotContain(first.RegionDiagnostics, d => d.Code == "distortion-reverted");
    }

    [Fact]
    public void MicroRegionsManyRegionsWithTerrainGuidanceAndRasterizationSatisfiesContract()
    {
        // Regional ~1100 x 825 km landmass with target 65 km micro-regions -> ~180–250 regions.
        const int width = 160;
        const int height = 120;
        var mask = CreateRegionalMask(width, height, margin: 5);
        var (elevation, hydrology, _) = CreateSyntheticRiverAndMountainTerrain(width, height, riverX: 52.5, mountainStartX: 105);

        var spatial = new MapSpatialOptions
        {
            WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
            Coverage = MapCoverage.Regional(new LongitudeInterval(10.0, 14.0), 40.0, 48.0),
            GridMapping = GridMappingKind.Equirectangular,
            Topology = GridTopologyKind.OpenRectangular,
            UnitsPerCell = 1.0,
            LegacyCompatibility = LegacyCompatibilityProfile.None
        };

        var options = new MapGenerationOptions
        {
            Spatial = spatial,
            Seed = 999,
            ShapeExtraction = new ShapeExtractionOptions { SimplifyTolerance = 0.5 },
            Regions = new RegionGenerationOptions
            {
                TargetDiameterKm = 65.0,
                MinAreaRatio = 0.65,
                MaxAreaRatio = 1.85,
                TerrainGuidance = new RegionTerrainGuidanceOptions
                {
                    Enabled = true,
                    DependencyMode = RegionTerrainDependencyMode.UseIfAvailable,
                    RiverWeight = 1.2,
                    MountainTransitionWeight = 0.9,
                    OrganicNoiseStrength = 0.3,
                    RelaxationIterations = 1,
                    BoundarySmoothingIterations = 2
                }
            },
            Boundaries = new BoundaryDistortionOptions
            {
                Enabled = true,
                PreserveTerrainAlignedBorders = true
            }
        };

        var pipeline = new MapGenerationPipelineBuilder()
            .AddStage(new ExtractLandmassesStage())
            .AddStage(new InjectTerrainStage(elevation, hydrology))
            .AddStage(new GenerateRegionsStage())
            .AddStage(new CanonicalizeRegionDraftStage())
            .AddStage(new DistortRegionBoundariesStage())
            .AddRegionRasterization()
            .Build();

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options), pipeline);
        session.RunFull();

        Assert.Empty(RegionGeometryContract.Validate(session.Landmasses, session.Regions));
        Assert.True(session.Regions.Count >= 120, $"Expected 120+ micro-regions, got {session.Regions.Count}.");
        Assert.NotNull(session.RegionRaster);

        var metrics = PhysicalGridMetrics.Create(session.SpatialContext);
        var meanDiaKm = session.Regions.Average(r => PhysicalGridMetrics.AreaKm2ToEquivalentDiameterKm(metrics.EstimatePolygonAreaKm2(r.Shape)));
        Assert.InRange(meanDiaKm, 48.0, 88.0);

        // Every land pixel in the mask must be assigned a valid region ID.
        var assignedLand = mask.LandPoints.Count(p => session.RegionRaster!.GetRegionId(p) > 0);
        Assert.Equal(mask.LandPoints.Count, assignedLand);
    }

    [Fact]
    public void SnapBordersToRiversOnSimplifiedDiagonalCoastlineSatisfiesContractDeterministically()
    {
        // Slanted coastline with SimplifyTolerance = 1.0 so river-snapped and smoothed borders meet
        // diagonal coastline segments at repeating-decimal coordinates.
        const int width = 72;
        const int height = 56;
        var land = new HashSet<GridPoint>();
        for (var y = 4; y < height - 4; y++)
        {
            var leftCoast = 6 + (int)Math.Floor((y - 4) * (11.0 / 48.0));
            var rightCoast = width - 6 - (int)Math.Floor((y - 4) * (13.0 / 48.0));
            for (var x = leftCoast; x <= rightCoast; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var (elevation, hydrology, _) = CreateSyntheticRiverAndMountainTerrain(width, height, riverX: 28.37, mountainStartX: 44);

        var options = new MapGenerationOptions
        {
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Coverage = MapCoverage.Regional(new LongitudeInterval(10.0, 5.0), 42.0, 45.0),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.OpenRectangular,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            Seed = 18907,
            ShapeExtraction = new ShapeExtractionOptions { SimplifyTolerance = 1.0 },
            Regions = new RegionGenerationOptions
            {
                TargetDiameterKm = 45.0,
                MinAreaRatio = 0.65,
                MaxAreaRatio = 1.85,
                TerrainGuidance = new RegionTerrainGuidanceOptions
                {
                    Enabled = true,
                    SnapBordersToRivers = true,
                    RiverWeight = 1.5,
                    MountainTransitionWeight = 1.0,
                    RelaxationIterations = 1,
                    BoundarySmoothingIterations = 2
                }
            },
            Boundaries = new BoundaryDistortionOptions
            {
                Enabled = true,
                PreserveTerrainAlignedBorders = true
            }
        };

        var first = RunWithSyntheticTerrain(mask, options, elevation, hydrology);
        var second = RunWithSyntheticTerrain(mask, options, elevation, hydrology);

        Assert.Equal(Signature(first), Signature(second));
        Assert.True(first.Count >= 12);
        foreach (var coordinate in first.SelectMany(region => region.Shape.Coordinates))
        {
            Assert.Equal(RegionGeometryPrecision.Canonicalize(coordinate.X), coordinate.X);
            Assert.Equal(RegionGeometryPrecision.Canonicalize(coordinate.Y), coordinate.Y);
        }
    }

    [Fact]
    public void MeanderingRiverLockedArcsStayOnPolylineUnderHighChaikinSmoothing()
    {
        const int width = 80;
        const int height = 60;
        var mask = CreateRegionalMask(width, height, margin: 4);
        var (elevation, hydrology, riverPolyline) = CreateSyntheticMeanderingRiverTerrain(width, height, riverX: 38.5, amplitude: 2.8);

        var snappedOptions = CreateRegionalOptions(targetDiameterKm: 70.0, terrainEnabled: true, seed: 4242);
        snappedOptions = new MapGenerationOptions
        {
            Spatial = snappedOptions.Spatial,
            Seed = snappedOptions.Seed,
            ShapeExtraction = snappedOptions.ShapeExtraction,
            Boundaries = snappedOptions.Boundaries,
            Regions = new RegionGenerationOptions
            {
                TargetDiameterKm = snappedOptions.Regions.TargetDiameterKm,
                PointsMultiplier = snappedOptions.Regions.PointsMultiplier,
                MinAreaRatio = snappedOptions.Regions.MinAreaRatio,
                MaxAreaRatio = snappedOptions.Regions.MaxAreaRatio,
                TerrainGuidance = new RegionTerrainGuidanceOptions
                {
                    Enabled = true,
                    RiverWeight = 1.8,
                    SnapBordersToRivers = true,
                    MountainTransitionWeight = 0.0,
                    RidgeWeight = 0.0,
                    WatershedWeight = 0.0,
                    OrganicNoiseStrength = 0.15,
                    RelaxationIterations = 1,
                    BoundarySmoothingIterations = 4
                }
            }
        };

        var unsnappedOptions = new MapGenerationOptions
        {
            Spatial = snappedOptions.Spatial,
            Seed = snappedOptions.Seed,
            ShapeExtraction = snappedOptions.ShapeExtraction,
            Boundaries = snappedOptions.Boundaries,
            Regions = new RegionGenerationOptions
            {
                TargetDiameterKm = snappedOptions.Regions.TargetDiameterKm,
                PointsMultiplier = snappedOptions.Regions.PointsMultiplier,
                MinAreaRatio = snappedOptions.Regions.MinAreaRatio,
                MaxAreaRatio = snappedOptions.Regions.MaxAreaRatio,
                TerrainGuidance = new RegionTerrainGuidanceOptions
                {
                    Enabled = true,
                    RiverWeight = 1.8,
                    SnapBordersToRivers = false,
                    MountainTransitionWeight = 0.0,
                    RidgeWeight = 0.0,
                    WatershedWeight = 0.0,
                    OrganicNoiseStrength = 0.15,
                    RelaxationIterations = 1,
                    BoundarySmoothingIterations = 4
                }
            }
        };

        var snappedRegions = RunWithSyntheticTerrain(mask, snappedOptions, elevation, hydrology);
        var unsnappedRegions = RunWithSyntheticTerrain(mask, unsnappedOptions, elevation, hydrology);

        // River-locked sub-arcs must follow the meander polyline tightly (within 0.2 cells),
        // without Chaikin cutting corners inside meander bends.
        var tightSnappedAlignment = MeasureRiverBoundaryAlignment(snappedRegions, riverPolyline, tolerance: 0.20);
        var tightUnsnappedAlignment = MeasureRiverBoundaryAlignment(unsnappedRegions, riverPolyline, tolerance: 0.20);

        Assert.True(tightSnappedAlignment >= 0.75,
            $"Expected river-locked borders to follow >=75% of the meander polyline within 0.2 cells even at BoundarySmoothingIterations=4, got {tightSnappedAlignment:P1} (unsnapped Chaikin: {tightUnsnappedAlignment:P1}).");
        Assert.True(tightSnappedAlignment > tightUnsnappedAlignment + 0.15,
            $"Expected river-locked tight alignment ({tightSnappedAlignment:P1}) to significantly exceed Chaikin-only alignment ({tightUnsnappedAlignment:P1}).");
    }

    [Fact]
    public void NarrowStripBetweenCloseRiversMergesAcrossMinorTributary()
    {
        const int width = 80;
        const int height = 60;
        var mask = CreateRegionalMask(width, height, margin: 4);
        var (elevation, hydrology, majorPolyline) = CreateSyntheticCloseParallelRiversTerrain(
            width,
            height,
            majorRiverX: 34.5,
            minorTributaryX: 36.3);

        var options = CreateRegionalOptions(targetDiameterKm: 70.0, terrainEnabled: true, seed: 31415);
        var regions = RunWithSyntheticTerrain(mask, options, elevation, hydrology);

        // No narrow 1-2 pixel sliver region should remain trapped between the two close rivers.
        var trappedSlivers = regions.Where(r =>
        {
            var env = r.Shape.EnvelopeInternal;
            return env.Width < 3.0 && env.MinX >= 32.0 && env.MaxX <= 39.0;
        }).ToList();

        Assert.Empty(trappedSlivers);

        // The major river border itself must still be preserved.
        var majorAlignment = MeasureRiverBoundaryAlignment(regions, majorPolyline, tolerance: 0.50);
        Assert.True(majorAlignment >= 0.70,
            $"Expected major river alignment >=70% after narrow-strip cleanup across minor tributary, got {majorAlignment:P1}.");
    }

    [Fact]
    public void PerArcGraduatedFallbackPreservesRiverLockedAndNonConflictingArcs()
    {
        // Build a 3-region 24x24 raster:
        // - Region 1 (top-left, diagonal stair boundary with Region 2 on the right, river-locked boundary with Region 3 below-left)
        // - Region 2 (right half)
        // - Region 3 (bottom-left)
        const int width = 24;
        const int height = 24;
        var labels = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Diagonal border separating region 2 on the right from regions 1 and 3 on the left.
                if (x >= 10 + (y / 2))
                    labels[y * width + x] = 2;
                else if (y < 12)
                    labels[y * width + x] = 1;
                else
                    labels[y * width + x] = 3;
            }
        }

        Coordinate[]? expectedRiverLockedCoords = null;
        Coordinate[]? rawDiagonalCoords = null;

        var geometries = SharedArcGridPolygonizer.Polygonize(
            width,
            height,
            labels,
            originXMapUnits: 0.0,
            originYMapUnits: 0.0,
            unitsPerCell: 1.0,
            internalSmoothingIterations: 2,
            simplifyTolerance: 0.1,
            GeometryFactory.Default,
            customArcPlanner: (arcs, originX, originY, unitsPerCell, smoothIter, internalTol) =>
            {
                var plans = new SharedArcGridPolygonizer.ArcGeometryPlan?[arcs.Count];
                for (var i = 0; i < arcs.Count; i++)
                {
                    var arc = arcs[i];
                    var pairA = Math.Min(arc.RightLabel, arc.LeftLabel);
                    var pairB = Math.Max(arc.RightLabel, arc.LeftLabel);
                    var gridCoords = SharedArcGridPolygonizer.GridVerticesToCoordinates(arc.GridVertices, originX, originY, unitsPerCell);

                    if (pairA == 1 && pairB == 3)
                    {
                        // River-locked arc between regions 1 and 3: smooth custom sine wave with no Chaikin distortion.
                        var riverWave = new List<Coordinate>(gridCoords.Length);
                        for (var k = 0; k < gridCoords.Length; k++)
                        {
                            var t = k / (double)(gridCoords.Length - 1);
                            var waveY = k == 0 || k == gridCoords.Length - 1 ? gridCoords[k].Y : gridCoords[k].Y + 0.45 * Math.Sin(t * Math.PI * 2.0);
                            riverWave.Add(new Coordinate(gridCoords[k].X, waveY));
                        }

                        expectedRiverLockedCoords = riverWave.ToArray();
                        plans[i] = new SharedArcGridPolygonizer.ArcGeometryPlan
                        {
                            IsRiverLocked = true,
                            RiverPreservingLevelCount = 1,
                            Levels = [expectedRiverLockedCoords, SharedArcGridPolygonizer.CollapseCollinearCoordinates(gridCoords)]
                        };
                    }
                    else if (pairA == 2 && pairB == 3)
                    {
                        // Inject a deliberate self-intersecting bow-tie on Level 0 only for the (2, 3) arc,
                        // with gentle Laplacian smoothing on Level 1.
                        var mid = gridCoords[gridCoords.Length / 2];
                        var bowTie = new Coordinate[]
                        {
                            gridCoords[0].Copy(),
                            new(mid.X + 2.0, mid.Y + 2.0),
                            new(mid.X - 2.0, mid.Y + 2.0),
                            new(mid.X + 2.0, mid.Y - 2.0),
                            gridCoords[^1].Copy()
                        };
                        var lapFallback = SharedArcGridPolygonizer.LaplacianSmoothPinned(gridCoords, iterations: 2, alpha: 0.35);
                        plans[i] = new SharedArcGridPolygonizer.ArcGeometryPlan
                        {
                            IsRiverLocked = false,
                            RiverPreservingLevelCount = 0,
                            Levels = [bowTie, lapFallback, SharedArcGridPolygonizer.CollapseCollinearCoordinates(gridCoords)]
                        };
                    }
                    else if (pairA == 1 && pairB == 2)
                    {
                        rawDiagonalCoords = SharedArcGridPolygonizer.CollapseCollinearCoordinates(gridCoords);
                    }
                }

                return plans;
            });

        Assert.Equal(3, geometries.Count);
        Assert.All(geometries.Values, g => Assert.True(g.IsValid));
        Assert.NotNull(expectedRiverLockedCoords);
        Assert.NotNull(rawDiagonalCoords);

        // 1. River-locked arc between 1 and 3 must remain completely intact (not degraded by the conflict on arc 2-3).
        var boundary1 = geometries[1].Boundary;
        var boundary3 = geometries[3].Boundary;
        foreach (var pt in expectedRiverLockedCoords!)
        {
            var pointGeom = GeometryFactory.Default.CreatePoint(pt);
            Assert.True(boundary1.Distance(pointGeom) < 1e-6, $"River-locked vertex {pt} missing from region 1 boundary.");
            Assert.True(boundary3.Distance(pointGeom) < 1e-6, $"River-locked vertex {pt} missing from region 3 boundary.");
        }

        // 2. Non-conflicting diagonal arc between 1 and 2 must remain smoothed (not reverted to raw 90-degree staircase).
        var shared12 = geometries[1].Boundary.Intersection(geometries[2].Boundary);
        var rawStairPointsOnShared12 = rawDiagonalCoords!
            .Skip(1)
            .Take(rawDiagonalCoords.Length - 2)
            .Count(pt => shared12.Distance(GeometryFactory.Default.CreatePoint(pt)) < 1e-4);
        Assert.True(rawStairPointsOnShared12 < rawDiagonalCoords.Length / 2,
            $"Expected non-conflicting diagonal arc 1-2 to stay smoothed, but {rawStairPointsOnShared12}/{rawDiagonalCoords.Length - 2} raw staircase corners remained.");

        // 3. Conflicting arc 2-3 must have landed on smooth Laplacian Level 1 rather than raw 90-degree staircase.
        var shared23 = geometries[2].Boundary.Intersection(geometries[3].Boundary);
        var hasOffGridSmoothVertex = shared23.Coordinates.Any(c =>
            Math.Abs(c.X - Math.Round(c.X)) > 0.05 || Math.Abs(c.Y - Math.Round(c.Y)) > 0.05);
        Assert.True(hasOffGridSmoothVertex, "Expected conflicting arc 2-3 to use gentle Laplacian fallback instead of reverting to a raw 90-degree staircase.");
    }

    private static IReadOnlyList<MapRegion> RunWithSyntheticTerrain(
        MapMask mask,
        MapGenerationOptions options,
        ElevationMap elevation,
        HydrologyMap hydrology)
    {
        var pipeline = new MapGenerationPipelineBuilder()
            .AddStage(new ExtractLandmassesStage())
            .AddStage(new InjectTerrainStage(elevation, hydrology))
            .AddStage(new GenerateRegionsStage())
            .AddStage(new CanonicalizeRegionDraftStage())
            .AddStage(new DistortRegionBoundariesStage())
            .Build();

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options), pipeline);
        session.RunFull();

        Assert.Empty(RegionGeometryContract.Validate(session.Landmasses, session.Regions));
        if (options.Regions.TerrainGuidance.Enabled && options.Boundaries.PreserveTerrainAlignedBorders)
            Assert.Equal(Signature(session.RawRegions), Signature(session.Regions));

        return session.Regions;
    }

    private static double MeasureRiverBoundaryAlignment(
        IReadOnlyList<MapRegion> regions,
        IReadOnlyList<MapPoint> riverPolyline,
        double tolerance)
    {
        var factory = regions[0].Shape.Factory;
        var boundaries = regions.Select(r => r.Shape.Boundary).ToArray();
        var aligned = 0;
        var total = 0;

        // Skip very ends near coastline to measure interior river alignment.
        for (var i = 3; i < riverPolyline.Count - 3; i++)
        {
            var pt = factory.CreatePoint(new Coordinate(riverPolyline[i].X, riverPolyline[i].Y));
            var minDist = boundaries.Min(b => b.Distance(pt));
            if (minDist <= tolerance)
                aligned++;
            total++;
        }

        return total == 0 ? 0.0 : aligned / (double)total;
    }

    private static double MeasureMountainSplitPurity(IReadOnlyList<MapRegion> regions, double mountainStartX)
    {
        var factory = regions[0].Shape.Factory;
        var lowBox = factory.CreatePolygon([
            new Coordinate(-10, -10),
            new Coordinate(mountainStartX, -10),
            new Coordinate(mountainStartX, 10000),
            new Coordinate(-10, 10000),
            new Coordinate(-10, -10)
        ]);

        var totalArea = 0.0;
        var pureArea = 0.0;
        foreach (var region in regions)
        {
            var area = region.Shape.Area;
            if (area <= 0)
                continue;
            var lowArea = region.Shape.Intersection(lowBox).Area;
            var mtnArea = Math.Max(0.0, area - lowArea);
            pureArea += Math.Max(lowArea, mtnArea);
            totalArea += area;
        }

        return totalArea <= 0 ? 0.0 : pureArea / totalArea;
    }

    private static MapMask CreateRegionalMask(int width, int height, int margin = 3)
    {
        var land = new HashSet<GridPoint>();
        for (var y = margin; y < height - margin; y++)
        {
            for (var x = margin; x < width - margin; x++)
                land.Add(new GridPoint(x, y));
        }

        return new MapMask(width, height, land);
    }

    private static MapGenerationOptions CreateRegionalOptions(
        double targetDiameterKm,
        bool terrainEnabled,
        RegionTerrainDependencyMode dependencyMode = RegionTerrainDependencyMode.UseIfAvailable,
        int seed = 12345,
        BoundaryDistortionOptions? boundaries = null)
    {
        var spatial = new MapSpatialOptions
        {
            WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
            Coverage = MapCoverage.Regional(new LongitudeInterval(10.0, 5.0), 42.0, 45.0),
            GridMapping = GridMappingKind.Equirectangular,
            Topology = GridTopologyKind.OpenRectangular,
            UnitsPerCell = 1.0,
            LegacyCompatibility = LegacyCompatibilityProfile.None
        };

        return new MapGenerationOptions
        {
            Spatial = spatial,
            Seed = seed,
            ShapeExtraction = new ShapeExtractionOptions { SimplifyTolerance = 0 },
            Regions = new RegionGenerationOptions
            {
                TargetDiameterKm = targetDiameterKm,
                PointsMultiplier = 3.0,
                MinAreaRatio = 0.65,
                MaxAreaRatio = 1.85,
                TerrainGuidance = new RegionTerrainGuidanceOptions
                {
                    Enabled = terrainEnabled,
                    DependencyMode = dependencyMode,
                    RiverWeight = 1.5,
                    MountainTransitionWeight = 1.2,
                    RidgeWeight = 0.6,
                    WatershedWeight = 0.15,
                    OrganicNoiseStrength = 0.15,
                    RelaxationIterations = 1,
                    BoundarySmoothingIterations = 2
                }
            },
            Boundaries = boundaries ?? new BoundaryDistortionOptions { Enabled = true }
        };
    }

    private static (ElevationMap Elevation, HydrologyMap Hydrology, List<MapPoint> RiverPolyline) CreateSyntheticRiverAndMountainTerrain(
        int width,
        int height,
        double riverX,
        int mountainStartX)
    {
        var len = width * height;
        var elev = new double[len];
        var baseElev = new double[len];
        var tectElev = new double[len];
        var rough = new double[len];
        var erosion = new double[len];
        var classes = new byte[len];
        var pass = new double[len];
        var ridge = new double[len];
        var foothill = new double[len];
        var basin = new double[len];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x < mountainStartX)
                {
                    elev[idx] = 120.0;
                    classes[idx] = (byte)TerrainClassKind.AlluvialPlain;
                    if (x >= mountainStartX - 3)
                        foothill[idx] = 0.6;
                }
                else
                {
                    elev[idx] = 2400.0 + (x - mountainStartX) * 20.0;
                    classes[idx] = (byte)TerrainClassKind.Mountain;
                    foothill[idx] = x <= mountainStartX + 3 ? 0.8 : 0.2;
                    ridge[idx] = x == mountainStartX + 6 ? 0.9 : 0.35;
                }

                baseElev[idx] = elev[idx];
            }
        }

        var elevationMap = new ElevationMap(
            width, height, elev, baseElev, tectElev, rough, erosion, classes, pass, ridge, foothill, basin);

        var riverCells = new byte[len];
        var flowDir = new int[len];
        Array.Fill(flowDir, -1);
        var flowAcc = new double[len];
        var basinIds = new int[len];
        var cells = new List<GridPoint>();
        var polyline = new List<MapPoint>();

        var riverCol = (int)Math.Floor(riverX);
        for (var y = 4; y < height - 4; y++)
        {
            var wobble = Math.Sin(y * 0.2) * 1.4;
            var px = riverX + wobble;
            var gx = Math.Clamp((int)Math.Floor(px), 1, width - 2);
            riverCells[y * width + gx] = 1;
            cells.Add(new GridPoint(gx, y));
            polyline.Add(new MapPoint(px, y + 0.5));
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                basinIds[y * width + x] = x < riverCol ? 1 : (x < mountainStartX ? 2 : 3);
        }

        var river = new RiverSegment(
            Id: 1,
            Cells: cells,
            Polyline: polyline,
            Source: cells[0],
            Mouth: cells[^1],
            DrainageTerminal: cells[^1],
            LandComponentId: 1,
            TargetKind: DrainageTargetKind.Ocean,
            TargetId: 1,
            Discharge: 5000.0,
            LengthCells: cells.Count,
            MeanSlope: 0.002,
            Kind: RiverKind.Plain,
            MouthKind: RiverMouthKind.SimpleMouth,
            Order: 4,
            IsMajor: true,
            VisibleRank: 1.0);

        var hydrologyMap = new HydrologyMap(
            width,
            height,
            elev.ToArray(),
            flowDir,
            flowAcc,
            basinIds,
            riverCells,
            [river],
            [],
            [],
            []);

        return (elevationMap, hydrologyMap, polyline);
    }

    private static (ElevationMap Elevation, HydrologyMap Hydrology, List<MapPoint> RiverPolyline) CreateSyntheticMeanderingRiverTerrain(
        int width,
        int height,
        double riverX,
        double amplitude)
    {
        var len = width * height;
        var elev = Enumerable.Repeat(120.0, len).ToArray();
        var baseElev = elev.ToArray();
        var tectElev = new double[len];
        var rough = new double[len];
        var erosion = new double[len];
        var classes = Enumerable.Repeat((byte)TerrainClassKind.AlluvialPlain, len).ToArray();
        var pass = new double[len];
        var ridge = new double[len];
        var foothill = new double[len];
        var basin = new double[len];

        var elevationMap = new ElevationMap(
            width, height, elev, baseElev, tectElev, rough, erosion, classes, pass, ridge, foothill, basin);

        var riverCells = new byte[len];
        var flowDir = Enumerable.Repeat(-1, len).ToArray();
        var flowAcc = new double[len];
        var basinIds = Enumerable.Repeat(1, len).ToArray();
        var cells = new List<GridPoint>();
        var polyline = new List<MapPoint>();

        // Dense 0.5-cell resampled meandering polyline matching RiverMeanderSimulator output.
        for (var step = 0; step <= (height - 8) * 2; step++)
        {
            var py = 4.0 + step * 0.5;
            var px = riverX + amplitude * Math.Sin((py - 4.0) * 0.28);
            polyline.Add(new MapPoint(px, py));

            var gx = Math.Clamp((int)Math.Floor(px), 1, width - 2);
            var gy = Math.Clamp((int)Math.Floor(py), 1, height - 2);
            if (cells.Count == 0 || cells[^1] != new GridPoint(gx, gy))
            {
                riverCells[gy * width + gx] = 1;
                cells.Add(new GridPoint(gx, gy));
            }
        }

        var river = new RiverSegment(
            Id: 1,
            Cells: cells,
            Polyline: polyline,
            Source: cells[0],
            Mouth: cells[^1],
            DrainageTerminal: cells[^1],
            LandComponentId: 1,
            TargetKind: DrainageTargetKind.Ocean,
            TargetId: 1,
            Discharge: 6000.0,
            LengthCells: cells.Count,
            MeanSlope: 0.001,
            Kind: RiverKind.Plain,
            MouthKind: RiverMouthKind.SimpleMouth,
            Order: 4,
            IsMajor: true,
            VisibleRank: 1.0);

        var hydrologyMap = new HydrologyMap(
            width, height, elev.ToArray(), flowDir, flowAcc, basinIds, riverCells, [river], [], [], []);

        return (elevationMap, hydrologyMap, polyline);
    }

    private static (ElevationMap Elevation, HydrologyMap Hydrology, List<MapPoint> MajorPolyline) CreateSyntheticCloseParallelRiversTerrain(
        int width,
        int height,
        double majorRiverX,
        double minorTributaryX)
    {
        var len = width * height;
        var elev = Enumerable.Repeat(120.0, len).ToArray();
        var baseElev = elev.ToArray();
        var tectElev = new double[len];
        var rough = new double[len];
        var erosion = new double[len];
        var classes = Enumerable.Repeat((byte)TerrainClassKind.AlluvialPlain, len).ToArray();
        var pass = new double[len];
        var ridge = new double[len];
        var foothill = new double[len];
        var basin = new double[len];

        var elevationMap = new ElevationMap(
            width, height, elev, baseElev, tectElev, rough, erosion, classes, pass, ridge, foothill, basin);

        var riverCells = new byte[len];
        var flowDir = Enumerable.Repeat(-1, len).ToArray();
        var flowAcc = new double[len];
        var basinIds = Enumerable.Repeat(1, len).ToArray();

        RiverSegment BuildRiver(int id, double centerX, bool isMajor, int order, out List<MapPoint> poly)
        {
            var cells = new List<GridPoint>();
            poly = [];
            for (var step = 0; step <= (height - 8) * 2; step++)
            {
                var py = 4.0 + step * 0.5;
                var px = centerX + 0.9 * Math.Sin((py - 4.0) * 0.22);
                poly.Add(new MapPoint(px, py));

                var gx = Math.Clamp((int)Math.Floor(px), 1, width - 2);
                var gy = Math.Clamp((int)Math.Floor(py), 1, height - 2);
                if (cells.Count == 0 || cells[^1] != new GridPoint(gx, gy))
                {
                    riverCells[gy * width + gx] = 1;
                    cells.Add(new GridPoint(gx, gy));
                }
            }

            return new RiverSegment(
                Id: id,
                Cells: cells,
                Polyline: poly,
                Source: cells[0],
                Mouth: cells[^1],
                DrainageTerminal: cells[^1],
                LandComponentId: 1,
                TargetKind: DrainageTargetKind.Ocean,
                TargetId: 1,
                Discharge: isMajor ? 6000.0 : 400.0,
                LengthCells: cells.Count,
                MeanSlope: 0.001,
                Kind: RiverKind.Plain,
                MouthKind: RiverMouthKind.SimpleMouth,
                Order: order,
                IsMajor: isMajor,
                VisibleRank: isMajor ? 1.0 : 0.2);
        }

        var majorRiver = BuildRiver(1, majorRiverX, isMajor: true, order: 4, out var majorPolyline);
        var minorRiver = BuildRiver(2, minorTributaryX, isMajor: false, order: 1, out _);

        var hydrologyMap = new HydrologyMap(
            width, height, elev.ToArray(), flowDir, flowAcc, basinIds, riverCells, [majorRiver, minorRiver], [], [], []);

        return (elevationMap, hydrologyMap, majorPolyline);
    }

    private static IReadOnlyList<string> Signature(IEnumerable<MapRegion> regions) =>
        regions.Select(region => string.Join(
            '|',
            region.Id.Value.ToString(CultureInfo.InvariantCulture),
            region.LandmassId.Value.ToString(CultureInfo.InvariantCulture),
            string.Join(';', region.Shape.Coordinates.Select(c => $"{c.X:R},{c.Y:R}")))).ToList();

    private sealed class InjectTerrainStage(ElevationMap elevation, HydrologyMap hydrology) : IMapGenerationStage
    {
        public string Id => "injectSyntheticTerrain";
        public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Mask };
        public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.Elevation, MapDataKeys.Hydrology };

        public void Execute(MapGenerationContext context)
        {
            context.Elevation = elevation;
            context.Hydrology = hydrology;
        }
    }
}
