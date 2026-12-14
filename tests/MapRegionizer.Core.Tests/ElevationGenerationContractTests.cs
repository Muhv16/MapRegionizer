using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Generation.Stages;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Terrain;
using MapRegionizer.Rendering;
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

    [Fact]
    public void IsostaticLandBaseEliminatesPassiveMarginMoatAndPreservesCratonAndLipHierarchy()
    {
        const int width = 128;
        const int height = 64;
        var length = width * height;

        // Rectangular continent from x=[16..111], y=[10..53] with passive west coast (x=16) and active east coast (x=111).
        var land = new HashSet<GridPoint>();
        for (var y = 10; y < 54; y++)
        {
            for (var x = 16; x < 112; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var oceanicAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var continentalAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var provinceKind = new byte[length];
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var cratonId = new int[length];

        var baseDomain = new byte[length];
        var shieldExposure = new double[length];
        var basinId = new int[length];
        var basinKind = new byte[length];
        var sedThick = new double[length];
        var basinAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var maturity = new double[length];

        var plates = new short[length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                plates[idx] = x >= 114 ? (short)2 : (short)1;

                if (!isLand)
                {
                    crust[idx] = (byte)CrustKind.Oceanic;
                    oceanicAge[idx] = 80.0;
                    crustThickness[idx] = 7.5;
                    lithThickness[idx] = 80.0;
                    baseDomain[idx] = (byte)BaseCrustalDomainKind.DeepOcean;
                    continue;
                }

                crust[idx] = (byte)CrustKind.Continental;
                continentalAge[idx] = 1800.0;
                crustThickness[idx] = 39.5;
                lithThickness[idx] = 195.0;
                cratonId[idx] = 1;
                baseDomain[idx] = (byte)BaseCrustalDomainKind.Craton;
                provinceKind[idx] = (byte)TectonicProvinceKind.CratonPlatform;

                if (x <= 24)
                {
                    coastal[idx] = (byte)CoastalZoneKind.PassiveMargin;
                    crustThickness[idx] = 34.0;
                    lithThickness[idx] = 125.0;
                    cratonId[idx] = 0;
                    baseDomain[idx] = (byte)BaseCrustalDomainKind.ContinentalMargin;
                    provinceKind[idx] = (byte)TectonicProvinceKind.PassiveMarginShelf;
                    basinId[idx] = 1;
                    basinKind[idx] = (byte)SedimentaryBasinKind.PassiveMargin;
                    sedThick[idx] = 3.5;
                }
                else if (x >= 104)
                {
                    coastal[idx] = (byte)CoastalZoneKind.ActiveMargin;
                    crustThickness[idx] = 43.0;
                    lithThickness[idx] = 95.0;
                    cratonId[idx] = 0;
                    baseDomain[idx] = (byte)BaseCrustalDomainKind.ContinentalMargin;
                    provinceKind[idx] = (byte)TectonicProvinceKind.ActiveMargin;
                }
                else if (x is >= 34 and <= 50 && y is >= 22 and <= 42)
                {
                    // Exposed crystalline craton shield.
                    shieldExposure[idx] = 0.90;
                    provinceKind[idx] = (byte)TectonicProvinceKind.CratonShield;
                }
                else if (x is >= 58 and <= 74 && y is >= 22 and <= 42)
                {
                    // Intracratonic sag sedimentary basin.
                    provinceKind[idx] = (byte)TectonicProvinceKind.IntracratonicBasin;
                    basinId[idx] = 2;
                    basinKind[idx] = (byte)SedimentaryBasinKind.IntracratonicSag;
                    sedThick[idx] = 4.2;
                }
                else if (x is >= 80 and <= 96 && y is >= 14 and <= 26)
                {
                    // Continental flood-basalt LIP center region (with magmatic underplating).
                    crustThickness[idx] = 43.5;
                    provinceKind[idx] = (byte)TectonicProvinceKind.LargeIgneousProvince;
                }
            }
        }

        var metrics = TerrainSpatialMetrics.Create(width, height, spatial);
        var distLandKm = metrics.ComputeDistanceKm(mask, sourceIsLand: true);
        var distWaterKm = metrics.ComputeDistanceKm(mask, sourceIsLand: false);

        var architecture = new CrustalArchitectureMap(
            width,
            height,
            [],
            [],
            [],
            distLandKm,
            distWaterKm,
            new double[length],
            baseDomain,
            new int[length],
            cratonId,
            new int[length],
            shieldExposure);

        var activeBoundaryPts = Enumerable.Range(10, 44).Select(y => new GridPoint(114, y)).ToArray();
        var boundaries = new TectonicBoundaryMap(
            width,
            height,
            [
                new PlateBoundarySegment(
                    Id: 1,
                    PlateA: new TectonicPlateId(1),
                    PlateB: new TectonicPlateId(2),
                    Points: activeBoundaryPts,
                    Kind: BoundarySegmentKind.Subduction,
                    BoundaryMode: BoundaryMode.OceanContinentSubduction,
                    Convergence: 1.0,
                    Divergence: 0.0,
                    Shear: 0.1,
                    Activity: 1.0,
                    MeanOceanicAge: 110.0,
                    SubductingOceanicAge: 110.0,
                    SubductingPlate: new TectonicPlateId(2),
                    OverridingPlate: new TectonicPlateId(1),
                    SlabDipDegrees: 40.0)
            ]);

        var lip = new LargeIgneousProvince(
            Id: 1,
            Center: new GridPoint(88, 20),
            AgeMa: 55.0,
            RadiusKm: 650.0,
            IsContinental: true,
            Kind: LargeIgneousProvinceKind.ContinentalFloodBasalt,
            MagmatismKind: MagmatismKind.FloodBasaltLip,
            Intensity: 1.0);

        var plume = new MantlePlumeTrack(
            Id: 1,
            ActiveCenter: new GridPoint(88, 42),
            PlateId: new TectonicPlateId(1),
            TrackPoints: [new GridPoint(88, 42), new GridPoint(85, 42)],
            TrackAgesMa: [0.0, 12.0],
            Intensity: 1.0);

        var history = new TectonicHistory(
            width,
            height,
            [],
            [],
            [],
            [plume.ActiveCenter],
            PlumeTracks: [plume],
            LargeIgneousProvinces: [lip]);

        var basins = new SedimentaryBasinMap(width, height, [], basinId, basinKind, sedThick, basinAge, maturity);
        var crustFields = new CrustFieldMap(width, height, crust, coastal, oceanicAge, continentalAge, nanField, nanField, nanField, provinceKind, crustThickness, lithThickness, cratonId: cratonId);
        var plateDomains = new PlateDomainMap(
            width,
            height,
            plates,
            [
                new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, width * height / 2, new GridPoint(64, 32), new GridVector(0.2, 0), 0.7, 0.5, 1.0, null, IsMicroplate: false),
                new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Oceanic, width * height / 2, new GridPoint(120, 32), new GridVector(-0.8, 0), 0.9, 1.0, 0.6, 110.0, IsMicroplate: false)
            ]);
        var emptyOrogens = new OrogenProvinceMap(width, height, [], new double[length], new double[length], new double[length]);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var input = ElevationInput.Prepare(
            mask,
            crustFields,
            plateDomains,
            boundaries,
            emptyOrogens,
            emptyRifts,
            emptyFeatures,
            waterBodyTopology: null,
            new ElevationGenerationOptions(),
            spatial.GridTopology,
            architecture,
            history,
            basins,
            spatial,
            seed: 42);

        var coastalFields = new CoastalFieldBuilder().Build(input);
        var iso = new IsostaticBaseFieldBuilder().Build(input, coastalFields);

        // Passive coast stays strictly positive (never collapses to 1 m moat), while active coast rises faster.
        var passiveShore = iso.BaseElevation[32 * width + 16];
        var passiveNearCoast = iso.BaseElevation[32 * width + 18];
        var activeNearCoast = iso.BaseElevation[32 * width + 109];
        Assert.True(passiveShore >= 12.0, $"Expected positive passive shoreline base >= 12 m, got {passiveShore:F1} m.");
        Assert.True(activeNearCoast > passiveNearCoast + 120.0, $"Expected active margin ({activeNearCoast:F1} m) to rise steeper than passive margin ({passiveNearCoast:F1} m).");

        // Geological hierarchy: LIP plateau & Plume swell > CratonShield > CratonPlatform > IntracratonicBasin.
        var shieldBase = iso.BaseElevation[32 * width + 42];
        var sagBasinBase = iso.BaseElevation[32 * width + 66];
        var platformBase = iso.BaseElevation[46 * width + 66];
        var lipBase = iso.BaseElevation[20 * width + 88];
        var plumeBase = iso.BaseElevation[42 * width + 88];

        Assert.True(shieldBase > platformBase + 80.0, $"Expected CratonShield ({shieldBase:F1} m) > CratonPlatform ({platformBase:F1} m).");
        Assert.True(platformBase > sagBasinBase + 80.0, $"Expected CratonPlatform ({platformBase:F1} m) > IntracratonicSag ({sagBasinBase:F1} m).");
        Assert.True(lipBase > platformBase + 350.0, $"Expected ContinentalFloodBasalt LIP ({lipBase:F1} m) > CratonPlatform ({platformBase:F1} m) + 350 m.");
        Assert.True(plumeBase > platformBase + 250.0, $"Expected young Plume swell ({plumeBase:F1} m) > CratonPlatform ({platformBase:F1} m) + 250 m.");

        // PlateauInfluence = 0 cleanly removes stepped LIP uplift while keeping base finite.
        var zeroPlateauInput = ElevationInput.Prepare(
            mask, crustFields, plateDomains, boundaries, emptyOrogens, emptyRifts, emptyFeatures,
            null, new ElevationGenerationOptions { PlateauInfluence = 0.0 }, spatial.GridTopology,
            architecture, history, basins, spatial, seed: 42);
        var zeroPlateauIso = new IsostaticBaseFieldBuilder().Build(zeroPlateauInput, new CoastalFieldBuilder().Build(zeroPlateauInput));
        Assert.True(lipBase - zeroPlateauIso.BaseElevation[20 * width + 88] > 300.0);
    }

    [Fact]
    public void PhysicalOceanBathymetryFollowsThermalCoolingTrenchesPlateausAndContinuousShelves()
    {
        const int width = 160;
        const int height = 80;
        var length = width * height;

        // Small land block on the far left (x=[2..12]) to test continuous shelf transition, rest is open ocean.
        var land = new HashSet<GridPoint>();
        for (var y = 20; y < 60; y++)
        {
            for (var x = 2; x < 12; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var oceanicAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var provinceKind = new byte[length];
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var plates = new short[length];

        // Slow MOR at x=50 (y=[8..71]), trench at x=115 (SubductingPlate=1 on left, OverridingPlate=2 on right),
        // volcanic arc at x=122, oceanic plateau centered at (82, 40), plume track along y=64 x=[72..92].
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                plates[idx] = x >= 116 ? (short)2 : (short)1;

                if (mask.IsLand(new GridPoint(x, y)))
                {
                    crust[idx] = (byte)CrustKind.Continental;
                    crustThickness[idx] = 36.5;
                    lithThickness[idx] = 125.0;
                    continue;
                }

                crust[idx] = (byte)CrustKind.Oceanic;
                var ageFromMor = Math.Clamp(Math.Abs(x - 50) * 3.8, 0.0, 200.0);
                oceanicAge[idx] = ageFromMor;
                crustThickness[idx] = 7.0;
                lithThickness[idx] = 12.0 + 9.0 * Math.Sqrt(ageFromMor);
                provinceKind[idx] = (byte)TectonicProvinceKind.OceanicAbyssal;
            }
        }

        var morPoints = Enumerable.Range(8, 64).Select(y => new GridPoint(50, y)).ToArray();
        var trenchPoints = Enumerable.Range(8, 64).Select(y => new GridPoint(115, y)).ToArray();
        var arcPoints = Enumerable.Range(12, 56).Select(y => new GridPoint(122, y)).ToArray();

        var boundaries = new TectonicBoundaryMap(
            width,
            height,
            [
                new PlateBoundarySegment(
                    Id: 1,
                    PlateA: new TectonicPlateId(1),
                    PlateB: new TectonicPlateId(1),
                    Points: morPoints,
                    Kind: BoundarySegmentKind.MidOceanRidge,
                    BoundaryMode: BoundaryMode.MidOceanRidge,
                    Convergence: 0.0,
                    Divergence: 0.45,
                    Shear: 0.0,
                    Activity: 0.9,
                    MeanOceanicAge: 0.0,
                    SubductingOceanicAge: null,
                    SubductingPlate: null,
                    SpreadingRate: 0.40),
                new PlateBoundarySegment(
                    Id: 2,
                    PlateA: new TectonicPlateId(1),
                    PlateB: new TectonicPlateId(2),
                    Points: trenchPoints,
                    Kind: BoundarySegmentKind.Subduction,
                    BoundaryMode: BoundaryMode.OceanOceanSubduction,
                    Convergence: 1.05,
                    Divergence: 0.0,
                    Shear: 0.0,
                    Activity: 1.0,
                    MeanOceanicAge: 140.0,
                    SubductingOceanicAge: 140.0,
                    SubductingPlate: new TectonicPlateId(1),
                    OverridingPlate: new TectonicPlateId(2),
                    SlabDipDegrees: 55.0,
                    VolcanicArcPoints: arcPoints)
            ]);

        var plateauLip = new LargeIgneousProvince(
            Id: 1,
            Center: new GridPoint(84, 34),
            AgeMa: 70.0,
            RadiusKm: 700.0,
            IsContinental: false,
            Kind: LargeIgneousProvinceKind.OceanicPlateau,
            MagmatismKind: MagmatismKind.FloodBasaltLip,
            Intensity: 1.0);

        var oceanPlume = new MantlePlumeTrack(
            Id: 2,
            ActiveCenter: new GridPoint(74, 62),
            PlateId: new TectonicPlateId(1),
            TrackPoints: [new GridPoint(74, 62), new GridPoint(78, 62), new GridPoint(82, 62), new GridPoint(86, 62), new GridPoint(90, 62)],
            TrackAgesMa: [0.0, 22.0, 48.0, 76.0, 108.0],
            Intensity: 1.0);

        var history = new TectonicHistory(
            width,
            height,
            [],
            [],
            [],
            [oceanPlume.ActiveCenter],
            PlumeTracks: [oceanPlume],
            LargeIgneousProvinces: [plateauLip]);

        var crustFields = new CrustFieldMap(width, height, crust, coastal, oceanicAge, nanField, nanField, nanField, nanField, provinceKind, crustThickness, lithThickness);
        var plateDomains = new PlateDomainMap(
            width,
            height,
            plates,
            [
                new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, length / 2, new GridPoint(60, 40), new GridVector(0.6, 0), 0.9, 1.0, 0.6, 80.0, IsMicroplate: false),
                new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Oceanic, length / 2, new GridPoint(135, 40), new GridVector(-0.4, 0), 0.9, 1.0, 0.6, 60.0, IsMicroplate: false)
            ]);
        var emptyOrogens = new OrogenProvinceMap(width, height, [], new double[length], new double[length], new double[length]);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var input = ElevationInput.Prepare(
            mask,
            crustFields,
            plateDomains,
            boundaries,
            emptyOrogens,
            emptyRifts,
            emptyFeatures,
            null,
            new ElevationGenerationOptions(),
            spatial.GridTopology,
            crustalArchitecture: null,
            tectonicHistory: history,
            sedimentaryBasins: null,
            spatialContext: spatial,
            seed: 42);

        var iso = new IsostaticBaseFieldBuilder().Build(input, new CoastalFieldBuilder().Build(input));

        // 1. Parsons-Sclater / Stein-Stein thermal cooling along y=18 (away from plateau/plume).
        var youngDepth = iso.BaseElevation[18 * width + 52]; // ~7.6 Ma
        var oldDepth = iso.BaseElevation[18 * width + 88];   // ~144 Ma
        Assert.True(youngDepth > oldDepth + 1500.0, $"Expected young oceanic crust ({youngDepth:F1} m) >> older abyssal crust ({oldDepth:F1} m) + 1500 m.");

        // 2. Deep subduction trench on the trench axis and deeper on subducting plate side vs overriding side.
        var trenchAxis = iso.BaseElevation[36 * width + 115];
        var subductingFlank = iso.BaseElevation[36 * width + 114];
        var overridingFlank = iso.BaseElevation[36 * width + 117];
        Assert.True(trenchAxis < -6200.0, $"Expected deep subduction trench < -6200 m, got {trenchAxis:F1} m.");
        Assert.True(subductingFlank < overridingFlank - 400.0, $"Expected asymmetric trench deeper on subducting side ({subductingFlank:F1} m) than overriding side ({overridingFlank:F1} m).");

        // 3. Submarine volcanic arc ridge rises above adjacent deep ocean while remaining submarine.
        var arcDepth = iso.BaseElevation[36 * width + 122];
        var behindArcAbyssal = iso.BaseElevation[36 * width + 138];
        Assert.InRange(arcDepth, -3200.0, -500.0);
        Assert.True(arcDepth > behindArcAbyssal + 1200.0, $"Expected submarine volcanic arc ({arcDepth:F1} m) > abyssal ({behindArcAbyssal:F1} m) + 1200 m.");

        // 4. Oceanic plateau LIP lifts abyssal seabed dramatically while remaining submarine.
        var plateauCenter = iso.BaseElevation[34 * width + 84];
        Assert.InRange(plateauCenter, -2000.0, -350.0);
        Assert.True(plateauCenter > oldDepth + 2500.0, $"Expected OceanicPlateau ({plateauCenter:F1} m) > abyssal ({oldDepth:F1} m) + 2500 m.");

        // 5. Oceanic plume seamount chain rises above adjacent abyssal floor and subsides with age.
        var youngSeamount = iso.BaseElevation[62 * width + 74];
        var oldGuyot = iso.BaseElevation[62 * width + 90];
        var nearbyAbyssal = iso.BaseElevation[52 * width + 74];
        Assert.True(youngSeamount > nearbyAbyssal + 800.0, $"Expected active ocean hotspot seamount ({youngSeamount:F1} m) above abyssal ({nearbyAbyssal:F1} m).");
        Assert.True(youngSeamount > oldGuyot + 300.0, $"Expected young plume head ({youngSeamount:F1} m) shallower than old guyot ({oldGuyot:F1} m).");

        // 6. ShelfWidthFactor = 0 and SeaDepthScale = 0.5 remain well-conditioned and finite everywhere.
        var scaledOptions = new ElevationGenerationOptions { ShelfWidthFactor = 0.0, SeaDepthScale = 0.5 };
        var scaledInput = ElevationInput.Prepare(
            mask, crustFields, plateDomains, boundaries, emptyOrogens, emptyRifts, emptyFeatures,
            null, scaledOptions, spatial.GridTopology, null, history, null, spatial, seed: 42);
        var scaledIso = new IsostaticBaseFieldBuilder().Build(scaledInput, new CoastalFieldBuilder().Build(scaledInput));

        Assert.All(scaledIso.BaseElevation, value => Assert.True(double.IsFinite(value)));
        Assert.True(scaledIso.BaseElevation[36 * width + 115] > trenchAxis * 0.75, "Expected SeaDepthScale=0.5 to halve ocean depth.");
    }

    [Fact]
    public void IsostaticBaseFieldBuilderHandlesNullOptionalLayersAndOpenRegionalTopology()
    {
        const int width = 20;
        const int height = 12;
        var length = width * height;

        // Open regional topology with land only on the right half (x >= 10) to verify zero wrap bleed onto x = 0.
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 10; x < width; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                Coverage = MapCoverage.Regional(new LongitudeInterval(10, 26), 35, 45),
                Topology = GridTopologyKind.Open
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var plates = Enumerable.Repeat((short)1, length).ToArray();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                crust[y * width + x] = (byte)(x >= 10 ? CrustKind.Continental : CrustKind.Oceanic);
        }

        // Deliberately leave optional CrustThicknessKm / LithosphereThicknessKm zero and Architecture/History/Basins null.
        var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField);
        var plateDomains = new PlateDomainMap(width, height, plates, [new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Mixed, length, new GridPoint(10, 6), new GridVector(0, 0), 0.5, 0.7, 0.8, null, IsMicroplate: false)]);
        var emptyBoundaries = new TectonicBoundaryMap(width, height, []);
        var emptyOrogens = new OrogenProvinceMap(width, height, [], new double[length], new double[length], new double[length]);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var inputA = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, null, null, null, spatial, seed: 77);
        var inputB = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, null, null, null, spatial, seed: 77);

        var isoA = new IsostaticBaseFieldBuilder().Build(inputA, new CoastalFieldBuilder().Build(inputA));
        var isoB = new IsostaticBaseFieldBuilder().Build(inputB, new CoastalFieldBuilder().Build(inputB));

        Assert.True(isoA.BaseElevation.SequenceEqual(isoB.BaseElevation));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = isoA.BaseElevation[y * width + x];
                Assert.True(double.IsFinite(value));
                if (x >= 10)
                    Assert.True(value >= 1.0, $"Expected land cell ({x},{y}) >= 1 m, got {value:F1} m.");
                else
                    Assert.True(value <= -1.0, $"Expected ocean cell ({x},{y}) <= -1 m, got {value:F1} m.");
            }
        }

        // Far-left ocean edge (x=0) must be strictly deeper than near-shore ocean (x=9) on open topology (no wrap to x=19 land!).
        Assert.True(
            isoA.BaseElevation[6 * width + 0] < isoA.BaseElevation[6 * width + 9] - 1000.0,
            $"Expected open-topology western ocean edge ({isoA.BaseElevation[6 * width + 0]:F1} m) deeper than shelf ({isoA.BaseElevation[6 * width + 9]:F1} m) without wrapping to x=19.");
    }

    [Fact]
    public void OrogenReliefBuilderPreservesMultiAgeEpochHierarchyAndAnisotropicRidges()
    {
        const int width = 200;
        const int height = 80;
        var length = width * height;

        // Large continent spanning x=[8..191], y=[6..73] hosting five separated N-S fold belts of distinct ages.
        var land = new HashSet<GridPoint>();
        for (var y = 6; y < 74; y++)
        {
            for (var x = 8; x < 192; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var plates = Enumerable.Repeat((short)1, length).ToArray();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);
                crustThickness[idx] = isLand ? 38.0 : 7.0;
                lithThickness[idx] = isLand ? 130.0 : 75.0;
            }
        }

        static GridPoint[] BeltPoints(int xCol) =>
            Enumerable.Range(14, 52).Select(y => new GridPoint(xCol, y)).ToArray();

        var alpineBelt = new OrogenProvince(1, BeltPoints(28), Age: 25.0, Activity: 0.95, MeanScore: 0.9, BaseWidth: 2.8, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Alpine, ExhumationLevel: 0.12, PeakCrustThicknessKm: 66.0, ForelandDirection: new GridVector(1, 0));
        var mesozoicBelt = new OrogenProvince(2, BeltPoints(64), Age: 140.0, Activity: 0.55, MeanScore: 0.7, BaseWidth: 2.6, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Mesozoic, ExhumationLevel: 0.36, PeakCrustThicknessKm: 49.5, ForelandDirection: new GridVector(1, 0));
        var hercynianBelt = new OrogenProvince(3, BeltPoints(100), Age: 320.0, Activity: 0.52, MeanScore: 0.65, BaseWidth: 2.5, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Hercynian, ExhumationLevel: 0.62, PeakCrustThicknessKm: 45.0, ForelandDirection: new GridVector(1, 0));
        var caledonianBelt = new OrogenProvince(4, BeltPoints(136), Age: 460.0, Activity: 0.48, MeanScore: 0.60, BaseWidth: 2.5, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Caledonian, ExhumationLevel: 0.78, PeakCrustThicknessKm: 42.5, ForelandDirection: new GridVector(1, 0));
        var baikalianBelt = new OrogenProvince(5, BeltPoints(172), Age: 720.0, Activity: 0.45, MeanScore: 0.55, BaseWidth: 2.4, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Baikalian, ExhumationLevel: 0.88, PeakCrustThicknessKm: 40.5, ForelandDirection: new GridVector(1, 0));

        var orogens = new OrogenProvinceMap(
            width,
            height,
            [alpineBelt, mesozoicBelt, hercynianBelt, caledonianBelt, baikalianBelt],
            new double[length],
            new double[length],
            new double[length]);

        var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, crustThicknessKm: crustThickness, lithosphereThicknessKm: lithThickness);
        var plateDomains = new PlateDomainMap(width, height, plates, [new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, length, new GridPoint(100, 40), new GridVector(0.2, 0), 0.8, 0.5, 1.0, null, IsMicroplate: false)]);
        var emptyBoundaries = new TectonicBoundaryMap(width, height, []);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var input = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, null, null, null, spatial, seed: 42);
        var iso = new IsostaticBaseFieldBuilder().Build(input, new CoastalFieldBuilder().Build(input));
        var relief = new OrogenReliefBuilder().Build(input, iso);

        double BeltStats(int xCol, out double maxRidge, out double maxPass, out double maxFoothill)
        {
            var sum = 0.0;
            var count = 0;
            maxRidge = 0.0;
            maxPass = 0.0;
            maxFoothill = 0.0;
            for (var y = 20; y < 60; y++)
            {
                for (var dx = -2; dx <= 2; dx++)
                {
                    var idx = y * width + (xCol + dx);
                    sum += relief.ReliefMeters[idx];
                    maxRidge = Math.Max(maxRidge, relief.RidgeContinuity[idx]);
                    maxPass = Math.Max(maxPass, relief.MountainPassPotential[idx]);
                    count++;
                }

                // Sample outer piedmont foothills 4 cells off the spine.
                maxFoothill = Math.Max(maxFoothill, relief.FoothillInfluence[y * width + (xCol + 4)]);
            }

            return sum / Math.Max(1, count);
        }

        var alpineMean = BeltStats(28, out var alpineRidge, out var alpinePass, out var alpineFoothill);
        var mesozoicMean = BeltStats(64, out var mesozoicRidge, out _, out _);
        var hercynianMean = BeltStats(100, out var hercynianRidge, out _, out _);
        var caledonianMean = BeltStats(136, out _, out _, out _);
        var baikalianMean = BeltStats(172, out _, out _, out _);

        // Strict multi-age relief hierarchy across all epochs.
        Assert.True(alpineMean > mesozoicMean + 450.0, $"Expected Alpine ({alpineMean:F1} m) >> Mesozoic ({mesozoicMean:F1} m).");
        Assert.True(mesozoicMean > hercynianMean + 150.0, $"Expected Mesozoic ({mesozoicMean:F1} m) > Hercynian ({hercynianMean:F1} m).");
        Assert.True(hercynianMean > caledonianMean + 50.0, $"Expected Hercynian ({hercynianMean:F1} m) > Caledonian ({caledonianMean:F1} m).");
        Assert.True(caledonianMean > baikalianMean + 80.0, $"Expected Caledonian ({caledonianMean:F1} m) > Baikalian ({baikalianMean:F1} m).");
        Assert.True(baikalianMean > 60.0, $"Expected Baikalian ({baikalianMean:F1} m) > 60 m.");

        // RidgeContinuity honestly reflects Alpine AND ancient fold belts (no legacy 0.42 ceiling).
        Assert.True(alpineRidge > 0.65, $"Expected Alpine RidgeContinuity > 0.65, got {alpineRidge:F3}.");
        Assert.True(mesozoicRidge > 0.45, $"Expected Mesozoic RidgeContinuity > 0.45, got {mesozoicRidge:F3}.");
        Assert.True(hercynianRidge > 0.25, $"Expected Hercynian RidgeContinuity > 0.25, got {hercynianRidge:F3}.");
        Assert.True(alpinePass > 0.15, $"Expected non-trivial Alpine mountain passes > 0.15, got {alpinePass:F3}.");
        Assert.True(alpineFoothill > 0.15, $"Expected outer foothills > 0.15, got {alpineFoothill:F3}.");

        // AncientOrogenReliefFactor = 0 suppresses pre-Alpine belts cleanly while preserving Alpine relief.
        var noAncientInput = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions { AncientOrogenReliefFactor = 0.0 }, spatial.GridTopology, null, null, null, spatial, seed: 42);
        var noAncientIso = new IsostaticBaseFieldBuilder().Build(noAncientInput, new CoastalFieldBuilder().Build(noAncientInput));
        var noAncientRelief = new OrogenReliefBuilder().Build(noAncientInput, noAncientIso);

        Assert.Equal(0.0, noAncientRelief.ReliefMeters[40 * width + 64]);
        Assert.Equal(0.0, noAncientRelief.ReliefMeters[40 * width + 100]);
        Assert.Equal(0.0, noAncientRelief.ReliefMeters[40 * width + 136]);
        Assert.True(noAncientRelief.ReliefMeters[40 * width + 28] > 800.0);
    }

    [Fact]
    public void OrogenReliefBuilderFormsAsymmetricHighPlateausAndContinentalVolcanicArcCones()
    {
        const int width = 160;
        const int height = 80;
        var length = width * height;

        var land = new HashSet<GridPoint>();
        for (var y = 8; y < 72; y++)
        {
            for (var x = 10; x < 150; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var plates = new short[length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                plates[idx] = x <= 50 ? (short)1 : (short)2;
                crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);
                // Thickened Tibet-style overriding root west of collisional spine at x=50,
                // and thickened Altiplano root east of subduction arc at x=112.
                crustThickness[idx] = isLand
                    ? (x is >= 43 and <= 51 ? 65.0 : x is >= 111 and <= 118 ? 60.0 : 38.0)
                    : 7.0;
                lithThickness[idx] = isLand ? 110.0 : 70.0;
            }
        }

        // 1. Wide Alpine collisional belt at x=50 with ForelandDirection pointing east (+1, 0) and OverridingPlate=1 (west).
        var collAxis = Enumerable.Range(16, 48).Select(y => new GridPoint(50, y)).ToArray();
        var collProvince = new OrogenProvince(
            Id: 1,
            AxisPoints: collAxis,
            Age: 20.0,
            Activity: 1.0,
            MeanScore: 0.95,
            BaseWidth: 3.5,
            Style: OrogenStyle.Collisional,
            Epoch: OrogenicEpoch.Alpine,
            ExhumationLevel: 0.10,
            PeakCrustThicknessKm: 68.0,
            OverridingPlate: new TectonicPlateId(1),
            ForelandDirection: new GridVector(1.0, 0.0));

        // 2. Shallow-slab Alpine subduction arc at x=112 with inland ForelandDirection (+1, 0) and continental VolcanicArcPoints.
        var arcAxis = Enumerable.Range(16, 48).Select(y => new GridPoint(112, y)).ToArray();
        var arcProvince = new OrogenProvince(
            Id: 2,
            AxisPoints: arcAxis,
            Age: 12.0,
            Activity: 0.95,
            MeanScore: 0.9,
            BaseWidth: 3.0,
            SourceBoundarySegmentId: 9,
            Style: OrogenStyle.SubductionArc,
            Epoch: OrogenicEpoch.Alpine,
            ExhumationLevel: 0.08,
            PeakCrustThicknessKm: 61.0,
            OverridingPlate: new TectonicPlateId(2),
            ForelandDirection: new GridVector(1.0, 0.0));

        var subSeg = new PlateBoundarySegment(
            Id: 9,
            PlateA: new TectonicPlateId(1),
            PlateB: new TectonicPlateId(2),
            Points: Enumerable.Range(16, 48).Select(y => new GridPoint(108, y)).ToArray(),
            Kind: BoundarySegmentKind.Subduction,
            BoundaryMode: BoundaryMode.OceanContinentSubduction,
            Convergence: 1.0,
            Divergence: 0.0,
            Shear: 0.1,
            Activity: 1.0,
            MeanOceanicAge: 70.0,
            SubductingOceanicAge: 70.0,
            SubductingPlate: new TectonicPlateId(1),
            OverridingPlate: new TectonicPlateId(2),
            SlabDipDegrees: 24.0,
            VolcanicArcPoints: arcAxis);

        var boundaries = new TectonicBoundaryMap(width, height, [subSeg]);
        var orogens = new OrogenProvinceMap(width, height, [collProvince, arcProvince], new double[length], new double[length], new double[length]);
        var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, crustThicknessKm: crustThickness, lithosphereThicknessKm: lithThickness);
        var plateDomains = new PlateDomainMap(
            width,
            height,
            plates,
            [
                new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, length / 2, new GridPoint(30, 40), new GridVector(0.5, 0), 0.9, 0.5, 1.0, null, IsMicroplate: false),
                new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, length / 2, new GridPoint(110, 40), new GridVector(-0.5, 0), 0.9, 0.5, 1.0, null, IsMicroplate: false)
            ]);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var inputA = ElevationInput.Prepare(mask, crustFields, plateDomains, boundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, null, null, null, spatial, seed: 42);
        var inputB = ElevationInput.Prepare(mask, crustFields, plateDomains, boundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, null, null, null, spatial, seed: 42);
        var isoA = new IsostaticBaseFieldBuilder().Build(inputA, new CoastalFieldBuilder().Build(inputA));
        var isoB = new IsostaticBaseFieldBuilder().Build(inputB, new CoastalFieldBuilder().Build(inputB));
        var reliefA = new OrogenReliefBuilder().Build(inputA, isoA);
        var reliefB = new OrogenReliefBuilder().Build(inputB, isoB);

        // Strict determinism and finiteness.
        Assert.True(reliefA.ReliefMeters.SequenceEqual(reliefB.ReliefMeters));
        Assert.All(reliefA.ReliefMeters, v => Assert.True(double.IsFinite(v) && v >= 0.0));

        // Collisional high plateau forms strictly on the overriding hinterland (west of x=50, ~250..500 km behind spine),
        // not on the subducting foreland (east of x=50).
        var hinterlandBlend = reliefA.PlateauBlend[40 * width + 48];
        var hinterlandTarget = reliefA.PlateauTargetMeters[40 * width + 48];
        var forelandBlend = reliefA.PlateauBlend[40 * width + 52];
        Assert.True(hinterlandBlend > 0.35, $"Expected collisional hinterland plateau blend > 0.35, got {hinterlandBlend:F3}.");
        Assert.True(hinterlandTarget > 2700.0, $"Expected collisional Tibet-style plateau target > 2700 m, got {hinterlandTarget:F1} m.");
        Assert.Equal(0.0, forelandBlend);

        // Shallow-slab subduction arc forms Altiplano-style plateau on the inland side (~250 km east of x=112).
        var altiplanoBlend = reliefA.PlateauBlend[40 * width + 113];
        var altiplanoTarget = reliefA.PlateauTargetMeters[40 * width + 113];
        Assert.True(altiplanoBlend > 0.30, $"Expected Altiplano plateau blend > 0.30, got {altiplanoBlend:F3}.");
        Assert.True(altiplanoTarget > 2600.0, $"Expected Altiplano plateau target > 2600 m, got {altiplanoTarget:F1} m.");

        // PlateauInfluence = 0 eliminates high orogenic plateaus cleanly.
        var noPlateauInput = ElevationInput.Prepare(mask, crustFields, plateDomains, boundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions { PlateauInfluence = 0.0 }, spatial.GridTopology, null, null, null, spatial, seed: 42);
        var noPlateauRelief = new OrogenReliefBuilder().Build(noPlateauInput, new IsostaticBaseFieldBuilder().Build(noPlateauInput, new CoastalFieldBuilder().Build(noPlateauInput)));
        Assert.Equal(0.0, noPlateauRelief.PlateauBlend[40 * width + 48]);
        Assert.Equal(0.0, noPlateauRelief.PlateauBlend[40 * width + 113]);

        // Continental volcanic arc cones add clear peak uplift along VolcanicArcPoints when VolcanismInfluence > 0.
        var noVolcInput = ElevationInput.Prepare(mask, crustFields, plateDomains, boundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions { VolcanismInfluence = 0.0 }, spatial.GridTopology, null, null, null, spatial, seed: 42);
        var noVolcRelief = new OrogenReliefBuilder().Build(noVolcInput, new IsostaticBaseFieldBuilder().Build(noVolcInput, new CoastalFieldBuilder().Build(noVolcInput)));

        var maxArcConeDelta = 0.0;
        for (var y = 16; y < 64; y++)
            maxArcConeDelta = Math.Max(maxArcConeDelta, reliefA.ReliefMeters[y * width + 112] - noVolcRelief.ReliefMeters[y * width + 112]);
        Assert.True(maxArcConeDelta > 550.0, $"Expected continental stratovolcano cone boost > 550 m along VolcanicArcPoints, got {maxArcConeDelta:F1} m.");
    }

    [Fact]
    public void OrogenReliefBuilderPlungesAcrossStraitsAndGatesHighPlateausInland()
    {
        const int width = 320;
        const int height = 160;
        var length = width * height;

        // Build two large continents separated by a narrow strait hosting a small island, plus a straight active
        // western subduction coast:
        //   Continent A: x in [24..119], y in [24..135]
        //   Strait 1:    x = 120 (125 km wide, narrower than jumpThresholdKm so water-aware splitting is exercised)
        //   Island:      x in [121..122], y in [76..84]
        //   Strait 2:    x = 123
        //   Continent B: x in [124..220], y in [24..135]
        var land = new HashSet<GridPoint>();
        for (var y = 24; y < 136; y++)
        {
            for (var x = 24; x < 120; x++)
                land.Add(new GridPoint(x, y));
            for (var x = 124; x < 220; x++)
                land.Add(new GridPoint(x, y));
        }

        for (var y = 76; y <= 84; y++)
        {
            land.Add(new GridPoint(121, y));
            land.Add(new GridPoint(122, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var plates = new short[length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                plates[idx] = x <= 21 ? (short)3 : (y <= 80 ? (short)1 : (short)2);
                crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);

                if (isLand)
                {
                    if (x <= 28)
                    {
                        coastal[idx] = (byte)CoastalZoneKind.ActiveMargin;
                        crustThickness[idx] = 56.0;
                    }
                    else if (y is >= 70 and <= 84 && x is >= 50 and <= 190)
                    {
                        crustThickness[idx] = 66.0;
                    }
                    else
                    {
                        crustThickness[idx] = 38.0;
                    }

                    lithThickness[idx] = 120.0;
                }
                else
                {
                    crustThickness[idx] = 7.0;
                    lithThickness[idx] = 75.0;
                }
            }
        }

        // Collisional Alpine belt cutting straight east-west across Continent A -> Strait -> Island -> Strait -> Continent B.
        var collAxis = Enumerable.Range(56, 128).Select(x => new GridPoint(x, 80)).ToArray();
        var collProvince = new OrogenProvince(
            Id: 1,
            AxisPoints: collAxis,
            Age: 18.0,
            Activity: 1.0,
            MeanScore: 0.95,
            BaseWidth: 3.0,
            Style: OrogenStyle.Collisional,
            Epoch: OrogenicEpoch.Alpine,
            ExhumationLevel: 0.10,
            PeakCrustThicknessKm: 68.0,
            OverridingPlate: new TectonicPlateId(1),
            ForelandDirection: new GridVector(0.0, 1.0));

        // Active Andean subduction arc hugging the western coast of Continent A (x=25, 1 cell inland from shore x=24).
        var arcAxis = Enumerable.Range(34, 92).Select(y => new GridPoint(25, y)).ToArray();
        var arcProvince = new OrogenProvince(
            Id: 2,
            AxisPoints: arcAxis,
            Age: 12.0,
            Activity: 1.0,
            MeanScore: 0.92,
            BaseWidth: 2.5,
            SourceBoundarySegmentId: 11,
            Style: OrogenStyle.SubductionArc,
            Epoch: OrogenicEpoch.Alpine,
            ExhumationLevel: 0.08,
            PeakCrustThicknessKm: 58.0,
            OverridingPlate: new TectonicPlateId(1),
            ForelandDirection: new GridVector(1.0, 0.0));

        var subSeg = new PlateBoundarySegment(
            Id: 11,
            PlateA: new TectonicPlateId(3),
            PlateB: new TectonicPlateId(1),
            Points: Enumerable.Range(34, 92).Select(y => new GridPoint(21, y)).ToArray(),
            Kind: BoundarySegmentKind.Subduction,
            BoundaryMode: BoundaryMode.OceanContinentSubduction,
            Convergence: 1.0,
            Divergence: 0.0,
            Shear: 0.1,
            Activity: 1.0,
            MeanOceanicAge: 80.0,
            SubductingOceanicAge: 80.0,
            SubductingPlate: new TectonicPlateId(3),
            OverridingPlate: new TectonicPlateId(1),
            SlabDipDegrees: 32.0,
            VolcanicArcPoints: arcAxis);

        var boundaries = new TectonicBoundaryMap(width, height, [subSeg]);
        var orogens = new OrogenProvinceMap(width, height, [collProvince, arcProvince], new double[length], new double[length], new double[length]);
        var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, crustThicknessKm: crustThickness, lithosphereThicknessKm: lithThickness);
        var plateDomains = new PlateDomainMap(
            width,
            height,
            plates,
            [
                new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, length / 2, new GridPoint(110, 50), new GridVector(0, 0.5), 0.9, 0.5, 1.0, null, IsMicroplate: false),
                new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, length / 3, new GridPoint(110, 110), new GridVector(0, -0.5), 0.9, 0.5, 1.0, null, IsMicroplate: false),
                new PlateDomain(new TectonicPlateId(3), TectonicPlateKind.Oceanic, length / 6, new GridPoint(10, 80), new GridVector(0.8, 0), 0.9, 1.0, 0.6, 80.0, IsMicroplate: false)
            ]);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var input = ElevationInput.Prepare(mask, crustFields, plateDomains, boundaries, orogens, emptyRifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, null, null, null, spatial, seed: 42);
        var iso = new IsostaticBaseFieldBuilder().Build(input, new CoastalFieldBuilder().Build(input));
        var orogenRelief = new OrogenReliefBuilder().Build(input, iso);
        var elevation = new ElevationGenerator(42).Generate(
            mask,
            crustFields,
            plateDomains,
            boundaries,
            orogens,
            emptyRifts,
            emptyFeatures,
            null,
            new ElevationGenerationOptions(),
            spatial.GridTopology,
            null,
            null,
            null,
            spatial);

        // 1. Deep continental interior retains full collisional Alpine crest and high hinterland plateau.
        var interiorCrest = elevation.GetElevation(84, 80);
        var interiorPlateauBlend = orogenRelief.PlateauBlend[78 * width + 84];
        Assert.True(interiorCrest > 3500.0, $"Expected continental collisional interior crest > 3500 m, got {interiorCrest:F1} m.");
        Assert.True(interiorPlateauBlend > 0.35, $"Expected deep interior collisional plateau blend > 0.35, got {interiorPlateauBlend:F3}.");

        // 2. Strait shorelines plunge steeply down from the continental spine and NEVER spawn sheer plateau cliffs.
        var westStraitShore = elevation.GetElevation(119, 80);
        var eastStraitShore = elevation.GetElevation(124, 80);
        Assert.True(westStraitShore < interiorCrest - 1800.0, $"Expected west strait shore ({westStraitShore:F1} m) to plunge >> below interior ({interiorCrest:F1} m).");
        Assert.True(eastStraitShore < interiorCrest - 1800.0, $"Expected east strait shore ({eastStraitShore:F1} m) to plunge >> below interior ({interiorCrest:F1} m).");
        Assert.True(westStraitShore < 1900.0 && eastStraitShore < 1900.0, $"Expected strait shoreline cells < 1900 m, got west={westStraitShore:F1} m, east={eastStraitShore:F1} m.");
        Assert.Equal(0.0, orogenRelief.PlateauBlend[78 * width + 119]);
        Assert.Equal(0.0, orogenRelief.PlateauBlend[78 * width + 124]);

        // 3. Small island inside the strait stays mountainous/hilly without becoming a 4500+ m Himalayan snow wall.
        var islandPeak = Math.Max(elevation.GetElevation(121, 80), elevation.GetElevation(122, 80));
        Assert.InRange(islandPeak, 300.0, 2500.0);
        Assert.Equal(0.0, orogenRelief.PlateauBlend[79 * width + 121]);

        // 4. Active subduction coast rises rapidly inland (~125..250 km) while damping the outermost shoreline cell.
        var activeShore = elevation.GetElevation(24, 52);
        var activeInlandCrest = Math.Max(elevation.GetElevation(25, 52), elevation.GetElevation(26, 52));
        Assert.True(activeInlandCrest > 2800.0, $"Expected active subduction arc to reach > 2800 m near coast, got {activeInlandCrest:F1} m.");
        Assert.True(activeShore < activeInlandCrest - 900.0, $"Expected outermost active shoreline ({activeShore:F1} m) distinctly below inland arc crest ({activeInlandCrest:F1} m).");
    }

    [Fact]
    public void EndToEndMultiAgeOrogenHierarchyHoldsOnGlobalContinentMask()
    {
        const int width = 200;
        const int height = 100;
        var land = new HashSet<GridPoint>();

        // Two realistic continents separated by ocean so tectonics generates active Alpine & ancient fold belts.
        for (var y = 18; y < 82; y++)
        {
            for (var x = 22; x < 84; x++)
                land.Add(new GridPoint(x, y));
            for (var x = 114; x < 176; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
        session.RunUntil(MapDataKeys.Elevation);

        var elevation = session.Elevation!;
        var crustFields = session.CrustFields!;
        var orogens = session.OrogenProvinces!;

        var alpineElevs = new List<double>();
        var ancientElevs = new List<double>();
        var platformElevs = new List<double>();
        var maxRidge = 0.0;
        var maxElevation = double.NegativeInfinity;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!mask.IsLand(new GridPoint(x, y)))
                    continue;

                var h = elevation.GetElevation(x, y);
                maxElevation = Math.Max(maxElevation, h);
                maxRidge = Math.Max(maxRidge, elevation.GetRidgeContinuity(x, y));

                var epoch = orogens.GetEpoch(x, y);
                var prov = crustFields.GetProvinceKind(x, y);

                if (epoch == OrogenicEpoch.Alpine)
                    alpineElevs.Add(h);
                else if (epoch is not OrogenicEpoch.None)
                    ancientElevs.Add(h);

                if (prov == TectonicProvinceKind.CratonPlatform)
                    platformElevs.Add(h);
            }
        }

        Assert.True(alpineElevs.Count >= 30, $"Expected Alpine belt land cells, got {alpineElevs.Count}.");
        Assert.True(ancientElevs.Count >= 50, $"Expected ancient fold-belt land cells, got {ancientElevs.Count}.");
        Assert.True(platformElevs.Count >= 50, $"Expected CratonPlatform land cells, got {platformElevs.Count}.");

        alpineElevs.Sort();
        ancientElevs.Sort();
        platformElevs.Sort();

        var alpineMedian = alpineElevs[alpineElevs.Count / 2];
        var ancientP90 = ancientElevs[(int)(ancientElevs.Count * 0.90)];
        var platformMedian = platformElevs[platformElevs.Count / 2];

        Assert.True(alpineMedian > platformMedian + 700.0, $"Expected Alpine median ({alpineMedian:F1} m) >> CratonPlatform median ({platformMedian:F1} m).");
        Assert.True(ancientP90 > platformMedian + 250.0, $"Expected ancient fold-belt p90 ({ancientP90:F1} m) > CratonPlatform median ({platformMedian:F1} m) + 250 m.");
        Assert.True(maxRidge > 0.50, $"Expected RidgeContinuity > 0.50 on generated ranges, got {maxRidge:F3}.");
        Assert.True(maxElevation < 8400.0, $"Expected soft summit compression to avoid flat 8500 m clipping, got max={maxElevation:F1} m.");
    }

    [Fact]
    public void ExtensionalAndIntraplateBuilderSculptsContinentalRiftsDiffuseExtensionAulacogensAndGreenstoneShields()
    {
        const int width = 160;
        const int height = 80;
        var length = width * height;

        var land = new HashSet<GridPoint>();
        for (var y = 8; y < 72; y++)
        {
            for (var x = 10; x < 150; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var plates = new short[length];
        var baseDomain = new byte[length];
        var landCompId = new int[length];
        var cratonId = new int[length];
        var blockId = new int[length];
        var shieldExposure = new double[length];
        var distLandKm = new double[length];
        var distWaterKm = new double[length];
        var medialAxis = new double[length];

        var metrics = TerrainSpatialMetrics.Create(width, height, spatial);
        var computedDistWater = metrics.ComputeDistanceKm(mask, sourceIsLand: false);
        var computedDistLand = metrics.ComputeDistanceKm(mask, sourceIsLand: true);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                plates[idx] = 1;
                crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);
                crustThickness[idx] = isLand ? 37.5 : 7.0;
                lithThickness[idx] = isLand ? 130.0 : 70.0;
                distWaterKm[idx] = computedDistWater[idx];
                distLandKm[idx] = computedDistLand[idx];
                baseDomain[idx] = (byte)(isLand ? BaseCrustalDomainKind.ContinentalMargin : BaseCrustalDomainKind.DeepOcean);
                landCompId[idx] = isLand ? 1 : 0;
                blockId[idx] = isLand ? 1 : 0;

                // Exposed crystalline shield on the eastern interior (x in [122..144]).
                if (isLand && x is >= 122 and <= 144)
                {
                    baseDomain[idx] = (byte)BaseCrustalDomainKind.Craton;
                    cratonId[idx] = 1;
                    shieldExposure[idx] = 0.88;
                }
            }
        }

        var architecture = new CrustalArchitectureMap(
            width,
            height,
            [new ContinentalComponent(1, new GridPoint(80, 40), land.Count, land.Count * metrics.MeanCellKm * metrics.MeanCellKm, IsMajorContinent: true)],
            [new CratonCore(1, 1, new GridPoint(132, 40), 4_000_000.0, 500, 2900.0, 210.0, IsShieldDominant: true)],
            [],
            distLandKm,
            distWaterKm,
            medialAxis,
            baseDomain,
            landCompId,
            cratonId,
            blockId,
            shieldExposure);

        // 1. Active ContinentalRift at x=34 (half-width ~1.4 cells ≈ 350 km -> graben at x=34, shoulder peaks near x=33/35).
        var contRiftAxis = Enumerable.Range(22, 36).Select(y => new GridPoint(34, y)).ToArray();
        var contRiftSeg = new RiftProvinceSegment(new GridPoint(34, 40), new GridVector(0.0, 1.0), Length: 24.0, Width: 1.8, Strength: 1.0, IsFailedArm: false);
        var contRift = new RiftProvince(1, RiftProvinceKind.ContinentalRift, contRiftAxis, [contRiftSeg], Age: 6.0, Activity: 1.0, MeanScore: 0.9, BaseWidth: 1.8);

        // 2. DiffuseExtension (Basin & Range) at x=76.
        var diffAxis = Enumerable.Range(22, 36).Select(y => new GridPoint(76, y)).ToArray();
        var diffSeg = new RiftProvinceSegment(new GridPoint(76, 40), new GridVector(0.0, 1.0), Length: 24.0, Width: 2.6, Strength: 0.95, IsFailedArm: false);
        var diffRift = new RiftProvince(2, RiftProvinceKind.DiffuseExtension, diffAxis, [diffSeg], Age: 14.0, Activity: 0.9, MeanScore: 0.8, BaseWidth: 2.6);

        // 3. Ancient buried Aulacogen at x=106.
        var aulAxis = Enumerable.Range(24, 32).Select(y => new GridPoint(106, y)).ToArray();
        var aulSeg = new RiftProvinceSegment(new GridPoint(106, 40), new GridVector(0.0, 1.0), Length: 20.0, Width: 1.4, Strength: 0.75, IsFailedArm: false);
        var aulRift = new RiftProvince(3, RiftProvinceKind.Aulacogen, aulAxis, [aulSeg], Age: 680.0, Activity: 0.55, MeanScore: 0.65, BaseWidth: 1.4);

        var rifts = new RiftProvinceMap(
            width,
            height,
            [contRift, diffRift, aulRift],
            new double[length],
            new double[length],
            new double[length],
            new double[length],
            new double[length],
            new double[length]);

        // 4. Archean greenstone belt inside exposed shield at x=132 + active continental plume at (56, 40).
        var greenstonePts = Enumerable.Range(24, 32).Select(y => new GridPoint(132, y)).ToArray();
        var history = new TectonicHistory(
            width,
            height,
            [],
            [],
            [new GridPoint(132, 40)],
            [new GridPoint(56, 40)],
            PlumeTracks: [new MantlePlumeTrack(1, new GridPoint(56, 40), new TectonicPlateId(1), [new GridPoint(56, 40), new GridPoint(54, 40)], [0.0, 12.0], Intensity: 1.0)],
            GreenstoneBelts: [new GreenstoneBeltTrace(1, 1, greenstonePts, AgeMa: 2800.0, Intensity: 1.0)]);

        var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, crustThicknessKm: crustThickness, lithosphereThicknessKm: lithThickness, cratonId: cratonId);
        var plateDomains = new PlateDomainMap(width, height, plates, [new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, length, new GridPoint(80, 40), new GridVector(0.4, 0.0), 0.8, 0.5, 1.0, null, IsMicroplate: false)]);
        var emptyBoundaries = new TectonicBoundaryMap(width, height, []);
        var emptyOrogens = new OrogenProvinceMap(width, height, [], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var inputA = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, rifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, architecture, history, null, spatial, seed: 42);
        var inputB = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, rifts, emptyFeatures, null, new ElevationGenerationOptions(), spatial.GridTopology, architecture, history, null, spatial, seed: 42);

        var isoA = new IsostaticBaseFieldBuilder().Build(inputA, new CoastalFieldBuilder().Build(inputA));
        var orogenA = new OrogenReliefBuilder().Build(inputA, isoA);
        var extA = new ExtensionalAndIntraplateBuilder().Build(inputA, isoA, orogenA);

        var isoB = new IsostaticBaseFieldBuilder().Build(inputB, new CoastalFieldBuilder().Build(inputB));
        var orogenB = new OrogenReliefBuilder().Build(inputB, isoB);
        var extB = new ExtensionalAndIntraplateBuilder().Build(inputB, isoB, orogenB);

        // Strict determinism and finiteness.
        Assert.True(extA.ReliefMeters.SequenceEqual(extB.ReliefMeters));
        Assert.All(extA.ReliefMeters, v => Assert.True(double.IsFinite(v)));

        // Continental rift: flanking border-fault shoulder rises substantially above central graben floor and is protected from erosion.
        var grabenElev = isoA.BaseElevation[40 * width + 34] + extA.ReliefMeters[40 * width + 34];
        var shoulderPeak = Math.Max(
            isoA.BaseElevation[40 * width + 32] + extA.ReliefMeters[40 * width + 32],
            isoA.BaseElevation[40 * width + 36] + extA.ReliefMeters[40 * width + 36]);
        var maxShoulderProtect = Math.Max(extA.EscarpmentProtection[40 * width + 32], extA.EscarpmentProtection[40 * width + 36]);
        Assert.True(shoulderPeak > grabenElev + 550.0, $"Expected continental rift shoulder ({shoulderPeak:F1} m) > graben ({grabenElev:F1} m) + 550 m.");
        Assert.True(maxShoulderProtect > 0.35, $"Expected rift shoulder escarpment protection > 0.35, got {maxShoulderProtect:F3}.");

        // DiffuseExtension: elevated horst-and-graben contrast across the extended province.
        var diffValues = new List<double>();
        for (var x = 72; x <= 80; x++)
            diffValues.Add(extA.ReliefMeters[40 * width + x]);
        var diffSpread = diffValues.Max() - diffValues.Min();
        Assert.True(diffSpread > 300.0, $"Expected DiffuseExtension horst-and-graben contrast > 300 m, got {diffSpread:F1} m.");

        // Ancient Aulacogen: gentle negative continental trough along axis with negligible shoulders.
        var aulacogenOffset = extA.ReliefMeters[40 * width + 106];
        Assert.InRange(aulacogenOffset, -260.0, -45.0);

        // Exposed CratonShield & GreenstoneBelt: greenstone axis rises distinctly above adjacent shield cells.
        var greenstoneLift = extA.ReliefMeters[40 * width + 132];
        var shieldFlankLift = extA.ReliefMeters[40 * width + 139];
        Assert.True(greenstoneLift > shieldFlankLift + 80.0, $"Expected Archean greenstone ridge ({greenstoneLift:F1} m) > surrounding shield ({shieldFlankLift:F1} m) + 80 m.");

        // Active continental plume volcanic edifice builds a sharp protected volcanic cone when VolcanismInfluence > 0.
        var noVolcInput = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, rifts, emptyFeatures, null, new ElevationGenerationOptions { VolcanismInfluence = 0.0 }, spatial.GridTopology, architecture, history, null, spatial, seed: 42);
        var noVolcIso = new IsostaticBaseFieldBuilder().Build(noVolcInput, new CoastalFieldBuilder().Build(noVolcInput));
        var noVolcExt = new ExtensionalAndIntraplateBuilder().Build(noVolcInput, noVolcIso, new OrogenReliefBuilder().Build(noVolcInput, noVolcIso));
        var plumeConeDelta = extA.ReliefMeters[40 * width + 56] - noVolcExt.ReliefMeters[40 * width + 56];
        Assert.True(plumeConeDelta > 280.0, $"Expected active continental plume volcanic edifice boost > 280 m, got {plumeConeDelta:F1} m.");
        Assert.True(extA.EscarpmentProtection[40 * width + 56] > 0.50);

        // RiftInfluence = 0 cleanly disables all extensional rift relief.
        var noRiftInput = ElevationInput.Prepare(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, rifts, emptyFeatures, null, new ElevationGenerationOptions { RiftInfluence = 0.0 }, spatial.GridTopology, architecture, history, null, spatial, seed: 42);
        var noRiftIso = new IsostaticBaseFieldBuilder().Build(noRiftInput, new CoastalFieldBuilder().Build(noRiftInput));
        var noRiftExt = new ExtensionalAndIntraplateBuilder().Build(noRiftInput, noRiftIso, new OrogenReliefBuilder().Build(noRiftInput, noRiftIso));
        Assert.Equal(0.0, noRiftExt.ReliefMeters[40 * width + 34]);
        Assert.Equal(0.0, noRiftExt.ReliefMeters[40 * width + 106]);
    }

    [Fact]
    public void AuthoritativeBasinFieldBuilderPopulatesBasinInfluenceAndPreservesHighIntermontaneBasins()
    {
        const int width = 160;
        const int height = 80;
        var length = width * height;

        var land = new HashSet<GridPoint>();
        for (var y = 8; y < 72; y++)
        {
            for (var x = 10; x < 150; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });

        var crust = new byte[length];
        var coastal = new byte[length];
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var crustThickness = new double[length];
        var lithThickness = new double[length];
        var plates = new short[length];

        var basinId = new int[length];
        var basinKind = new byte[length];
        var sedThickness = new double[length];
        var basinAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var maturity = new double[length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                plates[idx] = 1;
                crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);
                // Thick Alpine crustal root around x in [102..130] to host a high intermontane basin at x in [112..120].
                crustThickness[idx] = isLand
                    ? (x is >= 102 and <= 130 ? 60.0 : 37.5)
                    : 7.0;
                lithThickness[idx] = isLand ? 130.0 : 70.0;

                if (!isLand)
                    continue;

                // 1. IntracratonicSag lowland basin at x in [28..52], y in [26..54].
                if (x is >= 28 and <= 52 && y is >= 26 and <= 54)
                {
                    basinId[idx] = 1;
                    basinKind[idx] = (byte)SedimentaryBasinKind.IntracratonicSag;
                    sedThickness[idx] = 4.0;
                    basinAge[idx] = 420.0;
                    maturity[idx] = 0.45;
                }
                // 2. Foreland basin at x in [74..92], y in [24..56].
                else if (x is >= 74 and <= 92 && y is >= 24 and <= 56)
                {
                    basinId[idx] = 2;
                    basinKind[idx] = (byte)SedimentaryBasinKind.Foreland;
                    sedThickness[idx] = 5.4;
                    basinAge[idx] = 45.0;
                    maturity[idx] = 0.55;
                }
                // 3. Elevated Intermontane basin inside thickened Alpine fold belt at x in [113..119], y in [30..50].
                else if (x is >= 113 and <= 119 && y is >= 30 and <= 50)
                {
                    basinId[idx] = 3;
                    basinKind[idx] = (byte)SedimentaryBasinKind.Intermontane;
                    sedThickness[idx] = 2.6;
                    basinAge[idx] = 25.0;
                    maturity[idx] = 0.35;
                }
            }
        }

        var sedBasins = new SedimentaryBasinMap(
            width,
            height,
            [
                new SedimentaryBasin(1, SedimentaryBasinKind.IntracratonicSag, 420.0, 4.0, 0.45, 725, new GridPoint(40, 40)),
                new SedimentaryBasin(2, SedimentaryBasinKind.Foreland, 45.0, 5.4, 0.55, 627, new GridPoint(83, 40), RelatedOrogenId: 1),
                new SedimentaryBasin(3, SedimentaryBasinKind.Intermontane, 25.0, 2.6, 0.35, 147, new GridPoint(116, 40), RelatedOrogenId: 1)
            ],
            basinId,
            basinKind,
            sedThickness,
            basinAge,
            maturity);

        // Two flanking Alpine ridges at x=106 and x=126 framing the intermontane basin at x=116.
        var westRidge = new OrogenProvince(1, Enumerable.Range(16, 48).Select(y => new GridPoint(106, y)).ToArray(), 18.0, 1.0, 0.9, 2.4, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Alpine, ExhumationLevel: 0.10, PeakCrustThicknessKm: 62.0);
        var eastRidge = new OrogenProvince(2, Enumerable.Range(16, 48).Select(y => new GridPoint(126, y)).ToArray(), 18.0, 1.0, 0.9, 2.4, Style: OrogenStyle.Collisional, Epoch: OrogenicEpoch.Alpine, ExhumationLevel: 0.10, PeakCrustThicknessKm: 62.0);
        var orogens = new OrogenProvinceMap(width, height, [westRidge, eastRidge], new double[length], new double[length], new double[length]);

        var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, crustThicknessKm: crustThickness, lithosphereThicknessKm: lithThickness);
        var plateDomains = new PlateDomainMap(width, height, plates, [new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, length, new GridPoint(80, 40), new GridVector(0.3, 0.0), 0.8, 0.5, 1.0, null, IsMicroplate: false)]);
        var emptyBoundaries = new TectonicBoundaryMap(width, height, []);
        var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
        var emptyFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

        var elevation = new ElevationGenerator(42).Generate(
            mask,
            crustFields,
            plateDomains,
            emptyBoundaries,
            orogens,
            emptyRifts,
            emptyFeatures,
            null,
            new ElevationGenerationOptions(),
            spatial.GridTopology,
            null,
            null,
            sedBasins,
            spatial);

        // Live BasinInfluence across all authoritative basins and zero in ocean.
        Assert.True(elevation.GetBasinInfluence(40, 40) > 0.70, $"Expected high IntracratonicSag BasinInfluence, got {elevation.GetBasinInfluence(40, 40):F3}.");
        Assert.True(elevation.GetBasinInfluence(83, 40) > 0.70, $"Expected high Foreland BasinInfluence, got {elevation.GetBasinInfluence(83, 40):F3}.");
        Assert.True(elevation.GetBasinInfluence(116, 40) > 0.55, $"Expected live Intermontane BasinInfluence, got {elevation.GetBasinInfluence(116, 40):F3}.");
        Assert.Equal(0.0, elevation.GetBasinInfluence(2, 2));

        // IntracratonicSag is leveled into a smooth lowland.
        var sagElev = elevation.GetElevation(40, 40);
        Assert.InRange(sagElev, 80.0, 380.0);

        // High Intermontane basin stays genuinely elevated inside the mountain belt (> 950 m, NEVER pulled down to 150 m)
        // while sitting clearly lower and smoother than the flanking Alpine ridges!
        var intermontaneElev = elevation.GetElevation(116, 40);
        var westCrestElev = elevation.GetElevation(106, 40);
        var eastCrestElev = elevation.GetElevation(126, 40);
        Assert.True(intermontaneElev > 950.0, $"Expected elevated Intermontane basin > 950 m, got {intermontaneElev:F1} m.");
        Assert.True(intermontaneElev < Math.Min(westCrestElev, eastCrestElev) - 500.0, $"Expected Intermontane basin ({intermontaneElev:F1} m) lower than flanking Alpine crests ({westCrestElev:F1}, {eastCrestElev:F1} m).");
        Assert.True(elevation.GetRoughness(116, 40) < elevation.GetRoughness(106, 40), "Expected Intermontane floor smoother than flanking Alpine ridge.");
    }

    [Fact]
    public void IslandProfilesScalePhysicallyByAreaKm2AndRespectLandComponentBoundaries()
    {
        static (double VolcanicPeak, double ShelfCenter, double NearbyContinentBefore, double NearbyContinentWithIslands) RunIslandScenario(
            int width,
            int height,
            double smallIslandReliefFactor)
        {
            var length = width * height;
            var scale = width / 160;
            var land = new HashSet<GridPoint>();

            void AddDisk(int cx, int cy, int r)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    for (var dx = -r; dx <= r; dx++)
                    {
                        if (dx * dx + dy * dy <= r * r)
                            land.Add(new GridPoint(cx + dx, cy + dy));
                    }
                }
            }

            // Two physically comparable small islands (~62..78k km^2) across 2x grid resolutions + a nearby continent.
            var volcCenter = new GridPoint(36 * scale, 40 * scale);
            var shelfCenter = new GridPoint(84 * scale, 40 * scale);
            var islandRadius = scale == 1 ? 0 : 1;
            AddDisk(volcCenter.X, volcCenter.Y, islandRadius);
            AddDisk(shelfCenter.X, shelfCenter.Y, islandRadius);

            for (var y = 20 * scale; y < 60 * scale; y++)
            {
                for (var x = 40 * scale; x < 64 * scale; x++)
                    land.Add(new GridPoint(x, y));
            }

            var mask = new MapMask(width, height, land);
            var spatial = MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                    Topology = GridTopologyKind.CylindricalX
                });
            var metrics = TerrainSpatialMetrics.Create(width, height, spatial);

            var crust = new byte[length];
            var coastal = new byte[length];
            var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
            var crustThickness = new double[length];
            var lithThickness = new double[length];
            var plates = new short[length];
            var baseDomain = new byte[length];
            var landCompId = new int[length];
            var cratonId = new int[length];
            var blockId = new int[length];
            var distWaterKm = metrics.ComputeDistanceKm(mask, sourceIsLand: false);
            var distLandKm = metrics.ComputeDistanceKm(mask, sourceIsLand: true);

            double volcAreaKm2 = 0.0, shelfAreaKm2 = 0.0, contAreaKm2 = 0.0;
            int volcCells = 0, shelfCells = 0, contCells = 0;

            for (var y = 0; y < height; y++)
            {
                var cellArea = metrics.Rows[y].AreaKm2;
                for (var x = 0; x < width; x++)
                {
                    var idx = y * width + x;
                    var isLand = mask.IsLand(new GridPoint(x, y));
                    plates[idx] = 1;
                    crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);
                    crustThickness[idx] = isLand ? 36.5 : 7.0;
                    lithThickness[idx] = isLand ? 125.0 : 70.0;
                    baseDomain[idx] = (byte)(isLand ? BaseCrustalDomainKind.ContinentalMargin : BaseCrustalDomainKind.DeepOcean);

                    if (!isLand)
                        continue;

                    if (x < 40 * scale)
                    {
                        landCompId[idx] = 1;
                        volcAreaKm2 += cellArea;
                        volcCells++;
                    }
                    else if (x < 70 * scale)
                    {
                        landCompId[idx] = 2;
                        contAreaKm2 += cellArea;
                        contCells++;
                    }
                    else
                    {
                        landCompId[idx] = 3;
                        shelfAreaKm2 += cellArea;
                        shelfCells++;
                    }
                }
            }

            var architecture = new CrustalArchitectureMap(
                width,
                height,
                [
                    new ContinentalComponent(1, volcCenter, volcCells, volcAreaKm2, IsMajorContinent: false),
                    new ContinentalComponent(2, new GridPoint(52 * scale, 40 * scale), contCells, contAreaKm2, IsMajorContinent: true),
                    new ContinentalComponent(3, shelfCenter, shelfCells, shelfAreaKm2, IsMajorContinent: false)
                ],
                [],
                [],
                distLandKm,
                distWaterKm,
                new double[length],
                baseDomain,
                landCompId,
                cratonId,
                blockId);

            var islands = new[]
            {
                new TectonicIsland(volcCenter, IslandKind.VolcanicArc, volcCells, new TectonicPlateId(1)),
                new TectonicIsland(shelfCenter, IslandKind.ShelfArchipelago, shelfCells, new TectonicPlateId(1))
            };

            var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, crustThicknessKm: crustThickness, lithosphereThicknessKm: lithThickness);
            var plateDomains = new PlateDomainMap(width, height, plates, [new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, length, new GridPoint(80, 40), new GridVector(0.2, 0.0), 0.7, 0.5, 1.0, null, IsMicroplate: false)]);
            var emptyBoundaries = new TectonicBoundaryMap(width, height, []);
            var emptyOrogens = new OrogenProvinceMap(width, height, [], new double[length], new double[length], new double[length]);
            var emptyRifts = new RiftProvinceMap(width, height, [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

            var withIslandsFeatures = new TectonicFeatureMap(width, height, [], islands, new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);
            var withoutIslandsFeatures = new TectonicFeatureMap(width, height, [], [], new double[length], new double[length], new double[length], new double[length], new double[length], new double[length]);

            var options = new ElevationGenerationOptions { SmallIslandReliefFactor = smallIslandReliefFactor };
            var elevWith = new ElevationGenerator(42).Generate(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, emptyRifts, withIslandsFeatures, null, options, spatial.GridTopology, architecture, null, null, spatial);
            var elevWithout = new ElevationGenerator(42).Generate(mask, crustFields, plateDomains, emptyBoundaries, emptyOrogens, emptyRifts, withoutIslandsFeatures, null, options, spatial.GridTopology, architecture, null, null, spatial);

            var contProbeX = 42 * scale;
            var contProbeY = 40 * scale;
            return (
                elevWith.GetElevation(volcCenter.X, volcCenter.Y),
                elevWith.GetElevation(shelfCenter.X, shelfCenter.Y),
                elevWithout.GetElevation(contProbeX, contProbeY),
                elevWith.GetElevation(contProbeX, contProbeY));
        }

        var coarse = RunIslandScenario(160, 80, smallIslandReliefFactor: 0.55);
        var fine = RunIslandScenario(320, 160, smallIslandReliefFactor: 0.55);
        var compressed = RunIslandScenario(160, 80, smallIslandReliefFactor: 0.15);

        // VolcanicArc island rises distinctly above ShelfArchipelago island at both resolutions.
        Assert.True(coarse.VolcanicPeak > coarse.ShelfCenter + 220.0, $"Expected coarse VolcanicArc ({coarse.VolcanicPeak:F1} m) > ShelfArchipelago ({coarse.ShelfCenter:F1} m) + 220 m.");
        Assert.True(fine.VolcanicPeak > fine.ShelfCenter + 220.0, $"Expected fine VolcanicArc ({fine.VolcanicPeak:F1} m) > ShelfArchipelago ({fine.ShelfCenter:F1} m) + 220 m.");

        // Physical scale invariance: 2x resolution yields comparable volcanic island height (no 26 px clipping distortion).
        var ratio = fine.VolcanicPeak / Math.Max(1.0, coarse.VolcanicPeak);
        Assert.InRange(ratio, 0.72, 1.35);

        // LandComponent ownership prevents nearby VolcanicArc island profile from bleeding onto neighboring continent.
        Assert.InRange(Math.Abs(coarse.NearbyContinentWithIslands - coarse.NearbyContinentBefore), 0.0, 1e-6);
        Assert.InRange(Math.Abs(fine.NearbyContinentWithIslands - fine.NearbyContinentBefore), 0.0, 1e-6);

        // Lower SmallIslandReliefFactor reduces small volcanic island peak cleanly.
        Assert.True(compressed.VolcanicPeak < coarse.VolcanicPeak - 120.0, $"Expected SmallIslandReliefFactor=0.15 ({compressed.VolcanicPeak:F1} m) < 0.55 ({coarse.VolcanicPeak:F1} m) - 120 m.");
    }

    [Fact]
    public void EndToEndStage4BasinsAndShieldHierarchyHoldOnGlobalContinentMask()
    {
        const int width = 200;
        const int height = 100;
        var land = new HashSet<GridPoint>();

        for (var y = 18; y < 82; y++)
        {
            for (var x = 22; x < 84; x++)
                land.Add(new GridPoint(x, y));
            for (var x = 114; x < 176; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
        session.RunUntil(MapDataKeys.Elevation);

        var elevation = session.Elevation!;
        var crustFields = session.CrustFields!;
        var sedBasins = session.SedimentaryBasins!;

        var shieldElevs = new List<double>();
        var sagElevs = new List<double>();
        var intermontaneElevs = new List<double>();
        var landBasinInfluences = new List<double>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!mask.IsLand(new GridPoint(x, y)))
                    continue;

                var h = elevation.GetElevation(x, y);
                landBasinInfluences.Add(elevation.GetBasinInfluence(x, y));

                if (crustFields.GetProvinceKind(x, y) == TectonicProvinceKind.CratonShield)
                    shieldElevs.Add(h);

                var bKind = sedBasins.GetBasinKind(x, y);
                if (bKind == SedimentaryBasinKind.IntracratonicSag)
                    sagElevs.Add(h);
                else if (bKind == SedimentaryBasinKind.Intermontane)
                    intermontaneElevs.Add(h);
            }
        }

        landBasinInfluences.Sort();
        var basinP90 = landBasinInfluences[(int)(landBasinInfluences.Count * 0.90)];
        Assert.True(basinP90 > 0.45, $"Expected live BasinInfluence p90 > 0.45 on land, got {basinP90:F3}.");

        Assert.True(shieldElevs.Count >= 40, $"Expected CratonShield cells, got {shieldElevs.Count}.");
        Assert.True(sagElevs.Count >= 20, $"Expected IntracratonicSag cells, got {sagElevs.Count}.");
        shieldElevs.Sort();
        sagElevs.Sort();
        var shieldMedian = shieldElevs[shieldElevs.Count / 2];
        var sagMedian = sagElevs[sagElevs.Count / 2];
        Assert.True(shieldMedian > sagMedian + 150.0, $"Expected CratonShield median ({shieldMedian:F1} m) > IntracratonicSag median ({sagMedian:F1} m) + 150 m.");

        if (intermontaneElevs.Count > 0)
        {
            intermontaneElevs.Sort();
            var interMedian = intermontaneElevs[intermontaneElevs.Count / 2];
            Assert.True(interMedian > sagMedian + 250.0, $"Expected Intermontane median ({interMedian:F1} m) > IntracratonicSag median ({sagMedian:F1} m) + 250 m.");
        }
    }

    [Fact]
    public void PhysicalErosionProtectsRidgesScarpsAndOceanStructuresScaleInvariantly()
    {
        static (double UnprotectedRemaining, double RidgeRemaining, double ScarpRemaining, double TrenchDepth, double MorCrest) RunErosionScenario(int width, int height)
        {
            var scale = width / 160;
            var length = width * height;
            var land = new HashSet<GridPoint>();
            for (var y = 10 * scale; y < 70 * scale; y++)
            {
                for (var x = 10 * scale; x < 90 * scale; x++)
                    land.Add(new GridPoint(x, y));
            }

            var mask = new MapMask(width, height, land);
            var spatial = MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                    Topology = GridTopologyKind.CylindricalX
                });
            var metrics = TerrainSpatialMetrics.Create(width, height, spatial, spatial.GridTopology);

            var crust = new byte[length];
            var coastal = new byte[length];
            var province = new byte[length];
            var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
            var elevation = new double[length];
            var ridgeProtect = new double[length];
            var scarpProtect = new double[length];
            var trenchFactor = new double[length];
            var zero = new double[length];
            var erosionMask = new double[length];

            var unprotectedCenter = new GridPoint(30 * scale, 40 * scale);
            var ridgeCenter = new GridPoint(50 * scale, 40 * scale);
            var scarpCenter = new GridPoint(70 * scale, 40 * scale);
            var trenchCenter = new GridPoint(115 * scale, 40 * scale);
            var morCenter = new GridPoint(138 * scale, 40 * scale);

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var pt = new GridPoint(x, y);
                    var idx = y * width + x;
                    var isLand = mask.IsLand(pt);
                    crust[idx] = (byte)(isLand ? CrustKind.Continental : CrustKind.Oceanic);

                    if (isLand)
                    {
                        var h = 400.0;
                        var dUnp = metrics.DistanceKm(pt, unprotectedCenter);
                        var dRid = metrics.DistanceKm(pt, ridgeCenter);
                        var dScp = metrics.DistanceKm(pt, scarpCenter);
                        h += 1600.0 * Math.Exp(-(dUnp * dUnp) / (2.0 * 210.0 * 210.0));
                        h += 1600.0 * Math.Exp(-(dRid * dRid) / (2.0 * 210.0 * 210.0));
                        h += 1600.0 * Math.Exp(-(dScp * dScp) / (2.0 * 210.0 * 210.0));
                        elevation[idx] = h;
                        ridgeProtect[idx] = Math.Exp(-(dRid * dRid) / (2.0 * 320.0 * 320.0));
                        scarpProtect[idx] = Math.Exp(-(dScp * dScp) / (2.0 * 320.0 * 320.0));
                    }
                    else
                    {
                        var dTr = metrics.DistanceKm(pt, trenchCenter);
                        var dMor = metrics.DistanceKm(pt, morCenter);
                        var h = -4500.0;
                        if (dTr < 180.0)
                        {
                            var tf = Math.Exp(-(dTr * dTr) / (2.0 * 80.0 * 80.0));
                            h -= 3500.0 * tf;
                            trenchFactor[idx] = tf;
                            province[idx] = (byte)TectonicProvinceKind.OceanicTrench;
                        }
                        else if (dMor < 180.0)
                        {
                            h += 1900.0 * Math.Exp(-(dMor * dMor) / (2.0 * 85.0 * 85.0));
                            province[idx] = (byte)TectonicProvinceKind.MidOceanRidge;
                        }

                        elevation[idx] = h;
                    }
                }
            }

            var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField, provinceKind: province);
            var options = new ElevationGenerationOptions { Erosion = 0.95 };

            ErosionPass.SmoothElevationPhysical(
                mask,
                crustFields,
                elevation,
                metrics,
                zero,
                zero,
                trenchFactor,
                zero,
                ridgeProtect,
                scarpProtect,
                options,
                erosionMask);

            return (
                elevation[unprotectedCenter.Y * width + unprotectedCenter.X] - 400.0,
                elevation[ridgeCenter.Y * width + ridgeCenter.X] - 400.0,
                elevation[scarpCenter.Y * width + scarpCenter.X] - 400.0,
                elevation[trenchCenter.Y * width + trenchCenter.X],
                elevation[morCenter.Y * width + morCenter.X]);
        }

        var coarse = RunErosionScenario(160, 80);
        var fine = RunErosionScenario(320, 160);

        // Protected ridge crests and rift escarpments lose far less elevation than unprotected peaks.
        Assert.True(coarse.RidgeRemaining > coarse.UnprotectedRemaining + 120.0, $"Expected protected ridge ({coarse.RidgeRemaining:F1} m) >> unprotected ({coarse.UnprotectedRemaining:F1} m).");
        Assert.True(coarse.ScarpRemaining > coarse.UnprotectedRemaining + 110.0, $"Expected protected escarpment ({coarse.ScarpRemaining:F1} m) >> unprotected ({coarse.UnprotectedRemaining:F1} m).");
        Assert.True(fine.RidgeRemaining > fine.UnprotectedRemaining + 120.0, $"Expected fine protected ridge ({fine.RidgeRemaining:F1} m) >> unprotected ({fine.UnprotectedRemaining:F1} m).");

        // Ocean trenches and mid-ocean ridges keep crisp relief through physical diffusion.
        Assert.True(fine.TrenchDepth < -7100.0, $"Expected protected trench depth < -7100 m, got {fine.TrenchDepth:F1} m.");
        Assert.True(fine.MorCrest > -3100.0, $"Expected protected MOR crest > -3100 m, got {fine.MorCrest:F1} m.");

        // Physical scale invariance across 2x grid resolution: unprotected peak attenuation matches closely.
        var ratio = fine.UnprotectedRemaining / Math.Max(1.0, coarse.UnprotectedRemaining);
        Assert.InRange(ratio, 0.90, 1.12);
    }

    [Fact]
    public void TerrainClassifierUsesProvincesBasinsAndPhysicalDistancesWithoutRandomOceanBlobs()
    {
        const int width = 120;
        const int height = 60;
        var length = width * height;

        var land = new HashSet<GridPoint>();
        for (var y = 10; y < 50; y++)
        {
            for (var x = 10; x < 64; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(
            width,
            height,
            new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            });
        var metrics = TerrainSpatialMetrics.Create(width, height, spatial, spatial.GridTopology);
        var noise3D = new TerrainNoise3D(42, metrics);

        var crust = new byte[length];
        var coastal = new byte[length];
        var province = new byte[length];
        var oceanAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
        var basinKind = new byte[length];
        var sedThick = new double[length];

        var elevation = new double[length];
        var roughness = Enumerable.Repeat(0.25, length).ToArray();
        var sedimentSupply = new double[length];
        var heatFlow = new double[length];
        var basinInfluence = new double[length];
        var foothill = new double[length];
        var ridge = new double[length];
        var riftProv = new double[length];
        var riftGraben = new double[length];
        var terrainClasses = new byte[length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pt = new GridPoint(x, y);
                var idx = y * width + x;
                if (mask.IsLand(pt))
                {
                    crust[idx] = (byte)CrustKind.Continental;
                    province[idx] = (byte)TectonicProvinceKind.CratonPlatform;
                    elevation[idx] = 320.0;
                }
                else
                {
                    crust[idx] = (byte)CrustKind.Oceanic;
                    province[idx] = (byte)TectonicProvinceKind.OceanicAbyssal;
                    oceanAge[idx] = 45.0;
                    elevation[idx] = -3900.0;
                }
            }
        }

        // Land test probes:
        var beachCell = new GridPoint(10, 30);
        elevation[beachCell.Y * width + beachCell.X] = 22.0;

        var interiorLowCell = new GridPoint(38, 30);
        elevation[interiorLowCell.Y * width + interiorLowCell.X] = 28.0; // Far inland -> must NOT be Beach!

        var intermontaneCell = new GridPoint(26, 24);
        elevation[intermontaneCell.Y * width + intermontaneCell.X] = 1450.0;
        basinKind[intermontaneCell.Y * width + intermontaneCell.X] = (byte)SedimentaryBasinKind.Intermontane;
        sedThick[intermontaneCell.Y * width + intermontaneCell.X] = 2.5;
        basinInfluence[intermontaneCell.Y * width + intermontaneCell.X] = 0.72;

        var lipCell = new GridPoint(34, 24);
        elevation[lipCell.Y * width + lipCell.X] = 1120.0;
        province[lipCell.Y * width + lipCell.X] = (byte)TectonicProvinceKind.LargeIgneousProvince;
        roughness[lipCell.Y * width + lipCell.X] = 0.22;

        var shieldCell = new GridPoint(42, 24);
        elevation[shieldCell.Y * width + shieldCell.X] = 540.0;
        province[shieldCell.Y * width + shieldCell.X] = (byte)TectonicProvinceKind.CratonShield;

        var sagCell = new GridPoint(48, 24);
        elevation[sagCell.Y * width + sagCell.X] = 240.0;
        basinKind[sagCell.Y * width + sagCell.X] = (byte)SedimentaryBasinKind.IntracratonicSag;
        sedThick[sagCell.Y * width + sagCell.X] = 3.2;
        basinInfluence[sagCell.Y * width + sagCell.X] = 0.78;
        sedimentSupply[sagCell.Y * width + sagCell.X] = 0.70;

        var aulacogenCell = new GridPoint(48, 34);
        elevation[aulacogenCell.Y * width + aulacogenCell.X] = 210.0;
        basinKind[aulacogenCell.Y * width + aulacogenCell.X] = (byte)SedimentaryBasinKind.Aulacogen;
        sedThick[aulacogenCell.Y * width + aulacogenCell.X] = 4.5;

        var mountainCell = new GridPoint(32, 36);
        elevation[mountainCell.Y * width + mountainCell.X] = 2600.0;
        ridge[mountainCell.Y * width + mountainCell.X] = 0.75;

        // Ocean test probes:
        var trenchCell = new GridPoint(82, 30);
        province[trenchCell.Y * width + trenchCell.X] = (byte)TectonicProvinceKind.OceanicTrench;
        elevation[trenchCell.Y * width + trenchCell.X] = -7400.0;

        var morCell = new GridPoint(92, 30);
        province[morCell.Y * width + morCell.X] = (byte)TectonicProvinceKind.MidOceanRidge;
        elevation[morCell.Y * width + morCell.X] = -2650.0;

        var plateauCell = new GridPoint(100, 30);
        province[plateauCell.Y * width + plateauCell.X] = (byte)TectonicProvinceKind.OceanicPlateau;
        elevation[plateauCell.Y * width + plateauCell.X] = -1850.0;

        var oldAbyssCell = new GridPoint(108, 30);
        oceanAge[oldAbyssCell.Y * width + oldAbyssCell.X] = 135.0;
        elevation[oldAbyssCell.Y * width + oldAbyssCell.X] = -5200.0;

        var crustFields = new CrustFieldMap(width, height, crust, coastal, oceanAge, nanField, nanField, nanField, nanField, provinceKind: province);
        var sedBasins = new SedimentaryBasinMap(width, height, [], new int[length], basinKind, sedThick, new double[length], new double[length]);
        var distLandKm = metrics.ComputeDistanceKm(mask, sourceIsLand: true);
        var distWaterKm = metrics.ComputeDistanceKm(mask, sourceIsLand: false);
        var enclosure = metrics.BuildLandEnclosureFieldKm(mask, sigmaKm: 320.0);

        TerrainClassifier.ClassifyTerrain(
            mask,
            crustFields,
            sedBasins,
            metrics,
            noise3D,
            elevation,
            roughness,
            distLandKm,
            distWaterKm,
            enclosure,
            sedimentSupply,
            heatFlow,
            basinInfluence,
            foothill,
            ridge,
            ridgeMask: null,
            subductionMask: null,
            riftProv,
            riftGraben,
            terrainClasses);

        TerrainClassKind ClassAt(GridPoint p) => (TerrainClassKind)terrainClasses[p.Y * width + p.X];

        Assert.Equal(TerrainClassKind.Beach, ClassAt(beachCell));
        Assert.NotEqual(TerrainClassKind.Beach, ClassAt(interiorLowCell));
        Assert.Equal(TerrainClassKind.DryBasin, ClassAt(intermontaneCell));
        Assert.Equal(TerrainClassKind.DesertPlateauCandidate, ClassAt(lipCell));
        Assert.Equal(TerrainClassKind.Highland, ClassAt(shieldCell));
        Assert.Equal(TerrainClassKind.SedimentaryBasin, ClassAt(sagCell));
        Assert.Equal(TerrainClassKind.AlluvialPlain, ClassAt(aulacogenCell));
        Assert.Equal(TerrainClassKind.Mountain, ClassAt(mountainCell));

        Assert.Equal(TerrainClassKind.Trench, ClassAt(trenchCell));
        Assert.Equal(TerrainClassKind.SubmarineRidge, ClassAt(morCell));
        Assert.Equal(TerrainClassKind.ShallowBank, ClassAt(plateauCell));
        Assert.Equal(TerrainClassKind.AbyssalBasin, ClassAt(oldAbyssCell));

        // Open young abyssal floor has zero spurious noise-induced DeepChannel blobs.
        var spuriousDeepChannel = 0;
        for (var y = 12; y < 48; y++)
        {
            for (var x = 76; x < 116; x++)
            {
                if ((TerrainClassKind)terrainClasses[y * width + x] == TerrainClassKind.DeepChannel)
                    spuriousDeepChannel++;
            }
        }

        Assert.Equal(0, spuriousDeepChannel);
    }

    [Fact]
    public void LakeLevelGeneratorClassifiesRiftGrabenLakeAsTectonicAndScalesPhysicallyAcrossResolutions()
    {
        static WaterBodySurface RunLakeScenario(int width, int height)
        {
            var scale = width / 120;
            var land = new HashSet<GridPoint>();
            for (var y = 8 * scale; y < 52 * scale; y++)
            {
                for (var x = 14 * scale; x < 106 * scale; x++)
                {
                    // Elongated N-S inland rift lake carved out of the continent interior.
                    if (x >= 58 * scale && x < 62 * scale && y >= 22 * scale && y < 38 * scale)
                        continue;
                    land.Add(new GridPoint(x, y));
                }
            }

            var mask = new MapMask(width, height, land);
            var spatial = MapSpatialContext.Create(
                width,
                height,
                new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                    Topology = GridTopologyKind.CylindricalX
                });
            var length = width * height;
            var crust = new byte[length];
            var coastal = new byte[length];
            var nanField = Enumerable.Repeat(double.NaN, length).ToArray();
            var basinKind = new byte[length];
            var sedThick = new double[length];
            var baseElevation = new double[length];
            var zeros = new double[length];
            var classes = new byte[length];

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var pt = new GridPoint(x, y);
                    var idx = y * width + x;
                    crust[idx] = (byte)(mask.IsLand(pt) ? CrustKind.Continental : CrustKind.Oceanic);
                    baseElevation[idx] = mask.IsLand(pt) ? 620.0 : -3500.0;
                    if (x >= 56 * scale && x < 64 * scale && y >= 20 * scale && y < 40 * scale)
                    {
                        basinKind[idx] = (byte)SedimentaryBasinKind.RiftGraben;
                        sedThick[idx] = 5.5;
                    }
                }
            }

            var baseTerrain = new ElevationMap(width, height, baseElevation, baseElevation.ToArray(), zeros, Enumerable.Repeat(0.25, length).ToArray(), zeros, classes, zeros, zeros, zeros, zeros);
            var crustFields = new CrustFieldMap(width, height, crust, coastal, nanField, nanField, nanField, nanField, nanField);
            var sedBasins = new SedimentaryBasinMap(width, height, [], new int[length], basinKind, sedThick, zeros, zeros);
            var emptyBoundaries = new TectonicBoundaryMap(width, height, []);
            var riftSegment = new RiftProvinceSegment(new GridPoint(60 * scale, 30 * scale), new GridVector(0, 1), 16.0 * scale, 3.0 * scale, 1.0, false);
            var riftProvince = new RiftProvince(1, RiftProvinceKind.ContinentalRift, [new GridPoint(60 * scale, 30 * scale)], [riftSegment], Age: 12.0, Activity: 0.9, MeanScore: 0.85, BaseWidth: 3.0 * scale);
            var rifts = new RiftProvinceMap(width, height, [riftProvince], zeros, zeros, zeros, zeros, zeros, zeros);
            var features = new TectonicFeatureMap(width, height, [], [], zeros, zeros, zeros, zeros, zeros, zeros);

            var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
            session.RunUntil(MapDataKeys.WaterBodyTopology);
            var waterTopology = session.WaterBodyTopology!;
            var emptyLakes = GeneratedLakeMap.Empty(width, height);

            var result = new LakeLevelGenerator().Generate(
                mask,
                baseTerrain,
                crustFields,
                emptyBoundaries,
                rifts,
                features,
                waterTopology,
                emptyLakes,
                new ElevationGenerationOptions(),
                spatial.GridTopology,
                crustalArchitecture: null,
                orogenProvinces: null,
                sedimentaryBasins: sedBasins,
                spatialContext: spatial,
                seed: 42);

            return Assert.Single(result.WaterSurfaces!.Bodies, b => b.Kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea);
        }

        var coarseLake = RunLakeScenario(120, 60);
        var fineLake = RunLakeScenario(240, 120);

        Assert.Equal(LakeOriginKind.Tectonic, coarseLake.LakeOrigin);
        Assert.Equal(LakeOriginKind.Tectonic, fineLake.LakeOrigin);
        Assert.Equal(LakeProfileKind.TectonicTrough, coarseLake.LakeProfile);
        Assert.Equal(LakeProfileKind.TectonicTrough, fineLake.LakeProfile);
        Assert.True(coarseLake.MaxDepthMeters > 80.0, $"Expected deep coarse rift lake (>80 m), got {coarseLake.MaxDepthMeters:F1} m.");
        Assert.True(fineLake.MaxDepthMeters > 80.0, $"Expected deep fine rift lake (>80 m), got {fineLake.MaxDepthMeters:F1} m.");

        // Physical depth and water surface stay scale-consistent across 2x grid resolution.
        var depthRatio = fineLake.MaxDepthMeters / Math.Max(1.0, coarseLake.MaxDepthMeters);
        Assert.InRange(depthRatio, 0.72, 1.38);
    }

    [Fact]
    public void ElevationRendererHillshadeIsScaleInvariantAndHypsometricStopsMatchPhysicalRanges()
    {
        static (double FlatLuma, double NwLitLuma, double SeShadowLuma, RgbaColor MidMountainColor, RgbaColor HighSummitColor) RenderSlopeScenario(int width, int height)
        {
            var length = width * height;
            var spatialRef = new MapSpatialReference
            {
                GridWidth = width,
                GridHeight = height,
                UnitsPerCell = 1.0,
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX
            };
            var metrics = TerrainSpatialMetrics.Create(width, height, MapSpatialContext.Create(width, height, new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Topology = GridTopologyKind.CylindricalX
            }));

            var elevation = new double[length];
            var classes = new byte[length];
            var zeros = new double[length];
            var nanSurface = Enumerable.Repeat(double.NaN, length).ToArray();

            // Place a physical conical mountain centered at the equator (x=width/2, y=height/2) with constant slope (~22 m/km).
            var peak = new GridPoint(width / 2, height / 2);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var idx = y * width + x;
                    var dKm = metrics.DistanceKm(new GridPoint(x, y), peak);
                    var h = Math.Max(200.0, 5800.0 - dKm * 18.0);
                    elevation[idx] = h;
                    classes[idx] = (byte)(h >= 1800.0 ? TerrainClassKind.Mountain : TerrainClassKind.Highland);
                }
            }

            // Dedicated flat probes for 2400 m alpine rock vs 5600 m snow summit.
            var midX = width / 8;
            var midY = height / 2;
            var highX = width * 7 / 8;
            var highY = height / 2;
            for (var dy = -2; dy <= 2; dy++)
            {
                for (var dx = -2; dx <= 2; dx++)
                {
                    elevation[(midY + dy) * width + (midX + dx)] = 2400.0;
                    classes[(midY + dy) * width + (midX + dx)] = (byte)TerrainClassKind.Mountain;
                    elevation[(highY + dy) * width + (highX + dx)] = 5600.0;
                    classes[(highY + dy) * width + (highX + dx)] = (byte)TerrainClassKind.Mountain;
                }
            }

            var elevMap = new ElevationMap(width, height, elevation, elevation.ToArray(), zeros, zeros, zeros, classes, zeros, zeros, zeros, zeros, elevation.ToArray(), nanSurface);
            var map = new GeneratedMap(
                new MapBounds(width, height, 1.0),
                [],
                [],
                [],
                WorldContextMode.Isolated,
                Elevation: elevMap,
                SpatialReference: spatialRef);

            var lit = MapImageRenderer.RenderElevation(map, new ElevationRenderOptions { DrawHillshade = true });
            var flat = MapImageRenderer.RenderElevation(map, new ElevationRenderOptions { DrawHillshade = false });

            // Sample physical offset 100 km NW and 100 km SE of the peak.
            var offsetCells = Math.Max(1, (int)Math.Round(100.0 / metrics.MeanCellKm));
            var nwPx = lit.GetPixel(peak.X - offsetCells, peak.Y - offsetCells);
            var sePx = lit.GetPixel(peak.X + offsetCells, peak.Y + offsetCells);
            var nwFlat = flat.GetPixel(peak.X - offsetCells, peak.Y - offsetCells);

            static double Luma(RgbaColor c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;

            return (
                Luma(nwFlat),
                Luma(nwPx),
                Luma(sePx),
                flat.GetPixel(midX, midY),
                flat.GetPixel(highX, highY));
        }

        var defaultRenderOptions = new ElevationRenderOptions();
        Assert.Equal(-9000.0, defaultRenderOptions.DeepOceanDepthMeters);
        Assert.Equal(4600.0, defaultRenderOptions.SnowElevationMeters);
        var shallowLuma = 0.2126 * defaultRenderOptions.ShallowWaterColor.R +
                          0.7152 * defaultRenderOptions.ShallowWaterColor.G +
                          0.0722 * defaultRenderOptions.ShallowWaterColor.B;
        Assert.InRange(shallowLuma, 95.0, 140.0);

        var coarse = RenderSlopeScenario(160, 80);
        var fine = RenderSlopeScenario(320, 160);

        // NW slope is distinctly lit while SE slope is shaded at both resolutions.
        Assert.True(coarse.NwLitLuma > coarse.FlatLuma + 8.0, $"Expected coarse NW slope ({coarse.NwLitLuma:F1}) brighter than flat ({coarse.FlatLuma:F1}).");
        Assert.True(coarse.SeShadowLuma < coarse.FlatLuma - 12.0, $"Expected coarse SE slope ({coarse.SeShadowLuma:F1}) darker than flat ({coarse.FlatLuma:F1}).");
        Assert.True(fine.NwLitLuma > fine.FlatLuma + 8.0, $"Expected fine NW slope ({fine.NwLitLuma:F1}) brighter than flat ({fine.FlatLuma:F1}).");
        Assert.True(fine.SeShadowLuma < fine.FlatLuma - 12.0, $"Expected fine SE slope ({fine.SeShadowLuma:F1}) darker than flat ({fine.FlatLuma:F1}).");

        // Scale invariance: NW-vs-SE hillshade contrast matches closely across 2x grid resolution.
        var coarseContrast = coarse.NwLitLuma - coarse.SeShadowLuma;
        var fineContrast = fine.NwLitLuma - fine.SeShadowLuma;
        var contrastRatio = fineContrast / Math.Max(1.0, coarseContrast);
        Assert.InRange(contrastRatio, 0.80, 1.25);

        // Snow line calibration: 2400 m mid-mountain remains rocky brown/grey while 5600 m summit is bright snow white.
        Assert.True(coarse.MidMountainColor.R < 170 && coarse.MidMountainColor.B < 150, $"Expected 2400 m rock color without snow washout, got {coarse.MidMountainColor}.");
        Assert.True(coarse.HighSummitColor.R > 215 && coarse.HighSummitColor.G > 215 && coarse.HighSummitColor.B > 215, $"Expected 5600 m snow summit, got {coarse.HighSummitColor}.");
    }

    [Fact]
    public void EndToEndHypsometryRiftsAndOceanBathymetryMeetEarthLikeQualityContracts()
    {
        var mask = BuildTwoContinentGlobalMask(240, 120);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
        session.RunUntil(MapDataKeys.Elevation);

        var elevation = session.Elevation!;
        var crustFields = session.CrustFields!;
        var riftProvinces = session.RiftProvinces!;

        var landElevs = new List<double>();
        var youngOcean = new List<double>();
        var oldOcean = new List<double>();
        var trenchElevs = new List<double>();
        var abyssalElevs = new List<double>();
        var plateauElevs = new List<double>();
        var riftShoulderElevs = new List<double>();
        var riftGrabenElevs = new List<double>();

        var beachCount = 0;
        var clampedLandCount = 0;
        var highlandCount = 0;
        var mountainCount = 0;

        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var pt = new GridPoint(x, y);
                var h = elevation.GetElevation(x, y);
                var tc = elevation.GetTerrainClass(x, y);
                var zone = elevation.GetZone(x, y);
                var prov = crustFields.GetProvinceKind(x, y);

                Assert.True(double.IsFinite(h));

                if (mask.IsLand(pt))
                {
                    landElevs.Add(h);
                    if (h <= 1.01)
                        clampedLandCount++;
                    if (tc == TerrainClassKind.Beach)
                        beachCount++;
                    if (tc == TerrainClassKind.Highland)
                        highlandCount++;
                    if (tc == TerrainClassKind.Mountain)
                        mountainCount++;

                    if (h >= 4600.0)
                        Assert.Equal(ElevationZoneKind.IceCapCandidate, zone);

                    var shoulder = riftProvinces.GetShoulderUpliftMask(x, y);
                    var graben = riftProvinces.GetGrabenMask(x, y);
                    if (shoulder >= 0.35 && graben < 0.15)
                        riftShoulderElevs.Add(h);
                    if (graben >= 0.35 && shoulder < 0.15)
                        riftGrabenElevs.Add(h);
                }
                else if (elevation.HasWaterSurface(x, y) && elevation.GetWaterSurface(x, y) <= 0.0)
                {
                    if (h <= -2200.0)
                        Assert.Equal(ElevationZoneKind.DeepOcean, zone);

                    var age = crustFields.GetOceanicAge(x, y);
                    if (double.IsFinite(age) && prov is TectonicProvinceKind.OceanicAbyssal or TectonicProvinceKind.MidOceanRidge)
                    {
                        if (age < 25.0)
                            youngOcean.Add(h);
                        else if (age > 110.0)
                            oldOcean.Add(h);
                    }

                    if (prov == TectonicProvinceKind.OceanicTrench)
                        trenchElevs.Add(h);
                    else if (prov == TectonicProvinceKind.OceanicAbyssal)
                        abyssalElevs.Add(h);
                    else if (prov == TectonicProvinceKind.OceanicPlateau)
                        plateauElevs.Add(h);
                }
            }
        }

        landElevs.Sort();
        var landTotal = (double)landElevs.Count;
        var landMedian = landElevs[landElevs.Count / 2];
        var landMax = landElevs[^1];
        var beachShare = beachCount / landTotal;
        var clampedShare = clampedLandCount / landTotal;
        var highlandMountainShare = (highlandCount + mountainCount) / landTotal;
        var mountainShare = mountainCount / landTotal;

        // Hypsometry & landform contracts.
        Assert.True(beachShare < 0.10, $"Expected Beach share < 10%, got {beachShare:P2}.");
        Assert.True(clampedShare < 0.02, $"Expected clamped <=1 m land share < 2%, got {clampedShare:P2}.");
        Assert.True(highlandMountainShare >= 0.15, $"Expected Highland+Mountain share >= 15%, got {highlandMountainShare:P2}.");
        Assert.True(mountainShare >= 0.015, $"Expected Mountain share >= 1.5%, got {mountainShare:P2}.");
        Assert.InRange(landMedian, 200.0, 900.0);
        Assert.True(landMax >= 3000.0, $"Expected active continental summits >= 3000 m, got {landMax:F1} m.");

        // Rift shoulder-vs-graben hierarchy when an active rift occurs on the continent.
        if (riftShoulderElevs.Count >= 10 && riftGrabenElevs.Count >= 10)
        {
            riftShoulderElevs.Sort();
            riftGrabenElevs.Sort();
            var shoulderMed = riftShoulderElevs[riftShoulderElevs.Count / 2];
            var grabenMed = riftGrabenElevs[riftGrabenElevs.Count / 2];
            Assert.True(shoulderMed > grabenMed + 100.0, $"Expected RiftShoulder median ({shoulderMed:F1} m) > RiftGraben median ({grabenMed:F1} m) + 100 m.");
        }

        // Physical ocean bathymetry contracts: thermal cooling, deep trenches, and buoyant plateaus.
        Assert.True(youngOcean.Count >= 30 && oldOcean.Count >= 30, $"Expected both young (<25 Ma) and old (>110 Ma) ocean floor cells, got {youngOcean.Count} and {oldOcean.Count}.");
        var youngMean = youngOcean.Average();
        var oldMean = oldOcean.Average();
        Assert.True(youngMean > oldMean + 900.0, $"Expected young oceanic crust mean ({youngMean:F1} m) > old oceanic crust mean ({oldMean:F1} m) + 900 m.");

        Assert.True(trenchElevs.Count >= 20 && abyssalElevs.Count >= 100);
        trenchElevs.Sort();
        var trenchP10 = trenchElevs[(int)(trenchElevs.Count * 0.10)];
        var abyssalMean = abyssalElevs.Average();
        Assert.True(trenchP10 < -5500.0, $"Expected OceanicTrench p10 < -5500 m, got {trenchP10:F1} m.");
        Assert.True(trenchP10 < abyssalMean - 1200.0, $"Expected OceanicTrench p10 ({trenchP10:F1} m) << abyssal mean ({abyssalMean:F1} m).");

        if (plateauElevs.Count >= 10)
        {
            var plateauMean = plateauElevs.Average();
            Assert.True(plateauMean > abyssalMean + 1000.0, $"Expected OceanicPlateau mean ({plateauMean:F1} m) > abyssal mean ({abyssalMean:F1} m) + 1000 m.");
        }
    }

    [Fact]
    public void EndToEndMultiResolutionScaleInvariancePreservesQuantilesAndLandformShares()
    {
        static (double P50, double P90, double P95, double Max, double OceanP50, double OceanMin, double BeachShare, double ElevatedShare) RunAt(int width, int height)
        {
            var mask = BuildTwoContinentGlobalMask(width, height);
            var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
            session.RunUntil(MapDataKeys.Elevation);

            var elev = session.Elevation!;
            var land = new List<double>();
            var ocean = new List<double>();
            var beach = 0;
            var elevated = 0;

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var pt = new GridPoint(x, y);
                    var h = elev.GetElevation(x, y);
                    if (mask.IsLand(pt))
                    {
                        land.Add(h);
                        var tc = elev.GetTerrainClass(x, y);
                        if (tc == TerrainClassKind.Beach)
                            beach++;
                        if (tc is TerrainClassKind.Highland or TerrainClassKind.Mountain)
                            elevated++;
                    }
                    else if (elev.HasWaterSurface(x, y) && elev.GetWaterSurface(x, y) <= 0.0)
                    {
                        ocean.Add(h);
                    }
                }
            }

            land.Sort();
            ocean.Sort();
            return (
                land[land.Count / 2],
                land[(int)(land.Count * 0.90)],
                land[(int)(land.Count * 0.95)],
                land[^1],
                ocean[ocean.Count / 2],
                ocean[0],
                beach / (double)land.Count,
                elevated / (double)land.Count);
        }

        var coarse = RunAt(160, 80);
        var fine = RunAt(320, 160);

        Assert.InRange(fine.P50 / Math.Max(1.0, coarse.P50), 0.72, 1.38);
        Assert.InRange(fine.P90 / Math.Max(1.0, coarse.P90), 0.65, 1.50);
        Assert.InRange(fine.P95 / Math.Max(1.0, coarse.P95), 0.65, 1.55);
        Assert.True(coarse.Max >= 2800.0 && fine.Max >= 3000.0, $"Expected high summits at both resolutions: coarse={coarse.Max:F0} m, fine={fine.Max:F0} m.");
        Assert.InRange(Math.Abs(fine.OceanP50 - coarse.OceanP50), 0.0, 450.0);
        Assert.True(coarse.OceanMin < -5500.0 && fine.OceanMin < -5500.0, $"Expected deep trenches at both resolutions: coarse={coarse.OceanMin:F0} m, fine={fine.OceanMin:F0} m.");
        Assert.True(coarse.BeachShare < 0.10 && fine.BeachShare < 0.10);
        Assert.True(coarse.ElevatedShare >= 0.15 && fine.ElevatedShare >= 0.15);
    }

    [Fact]
    public void EndToEndElevationGenerationIsByteForByteDeterministic()
    {
        var mask = BuildTwoContinentGlobalMask(120, 60);

        var sessionA = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 1337 });
        sessionA.RunUntil(MapDataKeys.Elevation);

        var sessionB = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 1337 });
        sessionB.RunUntil(MapDataKeys.Elevation);

        var elevA = sessionA.Elevation!;
        var elevB = sessionB.Elevation!;

        static void AssertBitExact(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
        {
            Assert.Equal(a.Length, b.Length);
            for (var i = 0; i < a.Length; i++)
                Assert.Equal(BitConverter.DoubleToInt64Bits(a[i]), BitConverter.DoubleToInt64Bits(b[i]));
        }

        AssertBitExact(elevA.ElevationMetersSpan, elevB.ElevationMetersSpan);
        AssertBitExact(elevA.BedElevationMetersSpan, elevB.BedElevationMetersSpan);
        AssertBitExact(elevA.WaterSurfaceMetersSpan, elevB.WaterSurfaceMetersSpan);
        AssertBitExact(elevA.BaseElevationMetersSpan, elevB.BaseElevationMetersSpan);
        AssertBitExact(elevA.TectonicElevationMetersSpan, elevB.TectonicElevationMetersSpan);
        AssertBitExact(elevA.RoughnessSpan, elevB.RoughnessSpan);
        AssertBitExact(elevA.ErosionMaskSpan, elevB.ErosionMaskSpan);
        AssertBitExact(elevA.MountainPassPotentialSpan, elevB.MountainPassPotentialSpan);
        AssertBitExact(elevA.RidgeContinuitySpan, elevB.RidgeContinuitySpan);
        AssertBitExact(elevA.FoothillInfluenceSpan, elevB.FoothillInfluenceSpan);
        AssertBitExact(elevA.BasinInfluenceSpan, elevB.BasinInfluenceSpan);
        Assert.True(elevA.TerrainClassSpan.SequenceEqual(elevB.TerrainClassSpan));
        Assert.Equal(elevA.WaterSurfaces!.Bodies.Count, elevB.WaterSurfaces!.Bodies.Count);
    }

    [Fact]
    public void RegionalAndAutomaticCropContextProduceConsistentFiniteElevation()
    {
        var requested = new RequestedDomain(8, 6, 48, 28);
        var working = WorkingDomain.ForRequested(requested, 8);
        var source = new DelegateMapMaskSource(window => new MapMask(
            window,
            Enumerable.Range(0, window.Height)
                .SelectMany(y => Enumerable.Range(0, window.Width).Select(x => new GridPoint(x, y)))
                .Where(p => p.X >= 10 && p.X < window.Width - 10 && p.Y >= 6 && p.Y < window.Height - 6 &&
                            !(p.X >= 26 && p.X <= 30 && p.Y >= 14 && p.Y <= 17))
                .ToHashSet()));

        var options = new MapGenerationOptions
        {
            Seed = 515,
            WorldSeed = 515,
            Spatial = new MapSpatialOptions
            {
                Coverage = MapCoverage.Regional(new LongitudeInterval(-35, 35), -18, 22),
                Topology = GridTopologyKind.OpenRectangular
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 6,
                MinPlateSize = 20
            }
        };

        var request = MapGenerationRequest.Automatic(requested, working, source, options);
        var session = MapGenerationSession.Create(request);
        session.RunUntil(MapDataKeys.Elevation);

        var workingElevation = session.Elevation!;
        var croppedMap = session.CurrentMap;
        var croppedElevation = croppedMap.Elevation!;

        Assert.Equal(requested.Width, croppedElevation.Width);
        Assert.Equal(requested.Height, croppedElevation.Height);

        var offsetX = requested.X - working.X;
        var offsetY = requested.Y - working.Y;

        for (var y = 0; y < requested.Height; y++)
        {
            for (var x = 0; x < requested.Width; x++)
            {
                var cropH = croppedElevation.GetElevation(x, y);
                var workH = workingElevation.GetElevation(x + offsetX, y + offsetY);
                Assert.True(double.IsFinite(cropH));
                Assert.Equal(BitConverter.DoubleToInt64Bits(workH), BitConverter.DoubleToInt64Bits(cropH));
                Assert.Equal(workingElevation.GetTerrainClass(x + offsetX, y + offsetY), croppedElevation.GetTerrainClass(x, y));
                Assert.Equal(
                    BitConverter.DoubleToInt64Bits(workingElevation.GetWaterSurface(x + offsetX, y + offsetY)),
                    BitConverter.DoubleToInt64Bits(croppedElevation.GetWaterSurface(x, y)));
            }
        }
    }

    private static MapMask BuildTwoContinentGlobalMask(int width, int height)
    {
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            var ny = (y + 0.5) / height;
            for (var x = 0; x < width; x++)
            {
                var nx = (x + 0.5) / width;

                // Two large irregular continents + one mid-ocean island + one inland lake on continent A.
                var dxA = (nx - 0.27) / 0.16;
                var dyA = (ny - 0.50) / 0.30;
                var warpA = 0.14 * Math.Sin(ny * 17.0) + 0.10 * Math.Cos(nx * 23.0);
                var inContA = dxA * dxA + dyA * dyA < 1.0 + warpA;
                var inLakeA = Math.Abs(nx - 0.27) < 0.024 && Math.Abs(ny - 0.54) < 0.042;

                var dxB = (nx - 0.72) / 0.17;
                var dyB = (ny - 0.48) / 0.31;
                var warpB = 0.13 * Math.Cos(ny * 19.0) - 0.09 * Math.Sin(nx * 21.0);
                var inContB = dxB * dxB + dyB * dyB < 1.0 + warpB;

                var dxI = (nx - 0.50) / 0.032;
                var dyI = (ny - 0.36) / 0.055;
                var inIsland = dxI * dxI + dyI * dyI < 1.0;

                if ((inContA && !inLakeA) || inContB || inIsland)
                    land.Add(new GridPoint(x, y));
            }
        }

        return new MapMask(width, height, land);
    }
}
