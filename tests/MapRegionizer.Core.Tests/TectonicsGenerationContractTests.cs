using System.Text.Json;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Generation.Stages;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;
using MapRegionizer.Rendering.ImageSharp;
using MapRegionizer.Runner;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class TectonicsGenerationContractTests
{
    [Fact]
    public void CrustalArchitectureIsDeterministicAndIdempotentOnRegeneration()
    {
        var mask = CreateCShapedContinentWithLakeAndIslands();
        var options = new MapGenerationOptions { Seed = 1042 };

        var first = MapGenerationSession.Create(mask, options);
        first.RunUntil(MapDataKeys.CrustalArchitecture);

        var second = MapGenerationSession.Create(mask, options);
        second.RunUntil(MapDataKeys.CrustalArchitecture);

        AssertArchitectureEqual(first.CrustalArchitecture!, second.CrustalArchitecture!);

        first.Regenerate(MapDataKeys.CrustalArchitecture);
        AssertArchitectureEqual(second.CrustalArchitecture!, first.CrustalArchitecture!);
    }

    [Fact]
    public void CrustFieldsHaveNonNegativeFiniteAgesAndStableMicroplates()
    {
        var mask = CreateCShapedContinentWithLakeAndIslands();
        for (var seed = 10; seed <= 14; seed++)
        {
            var options = new MapGenerationOptions
            {
                Seed = seed,
                TectonicPlates = new TectonicPlateGenerationOptions
                {
                    MicroplateRatio = 0.5,
                    HistoryDepth = 1.0
                }
            };

            var session = MapGenerationSession.Create(mask, options);
            session.RunUntil(MapDataKeys.TectonicPlates);

            var crust = session.CrustFields!;
            for (var y = 0; y < mask.Height; y++)
            {
                for (var x = 0; x < mask.Width; x++)
                {
                    var continentalAge = crust.GetContinentalAge(x, y);
                    if (!double.IsNaN(continentalAge))
                    {
                        Assert.True(double.IsFinite(continentalAge));
                        Assert.True(continentalAge >= 0.0, $"Expected non-negative continental age at ({x},{y}), got {continentalAge}.");
                    }

                    var oceanicAge = crust.GetOceanicAge(x, y);
                    if (!double.IsNaN(oceanicAge))
                    {
                        Assert.True(double.IsFinite(oceanicAge));
                        Assert.InRange(oceanicAge, 0.0, 220.0);
                    }
                }
            }

            Assert.NotEmpty(session.PlateDomains!.Domains);
        }
    }

    [Fact]
    public void CrustalArchitecturePlacesCratonsOnlyOnMajorContinentsAndPreservesInlandLakes()
    {
        var mask = CreateCShapedContinentWithLakeAndIslands();
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 77 });
        session.RunUntil(MapDataKeys.CrustalArchitecture);

        var arch = session.CrustalArchitecture!;
        Assert.Contains(arch.LandComponents, c => c.IsMajorContinent);
        Assert.Contains(arch.LandComponents, c => !c.IsMajorContinent);
        Assert.NotEmpty(arch.Cratons);

        var majorIds = arch.LandComponents.Where(c => c.IsMajorContinent).Select(c => c.Id).ToHashSet();
        foreach (var craton in arch.Cratons)
        {
            Assert.Contains(craton.LandComponentId, majorIds);
            Assert.True(mask.IsLand(craton.Center), $"Craton {craton.Id} center {craton.Center} must lie on land.");
            Assert.InRange(craton.FormationAgeMa, 1600.0, 3800.0);
            Assert.InRange(craton.LithosphereThicknessKm, 155.0, 260.0);
            Assert.True(craton.CellCount > 0);
            Assert.True(craton.AreaKm2 > 0.0);
        }

        // Verify tiny islands have zero cratons.
        for (var y = 1; y <= 3; y++)
        {
            for (var x = 1; x <= 3; x++)
            {
                Assert.Equal(0, arch.GetCratonId(x, y));
                Assert.True(arch.GetContinentalBlockId(x, y) > 0);
            }
        }

        // Verify the inland lake inside the continent is tagged as InlandWater, not DeepOcean/Shelf.
        Assert.Equal(BaseCrustalDomainKind.InlandWater, arch.GetBaseDomain(16, 18));
        Assert.Equal(0.0, arch.GetDistanceToLandKm(16, 18));
        Assert.True(arch.GetDistanceToWaterKm(16, 18) > 0.0);
    }

    [Fact]
    public void CrustalArchitectureOceanMedialAxisPeaksMidOceanAndWrapsAcrossXSeam()
    {
        // 64x32 cylindrical world with two symmetric north-south continents at x in [12..23] and [40..51].
        // Two equal-width oceans sit centered at x=31..32 and across the X seam at x=0 / x=63.
        const int width = 64;
        const int height = 32;
        var land = new HashSet<GridPoint>();
        for (var y = 4; y < height - 4; y++)
        {
            for (var x = 12; x <= 23; x++)
                land.Add(new GridPoint(x, y));
            for (var x = 40; x <= 51; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 303 });
        session.RunUntil(MapDataKeys.CrustalArchitecture);

        var arch = session.CrustalArchitecture!;
        var midRow = height / 2;

        // Center of interior ocean (x = 31 or 32) must have stronger medial axis score than nearshore water (x = 24).
        var midOceanScore = Math.Max(arch.GetOceanMedialAxisScore(31, midRow), arch.GetOceanMedialAxisScore(32, midRow));
        var nearCoastScore = arch.GetOceanMedialAxisScore(24, midRow);
        Assert.True(midOceanScore > 0.4, $"Expected clear ocean medial axis at mid-ocean, got {midOceanScore}.");
        Assert.True(midOceanScore > nearCoastScore + 0.25);

        // Across the cylindrical X seam (x = 0 and x = width - 1 are equidistant from both continents).
        var seamLeftDist = arch.GetDistanceToLandKm(0, midRow);
        var seamRightDist = arch.GetDistanceToLandKm(width - 1, midRow);
        Assert.Equal(seamLeftDist, seamRightDist, precision: 6);

        var seamScore = Math.Max(arch.GetOceanMedialAxisScore(0, midRow), arch.GetOceanMedialAxisScore(width - 1, midRow));
        Assert.True(seamScore > 0.4, $"Expected clear ocean medial axis across X seam, got {seamScore}.");
        Assert.Equal(arch.GetOceanMedialAxisScore(0, midRow), arch.GetOceanMedialAxisScore(width - 1, midRow), precision: 6);
    }

    [Fact]
    public void SphericalMetricCompressesPolarDistancesAndAreasWhilePlanarKeepsUniformScale()
    {
        // Two identical 12x6 land rectangles: one centered near 75°N (rows 2..7) and one at the equator (rows 21..26).
        const int width = 72;
        const int height = 48;
        var land = new HashSet<GridPoint>();
        for (var x = 30; x < 42; x++)
        {
            for (var y = 2; y < 8; y++)
                land.Add(new GridPoint(x, y));
            for (var y = 21; y < 27; y++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);

        var sphericalSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 55,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        });
        sphericalSession.RunUntil(MapDataKeys.CrustalArchitecture);
        var sphericalArch = sphericalSession.CrustalArchitecture!;

        var polarComponent = sphericalArch.LandComponents.Single(c => c.RepresentativeCell.Y < 10);
        var equatorialComponent = sphericalArch.LandComponents.Single(c => c.RepresentativeCell.Y > 18);
        Assert.True(polarComponent.AreaKm2 < equatorialComponent.AreaKm2 * 0.45,
            $"Expected spherical polar area ({polarComponent.AreaKm2}) to be much smaller than equatorial area ({equatorialComponent.AreaKm2}).");

        // Compare distance inward from east-west coast along a wide horizontal band at polar vs equatorial rows.
        var planarSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 55,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            }
        });
        planarSession.RunUntil(MapDataKeys.CrustalArchitecture);
        var planarArch = planarSession.CrustalArchitecture!;

        var planarPolar = planarArch.LandComponents.Single(c => c.RepresentativeCell.Y < 10);
        var planarEquatorial = planarArch.LandComponents.Single(c => c.RepresentativeCell.Y > 18);
        Assert.Equal(planarPolar.AreaKm2, planarEquatorial.AreaKm2, precision: 4);
    }

    [Fact]
    public void LargeSupercontinentGeneratesMultipleCratonsAndBothSutureKinds()
    {
        const int width = 96;
        const int height = 48;
        var land = new HashSet<GridPoint>();
        for (var y = 8; y < 40; y++)
        {
            for (var x = 12; x < 84; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 2026 });
        session.RunUntil(MapDataKeys.CrustalArchitecture);

        var arch = session.CrustalArchitecture!;
        Assert.True(arch.Cratons.Count >= 2, $"Expected multiple cratons on large supercontinent, got {arch.Cratons.Count}.");
        Assert.Contains(arch.PaleoSutures, s => s.IsInterCratonic);
        Assert.Contains(arch.PaleoSutures, s => !s.IsInterCratonic);

        foreach (var suture in arch.PaleoSutures)
        {
            Assert.True(suture.Points.Count >= 3);
            foreach (var p in suture.Points)
                Assert.True(arch.GetContinentalBlockId(p) > 0);
        }
    }

    [Fact]
    public void CrustalArchitectureHandlesEdgeCasesAllLandAllOceanZeroCratonsAndCropping()
    {
        // All-land open regional map.
        var allLandPoints = Enumerable.Range(0, 12)
            .SelectMany(y => Enumerable.Range(0, 16).Select(x => new GridPoint(x, y)))
            .ToHashSet();
        var allLandMask = new MapMask(16, 12, allLandPoints);
        var allLandSession = MapGenerationSession.Create(allLandMask, new MapGenerationOptions
        {
            Seed = 9,
            Spatial = new MapSpatialOptions
            {
                Coverage = MapCoverage.Regional(new LongitudeInterval(10, 20), 30, 45),
                Topology = GridTopologyKind.OpenRectangular
            }
        });
        allLandSession.RunUntil(MapDataKeys.CrustalArchitecture);
        var allLandArch = allLandSession.CrustalArchitecture!;
        AssertAllFiniteNonNegative(allLandArch.DistanceToLandKmSpan);
        AssertAllFiniteNonNegative(allLandArch.DistanceToWaterKmSpan);
        Assert.NotEmpty(allLandArch.Cratons);

        // All-ocean map.
        var allOceanMask = new MapMask(16, 12, new HashSet<GridPoint>());
        var allOceanSession = MapGenerationSession.Create(allOceanMask, new MapGenerationOptions { Seed = 9 });
        allOceanSession.RunUntil(MapDataKeys.CrustalArchitecture);
        var allOceanArch = allOceanSession.CrustalArchitecture!;
        AssertAllFiniteNonNegative(allOceanArch.DistanceToLandKmSpan);
        AssertAllFiniteNonNegative(allOceanArch.DistanceToWaterKmSpan);
        Assert.Empty(allOceanArch.LandComponents);
        Assert.Empty(allOceanArch.Cratons);
        Assert.Empty(allOceanArch.PaleoSutures);

        // Zero craton coverage factor disables cratons cleanly.
        var zeroCratonSession = MapGenerationSession.Create(CreateCShapedContinentWithLakeAndIslands(), new MapGenerationOptions
        {
            Seed = 11,
            TectonicPlates = new TectonicPlateGenerationOptions { CratonCoverageFactor = 0.0 }
        });
        zeroCratonSession.RunUntil(MapDataKeys.CrustalArchitecture);
        Assert.Empty(zeroCratonSession.CrustalArchitecture!.Cratons);
        Assert.Empty(zeroCratonSession.CrustalArchitecture.PaleoSutures);
        foreach (var cid in zeroCratonSession.CrustalArchitecture.CratonIdSpan)
            Assert.Equal(0, cid);

        // Halo cropping preserves exact requested bounds on TectonicPlates.CrustalArchitecture.
        var requested = new RequestedDomain(6, 4, 24, 16);
        var working = WorkingDomain.ForRequested(requested, 4);
        var source = new DelegateMapMaskSource(window => new MapMask(
            window,
            Enumerable.Range(0, window.Height)
                .SelectMany(y => Enumerable.Range(0, window.Width).Select(x => new GridPoint(x, y)))
                .Where(p => p.X >= 2 && p.X < window.Width - 2 && p.Y >= 2 && p.Y < window.Height - 2)
                .ToHashSet()));
        var croppedMap = new MapGenerator().Generate(MapGenerationRequest.Automatic(
            requested,
            working,
            source,
            new MapGenerationOptions
            {
                Seed = 88,
                WorldSeed = 88,
                Spatial = new MapSpatialOptions
                {
                    Coverage = MapCoverage.Regional(new LongitudeInterval(20, 30), 20, 40),
                    Topology = GridTopologyKind.OpenRectangular
                }
            }));

        var croppedArch = croppedMap.TectonicPlates!.CrustalArchitecture!;
        Assert.Equal(requested.Width, croppedArch.Width);
        Assert.Equal(requested.Height, croppedArch.Height);
        foreach (var craton in croppedArch.Cratons)
        {
            Assert.InRange(craton.Center.X, 0, requested.Width - 1);
            Assert.InRange(craton.Center.Y, 0, requested.Height - 1);
        }

        foreach (var point in croppedArch.PaleoSutures.SelectMany(s => s.Points))
        {
            Assert.InRange(point.X, 0, requested.Width - 1);
            Assert.InRange(point.Y, 0, requested.Height - 1);
        }
    }

    [Fact]
    public void Diagonal45DegreeBoundaryUnderPureShearClassifiesAsPureTransform()
    {
        const int width = 32;
        const int height = 32;
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                plates[y * width + x] = (short)(x + y < width ? 1 : 2);
        }

        // Boundary runs along x + y = 32 (45° NE-SW, tangent = (+1, -1) / sqrt(2)).
        // Plate 1 stationary, Plate 2 sliding purely parallel to the diagonal at (+1.0, -1.0).
        var domain1 = new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, plates.Count(p => p == 1), new GridPoint(8, 8), new GridVector(0.0, 0.0), 1.0, 1.0, 0.5, 50.0, false);
        var domain2 = new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Oceanic, plates.Count(p => p == 2), new GridPoint(24, 24), new GridVector(1.0, -1.0), 1.0, 1.0, 0.5, 50.0, false);
        var syntheticPlates = new PlateDomainMap(width, height, plates, [domain1, domain2]);

        var mask = new MapMask(width, height, new HashSet<GridPoint>());
        var options = new MapGenerationOptions
        {
            Seed = 404,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-10, 20), -10, 10),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                MinBoundarySegmentLength = 4
            }
        };

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();
        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.TectonicBoundaries);

        var segments = session.TectonicBoundaries!.Segments;
        Assert.Single(segments);
        var segment = segments[0];
        Assert.Equal(BoundaryMode.PureTransform, segment.BoundaryMode);
        Assert.Equal(BoundarySegmentKind.Transform, segment.Kind);
        Assert.True(segment.Shear > 1.2, $"Expected strong pure strike-slip shear, got {segment.Shear}.");
        Assert.True(segment.Convergence < 0.05, $"Expected near-zero convergence on 45° pure transform, got {segment.Convergence}.");
        Assert.True(segment.Divergence < 0.05, $"Expected near-zero divergence on 45° pure transform, got {segment.Divergence}.");
        Assert.True(segment.Points.Count >= 24);
    }

    [Fact]
    public void DivergentOceanicBoundaryAlwaysProducesMidOceanRidgeWithSpreadingRate()
    {
        const int width = 40;
        const int height = 24;
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                plates[y * width + x] = (short)(x < width / 2 ? 1 : 2);
        }

        var domain1 = new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, width * height / 2, new GridPoint(10, 12), new GridVector(-0.7, 0.0), 1.0, 1.05, 0.5, 90.0, false);
        var domain2 = new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Oceanic, width * height / 2, new GridPoint(30, 12), new GridVector(0.7, 0.0), 1.0, 1.05, 0.5, 90.0, false);
        var syntheticPlates = new PlateDomainMap(width, height, plates, [domain1, domain2]);

        var mask = new MapMask(width, height, new HashSet<GridPoint>());
        var options = new MapGenerationOptions
        {
            Seed = 405,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-20, 20), -12, 12),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                MinBoundarySegmentLength = 4
            }
        };

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();
        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.TectonicBoundaries);

        var segments = session.TectonicBoundaries!.Segments;
        Assert.Single(segments);
        var mor = segments[0];
        Assert.Equal(BoundaryMode.MidOceanRidge, mor.BoundaryMode);
        Assert.Equal(BoundarySegmentKind.MidOceanRidge, mor.Kind);
        Assert.True(mor.SpreadingRate.HasValue && mor.SpreadingRate.Value > 1.0);
        Assert.Null(mor.SubductingPlate);
        Assert.Null(mor.OverridingPlate);
        Assert.Null(mor.VolcanicArcPoints);
    }

    [Fact]
    public void SubductionSegmentsPlaceVolcanicArcStrictlyOnOverridingPlate()
    {
        // Synthetic ocean-continent convergence: western half (x < 24) is oceanic Plate 1 moving east,
        // eastern half (x >= 24) is continental Plate 2 moving west.
        const int width = 48;
        const int height = 28;
        var land = new HashSet<GridPoint>();
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                plates[y * width + x] = (short)(x < 24 ? 1 : 2);
                if (x >= 25 && y >= 2 && y < height - 2)
                    land.Add(new GridPoint(x, y));
            }
        }

        var domain1 = new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 24 * height, new GridPoint(12, 14), new GridVector(0.85, 0.0), 1.0, 1.12, 0.5, 110.0, false);
        var domain2 = new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, 24 * height, new GridPoint(36, 14), new GridVector(-0.45, 0.0), 1.0, 0.72, 1.0, null, false);
        var syntheticPlates = new PlateDomainMap(width, height, plates, [domain1, domain2]);

        var mask = new MapMask(width, height, land);
        var options = new MapGenerationOptions
        {
            Seed = 406,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-30, 30), -18, 18),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                MinBoundarySegmentLength = 4
            }
        };

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();
        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.TectonicBoundaries);

        var subduction = Assert.Single(session.TectonicBoundaries!.Segments, s => s.Kind == BoundarySegmentKind.Subduction);
        Assert.Equal(BoundaryMode.OceanContinentSubduction, subduction.BoundaryMode);
        Assert.Equal(new TectonicPlateId(1), subduction.SubductingPlate);
        Assert.Equal(new TectonicPlateId(2), subduction.OverridingPlate);
        Assert.True(subduction.SlabDipDegrees.HasValue);
        Assert.InRange(subduction.SlabDipDegrees!.Value, 15.0, 75.0);
        Assert.NotNull(subduction.VolcanicArcPoints);
        Assert.NotEmpty(subduction.VolcanicArcPoints!);

        foreach (var arcPoint in subduction.VolcanicArcPoints!)
        {
            Assert.Equal(subduction.OverridingPlate!.Value, syntheticPlates.GetPlate(arcPoint));
            Assert.True(arcPoint.X >= 24, $"Expected volcanic arc point {arcPoint} strictly on overriding eastern plate.");
        }

        // Also validate full generated spherical multi-plate worlds: every subduction arc stays strictly on OverridingPlate.
        var globeSession = MapGenerationSession.Create(CreateCShapedContinentWithLakeAndIslands(), new MapGenerationOptions
        {
            Seed = 512,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                MinPlateSize = 20,
                MinBoundarySegmentLength = 5
            }
        });
        globeSession.RunUntil(MapDataKeys.TectonicPlates);

        var globePlates = globeSession.PlateDomains!;
        var globeBoundaries = globeSession.TectonicBoundaries!;
        Assert.NotEmpty(globeBoundaries.Segments);
        foreach (var seg in globeBoundaries.Segments)
        {
            if (seg.Kind == BoundarySegmentKind.Subduction)
            {
                Assert.NotNull(seg.SubductingPlate);
                Assert.NotNull(seg.OverridingPlate);
                Assert.NotEqual(seg.SubductingPlate, seg.OverridingPlate);
                Assert.True(seg.SlabDipDegrees.HasValue);
                Assert.InRange(seg.SlabDipDegrees!.Value, 15.0, 75.0);
                Assert.NotNull(seg.VolcanicArcPoints);
                Assert.NotEmpty(seg.VolcanicArcPoints!);
                foreach (var pt in seg.VolcanicArcPoints!)
                    Assert.Equal(seg.OverridingPlate!.Value, globePlates.GetPlate(pt));
            }

            if (seg.BoundaryMode == BoundaryMode.MidOceanRidge)
                Assert.True(seg.SpreadingRate.HasValue && seg.SpreadingRate.Value > 0.0);
        }
    }

    [Fact]
    public void ContinentalSeedRatioAndBoundaryNoiseScaleAffectPlateDomains()
    {
        var mask = CreateTwoContinentGlobeMask(96, 48);

        var lowContSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 707,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 12,
                ContinentalSeedRatio = 0.05,
                MicroplateRatio = 0.0,
                MinPlateSize = 20
            }
        });
        lowContSession.RunUntil(MapDataKeys.PlateDomains);

        var highContSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 707,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 12,
                ContinentalSeedRatio = 0.90,
                MicroplateRatio = 0.0,
                MinPlateSize = 20
            }
        });
        highContSession.RunUntil(MapDataKeys.PlateDomains);

        var lowContArray = lowContSession.PlateDomains!.PlatesSpan.ToArray();
        var highContArray = highContSession.PlateDomains!.PlatesSpan.ToArray();
        Assert.NotEqual(lowContArray, highContArray);

        var lowContinentalPlates = lowContSession.PlateDomains.Domains.Count(d => d.Kind == TectonicPlateKind.Continental);
        var highContinentalPlates = highContSession.PlateDomains.Domains.Count(d => d.Kind == TectonicPlateKind.Continental);
        Assert.True(
            highContinentalPlates > lowContinentalPlates,
            $"Expected higher ContinentalSeedRatio to yield more continental plates ({highContinentalPlates} vs {lowContinentalPlates}).");

        var lowLandCentroids = lowContSession.PlateDomains.Domains.Count(d => mask.IsLand(d.Centroid));
        var highLandCentroids = highContSession.PlateDomains.Domains.Count(d => mask.IsLand(d.Centroid));
        Assert.True(
            highLandCentroids > lowLandCentroids,
            $"Expected higher ContinentalSeedRatio to place more plate centroids on land ({highLandCentroids} vs {lowLandCentroids}).");

        // Compare BoundaryNoiseScale = 2.0 (fine undulation) vs 24.0 (broad smooth arcs).
        var fineNoiseSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 709,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                BoundaryNoise = 0.65,
                BoundaryNoiseScale = 2.0,
                MicroplateRatio = 0.0,
                MinPlateSize = 20
            }
        });
        fineNoiseSession.RunUntil(MapDataKeys.PlateDomains);

        var broadNoiseSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 709,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                BoundaryNoise = 0.65,
                BoundaryNoiseScale = 24.0,
                MicroplateRatio = 0.0,
                MinPlateSize = 20
            }
        });
        broadNoiseSession.RunUntil(MapDataKeys.PlateDomains);

        var fineRaster = fineNoiseSession.PlateDomains!.PlatesSpan.ToArray();
        var broadRaster = broadNoiseSession.PlateDomains!.PlatesSpan.ToArray();
        var differingCells = 0;
        for (var i = 0; i < fineRaster.Length; i++)
        {
            if (fineRaster[i] != broadRaster[i])
                differingCells++;
        }

        Assert.True(differingCells > 40, $"Expected BoundaryNoiseScale to meaningfully shift plate boundaries, got only {differingCells} differing cells.");
    }

    [Fact]
    public void SphericalKinematicsPopulatesEulerPolesWhilePlanarUsesNullEulerPoles()
    {
        var mask = CreateTwoContinentGlobeMask(80, 40);

        var spherical = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 808,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                UseSphericalKinematics = true,
                MinPlateSize = 20
            }
        });
        spherical.RunUntil(MapDataKeys.TectonicPlates);

        Assert.NotEmpty(spherical.PlateDomains!.Domains);
        Assert.All(spherical.PlateDomains.Domains, domain =>
        {
            Assert.True(domain.EulerPole.HasValue);
            var pole = domain.EulerPole!.Value;
            var axisLen = Math.Sqrt(pole.AxisX * pole.AxisX + pole.AxisY * pole.AxisY + pole.AxisZ * pole.AxisZ);
            Assert.InRange(axisLen, 0.999, 1.001);
            Assert.True(double.IsFinite(pole.AngularVelocity) && pole.AngularVelocity >= 0.0);
        });
        Assert.All(spherical.TectonicPlates!.Plates, plate => Assert.True(plate.EulerPole.HasValue));

        // Verify spherical Euler kinematics produces at least one Mid-Ocean Ridge along the oceans.
        Assert.Contains(spherical.TectonicBoundaries!.Segments, s => s.BoundaryMode == BoundaryMode.MidOceanRidge);

        var planar = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 808,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                UseSphericalKinematics = true,
                MinPlateSize = 20
            }
        });
        planar.RunUntil(MapDataKeys.TectonicPlates);

        Assert.All(planar.PlateDomains!.Domains, domain => Assert.Null(domain.EulerPole));
        Assert.All(planar.TectonicPlates!.Plates, plate => Assert.Null(plate.EulerPole));
    }

    [Fact]
    public void SphericalTectonicWorldContextProvidesEulerPolesAndPreservesSeamAndWindowInvariance()
    {
        var options = new TectonicPlateGenerationOptions
        {
            PlateCount = 14,
            BoundaryNoise = 0.45,
            BoundaryNoiseScale = 8.0,
            ContinentalSeedRatio = 0.4
        };
        var world = TectonicWorldContext.Create(909, options);

        Assert.Equal(14, world.PlateCount);
        Assert.All(world.Plates, plate =>
        {
            Assert.True(plate.EulerPole.HasValue);
            var pole = plate.EulerPole!.Value;
            var axisLen = Math.Sqrt(pole.AxisX * pole.AxisX + pole.AxisY * pole.AxisY + pole.AxisZ * pole.AxisZ);
            Assert.InRange(axisLen, 0.999, 1.001);
        });

        // Verify cylindrical X wrap equivalence at seam.
        for (var y = 64; y < TectonicWorldContext.WorldHeight; y += 256)
        {
            Assert.Equal(world.SamplePlateId(0, y), world.SamplePlateId(TectonicWorldContext.WorldWidth, y));
            Assert.Equal(world.SamplePlateId(TectonicWorldContext.WorldWidth - 1, y), world.SamplePlateId(-1, y));
        }

        // Verify BoundaryNoiseScale alters spherical domain-warped boundaries in world context.
        var smoothWorld = TectonicWorldContext.Create(909, new TectonicPlateGenerationOptions
        {
            PlateCount = 14,
            BoundaryNoise = 0.0,
            BoundaryNoiseScale = 8.0
        });
        var diffCount = 0;
        for (var y = 64; y < TectonicWorldContext.WorldHeight; y += 64)
        {
            for (var x = 0; x < TectonicWorldContext.WorldWidth; x += 64)
            {
                if (world.SamplePlateId(x, y) != smoothWorld.SamplePlateId(x, y))
                    diffCount++;
            }
        }

        Assert.True(diffCount > 10, $"Expected spherical domain warping to curve latent world plate boundaries, got {diffCount} differing samples.");
    }

    [Fact]
    public void CratonsSplitIntoShieldsAndPlatformsAndHostArcheanGreenstoneBelts()
    {
        var mask = CreateSupercontinentMask(96, 48);

        var balancedSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1301,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                CratonCoverageFactor = 0.60,
                ShieldExposureRatio = 0.35,
                HistoryDepth = 0.9
            }
        });
        balancedSession.RunUntil(MapDataKeys.TectonicHistory);

        var arch = balancedSession.CrustalArchitecture!;
        Assert.True(arch.Cratons.Count >= 2);
        var shieldCells = 0;
        var platformCells = 0;
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (arch.IsCratonShield(x, y))
                {
                    shieldCells++;
                    Assert.InRange(arch.GetCratonShieldExposure(x, y), 0.5, 1.0);
                }
                else if (arch.IsCratonPlatform(x, y))
                {
                    platformCells++;
                    Assert.InRange(arch.GetCratonShieldExposure(x, y), 0.0, 0.4999);
                }
                else
                {
                    Assert.Equal(0, arch.GetCratonId(x, y));
                    Assert.Equal(0.0, arch.GetCratonShieldExposure(x, y));
                }
            }
        }

        Assert.True(shieldCells > 20, $"Expected meaningful shield area, got {shieldCells} cells.");
        Assert.True(platformCells > 20, $"Expected meaningful platform area, got {platformCells} cells.");
        var shieldShare = shieldCells / (double)(shieldCells + platformCells);
        Assert.InRange(shieldShare, 0.20, 0.55);

        // Archean greenstone belts must lie strictly inside their host craton.
        var history = balancedSession.TectonicHistory!;
        Assert.NotNull(history.GreenstoneBelts);
        Assert.NotEmpty(history.GreenstoneBelts!);
        foreach (var belt in history.GreenstoneBelts!)
        {
            Assert.True(belt.Points.Count >= 3);
            Assert.InRange(belt.AgeMa, 2400.0, 3700.0);
            foreach (var p in belt.Points)
                Assert.Equal(belt.CratonId, arch.GetCratonId(p));
        }

        // Extreme ratios: 0.0 yields all platforms, 1.0 yields all shields.
        var allPlatform = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1301,
            TectonicPlates = new TectonicPlateGenerationOptions { ShieldExposureRatio = 0.0 }
        });
        allPlatform.RunUntil(MapDataKeys.CrustalArchitecture);
        Assert.All(allPlatform.CrustalArchitecture!.Cratons, c => Assert.False(c.IsShieldDominant));
        for (var i = 0; i < mask.Width * mask.Height; i++)
            Assert.False(allPlatform.CrustalArchitecture.IsCratonShield(i % mask.Width, i / mask.Width));

        var allShield = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1301,
            TectonicPlates = new TectonicPlateGenerationOptions { ShieldExposureRatio = 1.0 }
        });
        allShield.RunUntil(MapDataKeys.CrustalArchitecture);
        Assert.All(allShield.CrustalArchitecture!.Cratons, c => Assert.True(c.IsShieldDominant));
        for (var i = 0; i < mask.Width * mask.Height; i++)
            Assert.False(allShield.CrustalArchitecture.IsCratonPlatform(i % mask.Width, i / mask.Width));
    }

    [Fact]
    public void AncientIntracontinentalFoldBeltsSurviveWithoutModernPlateBoundariesAndMaintainRasterInvariants()
    {
        var mask = CreateSupercontinentMask(96, 48);
        // Single global plate: zero modern plate boundaries anywhere on the continent.
        var singlePlate = Enumerable.Repeat((short)1, mask.Width * mask.Height).ToArray();
        var domain = new PlateDomain(
            new TectonicPlateId(1),
            TectonicPlateKind.Mixed,
            singlePlate.Length,
            new GridPoint(48, 24),
            new GridVector(0.5, 0.1),
            0.8,
            0.85,
            0.85,
            80.0,
            false,
            new EulerPole(0.0, 0.0, 1.0, 0.6));
        var syntheticPlates = new PlateDomainMap(mask.Width, mask.Height, singlePlate, [domain]);

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1302,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                AncientFoldBeltDensity = 1.0,
                HistoryDepth = 0.9
            }
        }, pipeline);
        session.RunUntil(MapDataKeys.OrogenProvinces);

        Assert.Empty(session.TectonicBoundaries!.Segments);
        var orogens = session.OrogenProvinces!;
        Assert.True(orogens.Provinces.Count >= 2, $"Expected multiple ancient fold belts on supercontinent without modern boundaries, got {orogens.Provinces.Count}.");
        Assert.All(orogens.Provinces, p =>
        {
            Assert.NotEqual(OrogenicEpoch.None, p.Epoch);
            Assert.NotEqual(OrogenicEpoch.Alpine, p.Epoch);
            Assert.True(p.Age > 66.0);
        });
        Assert.True(orogens.Provinces.Select(p => p.Epoch).Distinct().Count() >= 2, "Expected multiple distinct ancient orogenic epochs.");
        Assert.Contains(orogens.Provinces, p => p.HasOphioliteSuture);
        Assert.Contains(orogens.OphioliteSutureSpan.ToArray(), v => v > 0.05);

        AssertOrogenRasterInvariants(orogens);

        // Setting AncientFoldBeltDensity = 0 removes ancient belts cleanly.
        var zeroAncient = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1302,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                AncientFoldBeltDensity = 0.0
            }
        }, pipeline);
        zeroAncient.RunUntil(MapDataKeys.OrogenProvinces);
        Assert.Empty(zeroAncient.TectonicHistory!.DatedSutures!);
        Assert.Empty(zeroAncient.OrogenProvinces!.Provinces);
    }

    [Fact]
    public void SubductionArcOrogenFormsOnOverridingPlateAndWidensForShallowSlabDip()
    {
        const int width = 56;
        const int height = 32;
        var land = new HashSet<GridPoint>();
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                plates[y * width + x] = (short)(x < 24 ? 1 : 2);
                if (x >= 25)
                    land.Add(new GridPoint(x, y));
            }
        }

        var mask = new MapMask(width, height, land);
        var domain1 = new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 24 * height, new GridPoint(12, 16), new GridVector(0.85, 0.0), 1.0, 1.12, 0.5, 95.0, false);
        var domain2 = new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, (width - 24) * height, new GridPoint(40, 16), new GridVector(-0.4, 0.0), 1.0, 0.72, 1.0, null, false);
        var syntheticPlates = new PlateDomainMap(width, height, plates, [domain1, domain2]);
        var baseOptions = new MapGenerationOptions
        {
            Seed = 1303,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-35, 35), -20, 20),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                MinBoundarySegmentLength = 4,
                AncientFoldBeltDensity = 0.0
            }
        };

        // End-to-end check: real TectonicBoundaryGenerator -> OrogenProvinceGenerator creates Andean SubductionArc strictly on OverridingPlate.
        var fullPipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();
        var fullSession = MapGenerationSession.Create(mask, baseOptions, fullPipeline);
        fullSession.RunUntil(MapDataKeys.OrogenProvinces);

        var fullOrogens = fullSession.OrogenProvinces!;
        AssertOrogenRasterInvariants(fullOrogens);
        var arcOrogen = Assert.Single(fullOrogens.Provinces, p => p.Style == OrogenStyle.SubductionArc);
        Assert.Equal(OrogenicEpoch.Alpine, arcOrogen.Epoch);
        Assert.Equal(new TectonicPlateId(2), arcOrogen.OverridingPlate);
        Assert.InRange(arcOrogen.PeakCrustThicknessKm, 45.0, 65.0);

        var stampedCells = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (fullOrogens.GetProvinceId(x, y) != arcOrogen.Id)
                    continue;

                stampedCells++;
                Assert.True(mask.IsLand(new GridPoint(x, y)));
                Assert.Equal(new TectonicPlateId(2), syntheticPlates.GetPlate(x, y));
            }
        }

        Assert.True(stampedCells >= 12, $"Expected substantial Andean orogen footprint on overriding plate, got {stampedCells} cells.");

        // Controlled slab-dip comparison at identical activity: shallower slab dip produces a wider Cordilleran/Andean belt.
        OrogenProvince RunWithFixedSlabDip(double slabDipDegrees)
        {
            var trench = Enumerable.Range(2, height - 4).Select(y => new GridPoint(24, y)).ToArray();
            var arc = Enumerable.Range(2, height - 4).Select(y => new GridPoint(28, y)).ToArray();
            var seg = new PlateBoundarySegment(
                1,
                new TectonicPlateId(1),
                new TectonicPlateId(2),
                trench,
                BoundarySegmentKind.Subduction,
                BoundaryMode.OceanContinentSubduction,
                Convergence: 1.0,
                Divergence: 0.0,
                Shear: 0.0,
                Activity: 0.9,
                MeanOceanicAge: 80.0,
                SubductingOceanicAge: 80.0,
                SubductingPlate: new TectonicPlateId(1),
                OverridingPlate: new TectonicPlateId(2),
                SlabDipDegrees: slabDipDegrees,
                SpreadingRate: null,
                VolcanicArcPoints: arc);
            var boundaryMap = new TectonicBoundaryMap(width, height, [seg]);
            var controlledPipeline = MapGenerationPipelineBuilder.CreateDefault()
                .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
                .ReplaceStage(MapStageIds.GenerateTectonicBoundaries, new SyntheticBoundariesStage(boundaryMap))
                .Build();
            var controlledSession = MapGenerationSession.Create(mask, baseOptions, controlledPipeline);
            controlledSession.RunUntil(MapDataKeys.OrogenProvinces);
            return Assert.Single(controlledSession.OrogenProvinces!.Provinces, p => p.Style == OrogenStyle.SubductionArc);
        }

        var steepSlabArc = RunWithFixedSlabDip(64.0);
        var shallowSlabArc = RunWithFixedSlabDip(20.0);

        Assert.True(
            shallowSlabArc.BaseWidth > steepSlabArc.BaseWidth * 1.3,
            $"Expected shallower slab dip to produce significantly wider SubductionArc belt ({shallowSlabArc.BaseWidth:F2} vs {steepSlabArc.BaseWidth:F2}).");
        Assert.True(
            shallowSlabArc.PeakCrustThicknessKm > steepSlabArc.PeakCrustThicknessKm,
            $"Expected shallower slab dip to produce thicker arc crust ({shallowSlabArc.PeakCrustThicknessKm:F1} vs {steepSlabArc.PeakCrustThicknessKm:F1} km).");
    }

    [Fact]
    public void ExhumationLevelIncreasesMonotonicallyWithOrogenAgeAcrossMultiEpochWorld()
    {
        var mask = CreateTwoContinentGlobeMask(96, 48);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1304,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 12,
                MinPlateSize = 24,
                MinBoundarySegmentLength = 5,
                AncientFoldBeltDensity = 1.0,
                HistoryDepth = 0.9
            }
        });
        session.RunUntil(MapDataKeys.OrogenProvinces);

        var orogens = session.OrogenProvinces!;
        AssertOrogenRasterInvariants(orogens);
        Assert.True(orogens.Provinces.Count >= 4, $"Expected at least 4 fold belts on two-continent globe, got {orogens.Provinces.Count}.");
        Assert.Contains(orogens.Provinces, p => p.Epoch == OrogenicEpoch.Alpine);
        Assert.Contains(orogens.Provinces, p => p.Epoch is OrogenicEpoch.Mesozoic or OrogenicEpoch.Hercynian or OrogenicEpoch.Caledonian or OrogenicEpoch.Baikalian or OrogenicEpoch.Precambrian);

        var orderedByAge = orogens.Provinces.OrderBy(p => p.Age).ToArray();
        for (var i = 1; i < orderedByAge.Length; i++)
        {
            var younger = orderedByAge[i - 1];
            var older = orderedByAge[i];
            Assert.True(
                older.ExhumationLevel >= younger.ExhumationLevel - 1e-12,
                $"ExhumationLevel must increase monotonically with age: ({younger.Age:F1} Ma -> {younger.ExhumationLevel:F3}) vs ({older.Age:F1} Ma -> {older.ExhumationLevel:F3}).");
        }

        // Verify idempotent regeneration of both TectonicHistory and OrogenProvinces.
        var snapshotProvinceIds = orogens.ProvinceIdSpan.ToArray();
        var snapshotAges = orogens.AgeMaSpan.ToArray();
        var snapshotOphiolite = orogens.OphioliteSutureSpan.ToArray();

        session.Regenerate(MapDataKeys.TectonicHistory);
        session.RunUntil(MapDataKeys.OrogenProvinces);
        Assert.Equal(snapshotProvinceIds, session.OrogenProvinces!.ProvinceIdSpan.ToArray());
        Assert.Equal(snapshotAges, session.OrogenProvinces.AgeMaSpan.ToArray());
        Assert.Equal(snapshotOphiolite, session.OrogenProvinces.OphioliteSutureSpan.ToArray());
    }

    [Fact]
    public void MantlePlumeTracksIntegrateAlongEulerPolePlateDriftWithMonotonicAges()
    {
        const int width = 72;
        const int height = 36;
        var mask = CreateTwoContinentGlobeMask(width, height);
        // Single spherical plate rotating eastward around the North Pole (+Z axis, omega = +1.0 => eastward drift everywhere).
        var singlePlate = Enumerable.Repeat((short)1, width * height).ToArray();
        var pole = new EulerPole(0.0, 0.0, 1.0, 1.0);
        var domain = new PlateDomain(
            new TectonicPlateId(1),
            TectonicPlateKind.Mixed,
            singlePlate.Length,
            new GridPoint(width / 2, height / 2),
            new GridVector(1.0, 0.0),
            1.0,
            0.9,
            0.7,
            70.0,
            false,
            pole);
        var syntheticPlates = new PlateDomainMap(width, height, singlePlate, [domain]);
        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();

        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1305,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.SphericalKilometers(6371.0),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = true,
                HotspotCount = 5,
                HistoryDepth = 0.9
            }
        }, pipeline);
        session.RunUntil(MapDataKeys.TectonicHistory);

        var history = session.TectonicHistory!;
        Assert.NotNull(history.PlumeTracks);
        Assert.Equal(5, history.PlumeTracks!.Count);

        var topology = session.SpatialContext.GridTopology;
        foreach (var track in history.PlumeTracks)
        {
            Assert.Equal(track.TrackPoints.Count, track.TrackAgesMa.Count);
            Assert.True(track.TrackPoints.Count >= 3, $"Expected multi-cell plume track under omega=1.0, got {track.TrackPoints.Count}.");
            Assert.Equal(track.ActiveCenter, track.TrackPoints[0]);
            Assert.Equal(0.0, track.TrackAgesMa[0]);

            for (var i = 1; i < track.TrackAgesMa.Count; i++)
                Assert.True(track.TrackAgesMa[i] > track.TrackAgesMa[i - 1], "Plume track ages must increase strictly away from the active center.");

            // Plate moves strictly eastward (+X), so older volcanic chain points must be carried eastward from ActiveCenter.
            var end = track.TrackPoints[^1];
            var wrappedDx = GridTopologyMath.WrappedDeltaX(topology, end.X - track.ActiveCenter.X);
            var dy = Math.Abs(end.Y - track.ActiveCenter.Y);
            Assert.True(wrappedDx > 0.0, $"Expected eastward plate drift to carry old plume track eastward, got dx={wrappedDx}.");
            Assert.True(dy <= 1, $"Expected pure polar Euler rotation to preserve latitude along track, got dy={dy}.");
        }
    }

    [Fact]
    public void LargeIgneousProvincesRespectHostGeologyAndAulacogensFormAtPassiveEmbayments()
    {
        var mask = CreateCShapedContinentWithLakeAndIslands();
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1306,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20,
                HistoryDepth = 0.9,
                RiftChance = 0.85,
                PlanetProfile = TectonicPlanetProfile.AncientCratonic
            }
        });
        session.RunUntil(MapDataKeys.OrogenProvinces);

        var arch = session.CrustalArchitecture!;
        var history = session.TectonicHistory!;
        Assert.NotEmpty(history.Events);
        Assert.NotNull(history.LargeIgneousProvinces);
        Assert.NotEmpty(history.LargeIgneousProvinces!);

        var cratonById = arch.Cratons.ToDictionary(c => c.Id);
        foreach (var lip in history.LargeIgneousProvinces!)
        {
            Assert.True(lip.AgeMa > 0.0);
            Assert.True(lip.RadiusKm > 0.0);
            if (lip.Kind == LargeIgneousProvinceKind.KimberliteField)
            {
                Assert.True(lip.IsContinental);
                Assert.Equal(MagmatismKind.Kimberlite, lip.MagmatismKind);
                var cid = arch.GetCratonId(lip.Center);
                Assert.True(cid > 0, "Kimberlite fields must lie inside a craton core.");
                Assert.True(cratonById[cid].LithosphereThicknessKm > 160.0, "Kimberlite fields must sit on thick cratonic keels (>160 km).");
            }
            else if (lip.Kind == LargeIgneousProvinceKind.OceanicPlateau)
            {
                Assert.False(lip.IsContinental);
                Assert.Equal(MagmatismKind.FloodBasaltLip, lip.MagmatismKind);
                Assert.False(mask.IsLand(lip.Center));
            }
        }

        Assert.NotNull(history.Aulacogens);
        Assert.NotEmpty(history.Aulacogens!);
        foreach (var aulacogen in history.Aulacogens!)
        {
            Assert.True(aulacogen.Points.Count >= 4);
            Assert.InRange(aulacogen.AgeMa, 150.0, 1200.0);
            Assert.All(aulacogen.Points, p => Assert.True(mask.IsLand(p)));
        }

        // Explicit LargeIgneousProvinceCount = 0 disables LIP placement cleanly.
        var noLipSession = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 1306,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20,
                LargeIgneousProvinceCount = 0
            }
        });
        noLipSession.RunUntil(MapDataKeys.TectonicHistory);
        Assert.Empty(noLipSession.TectonicHistory!.LargeIgneousProvinces!);
    }

    [Fact]
    public void RiftProvincesGenerateActiveRiftsSteepBackArcAndAulacogensWithoutCrustFields()
    {
        // Verify GenerateRiftProvincesStage no longer depends on CrustFields.
        var riftStage = new GenerateRiftProvincesStage();
        Assert.DoesNotContain(MapDataKeys.CrustFields, riftStage.Requires);

        const int width = 72;
        const int height = 36;
        // Large continent on the right half [26..65] with an eastern bay for passive-margin aulacogens,
        // and ocean on the left half [0..25] driving steep-slab ocean-continent subduction on the west coast.
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 26; x <= 64; x++)
            {
                if (x >= 56 && y >= 13 && y <= 22)
                    continue; // Passive-margin embayment on east coast for aulacogen seeding.
                land.Add(new GridPoint(x, y));
            }
        }

        var mask = new MapMask(width, height, land);
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Plate 1: oceanic [0..25] moving east (+1.0, 0) -> subducts beneath Plate 2.
                // Plate 2: western continent [26..45] moving west (-0.4, 0) -> collides/subducts with Plate 1 and rifts from Plate 3.
                // Plate 3: eastern continent [46..71] moving east (+0.9, 0) -> ContinentalRift along x=45/46!
                plates[y * width + x] = x < 26 ? (short)1 : x < 46 ? (short)2 : (short)3;
            }
        }

        var domains = new[]
        {
            new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 26 * height, new GridPoint(13, height / 2), new GridVector(1.0, 0.0), 0.9, 1.0, 0.4, 140.0, false),
            new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, 20 * height, new GridPoint(36, height / 2), new GridVector(-0.4, 0.0), 0.8, 0.3, 1.0, null, false),
            new PlateDomain(new TectonicPlateId(3), TectonicPlateKind.Continental, 26 * height, new GridPoint(58, height / 2), new GridVector(0.9, 0.0), 0.85, 0.3, 1.0, null, false)
        };
        var syntheticPlates = new PlateDomainMap(width, height, plates, domains);

        // Synthetic boundaries with a ContinentalRift, a steep-slab subduction (58°), and a shallow-slab control (22°).
        var trenchPts = Enumerable.Range(2, height - 4).Select(y => new GridPoint(25, y)).ToArray();
        var arcPts = Enumerable.Range(2, height - 4).Select(y => new GridPoint(29, y)).ToArray();
        var riftPts = Enumerable.Range(3, height - 6).Select(y => new GridPoint(45, y)).ToArray();

        RiftProvinceMap RunWithSlabDip(double slabDipDegrees)
        {
            var boundaries = new TectonicBoundaryMap(width, height,
            [
                new PlateBoundarySegment(
                    Id: 1,
                    PlateA: new TectonicPlateId(1),
                    PlateB: new TectonicPlateId(2),
                    Points: trenchPts,
                    Kind: BoundarySegmentKind.Subduction,
                    BoundaryMode: BoundaryMode.OceanContinentSubduction,
                    Convergence: 1.4,
                    Divergence: 0.0,
                    Shear: 0.0,
                    Activity: 0.95,
                    MeanOceanicAge: 130.0,
                    SubductingOceanicAge: 130.0,
                    SubductingPlate: new TectonicPlateId(1),
                    OverridingPlate: new TectonicPlateId(2),
                    SlabDipDegrees: slabDipDegrees,
                    SpreadingRate: null,
                    VolcanicArcPoints: arcPts),
                new PlateBoundarySegment(
                    Id: 2,
                    PlateA: new TectonicPlateId(2),
                    PlateB: new TectonicPlateId(3),
                    Points: riftPts,
                    Kind: BoundarySegmentKind.ContinentalRift,
                    BoundaryMode: BoundaryMode.ContinentalRift,
                    Convergence: 0.0,
                    Divergence: 1.3,
                    Shear: 0.0,
                    Activity: 0.92,
                    MeanOceanicAge: null,
                    SubductingOceanicAge: null,
                    SubductingPlate: null,
                    OverridingPlate: null,
                    SlabDipDegrees: null,
                    SpreadingRate: 1.3,
                    VolcanicArcPoints: null)
            ]);

            var pipeline = MapGenerationPipelineBuilder.CreateDefault()
                .RemoveStage(MapStageIds.GenerateCrustFields)
                .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
                .ReplaceStage(MapStageIds.GenerateTectonicBoundaries, new SyntheticBoundariesStage(boundaries))
                .Build();

            var options = new MapGenerationOptions
            {
                Seed = 404,
                Spatial = new MapSpatialOptions
                {
                    WorldModel = WorldModelDescriptor.Planar(),
                    Coverage = MapCoverage.Regional(new LongitudeInterval(-60, 60), -30, 30),
                    Topology = GridTopologyKind.OpenRectangular,
                    LegacyCompatibility = LegacyCompatibilityProfile.None
                },
                TectonicPlates = new TectonicPlateGenerationOptions
                {
                    UseSphericalKinematics = false,
                    RiftChance = 0.90,
                    CratonCoverageFactor = 0.50
                }
            };

            var session = MapGenerationSession.Create(mask, options, pipeline);
            session.RunUntil(MapDataKeys.RiftProvinces);
            Assert.Null(session.CrustFields);
            return session.RiftProvinces!;
        }

        var steepRifts = RunWithSlabDip(58.0);
        var shallowRifts = RunWithSlabDip(22.0);

        AssertAllFiniteNonNegative(steepRifts.RiftInfluenceSpan);
        AssertAllFiniteNonNegative(steepRifts.RiftAxisSpan);
        AssertAllFiniteNonNegative(steepRifts.GrabenMaskSpan);
        AssertAllFiniteNonNegative(steepRifts.ShoulderUpliftMaskSpan);
        AssertAllFiniteNonNegative(steepRifts.HeatFlowMaskSpan);
        AssertAllFiniteNonNegative(steepRifts.BreakupMaskSpan);

        var continentalRifts = steepRifts.Provinces.Where(p => p.Kind == RiftProvinceKind.ContinentalRift).ToArray();
        var backArcs = steepRifts.Provinces.Where(p => p.Kind == RiftProvinceKind.BackArcExtension).ToArray();
        var aulacogens = steepRifts.Provinces.Where(p => p.Kind == RiftProvinceKind.Aulacogen).ToArray();

        Assert.NotEmpty(continentalRifts);
        Assert.All(continentalRifts, p => Assert.NotEmpty(p.Segments));
        Assert.NotEmpty(backArcs);
        Assert.All(backArcs, p => Assert.All(p.AxisPoints, pt => Assert.Equal(new TectonicPlateId(2), syntheticPlates.GetPlate(pt))));
        Assert.DoesNotContain(shallowRifts.Provinces, p => p.Kind == RiftProvinceKind.BackArcExtension);

        Assert.NotEmpty(aulacogens);
        Assert.All(aulacogens, p => Assert.True(p.Age >= 150.0, $"Expected aulacogen age >= 150 Ma, got {p.Age}."));

        // Active continental rift shoulders must be clearly stronger than decayed ancient aulacogen shoulders.
        var activeRiftMaxShoulder = continentalRifts
            .SelectMany(p => p.AxisPoints)
            .SelectMany(pt => Enumerable.Range(-3, 7).Select(dx => Math.Clamp(pt.X + dx, 0, width - 1)).Select(x => steepRifts.GetShoulderUpliftMask(x, pt.Y)))
            .Max();
        var aulacogenMaxShoulder = aulacogens
            .SelectMany(p => p.AxisPoints)
            .Where(pt => Math.Abs(pt.X - 45) > 6)
            .Select(pt => steepRifts.GetShoulderUpliftMask(pt.X, pt.Y))
            .DefaultIfEmpty(0.0)
            .Max();

        Assert.True(activeRiftMaxShoulder > 0.25, $"Expected active rift shoulder uplift > 0.25, got {activeRiftMaxShoulder:F3}.");
        Assert.True(aulacogenMaxShoulder < activeRiftMaxShoulder * 0.65,
            $"Expected decayed aulacogen shoulder ({aulacogenMaxShoulder:F3}) << active rift shoulder ({activeRiftMaxShoulder:F3}).");
    }

    [Fact]
    public void SedimentaryBasinsKeepExposedShieldCoverThinAndExcludeActiveAlpineRidgesFromSags()
    {
        const int width = 96;
        const int height = 48;
        var mask = CreateSupercontinentMask(width, height);

        // Two colliding continental plates meeting vertically at x = 48 to produce an Alpine collisional belt
        // alongside interior craton shields and craton platforms.
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                plates[y * width + x] = x < width / 2 ? (short)1 : (short)2;
        }

        var syntheticPlates = new PlateDomainMap(width, height, plates,
        [
            new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Continental, (width / 2) * height, new GridPoint(width / 4, height / 2), new GridVector(1.0, 0.0), 1.0, 0.3, 1.0, null, false),
            new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, (width / 2) * height, new GridPoint(3 * width / 4, height / 2), new GridVector(-1.0, 0.0), 1.0, 0.3, 1.0, null, false)
        ]);

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();

        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 411,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-80, 80), -40, 40),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                CratonCoverageFactor = 0.62,
                ShieldExposureRatio = 0.35,
                AncientFoldBeltDensity = 1.0
            }
        }, pipeline);

        session.RunUntil(MapDataKeys.SedimentaryBasins);

        var arch = session.CrustalArchitecture!;
        var orogens = session.OrogenProvinces!;
        var basins = session.SedimentaryBasins!;

        AssertSedimentaryBasinInvariants(basins);

        var shieldCellCount = 0;
        var sagCellCount = 0;
        var forelandCellCount = 0;
        var alpineCrestCount = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var kind = basins.GetBasinKind(x, y);
                var thickness = basins.GetSedimentThicknessKm(x, y);
                var maturity = basins.GetThermalMaturity(x, y);

                if (arch.IsCratonShield(x, y))
                {
                    shieldCellCount++;
                    Assert.True(thickness < 0.5, $"Exposed shield cell ({x},{y}) must have cover < 0.5 km, got {thickness:F3} km.");
                    Assert.Equal(SedimentaryBasinKind.None, kind);
                    Assert.Equal(0, basins.GetBasinId(x, y));
                    Assert.Equal(0.0, maturity);
                }

                if (orogens.GetEpoch(x, y) == OrogenicEpoch.Alpine && (orogens.GetStrength(x, y) >= 0.42 || orogens.GetAxis(x, y) >= 0.42))
                {
                    alpineCrestCount++;
                    Assert.NotEqual(SedimentaryBasinKind.IntracratonicSag, kind);
                    Assert.Equal(SedimentaryBasinKind.None, kind);
                }

                if (kind == SedimentaryBasinKind.IntracratonicSag)
                {
                    sagCellCount++;
                    Assert.True(arch.IsCratonPlatform(x, y), $"IntracratonicSag at ({x},{y}) must lie on a craton platform.");
                }
                else if (kind == SedimentaryBasinKind.Foreland)
                {
                    forelandCellCount++;
                }
            }
        }

        Assert.True(shieldCellCount > 0, "Expected exposed craton shield cells.");
        Assert.True(alpineCrestCount > 0, "Expected active Alpine collisional crest cells.");
        Assert.True(sagCellCount > 0, "Expected IntracratonicSag basin cells on craton platforms.");
        Assert.True(forelandCellCount > 0, "Expected Foreland basin cells flanking the collisional orogen.");

        var orogenIds = orogens.Provinces.Select(p => p.Id).ToHashSet();
        var forelandBasins = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.Foreland).ToArray();
        Assert.NotEmpty(forelandBasins);
        Assert.All(forelandBasins, b =>
        {
            Assert.True(b.RelatedOrogenId.HasValue && orogenIds.Contains(b.RelatedOrogenId.Value),
                "Foreland basin must reference an existing OrogenProvince.");
            Assert.True(b.MaxSedimentThicknessKm >= 1.0, $"Expected foreland thickness >= 1.0 km, got {b.MaxSedimentThicknessKm:F2}.");
        });
        Assert.Contains(forelandBasins, b => b.MaxSedimentThicknessKm >= 3.5);

        // Intermontane pockets can form inside broad fold-belt saddles without sitting on sharp Alpine ridge crests.
        var intermontaneBasins = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.Intermontane).ToArray();
        Assert.NotEmpty(intermontaneBasins);
        Assert.All(intermontaneBasins, b =>
        {
            Assert.True(b.RelatedOrogenId.HasValue && orogenIds.Contains(b.RelatedOrogenId.Value));
            Assert.InRange(b.MaxSedimentThicknessKm, 0.9, 4.5);
        });
    }

    [Fact]
    public void SedimentaryBasinsGeneratePassiveMarginAncientForelandRiftAulacogenBackArcAndIntermontane()
    {
        const int width = 96;
        const int height = 48;
        // Two-continent mask with a deep eastern passive-margin bay on Continent 2 for aulacogens.
        var land = new HashSet<GridPoint>();
        for (var y = 6; y < 42; y++)
        {
            for (var x = 22; x < 42; x++)
                land.Add(new GridPoint(x, y));
            for (var x = 44; x < 82; x++)
            {
                if (x >= 72 && y >= 18 && y <= 29)
                    continue; // Concave passive-margin bay for aulacogen.
                land.Add(new GridPoint(x, y));
            }
        }

        var mask = new MapMask(width, height, land);
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                plates[y * width + x] = x < 20 ? (short)1 : x < 56 ? (short)2 : (short)3;
        }

        var syntheticPlates = new PlateDomainMap(width, height, plates,
        [
            new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 20 * height, new GridPoint(10, 24), new GridVector(1.0, 0.0), 0.9, 1.0, 0.4, 140.0, false),
            new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, 36 * height, new GridPoint(38, 24), new GridVector(-0.3, 0.0), 0.85, 0.3, 1.0, null, false),
            new PlateDomain(new TectonicPlateId(3), TectonicPlateKind.Continental, 40 * height, new GridPoint(76, 24), new GridVector(0.85, 0.0), 0.85, 0.3, 1.0, null, false)
        ]);

        var trenchPts = Enumerable.Range(6, 36).Select(y => new GridPoint(19, y)).ToArray();
        var arcPts = Enumerable.Range(6, 36).Select(y => new GridPoint(24, y)).ToArray();
        var riftPts = Enumerable.Range(8, 32).Select(y => new GridPoint(55, y)).ToArray();

        var boundaries = new TectonicBoundaryMap(width, height,
        [
            new PlateBoundarySegment(
                Id: 1,
                PlateA: new TectonicPlateId(1),
                PlateB: new TectonicPlateId(2),
                Points: trenchPts,
                Kind: BoundarySegmentKind.Subduction,
                BoundaryMode: BoundaryMode.OceanContinentSubduction,
                Convergence: 1.3,
                Divergence: 0.0,
                Shear: 0.0,
                Activity: 0.95,
                MeanOceanicAge: 135.0,
                SubductingOceanicAge: 135.0,
                SubductingPlate: new TectonicPlateId(1),
                OverridingPlate: new TectonicPlateId(2),
                SlabDipDegrees: 58.0,
                SpreadingRate: null,
                VolcanicArcPoints: arcPts),
            new PlateBoundarySegment(
                Id: 2,
                PlateA: new TectonicPlateId(2),
                PlateB: new TectonicPlateId(3),
                Points: riftPts,
                Kind: BoundarySegmentKind.ContinentalRift,
                BoundaryMode: BoundaryMode.ContinentalRift,
                Convergence: 0.0,
                Divergence: 1.15,
                Shear: 0.0,
                Activity: 0.90,
                MeanOceanicAge: null,
                SubductingOceanicAge: null,
                SubductingPlate: null,
                OverridingPlate: null,
                SlabDipDegrees: null,
                SpreadingRate: 1.15,
                VolcanicArcPoints: null)
        ]);

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .ReplaceStage(MapStageIds.GenerateTectonicBoundaries, new SyntheticBoundariesStage(boundaries))
            .Build();

        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 421,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-80, 80), -40, 40),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                CratonCoverageFactor = 0.55,
                ShieldExposureRatio = 0.25,
                AncientFoldBeltDensity = 1.2,
                RiftChance = 0.90
            }
        }, pipeline);

        session.RunUntil(MapDataKeys.SedimentaryBasins);
        var basins = session.SedimentaryBasins!;
        var rifts = session.RiftProvinces!;
        var orogens = session.OrogenProvinces!;

        AssertSedimentaryBasinInvariants(basins);

        var riftIds = rifts.Provinces.Select(p => p.Id).ToHashSet();
        var orogenIds = orogens.Provinces.Select(p => p.Id).ToHashSet();

        var passiveMargins = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.PassiveMargin).ToArray();
        var riftGrabens = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.RiftGraben).ToArray();
        var aulacogens = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.Aulacogen).ToArray();
        var backArcs = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.BackArc).ToArray();
        var forelands = basins.Basins.Where(b => b.Kind == SedimentaryBasinKind.Foreland).ToArray();

        Assert.NotEmpty(passiveMargins);
        Assert.Contains(passiveMargins, b => b.MaxSedimentThicknessKm >= 2.5 && b.MaxSedimentThicknessKm <= 12.5);

        Assert.NotEmpty(riftGrabens);
        Assert.All(riftGrabens, b => Assert.True(b.RelatedRiftId.HasValue && riftIds.Contains(b.RelatedRiftId.Value)));
        Assert.Contains(riftGrabens, b => b.MaxSedimentThicknessKm >= 3.0);

        Assert.NotEmpty(aulacogens);
        Assert.All(aulacogens, b => Assert.True(b.RelatedRiftId.HasValue && riftIds.Contains(b.RelatedRiftId.Value)));
        Assert.Contains(aulacogens, b => b.MaxSedimentThicknessKm >= 3.0 && b.AgeMa >= 150.0);

        Assert.NotEmpty(backArcs);
        Assert.Contains(backArcs, b => b.MaxSedimentThicknessKm >= 2.0);

        Assert.NotEmpty(forelands);
        Assert.All(forelands, b => Assert.True(b.RelatedOrogenId.HasValue && orogenIds.Contains(b.RelatedOrogenId.Value)));
        // Verify ancient (pre-Alpine) fold belts also generate foreland basins!
        var ancientOrogenIds = orogens.Provinces.Where(p => p.Epoch != OrogenicEpoch.Alpine).Select(p => p.Id).ToHashSet();
        Assert.NotEmpty(ancientOrogenIds);
        Assert.Contains(forelands, b => b.RelatedOrogenId.HasValue && ancientOrogenIds.Contains(b.RelatedOrogenId.Value));
    }

    [Fact]
    public void SedimentaryBasinsThermalMaturityRespondsToBurialDepthAndDepthFactor()
    {
        // Validation rejects negative SedimentaryBasinDepthFactor.
        Assert.Throws<ArgumentOutOfRangeException>(() => new TectonicPlateGenerationOptions { SedimentaryBasinDepthFactor = -0.1 }.Validate());

        // Pipeline scaling test on a real multi-continent mask.
        var mask = CreateTwoContinentGlobeMask(80, 40);
        SedimentaryBasinMap RunFactor(double factor)
        {
            var session = MapGenerationSession.Create(mask, new MapGenerationOptions
            {
                Seed = 433,
                TectonicPlates = new TectonicPlateGenerationOptions
                {
                    PlateCount = 8,
                    MinPlateSize = 20,
                    SedimentaryBasinDepthFactor = factor
                }
            });
            session.RunUntil(MapDataKeys.SedimentaryBasins);
            return session.SedimentaryBasins!;
        }

        var zeroBasins = RunFactor(0.0);
        var shallowBasins = RunFactor(0.5);
        var normalBasins = RunFactor(1.0);
        var deepBasins = RunFactor(1.5);

        Assert.Empty(zeroBasins.Basins);
        Assert.All(zeroBasins.SedimentThicknessKmSpan.ToArray(), v => Assert.Equal(0.0, v));

        Assert.NotEmpty(shallowBasins.Basins);
        Assert.NotEmpty(normalBasins.Basins);
        Assert.NotEmpty(deepBasins.Basins);

        AssertSedimentaryBasinInvariants(normalBasins);

        var shallowMax = shallowBasins.SedimentThicknessKmSpan.ToArray().Max();
        var normalMax = normalBasins.SedimentThicknessKmSpan.ToArray().Max();
        var deepMax = deepBasins.SedimentThicknessKmSpan.ToArray().Max();
        Assert.True(normalMax > shallowMax * 1.4, $"Expected normalMax ({normalMax:F2}) > shallowMax ({shallowMax:F2}).");
        Assert.True(deepMax > normalMax * 1.2, $"Expected deepMax ({deepMax:F2}) > normalMax ({normalMax:F2}).");

        // Deeper burial must strictly increase mean thermal maturity across basin cells.
        double MeanBasinMaturity(SedimentaryBasinMap map)
        {
            var sum = 0.0;
            var count = 0;
            var ids = map.BasinIdSpan;
            var mat = map.ThermalMaturitySpan;
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i] > 0)
                {
                    sum += mat[i];
                    count++;
                }
            }

            return count == 0 ? 0.0 : sum / count;
        }

        var shallowMat = MeanBasinMaturity(shallowBasins);
        var normalMat = MeanBasinMaturity(normalBasins);
        var deepMat = MeanBasinMaturity(deepBasins);
        Assert.True(shallowMat < normalMat && normalMat < deepMat,
            $"Expected maturity to increase monotonically with depth factor: shallow={shallowMat:F3}, normal={normalMat:F3}, deep={deepMat:F3}.");

        // Normal Earth-like basins should span both immature/oil and mature hydrocarbon windows.
        var normalMaturities = normalBasins.ThermalMaturitySpan.ToArray();
        Assert.Contains(normalMaturities, m => m > 0.05 && m <= 0.35);
        Assert.Contains(normalMaturities, m => m >= 0.35 && m <= 0.85);
    }

    [Fact]
    public void SedimentaryBasinsAndRiftProvincesAreDeterministicIdempotentAndCropCleanly()
    {
        var mask = CreateTwoContinentGlobeMask(80, 40);
        var options = new MapGenerationOptions
        {
            Seed = 447,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20,
                RiftChance = 0.75
            }
        };

        var first = MapGenerationSession.Create(mask, options);
        first.RunUntil(MapDataKeys.TectonicPlates);
        var second = MapGenerationSession.Create(mask, options);
        second.RunUntil(MapDataKeys.TectonicPlates);

        Assert.NotNull(first.TectonicPlates!.SedimentaryBasins);
        AssertSedimentaryBasinsEqual(first.SedimentaryBasins!, second.SedimentaryBasins!);
        Assert.True(first.RiftProvinces!.RiftInfluenceSpan.SequenceEqual(second.RiftProvinces!.RiftInfluenceSpan));
        Assert.True(first.RiftProvinces.GrabenMaskSpan.SequenceEqual(second.RiftProvinces.GrabenMaskSpan));
        Assert.True(first.RiftProvinces.ShoulderUpliftMaskSpan.SequenceEqual(second.RiftProvinces.ShoulderUpliftMaskSpan));
        Assert.True(first.RiftProvinces.HeatFlowMaskSpan.SequenceEqual(second.RiftProvinces.HeatFlowMaskSpan));

        // Idempotent stage regeneration.
        var snapshotBasinIds = first.SedimentaryBasins!.BasinIdSpan.ToArray();
        var snapshotThickness = first.SedimentaryBasins.SedimentThicknessKmSpan.ToArray();
        var snapshotMaturity = first.SedimentaryBasins.ThermalMaturitySpan.ToArray();
        first.Regenerate(MapDataKeys.RiftProvinces);
        first.RunUntil(MapDataKeys.SedimentaryBasins);
        Assert.Equal(snapshotBasinIds, first.SedimentaryBasins!.BasinIdSpan.ToArray());
        Assert.Equal(snapshotThickness, first.SedimentaryBasins.SedimentThicknessKmSpan.ToArray());
        Assert.Equal(snapshotMaturity, first.SedimentaryBasins.ThermalMaturitySpan.ToArray());

        // Halo cropping preserves exact requested bounds and valid cropped basin metadata.
        var requested = new RequestedDomain(6, 4, 48, 24);
        var working = WorkingDomain.ForRequested(requested, 6);
        var source = new DelegateMapMaskSource(window => new MapMask(
            window,
            Enumerable.Range(0, window.Height)
                .SelectMany(y => Enumerable.Range(0, window.Width).Select(x => new GridPoint(x, y)))
                .Where(p => p.X >= 8 && p.X < window.Width - 8 && p.Y >= 5 && p.Y < window.Height - 5)
                .ToHashSet()));
        var croppedMap = new MapGenerator().Generate(MapGenerationRequest.Automatic(
            requested,
            working,
            source,
            new MapGenerationOptions
            {
                Seed = 447,
                WorldSeed = 447,
                Spatial = new MapSpatialOptions
                {
                    Coverage = MapCoverage.Regional(new LongitudeInterval(-40, 40), -20, 20),
                    Topology = GridTopologyKind.OpenRectangular
                },
                TectonicPlates = new TectonicPlateGenerationOptions
                {
                    PlateCount = 6,
                    MinPlateSize = 20
                }
            }));
        var croppedBasins = croppedMap.TectonicPlates!.SedimentaryBasins!;

        Assert.Equal(requested.Width, croppedBasins.Width);
        Assert.Equal(requested.Height, croppedBasins.Height);
        AssertSedimentaryBasinInvariants(croppedBasins);

        // Edge case: all-ocean mask produces zero continental basins (only oceanic BackArc behind ocean-ocean arcs, if any).
        var oceanSession = MapGenerationSession.Create(new MapMask(32, 16, new HashSet<GridPoint>()), options);
        oceanSession.RunUntil(MapDataKeys.SedimentaryBasins);
        Assert.All(oceanSession.SedimentaryBasins!.Basins, b => Assert.Equal(SedimentaryBasinKind.BackArc, b.Kind));
        AssertSedimentaryBasinInvariants(oceanSession.SedimentaryBasins);
    }

    private static void AssertSedimentaryBasinInvariants(SedimentaryBasinMap map)
    {
        var basinById = map.Basins.ToDictionary(b => b.Id);
        var observedCounts = new Dictionary<int, int>();

        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < map.Width; x++)
            {
                var id = map.GetBasinId(x, y);
                var kind = map.GetBasinKind(x, y);
                var thickness = map.GetSedimentThicknessKm(x, y);
                var age = map.GetBasinAgeMa(x, y);
                var maturity = map.GetThermalMaturity(x, y);

                Assert.True(double.IsFinite(thickness) && thickness >= 0.0, $"Invalid thickness {thickness} at ({x},{y}).");
                Assert.True(double.IsFinite(maturity) && maturity >= 0.0 && maturity <= 1.0, $"Invalid maturity {maturity} at ({x},{y}).");

                if (id > 0)
                {
                    Assert.True(basinById.TryGetValue(id, out var basin), $"Raster references unknown basin ID {id}.");
                    Assert.NotEqual(SedimentaryBasinKind.None, kind);
                    Assert.Equal(basin!.Kind, kind);
                    Assert.True(thickness > 0.0, $"Basin cell ({x},{y}) must have positive thickness.");
                    Assert.True(double.IsFinite(age) && age > 0.0, $"Basin cell ({x},{y}) must have finite positive age.");
                    observedCounts[id] = observedCounts.GetValueOrDefault(id) + 1;
                }
                else
                {
                    Assert.Equal(SedimentaryBasinKind.None, kind);
                    Assert.True(double.IsNaN(age), $"Non-basin cell ({x},{y}) must have NaN age.");
                }
            }
        }

        foreach (var basin in map.Basins)
        {
            Assert.True(basin.Id > 0);
            Assert.NotEqual(SedimentaryBasinKind.None, basin.Kind);
            Assert.True(basin.CellCount > 0);
            Assert.Equal(basin.CellCount, observedCounts.GetValueOrDefault(basin.Id));
            Assert.InRange(basin.MeanThermalMaturity, 0.0, 1.0);
            Assert.True(basin.MaxSedimentThicknessKm > 0.0);
            Assert.Equal(basin.Id, map.GetBasinId(basin.Centroid));
        }
    }

    private static void AssertSedimentaryBasinsEqual(SedimentaryBasinMap expected, SedimentaryBasinMap actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.Basins, actual.Basins);
        Assert.True(expected.BasinIdSpan.SequenceEqual(actual.BasinIdSpan));
        Assert.True(expected.BasinKindSpan.SequenceEqual(actual.BasinKindSpan));
        Assert.True(expected.SedimentThicknessKmSpan.SequenceEqual(actual.SedimentThicknessKmSpan));
        Assert.True(expected.BasinAgeMaSpan.SequenceEqual(actual.BasinAgeMaSpan));
        Assert.True(expected.ThermalMaturitySpan.SequenceEqual(actual.ThermalMaturitySpan));
    }

    private static void AssertOrogenRasterInvariants(OrogenProvinceMap orogens)
    {
        var provinceById = orogens.Provinces.ToDictionary(p => p.Id);
        for (var y = 0; y < orogens.Height; y++)
        {
            for (var x = 0; x < orogens.Width; x++)
            {
                var pid = orogens.GetProvinceId(x, y);
                var age = orogens.GetAgeMa(x, y);
                var ep = orogens.GetEpoch(x, y);
                var st = orogens.GetStyle(x, y);
                var exh = orogens.GetExhumationLevel(x, y);
                var oph = orogens.GetOphioliteSuture(x, y);

                Assert.InRange(oph, 0.0, 1.0);

                if (pid > 0)
                {
                    Assert.True(provinceById.TryGetValue(pid, out var province), $"Raster references unknown province ID {pid}.");
                    Assert.NotEqual(OrogenicEpoch.None, ep);
                    Assert.NotEqual(OrogenStyle.None, st);
                    Assert.Equal(province!.Epoch, ep);
                    Assert.Equal(province.Style, st);
                    Assert.Equal(province.Age, age);
                    Assert.Equal(province.ExhumationLevel, exh);
                    Assert.InRange(exh, 0.05, 1.0);
                    Assert.True(orogens.GetInfluence(x, y) > 0.0);
                }
                else
                {
                    Assert.Equal(OrogenicEpoch.None, ep);
                    Assert.Equal(OrogenStyle.None, st);
                    Assert.True(double.IsNaN(age));
                    Assert.Equal(0.0, exh);
                }
            }
        }
    }

    private static MapMask CreateSupercontinentMask(int width, int height)
    {
        var land = new HashSet<GridPoint>();
        for (var y = height / 6; y < height - height / 6; y++)
        {
            for (var x = width / 8; x < width - width / 8; x++)
                land.Add(new GridPoint(x, y));
        }

        return new MapMask(width, height, land);
    }

    private static MapMask CreateTwoContinentGlobeMask(int width, int height)
    {
        var land = new HashSet<GridPoint>();
        for (var y = height / 6; y < height - height / 6; y++)
        {
            for (var x = width / 10; x < width * 38 / 100; x++)
                land.Add(new GridPoint(x, y));
            for (var x = width * 58 / 100; x < width * 88 / 100; x++)
                land.Add(new GridPoint(x, y));
        }

        return new MapMask(width, height, land);
    }

    [Fact]
    public void CrustFieldsRunAfterProvincesAndSynthesizeConsistentProvincesThicknessesAgesAndMagmatism()
    {
        var crustStage = new GenerateCrustFieldsStage();
        Assert.Contains(MapDataKeys.CrustalArchitecture, crustStage.Requires);
        Assert.Contains(MapDataKeys.PlateDomains, crustStage.Requires);
        Assert.Contains(MapDataKeys.TectonicBoundaries, crustStage.Requires);
        Assert.Contains(MapDataKeys.TectonicHistory, crustStage.Requires);
        Assert.Contains(MapDataKeys.OrogenProvinces, crustStage.Requires);
        Assert.Contains(MapDataKeys.RiftProvinces, crustStage.Requires);
        Assert.Contains(MapDataKeys.SedimentaryBasins, crustStage.Requires);

        const int width = 72;
        const int height = 36;
        // Ocean on [0..19], large continent spanning [20..66] with two colliding plates at x=43/44,
        // MOR in the ocean at x=5/6, and ocean-continent subduction at x=19/20 with volcanic arc at x=23.
        var land = new HashSet<GridPoint>();
        for (var y = 2; y <= height - 3; y++)
        {
            for (var x = 20; x <= 66; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                plates[y * width + x] = x <= 5
                    ? (short)1
                    : x <= 19
                        ? (short)2
                        : x <= 43
                            ? (short)3
                            : (short)4;
            }
        }

        var domains = new[]
        {
            new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 6 * height, new GridPoint(3, height / 2), new GridVector(-0.9, 0.0), 0.85, 1.0, 0.4, null, false),
            new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Oceanic, 14 * height, new GridPoint(12, height / 2), new GridVector(1.0, 0.0), 0.95, 1.0, 0.4, null, false),
            new PlateDomain(new TectonicPlateId(3), TectonicPlateKind.Continental, 24 * height, new GridPoint(32, height / 2), new GridVector(-0.3, 0.0), 0.90, 0.3, 1.0, null, false),
            new PlateDomain(new TectonicPlateId(4), TectonicPlateKind.Continental, 28 * height, new GridPoint(56, height / 2), new GridVector(-1.1, 0.0), 0.92, 0.3, 1.0, null, false)
        };
        var syntheticPlates = new PlateDomainMap(width, height, plates, domains);

        var morPts = Enumerable.Range(1, height - 2).Select(y => new GridPoint(5, y)).ToArray();
        var trenchPts = Enumerable.Range(2, height - 4).Select(y => new GridPoint(19, y)).ToArray();
        var arcPts = Enumerable.Range(2, height - 4).Select(y => new GridPoint(23, y)).ToArray();
        var collisionPts = Enumerable.Range(3, height - 6).Select(y => new GridPoint(43, y)).ToArray();

        var boundaries = new TectonicBoundaryMap(width, height,
        [
            new PlateBoundarySegment(
                Id: 1,
                PlateA: new TectonicPlateId(1),
                PlateB: new TectonicPlateId(2),
                Points: morPts,
                Kind: BoundarySegmentKind.MidOceanRidge,
                BoundaryMode: BoundaryMode.MidOceanRidge,
                Convergence: 0.0,
                Divergence: 1.4,
                Shear: 0.0,
                Activity: 0.95,
                MeanOceanicAge: 2.0,
                SubductingOceanicAge: null,
                SubductingPlate: null,
                OverridingPlate: null,
                SlabDipDegrees: null,
                SpreadingRate: 1.4,
                VolcanicArcPoints: null),
            new PlateBoundarySegment(
                Id: 2,
                PlateA: new TectonicPlateId(2),
                PlateB: new TectonicPlateId(3),
                Points: trenchPts,
                Kind: BoundarySegmentKind.Subduction,
                BoundaryMode: BoundaryMode.OceanContinentSubduction,
                Convergence: 1.3,
                Divergence: 0.0,
                Shear: 0.0,
                Activity: 0.95,
                MeanOceanicAge: 85.0,
                SubductingOceanicAge: 85.0,
                SubductingPlate: new TectonicPlateId(2),
                OverridingPlate: new TectonicPlateId(3),
                SlabDipDegrees: 32.0,
                SpreadingRate: null,
                VolcanicArcPoints: arcPts),
            new PlateBoundarySegment(
                Id: 3,
                PlateA: new TectonicPlateId(3),
                PlateB: new TectonicPlateId(4),
                Points: collisionPts,
                Kind: BoundarySegmentKind.Collision,
                BoundaryMode: BoundaryMode.ContinentContinentCollision,
                Convergence: 1.35,
                Divergence: 0.0,
                Shear: 0.0,
                Activity: 0.96,
                MeanOceanicAge: null,
                SubductingOceanicAge: null,
                SubductingPlate: null,
                OverridingPlate: new TectonicPlateId(4),
                SlabDipDegrees: null,
                SpreadingRate: null,
                VolcanicArcPoints: null)
        ]);

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .ReplaceStage(MapStageIds.GenerateTectonicBoundaries, new SyntheticBoundariesStage(boundaries))
            .Build();

        var options = new MapGenerationOptions
        {
            Seed = 505,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-60, 60), -30, 30),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                CratonCoverageFactor = 0.55,
                ShieldExposureRatio = 0.45,
                LargeIgneousProvinceCount = 6
            }
        };

        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.TectonicPlates);

        var arch = session.CrustalArchitecture!;
        var orogens = session.OrogenProvinces!;
        var crust = session.CrustFields!;
        var tectonicPlates = session.TectonicPlates!;

        // 1. Validate physical ranges and cross-layer consistency across every cell.
        var morNearAges = new List<double>();
        var morFarAges = new List<double>();
        var activeCollisionCoreCount = 0;
        var activeSubductionCount = 0;
        var activeSubductionCalcAlkalineCount = 0;
        var shieldCount = 0;
        var morProvinceCount = 0;
        var cratonNeighborDiffs = new List<double>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pt = new GridPoint(x, y);
                var isLand = mask.IsLand(pt);
                var prov = crust.GetProvinceKind(x, y);
                var crustKm = crust.GetCrustThicknessKm(x, y);
                var lithKm = crust.GetLithosphereThicknessKm(x, y);
                var magma = crust.GetMagmatismKind(x, y);
                var magmaInt = crust.GetMagmatismIntensity(x, y);
                var ophiolite = crust.GetOphioliteIntensity(x, y);

                Assert.InRange(crustKm, 6.0, 76.0);
                Assert.InRange(lithKm, 10.0, 255.0);
                Assert.Equal(arch.GetCratonId(x, y), crust.GetCratonId(x, y));
                Assert.Equal(Math.Clamp(orogens.GetOphioliteSuture(x, y), 0.0, 1.0), ophiolite, 6);

                if (magma == MagmatismKind.None)
                    Assert.Equal(0.0, magmaInt);
                else
                    Assert.InRange(magmaInt, 0.001, 1.0);

                if (magma == MagmatismKind.Kimberlite)
                {
                    Assert.True(lithKm >= 160.0, $"Kimberlite at ({x},{y}) requires thick cratonic keel >= 160 km, got {lithKm}.");
                    Assert.True(crust.GetCratonId(x, y) > 0);
                }

                if (prov == TectonicProvinceKind.OphioliteSuture)
                    Assert.True(ophiolite >= 0.50);

                if (isLand)
                {
                    var cAge = crust.GetContinentalAge(x, y);
                    Assert.True(double.IsFinite(cAge) && cAge >= 1.0, $"Expected coherent positive continental age at ({x},{y}), got {cAge}.");
                    Assert.True(double.IsNaN(crust.GetOceanicAge(x, y)));

                    // Measure spatial smoothness inside craton interiors (eliminates legacy white-noise bug).
                    var cid = crust.GetCratonId(x, y);
                    if (cid > 0 && x + 1 < width && crust.GetCratonId(x + 1, y) == cid &&
                        orogens.GetProvinceId(x, y) == 0 && orogens.GetProvinceId(x + 1, y) == 0)
                    {
                        cratonNeighborDiffs.Add(Math.Abs(cAge - crust.GetContinentalAge(x + 1, y)));
                    }
                }
                else if (arch.GetBaseDomain(x, y) == BaseCrustalDomainKind.DeepOcean)
                {
                    var oAge = crust.GetOceanicAge(x, y);
                    Assert.True(double.IsFinite(oAge));
                    Assert.InRange(oAge, 0.0, 220.0);
                    Assert.True(double.IsNaN(crust.GetContinentalAge(x, y)));

                    if (x == 5)
                        morNearAges.Add(oAge);
                    else if (x is >= 14 and <= 16)
                        morFarAges.Add(oAge);
                }

                if (prov == TectonicProvinceKind.ActiveCollisionalOrogen &&
                    orogens.GetStyle(x, y) == OrogenStyle.Collisional &&
                    orogens.GetStrength(x, y) >= 0.35)
                {
                    activeCollisionCoreCount++;
                    Assert.True(crust.GetLastOrogenyAge(x, y) <= 66.0, $"Active collisional core must have LastOrogenyAge <= 66 Ma, got {crust.GetLastOrogenyAge(x, y)}.");
                    Assert.True(crustKm >= 50.0, $"Active collisional core must have CrustThicknessKm >= 50 km, got {crustKm}.");
                    Assert.True(magma is MagmatismKind.FelsicCollision or MagmatismKind.CalcAlkalineArc or MagmatismKind.FloodBasaltLip,
                        $"Unexpected magmatism {magma} in active collisional core.");
                }

                if (prov == TectonicProvinceKind.ActiveSubductionOrogen)
                {
                    activeSubductionCount++;
                    Assert.True(crust.GetLastOrogenyAge(x, y) <= 66.0);
                    Assert.True(crustKm >= 40.0);
                    Assert.True(
                        magma is MagmatismKind.CalcAlkalineArc or MagmatismKind.FloodBasaltLip or MagmatismKind.AlkalineCarbonatite,
                        $"Unexpected magmatism {magma} in ActiveSubductionOrogen at ({x},{y}).");
                    if (magma == MagmatismKind.CalcAlkalineArc)
                        activeSubductionCalcAlkalineCount++;
                }

                if (prov == TectonicProvinceKind.CratonShield)
                {
                    shieldCount++;
                    Assert.True(crust.GetCratonId(x, y) > 0);
                    Assert.True(lithKm >= 160.0, $"Craton shield lithosphere must be >= 160 km, got {lithKm}.");
                    Assert.True(crust.GetContinentalAge(x, y) >= 1550.0, $"Craton shield age must be ancient, got {crust.GetContinentalAge(x, y)}.");
                }

                if (prov == TectonicProvinceKind.MidOceanRidge)
                {
                    morProvinceCount++;
                    Assert.True(crust.GetOceanicAge(x, y) <= 20.0);
                    Assert.InRange(crustKm, 6.0, 12.0);
                    Assert.True(lithKm <= 45.0, $"MOR lithosphere should be thin, got {lithKm}.");
                    Assert.Equal(MagmatismKind.MidOceanRidge, magma);
                }
            }
        }

        Assert.NotEmpty(morNearAges);
        Assert.NotEmpty(morFarAges);
        Assert.True(morNearAges.Average() <= 8.0, $"Expected young MOR crest ages, got mean {morNearAges.Average():F1} Ma.");
        Assert.True(morFarAges.Average() > morNearAges.Average() + 20.0,
            $"Expected oceanic age to grow away from MOR ({morNearAges.Average():F1} -> {morFarAges.Average():F1} Ma).");

        Assert.True(activeCollisionCoreCount > 0, "Expected ActiveCollisionalOrogen core cells.");
        Assert.True(activeSubductionCount > 0, "Expected ActiveSubductionOrogen cells.");
        Assert.True(
            activeSubductionCalcAlkalineCount >= activeSubductionCount * 0.70,
            $"Expected CalcAlkalineArc to dominate ActiveSubductionOrogen ({activeSubductionCalcAlkalineCount}/{activeSubductionCount}).");
        Assert.True(shieldCount > 0, "Expected CratonShield cells.");
        Assert.True(morProvinceCount > 0, "Expected MidOceanRidge cells.");

        Assert.NotEmpty(cratonNeighborDiffs);
        Assert.True(cratonNeighborDiffs.Average() < 80.0,
            $"Expected coherent craton ages without pixel white noise, got mean neighbor diff {cratonNeighborDiffs.Average():F1} Ma.");

        // Plate assembler enriches MeanOceanicAge on oceanic plates from authoritative CrustFields.
        var oceanicPlates = tectonicPlates.Plates.Where(p => p.Kind == TectonicPlateKind.Oceanic).ToArray();
        Assert.NotEmpty(oceanicPlates);
        Assert.All(oceanicPlates, p =>
        {
            Assert.NotNull(p.MeanOceanicAge);
            Assert.InRange(p.MeanOceanicAge!.Value, 0.0, 220.0);
        });
    }

    [Fact]
    public void TectonicFeaturesPublishBasinsAndLipsAndClassifyAllFiveIslandKinds()
    {
        const int width = 80;
        const int height = 40;
        var land = new HashSet<GridPoint>();

        // Major continent on [38..71] x [7..32].
        for (var y = 7; y <= 32; y++)
        {
            for (var x = 38; x <= 71; x++)
                land.Add(new GridPoint(x, y));
        }

        void AddIsland(int x0, int y0, int size)
        {
            for (var dy = 0; dy < size; dy++)
                for (var dx = 0; dx < size; dx++)
                    land.Add(new GridPoint(x0 + dx, y0 + dy));
        }

        // Five distinct islands covering all five IslandKind classifications:
        AddIsland(3, 8, 2);   // (1) UpliftedRidge: straddling MOR at x=4
        AddIsland(23, 17, 2); // (2) VolcanicArc: sitting directly on VolcanicArcPoints at x=23
        AddIsland(11, 31, 2); // (3) Hotspot: deep-ocean island over an active mantle plume at (11, 31)
        AddIsland(74, 19, 2); // (4) ShelfArchipelago: small island on the passive continental shelf off x=71
        AddIsland(14, 21, 3); // (5) Microcontinent: isolated deep-ocean continental fragment far from arc/plume/MOR/shelf

        var mask = new MapMask(width, height, land);
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                plates[y * width + x] = x <= 4 ? (short)1 : x <= 19 ? (short)2 : (short)3;
        }

        var domains = new[]
        {
            new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 5 * height, new GridPoint(2, height / 2), new GridVector(-0.8, 0.0), 0.85, 1.0, 0.4, null, false),
            new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Oceanic, 15 * height, new GridPoint(12, height / 2), new GridVector(0.95, 0.0), 0.90, 1.0, 0.4, null, false),
            new PlateDomain(new TectonicPlateId(3), TectonicPlateKind.Mixed, 60 * height, new GridPoint(50, height / 2), new GridVector(-0.4, 0.0), 0.85, 0.5, 0.85, null, false)
        };
        var syntheticPlates = new PlateDomainMap(width, height, plates, domains);

        var morPts = Enumerable.Range(2, height - 4).Select(y => new GridPoint(4, y)).ToArray();
        var trenchPts = Enumerable.Range(4, height - 8).Select(y => new GridPoint(19, y)).ToArray();
        var arcPts = Enumerable.Range(4, height - 8).Select(y => new GridPoint(23, y)).ToArray();

        var boundaries = new TectonicBoundaryMap(width, height,
        [
            new PlateBoundarySegment(
                Id: 1,
                PlateA: new TectonicPlateId(1),
                PlateB: new TectonicPlateId(2),
                Points: morPts,
                Kind: BoundarySegmentKind.MidOceanRidge,
                BoundaryMode: BoundaryMode.MidOceanRidge,
                Convergence: 0.0,
                Divergence: 1.2,
                Shear: 0.0,
                Activity: 0.9,
                MeanOceanicAge: 2.0,
                SubductingOceanicAge: null,
                SubductingPlate: null,
                SpreadingRate: 1.2),
            new PlateBoundarySegment(
                Id: 2,
                PlateA: new TectonicPlateId(2),
                PlateB: new TectonicPlateId(3),
                Points: trenchPts,
                Kind: BoundarySegmentKind.Subduction,
                BoundaryMode: BoundaryMode.OceanOceanSubduction,
                Convergence: 1.2,
                Divergence: 0.0,
                Shear: 0.0,
                Activity: 0.92,
                MeanOceanicAge: 95.0,
                SubductingOceanicAge: 95.0,
                SubductingPlate: new TectonicPlateId(2),
                OverridingPlate: new TectonicPlateId(3),
                SlabDipDegrees: 52.0,
                VolcanicArcPoints: arcPts)
        ]);

        var pinnedPlume = new MantlePlumeTrack(
            Id: 99,
            ActiveCenter: new GridPoint(11, 31),
            PlateId: new TectonicPlateId(2),
            TrackPoints: [new GridPoint(11, 31), new GridPoint(10, 31), new GridPoint(9, 31)],
            TrackAgesMa: [0.0, 12.0, 24.0],
            Intensity: 1.0);
        var pinnedLip = new LargeIgneousProvince(
            Id: 99,
            Center: new GridPoint(54, 18),
            AgeMa: 110.0,
            RadiusKm: 320.0,
            IsContinental: true,
            Kind: LargeIgneousProvinceKind.ContinentalFloodBasalt,
            MagmatismKind: MagmatismKind.FloodBasaltLip,
            Intensity: 0.92);

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .ReplaceStage(MapStageIds.GenerateTectonicBoundaries, new SyntheticBoundariesStage(boundaries))
            .ReplaceStage(MapStageIds.GenerateTectonicHistory, new AugmentedHistoryStage(pinnedPlume, pinnedLip))
            .Build();

        var options = new MapGenerationOptions
        {
            Seed = 612,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-60, 60), -30, 30),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                ShelfWidthFactor = 1.6,
                HotspotCount = 0,
                LargeIgneousProvinceCount = 0
            }
        };

        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.TectonicFeatures);

        var features = session.TectonicFeatures!;
        AssertAllFiniteNonNegative(features.UpliftSpan);
        AssertAllFiniteNonNegative(features.SubsidenceSpan);
        AssertAllFiniteNonNegative(features.VolcanismSpan);
        AssertAllFiniteNonNegative(features.SeismicitySpan);
        AssertAllFiniteNonNegative(features.HeatFlowSpan);
        AssertAllFiniteNonNegative(features.SedimentSupplySpan);

        // Published feature records include SedimentaryBasin, LargeIgneousProvince, Hotspot, Arc, Ridge, Trench, Craton.
        Assert.Contains(features.Features, f => f.Kind == TectonicFeatureKind.SedimentaryBasin);
        Assert.Contains(features.Features, f => f.Kind == TectonicFeatureKind.LargeIgneousProvince);
        Assert.Contains(features.Features, f => f.Kind == TectonicFeatureKind.Hotspot);
        Assert.Contains(features.Features, f => f.Kind == TectonicFeatureKind.Arc);
        Assert.Contains(features.Features, f => f.Kind == TectonicFeatureKind.Ridge);
        Assert.Contains(features.Features, f => f.Kind == TectonicFeatureKind.Trench);

        // Verify all 5 IslandKind classifications match their exact island positions.
        IslandKind KindNear(int targetX, int targetY) =>
            features.Islands
                .OrderBy(i => Math.Abs(i.Center.X - targetX) + Math.Abs(i.Center.Y - targetY))
                .First()
                .Kind;

        Assert.Equal(5, features.Islands.Count);
        Assert.Equal(IslandKind.UpliftedRidge, KindNear(3, 8));
        Assert.Equal(IslandKind.VolcanicArc, KindNear(23, 17));
        Assert.Equal(IslandKind.Hotspot, KindNear(11, 31));
        Assert.Equal(IslandKind.ShelfArchipelago, KindNear(74, 19));
        Assert.Equal(IslandKind.Microcontinent, KindNear(14, 21));
    }

    [Fact]
    public void CrustFieldsCropAndRegenerateDeterministicallyInAutomaticRegionalMode()
    {
        var requested = new RequestedDomain(10, 6, 36, 20);
        var working = new WorkingDomain(new GridWindow(2, 2, 52, 28));
        var source = new DelegateMapMaskSource(window =>
        {
            var land = new HashSet<GridPoint>();
            for (var y = 4; y < window.Height - 4; y++)
            {
                for (var x = 8; x < window.Width - 8; x++)
                    land.Add(new GridPoint(x, y));
            }

            return new MapMask(window, land);
        });

        var options = new MapGenerationOptions
        {
            Seed = 777,
            WorldSeed = 777,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Spherical(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-45, 45), -25, 25),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var request = MapGenerationRequest.Automatic(requested, working, source, options);
        var session = MapGenerationSession.Create(request);
        session.RunUntil(MapDataKeys.TectonicPlates);

        var initialCrust = session.CrustFields!;
        var initialFeatures = session.TectonicFeatures!;
        var initialProvinceBytes = initialCrust.ProvinceKindSpan.ToArray();
        var initialThickness = initialCrust.CrustThicknessKmSpan.ToArray();
        var initialLith = initialCrust.LithosphereThicknessKmSpan.ToArray();
        var initialUplift = initialFeatures.UpliftSpan.ToArray();

        session.Regenerate(MapDataKeys.CrustFields);
        Assert.True(initialProvinceBytes.AsSpan().SequenceEqual(session.CrustFields!.ProvinceKindSpan));
        Assert.True(initialThickness.AsSpan().SequenceEqual(session.CrustFields!.CrustThicknessKmSpan));
        Assert.True(initialLith.AsSpan().SequenceEqual(session.CrustFields!.LithosphereThicknessKmSpan));

        session.Regenerate(MapDataKeys.TectonicFeatures);
        Assert.True(initialUplift.AsSpan().SequenceEqual(session.TectonicFeatures!.UpliftSpan));

        var map = session.CurrentMap;
        var croppedCrust = map.TectonicPlates!.CrustFields!;
        var croppedArch = map.TectonicPlates!.CrustalArchitecture!;

        Assert.Equal(requested.Width, croppedCrust.Width);
        Assert.Equal(requested.Height, croppedCrust.Height);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.ProvinceKindSpan.Length);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.CrustThicknessKmSpan.Length);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.LithosphereThicknessKmSpan.Length);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.MagmatismKindSpan.Length);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.MagmatismIntensitySpan.Length);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.OphioliteIntensitySpan.Length);
        Assert.Equal(requested.Width * requested.Height, croppedCrust.CratonIdSpan.Length);
        Assert.True(croppedArch.CratonIdSpan.SequenceEqual(croppedCrust.CratonIdSpan));
    }

    [Fact]
    public void FullPipelineFromMaskThroughClimateAndRegionsRemainsValidOnMultiContinentWorld()
    {
        var mask = CreateTwoContinentGlobeMask(96, 48);
        var options = new MapGenerationOptions { Seed = 1337 };

        var first = MapGenerationSession.Create(mask, options);
        first.RunFull();

        var second = MapGenerationSession.Create(mask, options);
        second.RunFull();

        Assert.NotNull(first.CrustalArchitecture);
        Assert.NotNull(first.PlateDomains);
        Assert.NotNull(first.TectonicBoundaries);
        Assert.NotNull(first.TectonicHistory);
        Assert.NotNull(first.OrogenProvinces);
        Assert.NotNull(first.RiftProvinces);
        Assert.NotNull(first.SedimentaryBasins);
        Assert.NotNull(first.CrustFields);
        Assert.NotNull(first.TectonicFeatures);
        Assert.NotNull(first.TectonicPlates);
        Assert.NotNull(first.Elevation);
        Assert.NotNull(first.Hydrology);
        Assert.NotNull(first.Climate);
        Assert.NotEmpty(first.Regions);

        // Determinism across the entire pipeline.
        Assert.True(first.CrustFields!.ProvinceKindSpan.SequenceEqual(second.CrustFields!.ProvinceKindSpan));
        Assert.True(first.CrustFields!.CrustThicknessKmSpan.SequenceEqual(second.CrustFields!.CrustThicknessKmSpan));
        Assert.True(first.Elevation!.ElevationMetersSpan.SequenceEqual(second.Elevation!.ElevationMetersSpan));
        Assert.True(first.Climate!.MeanAnnualTemperatureSpan.SequenceEqual(second.Climate!.MeanAnnualTemperatureSpan));

        // Elevation & climate sanity checks (no NaN, no runaway height spikes, realistic ocean & mountain relief).
        var minElev = double.PositiveInfinity;
        var maxElev = double.NegativeInfinity;
        foreach (var elev in first.Elevation!.ElevationMetersSpan)
        {
            Assert.True(double.IsFinite(elev));
            if (elev < minElev) minElev = elev;
            if (elev > maxElev) maxElev = elev;
        }

        Assert.InRange(minElev, -11000.0, -1000.0);
        Assert.InRange(maxElev, 600.0, 9500.0);

        foreach (var temp in first.Climate!.MeanAnnualTemperatureSpan)
        {
            Assert.True(double.IsFinite(temp));
            Assert.InRange(temp, -80.0, 60.0);
        }

        Assert.NotEmpty(first.Hydrology!.Rivers);
    }

    private sealed class AugmentedHistoryStage(MantlePlumeTrack extraPlume, LargeIgneousProvince extraLip) : IMapGenerationStage
    {
        private readonly GenerateTectonicHistoryStage _inner = new();

        public string Id => _inner.Id;
        public IReadOnlySet<MapDataKey> Requires => _inner.Requires;
        public IReadOnlySet<MapDataKey> Produces => _inner.Produces;

        public void Execute(MapGenerationContext context)
        {
            _inner.Execute(context);
            var h = context.TectonicHistory!;
            var tracks = (h.PlumeTracks ?? []).Concat([extraPlume]).ToArray();
            var lips = (h.LargeIgneousProvinces ?? []).Concat([extraLip]).ToArray();
            var hotspots = h.Hotspots.Concat([extraPlume.ActiveCenter]).ToArray();
            context.TectonicHistory = h with
            {
                Hotspots = hotspots,
                PlumeTracks = tracks,
                LargeIgneousProvinces = lips
            };
        }
    }

    private sealed class SyntheticPlateDomainsStage(PlateDomainMap plateDomains) : IMapGenerationStage
    {
        public string Id => MapStageIds.GeneratePlateDomains;
        public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
        {
            MapDataKeys.Mask,
            MapDataKeys.CrustalArchitecture,
            MapDataKeys.SpatialContext
        };
        public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.PlateDomains };
        public void Execute(MapGenerationContext context) => context.PlateDomains = plateDomains;
    }

    private sealed class SyntheticBoundariesStage(TectonicBoundaryMap boundaries) : IMapGenerationStage
    {
        public string Id => MapStageIds.GenerateTectonicBoundaries;
        public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
        {
            MapDataKeys.PlateDomains,
            MapDataKeys.CrustalArchitecture,
            MapDataKeys.SpatialContext
        };
        public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicBoundaries };
        public void Execute(MapGenerationContext context) => context.TectonicBoundaries = boundaries;
    }

    private static MapMask CreateCShapedContinentWithLakeAndIslands()
    {
        const int width = 64;
        const int height = 36;
        var land = new HashSet<GridPoint>();

        // Large C-shaped continent spanning x in [10..50], y in [6..30], with a deep eastern bay
        // (putting its geometric center inside the bay) and an enclosed inland lake at x in [15..18], y in [17..19].
        for (var y = 6; y <= 30; y++)
        {
            for (var x = 10; x <= 50; x++)
            {
                var inEasternBay = x >= 28 && y >= 13 && y <= 23;
                var inInlandLake = x >= 15 && x <= 18 && y >= 17 && y <= 19;
                if (inEasternBay || inInlandLake)
                    continue;
                land.Add(new GridPoint(x, y));
            }
        }

        // Two small 3x3 oceanic islands.
        for (var y = 1; y <= 3; y++)
        {
            for (var x = 1; x <= 3; x++)
                land.Add(new GridPoint(x, y));
        }

        for (var y = 31; y <= 33; y++)
        {
            for (var x = 58; x <= 60; x++)
                land.Add(new GridPoint(x, y));
        }

        return new MapMask(width, height, land);
    }

    private static void AssertAllFiniteNonNegative(ReadOnlySpan<double> values)
    {
        foreach (var value in values)
        {
            Assert.True(double.IsFinite(value), $"Expected finite value, got {value}.");
            Assert.True(value >= 0.0, $"Expected non-negative value, got {value}.");
        }
    }

    private static void AssertArchitectureEqual(CrustalArchitectureMap expected, CrustalArchitectureMap actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.LandComponents, actual.LandComponents);
        Assert.Equal(expected.Cratons, actual.Cratons);
        Assert.Equal(expected.PaleoSutures.Count, actual.PaleoSutures.Count);
        for (var i = 0; i < expected.PaleoSutures.Count; i++)
        {
            Assert.Equal(expected.PaleoSutures[i].Id, actual.PaleoSutures[i].Id);
            Assert.Equal(expected.PaleoSutures[i].BlockA, actual.PaleoSutures[i].BlockA);
            Assert.Equal(expected.PaleoSutures[i].BlockB, actual.PaleoSutures[i].BlockB);
            Assert.Equal(expected.PaleoSutures[i].IsInterCratonic, actual.PaleoSutures[i].IsInterCratonic);
            Assert.Equal(expected.PaleoSutures[i].Points, actual.PaleoSutures[i].Points);
        }

        Assert.True(expected.DistanceToLandKmSpan.SequenceEqual(actual.DistanceToLandKmSpan));
        Assert.True(expected.DistanceToWaterKmSpan.SequenceEqual(actual.DistanceToWaterKmSpan));
        Assert.True(expected.OceanMedialAxisScoreSpan.SequenceEqual(actual.OceanMedialAxisScoreSpan));
        Assert.True(expected.BaseDomainSpan.SequenceEqual(actual.BaseDomainSpan));
        Assert.True(expected.LandComponentIdSpan.SequenceEqual(actual.LandComponentIdSpan));
        Assert.True(expected.CratonIdSpan.SequenceEqual(actual.CratonIdSpan));
        Assert.True(expected.ContinentalBlockIdSpan.SequenceEqual(actual.ContinentalBlockIdSpan));
        Assert.True(expected.CratonShieldExposureSpan.SequenceEqual(actual.CratonShieldExposureSpan));
    }

    [Fact]
    public void TectonicPlateJsonWriterExportsCompactSummaryAndDetailedDiagnosticRleRasters()
    {
        var mask = CreateTwoContinentGlobeMask(64, 32);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 601,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20,
                LargeIgneousProvinceCount = 4
            }
        });
        session.RunUntil(MapDataKeys.TectonicPlates);
        var map = session.CurrentMap;

        var summaryJson = TectonicPlateJsonWriter.Write(map, new TectonicPlateJsonExportOptions
        {
            Mode = TectonicPlateJsonExportMode.Summary
        });
        var summaryRepeat = TectonicPlateJsonWriter.Write(map, new TectonicPlateJsonExportOptions
        {
            Mode = TectonicPlateJsonExportMode.Summary
        });
        Assert.Equal(summaryJson, summaryRepeat);

        var compactJson = TectonicPlateJsonWriter.Write(map, new TectonicPlateJsonExportOptions
        {
            Mode = TectonicPlateJsonExportMode.CompactDiagnostic
        });
        var diagnosticJson = TectonicPlateJsonWriter.Write(map, new TectonicPlateJsonExportOptions
        {
            Mode = TectonicPlateJsonExportMode.Diagnostic
        });

        using (var doc = JsonDocument.Parse(summaryJson))
        {
            var root = doc.RootElement;
            Assert.Equal(64, root.GetProperty("Width").GetInt32());
            Assert.Equal(32, root.GetProperty("Height").GetInt32());

            var firstPlate = root.GetProperty("Plates")[0];
            Assert.True(firstPlate.TryGetProperty("EulerPole", out var pole), "Spherical plates should export EulerPole in Summary.");
            Assert.True(pole.TryGetProperty("AngularVelocity", out _));

            var layers = root.GetProperty("Layers");
            var crustFields = layers.GetProperty("CrustFields");
            Assert.False(crustFields.TryGetProperty("ProvinceKindRows", out _));
            Assert.False(crustFields.TryGetProperty("CrustThicknessKmRows", out _));
            Assert.False(crustFields.TryGetProperty("LithosphereThicknessKmRows", out _));
            Assert.False(crustFields.TryGetProperty("MagmatismKindRows", out _));

            var orogens = layers.GetProperty("OrogenProvinces");
            Assert.False(orogens.TryGetProperty("EpochRows", out _));
            var firstOrogen = orogens.GetProperty("Provinces")[0];
            Assert.True(firstOrogen.TryGetProperty("Style", out _));
            Assert.True(firstOrogen.TryGetProperty("Epoch", out _));
            Assert.True(firstOrogen.TryGetProperty("ExhumationLevel", out _));
            Assert.True(firstOrogen.TryGetProperty("PeakCrustThicknessKm", out _));
            Assert.True(firstOrogen.TryGetProperty("HasOphioliteSuture", out _));
            Assert.True(firstOrogen.TryGetProperty("IsReactivated", out _));

            var basins = layers.GetProperty("SedimentaryBasins");
            Assert.True(basins.GetProperty("Basins").GetArrayLength() > 0);
            Assert.False(basins.TryGetProperty("BasinKindRows", out _));
            Assert.False(basins.TryGetProperty("SedimentThicknessKmRows", out _));
            Assert.False(basins.TryGetProperty("ThermalMaturityRows", out _));

            Assert.True(layers.GetProperty("Cratons").GetArrayLength() > 0);
            Assert.True(layers.GetProperty("LargeIgneousProvinces").GetArrayLength() > 0);

            if (layers.TryGetProperty("PlumeTracks", out var tracks) && tracks.GetArrayLength() > 0)
            {
                var firstTrack = tracks[0];
                Assert.True(firstTrack.TryGetProperty("PointCount", out _));
                Assert.True(firstTrack.TryGetProperty("MaxAgeMa", out _));
                Assert.False(firstTrack.TryGetProperty("TrackPoints", out _));
            }
        }

        foreach (var json in new[] { compactJson, diagnosticJson })
        {
            using var doc = JsonDocument.Parse(json);
            var layers = doc.RootElement.GetProperty("Layers");

            var crustFields = layers.GetProperty("CrustFields");
            AssertRleRasterDimensions(crustFields.GetProperty("ProvinceKindRows"), 64, 32);
            AssertRleRasterDimensions(crustFields.GetProperty("CrustThicknessKmRows"), 64, 32);
            AssertRleRasterDimensions(crustFields.GetProperty("LithosphereThicknessKmRows"), 64, 32);
            AssertRleRasterDimensions(crustFields.GetProperty("MagmatismKindRows"), 64, 32);
            AssertRleRasterDimensions(crustFields.GetProperty("MagmatismIntensityRows"), 64, 32);
            AssertRleRasterDimensions(crustFields.GetProperty("OphioliteIntensityRows"), 64, 32);

            var orogens = layers.GetProperty("OrogenProvinces");
            AssertRleRasterDimensions(orogens.GetProperty("EpochRows"), 64, 32);
            AssertRleRasterDimensions(orogens.GetProperty("StyleRows"), 64, 32);
            AssertRleRasterDimensions(orogens.GetProperty("ExhumationLevelRows"), 64, 32);
            AssertRleRasterDimensions(orogens.GetProperty("OphioliteSutureRows"), 64, 32);
            AssertRleRasterDimensions(orogens.GetProperty("AgeMaRows"), 64, 32);

            var basins = layers.GetProperty("SedimentaryBasins");
            AssertRleRasterDimensions(basins.GetProperty("BasinKindRows"), 64, 32);
            AssertRleRasterDimensions(basins.GetProperty("SedimentThicknessKmRows"), 64, 32);
            AssertRleRasterDimensions(basins.GetProperty("ThermalMaturityRows"), 64, 32);
            AssertRleRasterDimensions(basins.GetProperty("BasinAgeMaRows"), 64, 32);

            if (layers.TryGetProperty("PlumeTracks", out var tracks) && tracks.GetArrayLength() > 0)
            {
                var firstTrack = tracks[0];
                var trackPoints = firstTrack.GetProperty("TrackPoints");
                var trackAges = firstTrack.GetProperty("TrackAgesMa");
                Assert.Equal(trackPoints.GetArrayLength(), trackAges.GetArrayLength());
            }
        }
    }

    [Fact]
    public void DetailedTectonicRenderersMatchImageSharpAndRespectArtifactExportSettings()
    {
        var mask = CreateTwoContinentGlobeMask(64, 32);
        var options = new MapGenerationOptions
        {
            Seed = 612,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20,
                LargeIgneousProvinceCount = 4
            }
        };
        var session = MapGenerationSession.Create(mask, options);
        session.RunUntil(MapDataKeys.TectonicPlates);
        session.RunUntil(MapDataKeys.Regions);
        var map = session.CurrentMap;

        var plateOpts = new TectonicPlateRenderOptions { ColorBoundariesByMode = true, DrawVelocityArrows = true };
        AssertNeutralMatchesImageSharp(MapImageRenderer.RenderTectonicPlates(map, plateOpts), MapImageSharpRenderer.RenderTectonicPlates(map, plateOpts));
        AssertNeutralMatchesImageSharp(MapImageRenderer.RenderTectonicProvinces(map), MapImageSharpRenderer.RenderTectonicProvinces(map));
        AssertNeutralMatchesImageSharp(MapImageRenderer.RenderTectonicOrogenyAge(map), MapImageSharpRenderer.RenderTectonicOrogenyAge(map));
        AssertNeutralMatchesImageSharp(MapImageRenderer.RenderTectonicBasins(map), MapImageSharpRenderer.RenderTectonicBasins(map));
        AssertNeutralMatchesImageSharp(MapImageRenderer.RenderTectonicMagmatismLithosphere(map), MapImageSharpRenderer.RenderTectonicMagmatismLithosphere(map));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"mapregionizer-stage6-{Guid.NewGuid():N}");
        var defaultOut = Path.Combine(tempRoot, "default");
        var detailedOut = Path.Combine(tempRoot, "detailed");
        try
        {
            var defaultResult = MapGenerationArtifactWriter.Write(
                map,
                Path.Combine(tempRoot, "synthetic.png"),
                defaultOut,
                options,
                TectonicPlateJsonExportMode.Summary);

            Assert.Null(defaultResult.Artifacts.TectonicProvincesImage);
            Assert.Null(defaultResult.Artifacts.TectonicOrogenyAgeImage);
            Assert.Null(defaultResult.Artifacts.TectonicBasinsImage);
            Assert.Null(defaultResult.Artifacts.TectonicMagmatismLithosphereImage);
            Assert.False(File.Exists(Path.Combine(defaultOut, "tectonic-provinces.png")));
            Assert.False(File.Exists(Path.Combine(defaultOut, "tectonic-orogeny-age.png")));
            Assert.False(File.Exists(Path.Combine(defaultOut, "tectonic-basins.png")));
            Assert.False(File.Exists(Path.Combine(defaultOut, "tectonic-magmatism-lithosphere.png")));
            Assert.Equal(false, defaultResult.Summary.Options.DetailedTectonicMaps);

            var detailedResult = MapGenerationArtifactWriter.Write(
                map,
                Path.Combine(tempRoot, "synthetic.png"),
                detailedOut,
                options,
                TectonicPlateJsonExportMode.Diagnostic,
                renderOptions: new MapArtifactRenderOptions { ExportDetailedTectonicMaps = true });

            Assert.NotNull(detailedResult.Artifacts.TectonicProvincesImage);
            Assert.NotNull(detailedResult.Artifacts.TectonicOrogenyAgeImage);
            Assert.NotNull(detailedResult.Artifacts.TectonicBasinsImage);
            Assert.NotNull(detailedResult.Artifacts.TectonicMagmatismLithosphereImage);
            Assert.True(File.Exists(detailedResult.Artifacts.TectonicProvincesImage));
            Assert.True(File.Exists(detailedResult.Artifacts.TectonicOrogenyAgeImage));
            Assert.True(File.Exists(detailedResult.Artifacts.TectonicBasinsImage));
            Assert.True(File.Exists(detailedResult.Artifacts.TectonicMagmatismLithosphereImage));

            Assert.Equal(true, detailedResult.Summary.Options.DetailedTectonicMaps);
            Assert.Equal(nameof(TectonicPlanetProfile.EarthLike), detailedResult.Summary.Options.TectonicPlanetProfile);
            Assert.True(detailedResult.Summary.Map.TectonicCratonCount > 0);
            Assert.True(detailedResult.Summary.Map.TectonicOrogenProvinceCount > 0);
            Assert.NotNull(detailedResult.Summary.Map.TectonicOrogenCountsByEpoch);
            Assert.Equal(
                detailedResult.Summary.Map.TectonicOrogenProvinceCount,
                detailedResult.Summary.Map.TectonicOrogenCountsByEpoch!.Values.Sum());
            Assert.True(detailedResult.Summary.Map.TectonicSedimentaryBasinCount > 0);
            Assert.True(detailedResult.Summary.Map.TectonicLargeIgneousProvinceCount > 0);

            var avifPaths = MapGenerationArtifactWriter.BuildArtifactPaths(detailedOut, map, RenderedImageFormat.Avif, exportDetailedTectonicMaps: true);
            Assert.EndsWith(".avif", avifPaths.TectonicProvincesImage!, StringComparison.Ordinal);
            Assert.EndsWith(".avif", avifPaths.TectonicOrogenyAgeImage!, StringComparison.Ordinal);
            Assert.EndsWith(".avif", avifPaths.TectonicBasinsImage!, StringComparison.Ordinal);
            Assert.EndsWith(".avif", avifPaths.TectonicMagmatismLithosphereImage!, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MapGenerationRunOptionsWiresStage6TectonicOptionsAndAutoDetailRules()
    {
        var runOptions = new MapGenerationRunOptions
        {
            TectonicPlanetProfile = TectonicPlanetProfile.AncientCratonic,
            UseSphericalKinematics = false,
            CratonCoverageFactor = 0.72,
            ShieldExposureRatio = 0.48,
            AncientFoldBeltDensity = 1.4,
            SedimentaryBasinDepthFactor = 1.25,
            LargeIgneousProvinceCount = 7
        };

        var coreTectonics = runOptions.ToGenerationOptions().TectonicPlates;
        Assert.Equal(TectonicPlanetProfile.AncientCratonic, coreTectonics.PlanetProfile);
        Assert.False(coreTectonics.UseSphericalKinematics);
        Assert.Equal(0.72, coreTectonics.CratonCoverageFactor);
        Assert.Equal(0.48, coreTectonics.ShieldExposureRatio);
        Assert.Equal(1.4, coreTectonics.AncientFoldBeltDensity);
        Assert.Equal(1.25, coreTectonics.SedimentaryBasinDepthFactor);
        Assert.Equal(7, coreTectonics.LargeIgneousProvinceCount);

        // Default Summary + non-debug leaves detailed maps off.
        Assert.False(runOptions.ToRequestOptions().RenderOptions.ExportDetailedTectonicMaps);

        // Diagnostic JSON or Debug auto-enables detailed maps unless explicitly turned off.
        runOptions.TectonicJsonMode = TectonicPlateJsonExportMode.Diagnostic;
        Assert.True(runOptions.ToRequestOptions().RenderOptions.ExportDetailedTectonicMaps);

        runOptions.DetailedTectonicMaps = false;
        Assert.False(runOptions.ToRequestOptions().RenderOptions.ExportDetailedTectonicMaps);

        runOptions.TectonicJsonMode = TectonicPlateJsonExportMode.Summary;
        runOptions.DetailedTectonicMaps = null;
        runOptions.Debug = true;
        Assert.True(runOptions.ToRequestOptions().RenderOptions.ExportDetailedTectonicMaps);

        runOptions.Debug = false;
        runOptions.DetailedTectonicMaps = true;
        Assert.True(runOptions.ToRequestOptions().RenderOptions.ExportDetailedTectonicMaps);
    }

    private static void AssertRleRasterDimensions(JsonElement rowsElement, int expectedWidth, int expectedHeight)
    {
        Assert.Equal(JsonValueKind.Array, rowsElement.ValueKind);
        Assert.Equal(expectedHeight, rowsElement.GetArrayLength());
        foreach (var row in rowsElement.EnumerateArray())
        {
            var text = row.GetString();
            Assert.False(string.IsNullOrEmpty(text));
            var decodedWidth = 0;
            foreach (var token in text!.Split(','))
            {
                var sep = token.IndexOf('x');
                Assert.True(sep > 0, $"Invalid RLE token '{token}'.");
                decodedWidth += int.Parse(token[(sep + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            }

            Assert.Equal(expectedWidth, decodedWidth);
        }
    }

    private static void AssertNeutralMatchesImageSharp(RenderedImage neutral, SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> direct)
    {
        using (direct)
        {
            var roundTripped = direct.ToRenderedImage();
            Assert.Equal(direct.Width, neutral.Width);
            Assert.Equal(direct.Height, neutral.Height);
            Assert.True(neutral.GetPixelBytes().SequenceEqual(roundTripped.GetPixelBytes()));

            var distinctColors = new HashSet<uint>();
            var bytes = neutral.GetPixelBytes();
            for (var i = 0; i + 3 < bytes.Length; i += 4)
            {
                var packed = ((uint)bytes[i] << 24) | ((uint)bytes[i + 1] << 16) | ((uint)bytes[i + 2] << 8) | bytes[i + 3];
                distinctColors.Add(packed);
            }

            Assert.True(distinctColors.Count >= 4, $"Expected at least 4 distinct colors in rendered image, got {distinctColors.Count}.");
        }
    }

    [Fact]
    public void OrogenProvincesRegenerationProducesByteIdenticalOrogenAndDownstreamRasters()
    {
        var mask = CreateTwoContinentGlobeMask(80, 40);
        var options = new MapGenerationOptions
        {
            Seed = 701,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20
            }
        };

        var session = MapGenerationSession.Create(mask, options);
        session.RunUntil(MapDataKeys.TectonicPlates);

        var initialOrogens = session.OrogenProvinces!;
        var initialBasins = session.SedimentaryBasins!;
        var initialCrust = session.CrustFields!;
        var initialFeatures = session.TectonicFeatures!;

        var orogenInfluence = initialOrogens.InfluenceSpan.ToArray();
        var orogenStrength = initialOrogens.StrengthSpan.ToArray();
        var orogenAxis = initialOrogens.AxisSpan.ToArray();
        var orogenProvinceId = initialOrogens.ProvinceIdSpan.ToArray();
        var orogenAge = initialOrogens.AgeMaSpan.ToArray();
        var orogenEpoch = initialOrogens.EpochSpan.ToArray();
        var orogenStyle = initialOrogens.StyleSpan.ToArray();
        var orogenExhumation = initialOrogens.ExhumationLevelSpan.ToArray();
        var orogenOphiolite = initialOrogens.OphioliteSutureSpan.ToArray();

        var basinThickness = initialBasins.SedimentThicknessKmSpan.ToArray();
        var basinMaturity = initialBasins.ThermalMaturitySpan.ToArray();
        var crustProvince = initialCrust.ProvinceKindSpan.ToArray();
        var crustThickness = initialCrust.CrustThicknessKmSpan.ToArray();
        var crustLithosphere = initialCrust.LithosphereThicknessKmSpan.ToArray();
        var featureUplift = initialFeatures.UpliftSpan.ToArray();

        session.Regenerate(MapDataKeys.OrogenProvinces);
        session.RunUntil(MapDataKeys.TectonicPlates);

        var regeneratedOrogens = session.OrogenProvinces!;
        Assert.Equal(orogenInfluence, regeneratedOrogens.InfluenceSpan.ToArray());
        Assert.Equal(orogenStrength, regeneratedOrogens.StrengthSpan.ToArray());
        Assert.Equal(orogenAxis, regeneratedOrogens.AxisSpan.ToArray());
        Assert.Equal(orogenProvinceId, regeneratedOrogens.ProvinceIdSpan.ToArray());
        Assert.Equal(orogenAge, regeneratedOrogens.AgeMaSpan.ToArray());
        Assert.Equal(orogenEpoch, regeneratedOrogens.EpochSpan.ToArray());
        Assert.Equal(orogenStyle, regeneratedOrogens.StyleSpan.ToArray());
        Assert.Equal(orogenExhumation, regeneratedOrogens.ExhumationLevelSpan.ToArray());
        Assert.Equal(orogenOphiolite, regeneratedOrogens.OphioliteSutureSpan.ToArray());

        Assert.Equal(basinThickness, session.SedimentaryBasins!.SedimentThicknessKmSpan.ToArray());
        Assert.Equal(basinMaturity, session.SedimentaryBasins!.ThermalMaturitySpan.ToArray());
        Assert.Equal(crustProvince, session.CrustFields!.ProvinceKindSpan.ToArray());
        Assert.Equal(crustThickness, session.CrustFields!.CrustThicknessKmSpan.ToArray());
        Assert.Equal(crustLithosphere, session.CrustFields!.LithosphereThicknessKmSpan.ToArray());
        Assert.Equal(featureUplift, session.TectonicFeatures!.UpliftSpan.ToArray());
    }

    [Fact]
    public void ContinentalAgeHasHighSpatialAutocorrelationAndOceanicAgeGrowsFromMidOceanRidge()
    {
        var mask = CreateTwoContinentGlobeMask(96, 48);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions
        {
            Seed = 709,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                MinPlateSize = 20
            }
        });
        session.RunUntil(MapDataKeys.TectonicPlates);

        var crust = session.CrustFields!;
        var arch = session.CrustalArchitecture!;

        var morAges = new List<double>();
        var abyssalAges = new List<double>();
        var pairA = new List<double>();
        var pairB = new List<double>();

        for (var y = 0; y < crust.Height; y++)
        {
            for (var x = 0; x < crust.Width; x++)
            {
                var pt = new GridPoint(x, y);
                if (mask.IsLand(pt))
                {
                    var age = crust.GetContinentalAge(x, y);
                    Assert.True(double.IsFinite(age) && age >= 0.0, $"Expected finite non-negative continental age at ({x},{y}), got {age}.");

                    if (x + 1 < crust.Width && mask.IsLand(new GridPoint(x + 1, y)))
                    {
                        pairA.Add(age);
                        pairB.Add(crust.GetContinentalAge(x + 1, y));
                    }

                    if (y + 1 < crust.Height && mask.IsLand(new GridPoint(x, y + 1)))
                    {
                        pairA.Add(age);
                        pairB.Add(crust.GetContinentalAge(x, y + 1));
                    }
                }
                else if (arch.GetBaseDomain(x, y) == BaseCrustalDomainKind.DeepOcean)
                {
                    var oAge = crust.GetOceanicAge(x, y);
                    Assert.True(double.IsFinite(oAge));
                    Assert.InRange(oAge, 0.0, 220.0);

                    var prov = crust.GetProvinceKind(x, y);
                    if (prov == TectonicProvinceKind.MidOceanRidge)
                        morAges.Add(oAge);
                    else if (prov == TectonicProvinceKind.OceanicAbyssal)
                        abyssalAges.Add(oAge);
                }
            }
        }

        Assert.NotEmpty(morAges);
        Assert.NotEmpty(abyssalAges);
        Assert.True(morAges.Average() < 20.0, $"Expected young MOR crust, got mean {morAges.Average():F1} Ma.");
        Assert.True(abyssalAges.Average() > morAges.Average() + 30.0,
            $"Expected abyssal oceanic age ({abyssalAges.Average():F1} Ma) to exceed MOR crest age ({morAges.Average():F1} Ma).");

        // Compute Pearson lag-1 spatial autocorrelation across adjacent land cells (must be strongly positive; white noise ~ 0).
        Assert.True(pairA.Count > 200);
        var meanA = pairA.Average();
        var meanB = pairB.Average();
        var cov = 0.0;
        var varA = 0.0;
        var varB = 0.0;
        for (var i = 0; i < pairA.Count; i++)
        {
            var da = pairA[i] - meanA;
            var db = pairB[i] - meanB;
            cov += da * db;
            varA += da * da;
            varB += db * db;
        }

        var correlation = cov / Math.Sqrt(Math.Max(1e-12, varA * varB));
        Assert.True(correlation >= 0.85, $"Expected coherent spatially correlated continental ages (r >= 0.85), got r = {correlation:F3}.");
    }

    [Fact]
    public void TectonicsRespectCylindricalSeamOpenEdgesAndAutomaticWindowShiftPlateIdentity()
    {
        // 1. CylindricalX: continent straddling x = 0 merges cleanly across the periodic seam.
        const int width = 80;
        const int height = 40;
        var seamLand = new HashSet<GridPoint>();
        for (var y = 8; y <= 31; y++)
        {
            for (var x = 0; x <= 12; x++)
                seamLand.Add(new GridPoint(x, y));
            for (var x = 67; x < width; x++)
                seamLand.Add(new GridPoint(x, y));
        }

        var seamMask = new MapMask(width, height, seamLand);
        var cylSession = MapGenerationSession.Create(seamMask, new MapGenerationOptions
        {
            Seed = 719,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Spherical(),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 8,
                MinPlateSize = 20
            }
        });
        cylSession.RunUntil(MapDataKeys.TectonicPlates);

        var cylArch = cylSession.CrustalArchitecture!;
        var cylPlates = cylSession.PlateDomains!;
        var seamMatchingPlates = 0;
        for (var y = 10; y <= 29; y++)
        {
            Assert.Equal(cylArch.GetLandComponentId(0, y), cylArch.GetLandComponentId(width - 1, y));
            if (cylPlates.GetPlate(0, y) == cylPlates.GetPlate(width - 1, y))
                seamMatchingPlates++;
        }

        Assert.True(seamMatchingPlates >= 10, $"Expected plates to cross CylindricalX seam seamlessly, matched {seamMatchingPlates}/20 rows.");

        // 2. OpenRectangular: west-edge continent must NOT wrap onto the east edge (x = width - 1).
        var westOnlyLand = new HashSet<GridPoint>();
        for (var y = 8; y <= 31; y++)
        {
            for (var x = 0; x <= 12; x++)
                westOnlyLand.Add(new GridPoint(x, y));
        }

        var westOnlyMask = new MapMask(width, height, westOnlyLand);
        var openSession = MapGenerationSession.Create(westOnlyMask, new MapGenerationOptions
        {
            Seed = 719,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-60, 60), -30, 30),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                PlateCount = 6,
                MinPlateSize = 20
            }
        });
        openSession.RunUntil(MapDataKeys.TectonicPlates);

        var openArch = openSession.CrustalArchitecture!;
        var eastEdgeDist = openArch.GetDistanceToLandKm(width - 1, height / 2);
        var nearCoastDist = openArch.GetDistanceToLandKm(20, height / 2);
        Assert.True(eastEdgeDist > nearCoastDist * 4.0,
            $"OpenRectangular east edge must remain far from west-edge continent without wrapping (east={eastEdgeDist:F0} km, near={nearCoastDist:F0} km).");
        Assert.Equal(BaseCrustalDomainKind.DeepOcean, openArch.GetBaseDomain(width - 1, height / 2));

        // 3. Automatic world-context mode preserves exact plate identity across shifted overlapping windows.
        var autoOptions = new MapGenerationOptions
        {
            Seed = 733,
            WorldSeed = 7330,
            Spatial = new MapSpatialOptions
            {
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 12,
                MinPlateSize = 10
            }
        };
        var worldSource = new DelegateMapMaskSource(window =>
        {
            var land = new HashSet<GridPoint>();
            for (var y = 0; y < window.Height; y++)
            {
                var wy = window.OriginY + y;
                for (var x = 0; x < window.Width; x++)
                {
                    var wx = window.OriginX + x;
                    if (wx is >= 8 and <= 36 && wy is >= 6 and <= 24)
                        land.Add(new GridPoint(x, y));
                }
            }

            return new MapMask(window, land);
        });

        var windowA = new RequestedDomain(4, 4, 24, 16);
        var windowB = new RequestedDomain(12, 8, 24, 16);
        var sessionA = MapGenerationSession.Create(MapGenerationRequest.Automatic(
            windowA, new WorkingDomain(windowA.Window), worldSource, autoOptions));
        var sessionB = MapGenerationSession.Create(MapGenerationRequest.Automatic(
            windowB, new WorkingDomain(windowB.Window), worldSource, autoOptions));

        sessionA.RunUntil(MapDataKeys.TectonicPlates);
        sessionB.RunUntil(MapDataKeys.TectonicPlates);

        var rasterA = sessionA.CurrentMap.TectonicPlates!.Raster;
        var rasterB = sessionB.CurrentMap.TectonicPlates!.Raster;

        var overlapStartX = Math.Max(windowA.X, windowB.X);
        var overlapEndX = Math.Min(windowA.X + windowA.Width, windowB.X + windowB.Width);
        var overlapStartY = Math.Max(windowA.Y, windowB.Y);
        var overlapEndY = Math.Min(windowA.Y + windowA.Height, windowB.Y + windowB.Height);
        var checkedCells = 0;

        for (var wy = overlapStartY; wy < overlapEndY; wy++)
        {
            for (var wx = overlapStartX; wx < overlapEndX; wx++)
            {
                var plateA = rasterA.GetPlate(wx - windowA.X, wy - windowA.Y);
                var plateB = rasterB.GetPlate(wx - windowB.X, wy - windowB.Y);
                Assert.Equal(plateA, plateB);
                checkedCells++;
            }
        }

        Assert.True(checkedCells > 100, $"Expected > 100 overlapping cells between shifted Automatic windows, checked {checkedCells}.");
    }

    [Fact]
    public void PlateCentroidsStayInsideOwnPlatesIncludingSeamWrappingAndCroppedWindows()
    {
        const int width = 96;
        const int height = 48;
        // Include continents crossing the cylindrical X seam (x=0 / x=width-1) so plates wrap horizontally.
        var land = new HashSet<GridPoint>();
        for (var y = 10; y <= 36; y++)
        {
            for (var x = 0; x <= 10; x++)
                land.Add(new GridPoint(x, y));
            for (var x = width - 11; x < width; x++)
                land.Add(new GridPoint(x, y));
            for (var x = 36; x <= 62; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var options = new MapGenerationOptions
        {
            Seed = 907,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Spherical(),
                Coverage = MapCoverage.Global(),
                Topology = GridTopologyKind.CylindricalX,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                MinPlateSize = 20
            }
        };

        var session = MapGenerationSession.Create(mask, options);
        session.RunUntil(MapDataKeys.TectonicPlates);

        var domains = session.PlateDomains!;
        var finalPlates = session.CurrentMap.TectonicPlates!;
        Assert.NotEmpty(domains.Domains);
        Assert.NotEmpty(finalPlates.Plates);

        foreach (var domain in domains.Domains)
        {
            Assert.Equal(domain.Id, domains.GetPlate(domain.Centroid));
        }

        foreach (var plate in finalPlates.Plates)
        {
            Assert.Equal(plate.Id, finalPlates.Raster.GetPlate(plate.Centroid));
        }

        // Cropped halo generation must also keep every cropped plate centroid strictly inside its own plate.
        var requested = new RequestedDomain(8, 6, 48, 24);
        var working = WorkingDomain.ForRequested(requested, 6);
        var source = new DelegateMapMaskSource(window => new MapMask(
            window,
            Enumerable.Range(0, window.Height)
                .SelectMany(y => Enumerable.Range(0, window.Width).Select(x => new GridPoint(x, y)))
                .Where(p => p.X >= 8 && p.X < window.Width - 8 && p.Y >= 5 && p.Y < window.Height - 5)
                .ToHashSet()));
        var croppedMap = new MapGenerator().Generate(MapGenerationRequest.Automatic(
            requested,
            working,
            source,
            new MapGenerationOptions
            {
                Seed = 907,
                WorldSeed = 907,
                Spatial = new MapSpatialOptions
                {
                    Coverage = MapCoverage.Regional(new LongitudeInterval(-45, 45), -22, 22),
                    Topology = GridTopologyKind.OpenRectangular
                },
                TectonicPlates = new TectonicPlateGenerationOptions
                {
                    PlateCount = 6,
                    MinPlateSize = 20
                }
            }));

        var croppedTectonics = croppedMap.TectonicPlates!;
        Assert.NotEmpty(croppedTectonics.Plates);
        foreach (var plate in croppedTectonics.Plates)
        {
            Assert.InRange(plate.Centroid.X, 0, croppedTectonics.Raster.Width - 1);
            Assert.InRange(plate.Centroid.Y, 0, croppedTectonics.Raster.Height - 1);
            Assert.Equal(plate.Id, croppedTectonics.Raster.GetPlate(plate.Centroid));
        }
    }

    [Fact]
    public void MantlePlumeTracksTerminateAtHomePlateBoundariesAndSubductionTrenches()
    {
        var mask = CreateTwoContinentGlobeMask(96, 48);
        var options = new MapGenerationOptions
        {
            Seed = 919,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlateCount = 10,
                MinPlateSize = 24,
                HotspotCount = 8
            }
        };

        var session = MapGenerationSession.Create(mask, options);
        session.RunUntil(MapDataKeys.TectonicHistory);

        var plateDomains = session.PlateDomains!;
        var tracks = session.TectonicHistory!.PlumeTracks!;
        Assert.NotEmpty(tracks);

        foreach (var track in tracks)
        {
            var homePlate = plateDomains.GetPlate(track.ActiveCenter);
            Assert.True(homePlate.Value > 0);
            foreach (var pt in track.TrackPoints)
            {
                Assert.Equal(homePlate, plateDomains.GetPlate(pt));
            }
        }
    }

    [Fact]
    public void CoastalSubductionUnderWideSlopePreservesOceanicSubductingPolarityAndOverridingBackArc()
    {
        const int width = 96;
        const int height = 48;
        // Continent on the right [34..82]; ocean on the left [0..33].
        // Plate boundary placed slightly offshore at x=27 (on outer ContinentalSlope) so the oceanic plate
        // converges eastward into the continental plate with steep slab dip.
        var land = new HashSet<GridPoint>();
        for (var y = 6; y <= height - 7; y++)
        {
            for (var x = 34; x <= 82; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var plates = new short[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                plates[y * width + x] = x < 28 ? (short)1 : (short)2;
        }

        var domains = new[]
        {
            new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, 28 * height, new GridPoint(14, height / 2), new GridVector(1.0, 0.0), 0.95, 1.0, 0.4, 150.0, false),
            new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Continental, (width - 28) * height, new GridPoint(58, height / 2), new GridVector(-0.35, 0.0), 0.85, 0.3, 1.0, null, false)
        };
        var syntheticPlates = new PlateDomainMap(width, height, plates, domains);

        var pipeline = MapGenerationPipelineBuilder.CreateDefault()
            .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(syntheticPlates))
            .Build();

        var options = new MapGenerationOptions
        {
            Seed = 929,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-60, 60), -30, 30),
                Topology = GridTopologyKind.OpenRectangular,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                UseSphericalKinematics = false,
                ShelfWidthFactor = 1.4
            }
        };

        var session = MapGenerationSession.Create(mask, options, pipeline);
        session.RunUntil(MapDataKeys.RiftProvinces);

        var subductionSegments = session.TectonicBoundaries!.Segments
            .Where(s => s.Kind == BoundarySegmentKind.Subduction)
            .ToArray();
        Assert.NotEmpty(subductionSegments);

        foreach (var seg in subductionSegments)
        {
            Assert.Equal(new TectonicPlateId(1), seg.SubductingPlate);
            Assert.Equal(new TectonicPlateId(2), seg.OverridingPlate);
            Assert.NotNull(seg.VolcanicArcPoints);
            Assert.NotEmpty(seg.VolcanicArcPoints!);
            Assert.All(seg.VolcanicArcPoints!, pt => Assert.Equal(new TectonicPlateId(2), syntheticPlates.GetPlate(pt)));
        }

        // Any back-arc extension spawned by the steep slab must stay strictly on OverridingPlate (Plate 2).
        var rifts = session.RiftProvinces!;
        foreach (var backArc in rifts.Provinces.Where(p => p.Kind == RiftProvinceKind.BackArcExtension))
        {
            Assert.All(backArc.AxisPoints, pt => Assert.Equal(new TectonicPlateId(2), syntheticPlates.GetPlate(pt)));
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (syntheticPlates.GetPlate(x, y) == new TectonicPlateId(1))
                    Assert.Equal(0.0, rifts.RiftInfluenceSpan[y * width + x], 6);
            }
        }
    }

    [Fact]
    public void RiftedPassiveMarginsAllowCratonsToReachCoastWithoutClosedCoastalFoldBeltRings()
    {
        var mask = CreateTwoContinentGlobeMask(160, 80);
        var options = new MapGenerationOptions
        {
            Seed = 941,
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                CratonCoverageFactor = 0.55,
                AncientFoldBeltDensity = 1.0
            }
        };

        var session = MapGenerationSession.Create(mask, options);
        session.RunUntil(MapDataKeys.OrogenProvinces);

        var architecture = session.CrustalArchitecture!;
        var history = session.TectonicHistory!;
        var topology = session.SpatialContext.GridTopology;

        Assert.NotEmpty(architecture.Cratons);

        // At least some craton cells must approach rifted passive coastlines rather than every continent
        // being surrounded by a uniform 360-degree margin moat.
        var maxLandCoastKm = 0.0;
        var minCratonCoastKm = double.PositiveInfinity;
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (!mask.IsLand(new GridPoint(x, y)))
                    continue;
                var dWater = architecture.GetDistanceToWaterKm(x, y);
                if (dWater > maxLandCoastKm)
                    maxLandCoastKm = dWater;
                if (architecture.GetCratonId(x, y) > 0 && dWater < minCratonCoastKm)
                    minCratonCoastKm = dWater;
            }
        }

        Assert.True(
            minCratonCoastKm <= maxLandCoastKm * 0.30,
            $"Expected rifted cratonic passive margins where cratons approach the coast (minCratonDist={minCratonCoastKm:F0} km, maxLandDist={maxLandCoastKm:F0} km).");

        // Ancient accretionary fold belts must be trimmed into finite arcs rather than closed 360-degree rings.
        foreach (var suture in (history.DatedSutures ?? []).Where(s => s.Style == OrogenStyle.Accretionary && s.Points.Count >= 12))
        {
            var start = suture.Points[0];
            var end = suture.Points[^1];
            var dx = GridTopologyMath.WrappedDeltaX(topology, end.X - start.X);
            var dy = end.Y - start.Y;
            var endGap = Math.Sqrt(dx * dx + dy * dy);
            Assert.True(endGap > 2.5, $"Expected accretionary belt {suture.Id} to be an open arc rather than a closed loop (gap={endGap:F2}).");
        }
    }

    [Fact]
    public void CoastalSubductionArcsSnapAcrossPhysicalShelfAtHigherResolution()
    {
        // At 512x256 on an Earth-sized sphere (~78 km/cell at the equator), placing a volcanic arc 5 cells (~300 km)
        // offshore of the coastline exceeds the legacy 3-cell pixel limit while staying well within physical shelf width.
        const int width = 512;
        const int height = 256;
        const int coastX = 240;
        var land = new HashSet<GridPoint>();
        for (var y = 64; y < 192; y++)
        {
            for (var x = coastX; x < 340; x++)
                land.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(width, height, land);
        var plates = new short[width * height];
        var plate1Count = 0;
        var plate2Count = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var isPlate2 = x >= 224 && x < 380;
                plates[y * width + x] = isPlate2 ? (short)2 : (short)1;
                if (isPlate2)
                    plate2Count++;
                else
                    plate1Count++;
            }
        }

        var plateDomains = new PlateDomainMap(
            width,
            height,
            plates,
            [
                new PlateDomain(new TectonicPlateId(1), TectonicPlateKind.Oceanic, plate1Count, new GridPoint(100, 128), new GridVector(1.0, 0.0), 0.9, 1.0, 0.7, 90.0, false),
                new PlateDomain(new TectonicPlateId(2), TectonicPlateKind.Mixed, plate2Count, new GridPoint(290, 128), new GridVector(-0.4, 0.0), 0.9, 0.6, 1.1, 45.0, false)
            ]);

        var trench = Enumerable.Range(88, 80).Select(y => new GridPoint(224, y)).ToArray();
        // Arc sits 5 cells offshore of coastX (235 vs 240) on Plate 2's continental shelf.
        var shelfArc = Enumerable.Range(88, 80).Select(y => new GridPoint(coastX - 5, y)).ToArray();

        OrogenProvinceMap RunWithMode(BoundaryMode mode, out CrustFieldMap crustFields)
        {
            var seg = new PlateBoundarySegment(
                1,
                new TectonicPlateId(1),
                new TectonicPlateId(2),
                trench,
                BoundarySegmentKind.Subduction,
                mode,
                Convergence: 1.05,
                Divergence: 0.0,
                Shear: 0.0,
                Activity: 0.95,
                MeanOceanicAge: 85.0,
                SubductingOceanicAge: 85.0,
                SubductingPlate: new TectonicPlateId(1),
                OverridingPlate: new TectonicPlateId(2),
                SlabDipDegrees: 32.0,
                SpreadingRate: null,
                VolcanicArcPoints: shelfArc);
            var boundaryMap = new TectonicBoundaryMap(width, height, [seg]);
            var pipeline = MapGenerationPipelineBuilder.CreateDefault()
                .ReplaceStage(MapStageIds.GeneratePlateDomains, new SyntheticPlateDomainsStage(plateDomains))
                .ReplaceStage(MapStageIds.GenerateTectonicBoundaries, new SyntheticBoundariesStage(boundaryMap))
                .Build();
            var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 177 }, pipeline);
            session.RunUntil(MapDataKeys.CrustFields);
            crustFields = session.CrustFields!;
            return session.OrogenProvinces!;
        }

        var continentalSubduction = RunWithMode(BoundaryMode.OceanContinentSubduction, out var crust);
        var arcProvince = Assert.Single(
            continentalSubduction.Provinces,
            p => p.Epoch == OrogenicEpoch.Alpine && p.Style == OrogenStyle.SubductionArc);
        Assert.True(arcProvince.AxisPoints.Count >= 40, $"Expected continuous Andean axis, got {arcProvince.AxisPoints.Count} points.");
        Assert.All(arcProvince.AxisPoints, pt =>
        {
            Assert.True(mask.IsLand(pt));
            Assert.Equal(new TectonicPlateId(2), plateDomains.GetPlate(pt));
        });

        // Axis should be nudged slightly inland from the 1-cell beach edge.
        var meanAxisX = arcProvince.AxisPoints.Average(p => p.X);
        Assert.True(meanAxisX > coastX + 0.5, $"Expected coastal Andean arc to nudge inland beyond coastX={coastX}, got meanX={meanAxisX:F2}.");

        var activeSubductionCells = 0;
        var maxArcCrustKm = 0.0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (crust.GetProvinceKind(x, y) != TectonicProvinceKind.ActiveSubductionOrogen)
                    continue;
                activeSubductionCells++;
                maxArcCrustKm = Math.Max(maxArcCrustKm, crust.GetCrustThicknessKm(x, y));
            }
        }

        Assert.True(activeSubductionCells >= 100, $"Expected substantial ActiveSubductionOrogen footprint, got {activeSubductionCells} cells.");
        Assert.True(maxArcCrustKm >= 46.0, $"Expected thickened Andean arc crust >= 46 km, got {maxArcCrustKm:F1} km.");

        // Open-ocean OceanOceanSubduction must NOT falsely snap across 5 ocean cells onto the continent.
        var oceanicSubduction = RunWithMode(BoundaryMode.OceanOceanSubduction, out _);
        Assert.DoesNotContain(
            oceanicSubduction.Provinces,
            p => p.Epoch == OrogenicEpoch.Alpine && p.Style == OrogenStyle.SubductionArc);
    }
}
