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
