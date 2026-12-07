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
    public void SyntheticWorldClassifiesOceansSeasGulfsStraitsAndValidPolygons()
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

        Assert.Contains(maritime.Zones, z => z.Kind == MaritimeZoneKind.Ocean);
        Assert.Contains(maritime.Zones, z => z.Kind == MaritimeZoneKind.Strait);
        Assert.Contains(maritime.Zones, z => z.Kind is MaritimeZoneKind.Gulf or MaritimeZoneKind.Sea);
        Assert.NotEmpty(maritime.Connections);

        // Verify 100% coverage of oceanic cells and 0% coverage of land and inland water.
        var assignedCells = 0;
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var isOceanic = topology.IsOceanicWater(x, y);
                var zoneId = maritime.GetZoneId(x, y);
                if (isOceanic)
                {
                    Assert.NotNull(zoneId);
                    Assert.NotNull(maritime.GetZone(zoneId.Value));
                    assignedCells++;
                }
                else
                {
                    Assert.Null(zoneId);
                }
            }
        }

        Assert.Equal(assignedCells, maritime.Zones.Sum(z => z.CellCount));

        // Verify inland lake inside western continent was excluded.
        Assert.True(topology.IsInlandWater(24, 34));
        Assert.Null(maritime.GetZoneId(24, 34));

        // Verify vector polygon validity and non-overlapping geometry.
        foreach (var zone in maritime.Zones)
        {
            Assert.False(zone.Shape.IsEmpty);
            Assert.True(zone.Shape.IsValid, $"Maritime zone {zone.Id.Value} ({zone.Kind}) has invalid geometry.");
            Assert.True(zone.Shape.Area > 0.5);
            Assert.NotEmpty(zone.EnumeratePolygons());
        }

        for (var i = 0; i < maritime.Zones.Count; i++)
        {
            for (var j = i + 1; j < maritime.Zones.Count; j++)
            {
                var overlap = maritime.Zones[i].Shape.Intersection(maritime.Zones[j].Shape);
                Assert.True(
                    overlap.Area <= 1e-2,
                    $"Maritime zones {maritime.Zones[i].Id.Value} and {maritime.Zones[j].Id.Value} overlap by {overlap.Area}.");
            }
        }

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
        // Central vertical continent spanning full height except small polar gaps, plus a wide open ocean wrapping X.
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
        var leftEdgeId = maritime.GetZoneId(0, 32);
        var rightEdgeId = maritime.GetZoneId(95, 32);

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
        // Full-height central barrier splitting the regional water into completely separate west and east basins.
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
        var westId = maritime.GetZoneId(10, 32);
        var eastId = maritime.GetZoneId(85, 32);

        Assert.NotNull(westId);
        Assert.NotNull(eastId);
        Assert.NotEqual(westId, eastId);
        Assert.All(maritime.Zones, z => Assert.False(z.WrapsCylindricalSeam));
    }

    [Fact]
    public void DeepDeadEndBayIsClassifiedAsGulfRatherThanStrait()
    {
        var land = new HashSet<GridPoint>();
        // Large continent with a deep C-shaped bay indented into its eastern side.
        FillRect(land, 20, 12, 92, 68);
        // Carve interior bay cavity and narrower mouth opening east to the open ocean.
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
                GulfMaxAreaRatio = 0.15
            }
        };

        var session = MapGenerationSession.Create(MapGenerationRequest.Isolated(new RequestedDomain(mask.Window), mask, options));
        session.RunUntil(MapDataKeys.MaritimeZones);

        var maritime = session.MaritimeZones!;
        var bayCenterId = maritime.GetZoneId(66, 40);
        Assert.NotNull(bayCenterId);

        var bayZone = maritime.GetZone(bayCenterId!.Value)!;
        Assert.Equal(MaritimeZoneKind.Gulf, bayZone.Kind);

        var openOceanId = maritime.GetZoneId(5, 40);
        Assert.NotNull(openOceanId);
        Assert.NotEqual(bayCenterId, openOceanId);
        Assert.Equal(MaritimeZoneKind.Ocean, maritime.GetZone(openOceanId!.Value)!.Kind);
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
        Assert.True(mapA.MaritimeZones!.ZoneIdsSpan.SequenceEqual(mapB.MaritimeZones!.ZoneIdsSpan));
        Assert.True(mapA.MaritimeZones.ZoneKindsSpan.SequenceEqual(mapB.MaritimeZones.ZoneKindsSpan));
        Assert.Equal(mapA.MaritimeZones.Connections, mapB.MaritimeZones.Connections);

        var geoJsonGrid = MaritimeZoneJsonWriter.Write(mapA, new MapOutputOptions { CoordinateSystem = OutputCoordinateSystem.GridMapUnits });
        var geoJsonGridB = MaritimeZoneJsonWriter.Write(mapB, new MapOutputOptions { CoordinateSystem = OutputCoordinateSystem.GridMapUnits });
        Assert.Equal(geoJsonGrid, geoJsonGridB);

        using (var doc = JsonDocument.Parse(geoJsonGrid))
        {
            Assert.Equal("FeatureCollection", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(mapA.MaritimeZones.Zones.Count, doc.RootElement.GetProperty("features").GetArrayLength());
            Assert.Equal(mapA.MaritimeZones.Connections.Count, doc.RootElement.GetProperty("connections").GetArrayLength());
            Assert.True(doc.RootElement.TryGetProperty("spatialReference", out _));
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
        Assert.NotEmpty(cropped.Zones);

        foreach (var zone in cropped.Zones)
        {
            Assert.True(zone.Shape.IsValid);
            var env = zone.Shape.EnvelopeInternal;
            Assert.True(env.MinX >= -1e-6 && env.MaxX <= requested.Width + 1e-6);
            Assert.True(env.MinY >= -1e-6 && env.MaxY <= requested.Height + 1e-6);
        }
    }

    [Fact]
    public void InvalidMaritimeOptionsThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { MaxStraitWidthRatio = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { BasinMergeConstrictionRatio = 1.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { SameLandmassStraitDetourRatio = 1.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaritimeZoneGenerationOptions { MaxAnalysisDimension = -1 }.Validate());
    }

    private static MapMask BuildSyntheticMaritimeMask()
    {
        // 144x96 world with:
        // - Western continent (x=14..46, y=16..74) containing an inland lake (x=21..28, y=30..38)
        // - Eastern continent (x=76..118, y=14..78) with a narrow strait at y=42..46? No, strait between continents & islands:
        // - Central peninsula / island chain separating a semi-enclosed sea from the northern ocean
        // - Offshore island creating a narrow island-channel strait (cycle)
        // - Deep gulf carved into eastern continent
        var land = new HashSet<GridPoint>();

        // Western continent
        FillRect(land, 14, 16, 46, 74);
        // Inland lake inside western continent
        CarveRect(land, 21, 30, 28, 39);

        // Island chain across the north between western and eastern continents (leaving narrow 3-4 cell straits)
        FillRect(land, 50, 18, 60, 25);
        FillRect(land, 64, 18, 72, 25);

        // Eastern continent
        FillRect(land, 76, 16, 118, 76);
        // Deep gulf carved into the south-west of eastern continent
        CarveRect(land, 86, 44, 108, 66);
        CarveRect(land, 75, 51, 87, 58);

        // Offshore island east of eastern continent creating a 3-cell strait channel (cycle)
        FillRect(land, 121, 32, 131, 56);

        // Tiny 2x2 micro-islet in open southern water (should be ignored as a macro barrier)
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
