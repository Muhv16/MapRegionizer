using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Serializes <see cref="GeneratedMap.MaritimeZones"/> to a GeoJSON <c>FeatureCollection</c> with inter-zone
/// connectivity graphs and spatial reference metadata.
/// </summary>
/// <remarks>
/// <para>
/// Each zone feature carries <c>zoneId</c>, <c>layer</c> (<c>"OceanBasin"</c> or <c>"MaritimeFeature"</c>),
/// <c>kind</c>, parent/connected ocean references, geometry metrics, transformed <c>labelPoint</c>, and
/// <c>neighborIds</c>. Top-level <c>oceanConnections</c>, <c>connections</c>, and <c>spatialReference</c>
/// properties describe maritime graph topology and the applied <see cref="MapOutputOptions"/> projection.
/// </para>
/// </remarks>
public static class MaritimeZoneJsonWriter
{
    /// <summary>
    /// Serializes the maritime zones of <paramref name="map"/> to a GeoJSON <c>FeatureCollection</c> string.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.MaritimeZones"/> populated.</param>
    /// <param name="options">Optional output coordinate system, projection, and antimeridian settings.</param>
    /// <returns>A compact GeoJSON string.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.MaritimeZones"/> is <see langword="null"/>.</exception>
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

    /// <summary>
    /// Writes the serialized maritime zones GeoJSON of <paramref name="map"/> to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.MaritimeZones"/> populated.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional output coordinate system, projection, and antimeridian settings.</param>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.MaritimeZones"/> is <see langword="null"/>.</exception>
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
