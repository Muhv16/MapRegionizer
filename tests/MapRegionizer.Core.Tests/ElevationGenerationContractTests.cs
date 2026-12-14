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
}
