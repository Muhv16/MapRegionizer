using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MapRegionizer.GeoJson;

public static class MaritimeZoneJsonWriter
{
    public static string Write(GeneratedMap map, MapOutputOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.MaritimeZones is null)
            throw new InvalidOperationException("The map does not contain maritime zone data.");

        options ??= new MapOutputOptions();
        options.Validate();

        var reference = map.SpatialReference ?? GeoJsonMapWriter.CreateLegacyReference(map);
        var transformer = new MapCoordinateTransformer(reference, options);
        var maritime = map.MaritimeZones;

        var features = new JArray();
        foreach (var zone in maritime.Zones)
        {
            var transformedGeometry = transformer.Transform(zone.Shape);
            var transformedLabel = transformer.Transform(zone.LabelPoint);
            var layer = zone.Kind == MaritimeZoneKind.Ocean ? "OceanBasin" : "MaritimeFeature";

            var properties = new JObject
            {
                ["zoneId"] = zone.Id.Value,
                ["layer"] = layer,
                ["kind"] = zone.Kind.ToString(),
                ["parentOceanId"] = zone.ParentOceanId?.Value,
                ["parentSeaId"] = zone.ParentSeaId?.Value,
                ["connectedOceanIds"] = new JArray(zone.EffectiveConnectedOceanIds.Select(id => id.Value)),
                ["waterBodyId"] = zone.WaterBodyId?.Value,
                ["cellCount"] = zone.CellCount,
                ["areaRatio"] = Math.Round(zone.AreaRatio, 6),
                ["maxClearanceCells"] = Math.Round(zone.MaxClearanceCells, 3),
                ["meanEnclosure"] = Math.Round(zone.MeanEnclosure, 4),
                ["wrapsCylindricalSeam"] = zone.WrapsCylindricalSeam,
                ["labelPoint"] = new JArray(
                    Math.Round(transformedLabel.X, 6),
                    Math.Round(transformedLabel.Y, 6)),
                ["neighborIds"] = new JArray(zone.NeighborIds.Select(n => n.Value))
            };

            features.Add(new JObject
            {
                ["type"] = "Feature",
                ["properties"] = properties,
                ["geometry"] = JToken.Parse(SerializeSingle(transformedGeometry))
            });
        }

        var oceanConnections = SerializeConnections(maritime.OceanConnections);
        var connections = SerializeConnections(maritime.Connections);

        var document = new JObject
        {
            ["type"] = "FeatureCollection",
            ["features"] = features,
            ["oceanConnections"] = oceanConnections,
            ["connections"] = connections,
            ["spatialReference"] = BuildSpatialReferenceJson(reference, options)
        };

        return document.ToString(Formatting.None);
    }

    public static void WriteToFile(GeneratedMap map, string filePath, MapOutputOptions? options = null) =>
        File.WriteAllText(filePath, Write(map, options));

    private static JArray SerializeConnections(IReadOnlyList<MaritimeZoneConnection> list)
    {
        var array = new JArray();
        foreach (var conn in list)
        {
            array.Add(new JObject
            {
                ["zoneA"] = conn.ZoneA.Value,
                ["zoneB"] = conn.ZoneB.Value,
                ["boundaryKind"] = conn.BoundaryKind.ToString(),
                ["throatWidthCells"] = Math.Round(conn.ThroatWidthCells, 3),
                ["wrapsCylindricalSeam"] = conn.WrapsCylindricalSeam
            });
        }

        return array;
    }

    private static string SerializeSingle(Geometry geometry)
    {
        var serializer = GeoJsonSerializer.Create();
        using var stringWriter = new StringWriter();
        using var jsonWriter = new JsonTextWriter(stringWriter);
        serializer.Serialize(jsonWriter, geometry);
        return stringWriter.ToString();
    }

    private static JObject BuildSpatialReferenceJson(MapSpatialReference reference, MapOutputOptions options) =>
        new()
        {
            ["gridWidth"] = reference.GridWidth,
            ["gridHeight"] = reference.GridHeight,
            ["unitsPerCell"] = reference.UnitsPerCell,
            ["worldModel"] = new JObject
            {
                ["kind"] = reference.WorldModel.Kind.ToString(),
                ["planetRadius"] = reference.WorldModel.PlanetRadius,
                ["planetRadiusUnit"] = reference.WorldModel.PlanetRadiusUnit.ToString()
            },
            ["coverage"] = new JObject
            {
                ["kind"] = reference.Coverage.Kind.ToString(),
                ["southLatitude"] = reference.Coverage.SouthLatitude,
                ["northLatitude"] = reference.Coverage.NorthLatitude,
                ["longitudeStart"] = reference.Longitude.StartLongitudeDegrees,
                ["longitudeSpan"] = reference.Longitude.SpanDegrees,
                ["longitudeEnd"] = reference.Longitude.EndLongitudeDegrees,
                ["crossesAntimeridian"] = reference.Longitude.CrossesAntimeridian
            },
            ["gridMapping"] = reference.GridMapping.ToString(),
            ["topology"] = reference.Topology.ToString(),
            ["canonicalCoordinates"] = reference.CanonicalCoordinates.ToString(),
            ["preserveProjectedCellAspectRatio"] = reference.PreserveProjectedCellAspectRatio,
            ["legacyCompatibility"] = reference.LegacyCompatibility.ToString(),
            ["outputCoordinates"] = options.CoordinateSystem.ToString(),
            ["projection"] = options.CoordinateSystem is OutputCoordinateSystem.WebMercator or OutputCoordinateSystem.WebMercator3857
                ? nameof(OutputCoordinateSystem.WebMercator3857)
                : options.CoordinateSystem.ToString(),
            ["latitudeOverflowPolicy"] = options.LatitudeOverflowPolicy.ToString(),
            ["antimeridianPolicy"] = options.AntimeridianPolicy.ToString(),
            ["effectiveAntimeridianPolicy"] = (options.AntimeridianPolicy == AntimeridianOutputPolicy.Auto
                ? options.CoordinateSystem is OutputCoordinateSystem.WebMercator or OutputCoordinateSystem.WebMercator3857
                    ? AntimeridianOutputPolicy.Split
                    : AntimeridianOutputPolicy.Unwrap
                : options.AntimeridianPolicy).ToString(),
            ["adaptiveDensification"] = options.EnableAdaptiveDensification,
            ["projectionErrorTolerance"] = options.ProjectionErrorTolerance,
            ["maxDensificationDepth"] = options.MaxDensificationDepth,
            ["minDensificationSegmentLength"] = options.MinDensificationSegmentLength
        };
}
