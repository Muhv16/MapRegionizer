using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Generation.Stages;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Terrain;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class ElevationGenerationContractTests
{
    [Fact]
    public void TerrainSpatialMetricsSmoothFieldPhysicalKmIsScaleInvariantAndSeamFree()
    {
        const double sigmaKm = 420.0;

        // Compare physical Gaussian impulse width across 2x grid resolutions (160x80 vs 320x160).
        static double MeasureHalfMaxRadiusKm(int width, int height, double sigma)
        {
            var spatial = MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                    Topology = GridTopologyKind.CylindricalX
                });
            var metrics = TerrainSpatialMetrics.Create(width, height, spatial);
            var impulse = new double[width * height];

            // Place a physical disk of radius 180 km straddling the antimeridian seam at the equator.
            var centerY = height / 2;
            var center = new GridPoint(0, centerY);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (metrics.DistanceKm(center, new GridPoint(x, y)) <= 180.0)
                        impulse[y * width + x] = 1.0;
                }
            }

            var smoothed = metrics.SmoothFieldPhysicalKm(impulse, sigma);

            // Verify bounds and seam symmetry across X = 0 (wrapping to width - 1 vs +1).
            foreach (var value in smoothed)
            {
                Assert.True(double.IsFinite(value));
                Assert.InRange(value, -1e-9, 1.0 + 1e-9);
            }

            var left = smoothed[centerY * width + (width - 2)];
            var right = smoothed[centerY * width + 2];
            Assert.InRange(Math.Abs(left - right), 0.0, 0.02);

            var peak = smoothed[centerY * width + 0];
            Assert.True(peak > 0.05, $"Expected non-trivial smoothed peak, got {peak:F4}.");

            var halfMax = peak * 0.5;
            var halfRadiusKm = 0.0;
            for (var dx = 1; dx < width / 4; dx++)
            {
                if (smoothed[centerY * width + dx] >= halfMax)
                    halfRadiusKm = dx * metrics.Rows[centerY].StepXKm;
            }

            return halfRadiusKm;
        }

        var coarseHalfKm = MeasureHalfMaxRadiusKm(160, 80, sigmaKm);
        var fineHalfKm = MeasureHalfMaxRadiusKm(320, 160, sigmaKm);

        Assert.True(coarseHalfKm > 250.0, $"Expected physical half-width > 250 km on coarse grid, got {coarseHalfKm:F1} km.");
        Assert.True(fineHalfKm > 250.0, $"Expected physical half-width > 250 km on fine grid, got {fineHalfKm:F1} km.");

        var ratio = fineHalfKm / Math.Max(1.0, coarseHalfKm);
        Assert.InRange(ratio, 0.72, 1.38);
    }

    [Fact]
    public void TerrainNoise3DSphericalAndPlanarFieldsAreBoundedDeterministicAndSeamFree()
    {
        const int width = 96;
        const int height = 48;

        void AssertNoiseContracts(MapSpatialContext spatial, bool expectHorizontalSeamContinuity)
        {
            var metrics = TerrainSpatialMetrics.Create(width, height, spatial);
            var noiseA = new TerrainNoise3D(12345, metrics);
            var noiseB = new TerrainNoise3D(12345, metrics);

            double fbmMin = 1.0, fbmMax = 0.0;
            double warpMin = 1.0, warpMax = 0.0;
            double ridgeMin = 1.0, ridgeMax = 0.0;
            double foldMin = 1.0, foldMax = 0.0;
            var seamDeltaSum = 0.0;
            var interiorDeltaSum = 0.0;
            var interiorSamples = 0;

            for (var y = 0; y < height; y++)
            {
                var prevRidge = 0.0;
                for (var x = 0; x < width; x++)
                {
                    var fbm = noiseA.Fbm(x, y, wavelengthKm: 1800.0, salt: 101, octaves: 4);
                    var fbm2 = noiseB.Fbm(x, y, wavelengthKm: 1800.0, salt: 101, octaves: 4);
                    Assert.Equal(fbm, fbm2);
                    Assert.InRange(fbm, 0.0, 1.0);
                    fbmMin = Math.Min(fbmMin, fbm);
                    fbmMax = Math.Max(fbmMax, fbm);

                    var warp = noiseA.DomainWarpedFbm(x, y, wavelengthKm: 1400.0, warpWavelengthKm: 900.0, warpAmplitudeKm: 350.0, salt: 202, octaves: 3);
                    Assert.Equal(warp, noiseB.DomainWarpedFbm(x, y, 1400.0, 900.0, 350.0, 202, 3));
                    Assert.InRange(warp, 0.0, 1.0);
                    warpMin = Math.Min(warpMin, warp);
                    warpMax = Math.Max(warpMax, warp);

                    var ridge = noiseA.DomainWarpedRidged(x, y, wavelengthKm: 1500.0, warpWavelengthKm: 900.0, warpAmplitudeKm: 250.0, salt: 303, octaves: 4, sharpness: 1.7);
                    Assert.Equal(ridge, noiseB.DomainWarpedRidged(x, y, 1500.0, 900.0, 250.0, 303, 4, 1.7));
                    Assert.InRange(ridge, 0.0, 1.0);
                    ridgeMin = Math.Min(ridgeMin, ridge);
                    ridgeMax = Math.Max(ridgeMax, ridge);

                    if (x > 0)
                    {
                        interiorDeltaSum += Math.Abs(ridge - prevRidge);
                        interiorSamples++;
                    }

                    prevRidge = ridge;

                    var fold = noiseA.AnisotropicFoldFabric(x * 80.0, (y - height / 2.0) * 80.0, strikeWavelengthKm: 650.0, crossWavelengthKm: 190.0, salt: 404);
                    Assert.InRange(fold, 0.0, 1.0);
                    foldMin = Math.Min(foldMin, fold);
                    foldMax = Math.Max(foldMax, fold);
                }

                if (expectHorizontalSeamContinuity)
                {
                    var left = noiseA.DomainWarpedRidged(0, y, 1500.0, 900.0, 250.0, 303, octaves: 4, sharpness: 1.7);
                    var right = noiseA.DomainWarpedRidged(width - 1, y, 1500.0, 900.0, 250.0, 303, octaves: 4, sharpness: 1.7);
                    seamDeltaSum += Math.Abs(left - right);
                }
            }

            Assert.True(fbmMax - fbmMin > 0.25, $"Expected non-degenerate Fbm spread, got {fbmMax - fbmMin:F3}.");
            Assert.True(warpMax - warpMin > 0.25, $"Expected non-degenerate DomainWarpedFbm spread, got {warpMax - warpMin:F3}.");
            Assert.True(ridgeMax - ridgeMin > 0.25, $"Expected non-degenerate Ridged spread, got {ridgeMax - ridgeMin:F3}.");
            Assert.True(foldMax - foldMin > 0.25, $"Expected non-degenerate AnisotropicFold spread, got {foldMax - foldMin:F3}.");

            if (expectHorizontalSeamContinuity)
            {
                var meanSeamDelta = seamDeltaSum / height;
                var meanInteriorDelta = interiorDeltaSum / Math.Max(1, interiorSamples);
                Assert.True(
                    meanSeamDelta <= meanInteriorDelta * 1.45 + 0.02,
                    $"Expected seamless antimeridian continuity (meanSeam={meanSeamDelta:F4} vs meanInterior={meanInteriorDelta:F4}).");
            }
        }

        AssertNoiseContracts(
            MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                    Topology = GridTopologyKind.CylindricalX
                }),
            expectHorizontalSeamContinuity: true);

        AssertNoiseContracts(
            MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.Planar(),
                    Topology = GridTopologyKind.CylindricalX
                }),
            expectHorizontalSeamContinuity: true);

        AssertNoiseContracts(
            MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.Planar(),
                    Topology = GridTopologyKind.Open
                }),
            expectHorizontalSeamContinuity: false);
    }

    [Fact]
    public void ElevationAndLakeStagesDeclareAuthoritativeTectonicDependenciesAndValidOptions()
    {
        var elevationStage = new GenerateElevationStage();
        Assert.Contains(MapDataKeys.CrustalArchitecture, elevationStage.Requires);
        Assert.Contains(MapDataKeys.TectonicHistory, elevationStage.Requires);
        Assert.Contains(MapDataKeys.SedimentaryBasins, elevationStage.Requires);
        Assert.Contains(MapDataKeys.SpatialContext, elevationStage.Requires);

        var lakeStage = new GenerateLakeLevelsStage();
        Assert.Contains(MapDataKeys.CrustalArchitecture, lakeStage.Requires);
        Assert.Contains(MapDataKeys.OrogenProvinces, lakeStage.Requires);
        Assert.Contains(MapDataKeys.SedimentaryBasins, lakeStage.Requires);
        Assert.Contains(MapDataKeys.SpatialContext, lakeStage.Requires);

        var defaults = new ElevationGenerationOptions();
        defaults.Validate();
        Assert.Equal(-9000.0, defaults.MinOceanDepthMeters);
        Assert.Equal(1.0, defaults.PlateauInfluence);
        Assert.Equal(1.0, defaults.AncientOrogenReliefFactor);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ElevationGenerationOptions { PlateauInfluence = -0.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ElevationGenerationOptions { AncientOrogenReliefFactor = -0.1 }.Validate());

        // End-to-end deterministic session check verifying Elevation resolves the full tectonic DAG cleanly.
        var land = new HashSet<GridPoint>();
        for (var y = 16; y < 48; y++)
        {
            for (var x = 24; x < 96; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(120, 60, land);
        var options = new MapGenerationOptions { Seed = 42 };
        var sessionA = MapGenerationSession.Create(mask, options);
        var sessionB = MapGenerationSession.Create(mask, options);
        sessionA.RunUntil(MapDataKeys.Elevation);
        sessionB.RunUntil(MapDataKeys.Elevation);

        Assert.NotNull(sessionA.Elevation);
        Assert.NotNull(sessionA.CrustalArchitecture);
        Assert.NotNull(sessionA.SedimentaryBasins);
        Assert.True(sessionA.Elevation!.ElevationMetersSpan.SequenceEqual(sessionB.Elevation!.ElevationMetersSpan));
    }
}
