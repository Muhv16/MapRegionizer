using System.Text.Json;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Options;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class MaritimeZoneContractTests
{
    [Fact]
    public void SyntheticWorldBuildsTwoLevelOceansAndNestedSubZonesWithValidPolygons()
    {
        var mask = BuildSyntheticMaritimeMask();
        var options = new MapGenerationOptions
        {
            Seed = 42,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var request = MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options);
        var session = MapGenerationSession.Create(request);
        session.RunUntil(MapDataKeys.MaritimeZones);

        Assert.NotNull(session.WaterBodyTopology);
        Assert.NotNull(session.MaritimeZones);
        Assert.Null(session.Elevation);
        Assert.Null(session.Climate);
        Assert.Empty(session.Regions);

        var topology = session.WaterBodyTopology!;
        var maritime = session.MaritimeZones!;

        Assert.NotEmpty(maritime.Oceans);
        Assert.All(maritime.Oceans, o =>
        {
            Assert.Equal(MaritimeZoneKind.Ocean, o.Kind);
            Assert.Null(o.ParentOceanId);
        });
        Assert.Contains(maritime.SubZones, z => z.Kind == MaritimeZoneKind.Strait);
        Assert.Contains(maritime.SubZones, z => z.Kind is MaritimeZoneKind.Gulf or MaritimeZoneKind.Sea);
        Assert.NotEmpty(maritime.Connections);

        // Layer 1 (Oceans) must cover 100% of oceanic water; Layer 2 (SubZones) is a partial nested overlay leaving open ocean uncovered.
        var oceanicCells = 0;
        var openOceanCells = 0;
        var subZoneCells = 0;
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var isOceanic = topology.IsOceanicWater(x, y);
                var oceanId = maritime.GetOceanId(x, y);
                var subId = maritime.GetSubZoneId(x, y);
                var effectiveId = maritime.GetZoneId(x, y);

                if (isOceanic)
                {
                    Assert.NotNull(oceanId);
                    Assert.NotNull(effectiveId);
                    Assert.NotNull(maritime.GetZone(oceanId.Value));
                    oceanicCells++;

                    if (subId.HasValue)
                    {
                        Assert.Equal(subId, effectiveId);
                        Assert.False(maritime.IsOpenOcean(x, y));
                        subZoneCells++;
                    }
                    else
                    {
                        Assert.Equal(oceanId, effectiveId);
                        Assert.True(maritime.IsOpenOcean(x, y));
                        openOceanCells++;
                    }
                }
                else
                {
                    Assert.Null(oceanId);
                    Assert.Null(subId);
                    Assert.Null(effectiveId);
                    Assert.False(maritime.IsOpenOcean(x, y));
                }
            }
        }

        Assert.Equal(oceanicCells, maritime.Oceans.Sum(z => z.CellCount));
        Assert.Equal(subZoneCells, maritime.SubZones.Sum(z => z.CellCount));
        Assert.True(openOceanCells > 0, "Expected open pelagic water to remain uncovered by nested seas/gulfs/straits.");

        // Every nested sub-zone must belong to a valid macro ocean basin.
        var oceanIdSet = maritime.Oceans.Select(o => o.Id).ToHashSet();
        foreach (var sub in maritime.SubZones)
        {
            Assert.NotEqual(MaritimeZoneKind.Ocean, sub.Kind);
            Assert.NotNull(sub.ParentOceanId);
            Assert.Contains(sub.ParentOceanId!.Value, oceanIdSet);
            Assert.Contains(sub.ParentOceanId.Value, sub.EffectiveConnectedOceanIds);
        }

        // Verify inland lake inside western continent was excluded.
        Assert.True(topology.IsInlandWater(24, 34));
        Assert.Null(maritime.GetOceanId(24, 34));
        Assert.Null(maritime.GetZoneId(24, 34));

        // Verify vector polygon validity across both layers and non-overlapping geometry within each layer.
        foreach (var zone in maritime.Zones)
        {
            Assert.False(zone.Shape.IsEmpty);
            Assert.True(zone.Shape.IsValid, $"Maritime zone {zone.Id.Value} ({zone.Kind}) has invalid geometry.");
            Assert.True(zone.Shape.Area > 0.5);
            Assert.NotEmpty(zone.EnumeratePolygons());
        }

        AssertNonOverlapping(maritime.Oceans);
        AssertNonOverlapping(maritime.SubZones);

        // Verify adjacency graph consistency.
        foreach (var conn in maritime.Connections)
        {
            Assert.True(conn.ZoneA.Value < conn.ZoneB.Value);
            var zoneA = maritime.GetZone(conn.ZoneA);
            var zoneB = maritime.GetZone(conn.ZoneB);
            Assert.NotNull(zoneA);
            Assert.NotNull(zoneB);
            Assert.Contains(conn.ZoneB, zoneA!.NeighborIds);
            Assert.Contains(conn.ZoneA, zoneB!.NeighborIds);
        }
    }

    [Fact]
    public void GlobalCylindricalOceanWrapsAcrossSeamAsSingleZone()
    {
        var land = new HashSet<GridPoint>();
        FillRect(land, 34, 14, 62, 50);

        var mask = new MapMask(96, 64, land);
        var options = new MapGenerationOptions
        {
            Seed = 7,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var leftEdgeId = maritime.GetOceanId(0, 32);
        var rightEdgeId = maritime.GetOceanId(95, 32);

        Assert.NotNull(leftEdgeId);
        Assert.Equal(leftEdgeId, rightEdgeId);

        var ocean = maritime.GetZone(leftEdgeId!.Value)!;
        Assert.Equal(MaritimeZoneKind.Ocean, ocean.Kind);
        Assert.True(ocean.WrapsCylindricalSeam);
        Assert.True(ocean.Shape.IsValid);
    }

    [Fact]
    public void RegionalOpenTopologyDoesNotWrapLeftAndRightEdges()
    {
        var land = new HashSet<GridPoint>();
        FillRect(land, 40, 0, 56, 64);

        var mask = new MapMask(96, 64, land);
        var options = new MapGenerationOptions
        {
            Seed = 7,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-20, 40), -20, 20),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.OpenRectangular,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var westId = maritime.GetOceanId(10, 32);
        var eastId = maritime.GetOceanId(85, 32);

        Assert.NotNull(westId);
        Assert.NotNull(eastId);
        Assert.NotEqual(westId, eastId);
        Assert.All(maritime.Zones, z => Assert.False(z.WrapsCylindricalSeam));
    }

    [Fact]
    public void DeepDeadEndBayIsClassifiedAsGulfInsideParentOcean()
    {
        var land = new HashSet<GridPoint>();
        FillRect(land, 20, 12, 92, 68);
        CarveRect(land, 54, 24, 80, 56);
        CarveRect(land, 78, 34, 93, 46);

        var mask = new MapMask(128, 80, land);
        var options = new MapGenerationOptions
        {
            Seed = 11,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            MaritimeZones = new MaritimeZoneGenerationOptions
            {
                MaxStraitWidthRatio = 0.04,
                SeaMaxAreaRatio = 0.20,
                GulfMaxAreaRatio = 0.15
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var baySubId = maritime.GetSubZoneId(66, 40);
        var bayOceanId = maritime.GetOceanId(66, 40);
        Assert.NotNull(baySubId);
        Assert.NotNull(bayOceanId);

        var bayZone = maritime.GetZone(baySubId!.Value)!;
        Assert.Equal(MaritimeZoneKind.Gulf, bayZone.Kind);
        Assert.Equal(bayOceanId, bayZone.ParentOceanId);

        Assert.True(maritime.IsOpenOcean(5, 40));
        Assert.Equal(MaritimeZoneKind.Ocean, maritime.GetKind(5, 40));
    }

    [Fact]
    public void MaritimeGenerationIsDeterministicAndSupportsGeoJsonAndRendering()
    {
        var mask = BuildSyntheticMaritimeMask();
        var options = new MapGenerationOptions { Seed = 123 };

        var sessionA = MapGenerationSession.Create(mask, options);
        sessionA.RunUntil(MapDataKeys.MaritimeZones);

        var sessionB = MapGenerationSession.Create(mask, options);
        sessionB.RunUntil(MapDataKeys.MaritimeZones);

        var mapA = sessionA.CurrentMap;
        var mapB = sessionB.CurrentMap;

        Assert.NotNull(mapA.MaritimeZones);
        Assert.NotNull(mapB.MaritimeZones);
        Assert.True(mapA.MaritimeZones!.OceanIdsSpan.SequenceEqual(mapB.MaritimeZones!.OceanIdsSpan));
        Assert.True(mapA.MaritimeZones.SubZoneIdsSpan.SequenceEqual(mapB.MaritimeZones.SubZoneIdsSpan));
        Assert.True(mapA.MaritimeZones.ZoneIdsSpan.SequenceEqual(mapB.MaritimeZones.ZoneIdsSpan));
        Assert.Equal(mapA.MaritimeZones.OceanConnections, mapB.MaritimeZones.OceanConnections);
        Assert.Equal(mapA.MaritimeZones.Connections, mapB.MaritimeZones.Connections);

        var geoJsonGrid = MaritimeZoneJsonWriter.Write(mapA, new MapOutputOptions { CoordinateSystem = OutputCoordinateSystem.GridMapUnits });
        var geoJsonGridB = MaritimeZoneJsonWriter.Write(mapB, new MapOutputOptions { CoordinateSystem = OutputCoordinateSystem.GridMapUnits });
        Assert.Equal(geoJsonGrid, geoJsonGridB);

        using (var doc = JsonDocument.Parse(geoJsonGrid))
        {
            Assert.Equal("FeatureCollection", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(mapA.MaritimeZones.Zones.Count, doc.RootElement.GetProperty("features").GetArrayLength());
            Assert.Equal(mapA.MaritimeZones.OceanConnections.Count, doc.RootElement.GetProperty("oceanConnections").GetArrayLength());
            Assert.Equal(mapA.MaritimeZones.Connections.Count, doc.RootElement.GetProperty("connections").GetArrayLength());
            Assert.True(doc.RootElement.TryGetProperty("spatialReference", out _));

            var features = doc.RootElement.GetProperty("features").EnumerateArray().ToList();
            Assert.Contains(features, f => f.GetProperty("properties").GetProperty("layer").GetString() == "OceanBasin");
            Assert.Contains(features, f =>
                f.GetProperty("properties").GetProperty("layer").GetString() == "MaritimeFeature" &&
                f.GetProperty("properties").GetProperty("parentOceanId").ValueKind == JsonValueKind.Number);
        }

        var geoJsonLonLat = MaritimeZoneJsonWriter.Write(mapA, new MapOutputOptions { CoordinateSystem = OutputCoordinateSystem.GeographicLongitudeLatitude });
        using (var doc = JsonDocument.Parse(geoJsonLonLat))
        {
            Assert.Equal("GeographicLongitudeLatitude", doc.RootElement.GetProperty("spatialReference").GetProperty("outputCoordinates").GetString());
        }

        var rendered = MapImageRenderer.RenderMaritimeZones(mapA, new MaritimeZoneRenderOptions { Scale = 1 });
        Assert.Equal((int)mapA.Bounds.Width, rendered.Width);
        Assert.Equal((int)mapA.Bounds.Height, rendered.Height);
    }

    [Fact]
    public void MaritimeZonesCropCleanlyFromWorkingDomainHalo()
    {
        var worldMask = BuildSyntheticMaritimeMask();
        var requested = new RequestedDomain(new GridWindow(16, 12, 80, 56));
        var working = WorkingDomain.ForRequested(requested, finiteHaloCells: 8);
        var options = new MapGenerationOptions
        {
            Seed = 42,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-40, 80), -30, 30),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.OpenRectangular,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var maskSource = new InMemoryMaskSource(worldMask);
        var request = MapGenerationRequest.Automatic(requested, working, maskSource, options);
        var session = MapGenerationSession.Create(request);
        session.RunUntil(MapDataKeys.MaritimeZones);

        var cropped = session.CurrentMap.MaritimeZones;
        Assert.NotNull(cropped);
        Assert.Equal(requested.Width, cropped!.Width);
        Assert.Equal(requested.Height, cropped.Height);
        Assert.NotEmpty(cropped.Oceans);

        foreach (var zone in cropped.Zones)
        {
            Assert.True(zone.Shape.IsValid);
            var env = zone.Shape.EnvelopeInternal;
            Assert.True(env.MinX >= -1e-6 && env.MaxX <= requested.Width + 1e-6);
            Assert.True(env.MinY >= -1e-6 && env.MaxY <= requested.Height + 1e-6);
        }
    }

    [Fact]
    public void ForkedIslandChannelsSplitIntoSeparateAtomicStraitsAndInnerSea()
    {
        // U-shaped continent opening south with a large island blocking the mouth, creating
        // an enclosed inner sea connected to the open ocean by TWO separate narrow channels (west and east).
        var land = new HashSet<GridPoint>();
        FillRect(land, 30, 12, 114, 72);
        // Carve the inner sea + southern exit corridor
        CarveRect(land, 50, 24, 94, 52);
        CarveRect(land, 54, 50, 90, 73);
        // Place an island splitting the southern exit into a west channel (x=54..57) and east channel (x=86..89)
        FillRect(land, 58, 52, 86, 70);

        var mask = new MapMask(144, 96, land);
        var options = new MapGenerationOptions
        {
            Seed = 19,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var innerSeaId = maritime.GetSubZoneId(72, 36);
        var westStraitId = maritime.GetSubZoneId(56, 61);
        var eastStraitId = maritime.GetSubZoneId(88, 61);

        Assert.NotNull(innerSeaId);
        Assert.NotNull(westStraitId);
        Assert.NotNull(eastStraitId);
        Assert.Equal(MaritimeZoneKind.Sea, maritime.GetZone(innerSeaId!.Value)!.Kind);
        Assert.Equal(MaritimeZoneKind.Strait, maritime.GetZone(westStraitId!.Value)!.Kind);
        Assert.Equal(MaritimeZoneKind.Strait, maritime.GetZone(eastStraitId!.Value)!.Kind);
        Assert.NotEqual(westStraitId, eastStraitId);
        Assert.True(maritime.IsOpenOcean(10, 48));
    }

    [Fact]
    public void WideMouthConcaveHookBayIsCarvedFromOpenOceanAsGulf()
    {
        // Continent with a wide-mouthed concave U-bay opening east (no narrow strait neck),
        // while the straight western outer coast faces open ocean.
        var land = new HashSet<GridPoint>();
        FillRect(land, 30, 14, 88, 82);
        // Carve a broad open-mouthed concave bay (20 cells tall, 32 cells deep) on the east side
        CarveRect(land, 56, 38, 89, 58);

        var mask = new MapMask(160, 96, land);
        var options = new MapGenerationOptions
        {
            Seed = 23,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            MaritimeZones = new MaritimeZoneGenerationOptions
            {
                GulfMaxAreaRatio = 0.15
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var baySubId = maritime.GetSubZoneId(68, 47);
        Assert.NotNull(baySubId);
        Assert.Equal(MaritimeZoneKind.Gulf, maritime.GetZone(baySubId!.Value)!.Kind);

        // Straight western coast and distant open water must remain open ocean.
        Assert.True(maritime.IsOpenOcean(22, 47));
        Assert.True(maritime.IsOpenOcean(130, 47));
    }

    [Fact]
    public void MaritimeZonesCoastlinesMatchSimplifiedLandmassesWithoutOverlapsOrGaps()
    {
        // Build a mask with diagonal/curved coastlines (where SimplifyTolerance = 1 moves coastline
        // segments relative to raw pixel steps), an offshore island forming straits, an enclosed
        // sea/gulf, and an inland lake.
        var land = new HashSet<GridPoint>();
        for (var y = 0; y < 96; y++)
        {
            for (var x = 0; x < 144; x++)
            {
                // Western continent with a curved diagonal coastline and an inland lake
                var dxW = (x - 32) / 22.0;
                var dyW = (y - 48) / 34.0;
                if (dxW * dxW + dyW * dyW <= 1.0)
                    land.Add(new GridPoint(x, y));

                // Eastern continent with a curved diagonal coastline and a concave bay/sea facing west
                var dxE = (x - 104) / 26.0;
                var dyE = (y - 48) / 34.0;
                if (dxE * dxE + dyE * dyE <= 1.0)
                    land.Add(new GridPoint(x, y));

                // Curved offshore island in the middle creating narrow straits and a sheltered sea
                var dxI = (x - 66) / 9.0;
                var dyI = (y - 48) / 14.0;
                if (dxI * dxI + dyI * dyI <= 1.0)
                    land.Add(new GridPoint(x, y));
            }
        }

        // Carve an inland lake inside the western continent and a curved bay inside the eastern continent
        CarveRect(land, 26, 40, 36, 54);
        for (var y = 34; y < 62; y++)
        {
            for (var x = 76; x < 102; x++)
            {
                var dxB = (x - 89) / 13.0;
                var dyB = (y - 48) / 13.0;
                if (dxB * dxB + dyB * dyB <= 1.0)
                    land.Remove(new GridPoint(x, y));
            }
        }

        var mask = new MapMask(144, 96, land);
        var options = new MapGenerationOptions
        {
            Seed = 42,
            ShapeExtraction = new ShapeExtractionOptions { SimplifyTolerance = 1.0 },
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Global(),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.CylindricalX,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var landmasses = session.Landmasses;
        var topology = session.WaterBodyTopology!;
        Assert.NotEmpty(maritime.Oceans);
        Assert.NotEmpty(maritime.SubZones);
        Assert.NotEmpty(landmasses);

        // 1. Neither Layer 1 Oceans nor Layer 2 SubZones (Seas/Gulfs/Straits) may overlap any simplified Landmass.
        foreach (var zone in maritime.Zones)
        {
            foreach (var landmass in landmasses)
            {
                var overlap = zone.Shape.Intersection(landmass.Shape);
                Assert.True(
                    overlap.Area <= 1e-4,
                    $"Maritime zone #{zone.Id.Value} ({zone.Kind}) overlaps Landmass #{landmass.Id.Value} by {overlap.Area:F4} sq units.");
            }
        }

        // 2. Layer 1 Oceans must match the exact oceanic complement of simplified Landmasses (zero gap, zero overlap).
        var factory = NetTopologySuite.NtsGeometryServices.Instance.CreateGeometryFactory();
        var fullMap = factory.CreatePolygon(
        [
            new NetTopologySuite.Geometries.Coordinate(0, 0),
            new NetTopologySuite.Geometries.Coordinate(mask.Width, 0),
            new NetTopologySuite.Geometries.Coordinate(mask.Width, mask.Height),
            new NetTopologySuite.Geometries.Coordinate(0, mask.Height),
            new NetTopologySuite.Geometries.Coordinate(0, 0)
        ]);
        var landUnion = NetTopologySuite.Operation.Union.CascadedPolygonUnion.Union(
            landmasses.Select(l => (NetTopologySuite.Geometries.Geometry)l.Shape).ToList());
        var waterDomain = fullMap.Difference(landUnion);
        var oceanicPolys = new List<NetTopologySuite.Geometries.Geometry>();
        for (var i = 0; i < waterDomain.NumGeometries; i++)
        {
            var g = waterDomain.GetGeometryN(i);
            if (g is not NetTopologySuite.Geometries.Polygon poly || poly.IsEmpty)
                continue;
            var pt = poly.InteriorPoint;
            var gx = Math.Clamp((int)Math.Floor(pt.X), 0, mask.Width - 1);
            var gy = Math.Clamp((int)Math.Floor(pt.Y), 0, mask.Height - 1);
            if (topology.IsOceanicWater(gx, gy))
                oceanicPolys.Add(poly);
        }

        var expectedOceanic = NetTopologySuite.Operation.Union.CascadedPolygonUnion.Union(oceanicPolys);
        var actualOceanUnion = NetTopologySuite.Operation.Union.CascadedPolygonUnion.Union(
            maritime.Oceans.Select(o => o.Shape).ToList());

        var oceanDiff = expectedOceanic.SymmetricDifference(actualOceanUnion);
        Assert.True(
            oceanDiff.Area <= 1e-3,
            $"Layer 1 Oceans diverge from simplified Landmasses complement by {oceanDiff.Area:F4} sq units.");

        // 3. Every Layer 2 SubZone must lie strictly inside the oceanic complement (zero land protrusion).
        foreach (var sub in maritime.SubZones)
        {
            var outside = sub.Shape.Difference(expectedOceanic);
            Assert.True(
                outside.Area <= 1e-4,
                $"SubZone #{sub.Id.Value} ({sub.Kind}) protrudes outside oceanic water by {outside.Area:F4} sq units.");
        }
    }

    [Fact]
    public void MutualSmallFragmentMergesTerminateWithoutCycling()
    {
        // Two symmetric water chambers separated by a narrow constriction so each chamber is ~50%
        // of oceanic water and its sole neighbor is the other chamber. Setting high minimum area
        // thresholds forces both chambers into the small-fragment merge pass simultaneously (A <-> B),
        // which previously created an A -> B -> A cycle in mergeMap.
        var land = new HashSet<GridPoint>();
        FillRect(land, 0, 0, 96, 48);
        // Left chamber (28x32) and right chamber (28x32) joined by a narrow neck (x=36..60, y=21..27)
        CarveRect(land, 8, 8, 36, 40);
        CarveRect(land, 60, 8, 88, 40);
        CarveRect(land, 36, 21, 60, 27);

        var mask = new MapMask(96, 48, land);
        var options = new MapGenerationOptions
        {
            Seed = 1517648556,
            Spatial = new MapSpatialOptions
            {
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-20, 20), -10, 10),
                GridMapping = GridMappingKind.Equirectangular,
                Topology = GridTopologyKind.OpenRectangular,
                UnitsPerCell = 1.0,
                LegacyCompatibility = LegacyCompatibilityProfile.None
            },
            MaritimeZones = new MaritimeZoneGenerationOptions
            {
                OceanMinContinentAreaRatio = 0.01,
                OceanMergeConstrictionRatio = 0.90,
                OceanMinAreaRatio = 0.65,
                MaxStraitWidthRatio = 0.01,
                BasinMergeConstrictionRatio = 0.90,
                MinBasinAreaRatio = 0.50
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        Assert.Single(maritime.Oceans);
        Assert.Equal(maritime.GetOceanId(20, 24), maritime.GetOceanId(74, 24));
        Assert.True(maritime.Oceans[0].Shape.IsValid);
    }

    [Fact]
    public void InvalidMaritimeOptionsThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { OceanMinContinentAreaRatio = -0.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { OceanMergeConstrictionRatio = 1.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { MaxStraitWidthRatio = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { BasinMergeConstrictionRatio = 1.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { SameLandmassStraitDetourRatio = 1.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { SeaMaxAreaRatio = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { ShelteredBayMinEnclosure = 0.4 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { MaxAnalysisDimension = -1 }.Validate());
    }

    private static void AssertNonOverlapping(IReadOnlyList<MaritimeZone> layer)
    {
        for (var i = 0; i < layer.Count; i++)
        {
            for (var j = i + 1; j < layer.Count; j++)
            {
                var overlap = layer[i].Shape.Intersection(layer[j].Shape);
                Assert.True(
                    overlap.Area <= 1e-2,
                    $"Maritime zones {layer[i].Id.Value} ({layer[i].Kind}) and {layer[j].Id.Value} ({layer[j].Kind}) overlap by {overlap.Area}.");
            }
        }
    }

    private static MapMask BuildSyntheticMaritimeMask()
    {
        var land = new HashSet<GridPoint>();

        // Western continent with an inland lake
        FillRect(land, 14, 16, 46, 74);
        CarveRect(land, 21, 30, 28, 39);

        // Island chain across the north between western and eastern continents
        FillRect(land, 50, 18, 60, 25);
        FillRect(land, 64, 18, 72, 25);

        // Eastern continent with a deep gulf carved into its southwest
        FillRect(land, 76, 16, 118, 76);
        CarveRect(land, 86, 44, 108, 66);
        CarveRect(land, 75, 51, 87, 58);

        // Offshore island east of eastern continent creating an island-channel strait (cycle)
        FillRect(land, 121, 32, 131, 56);

        // Tiny 2x2 micro-islet in open southern water
        FillRect(land, 58, 84, 60, 86);

        return new MapMask(144, 96, land);
    }

    private static void FillRect(HashSet<GridPoint> land, int x0, int y0, int x1, int y1)
    {
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
                land.Add(new GridPoint(x, y));
        }
    }

    private static void CarveRect(HashSet<GridPoint> land, int x0, int y0, int x1, int y1)
    {
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
                land.Remove(new GridPoint(x, y));
        }
    }

    private sealed class InMemoryMaskSource(MapMask worldMask) : IMapMaskSource
    {
        public MapMask GetMask(GridWindow window) => worldMask.Crop(window);
    }
}
