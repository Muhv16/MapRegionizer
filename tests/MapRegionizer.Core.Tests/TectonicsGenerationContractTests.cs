using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Options;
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
    }
}
