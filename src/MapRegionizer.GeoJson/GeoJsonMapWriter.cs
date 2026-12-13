#pragma warning disable CS0618

using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Exports vector layers of a <see cref="GeneratedMap"/> (regions, landmasses, water bodies, and maritime zones)
/// to GeoJSON strings or files, transforming geometries according to <see cref="MapOutputOptions"/>.
/// </summary>
public static class GeoJsonMapWriter
{
    /// <summary>
    /// Legacy geometry-array export. Coordinates are explicitly canonical
    /// GridMapUnits; callers that need a CRS-labelled GeoJSON document must
    /// use the overload accepting <see cref="MapOutputOptions"/>.
    /// </summary>
    [Obsolete("Use the overload accepting MapOutputOptions to select and label an output coordinate system.")]
    public static string WriteRegions(GeneratedMap map) => Serialize(map.Regions.Select(r => r.Shape));

    /// <summary>
    /// Serializes <see cref="GeneratedMap.Regions"/> as a CRS-labelled GeoJSON <c>FeatureCollection</c> transformed
    /// using <paramref name="options"/>.
    /// </summary>
    /// <param name="map">The generated map containing regions.</param>
    /// <param name="options">Output coordinate system, projection, and antimeridian policy.</param>
    /// <returns>The serialized GeoJSON string.</returns>
    public static string WriteRegions(GeneratedMap map, MapOutputOptions options) =>
        SerializeWithSpatialReference(map, map.Regions.Select(r => r.Shape), options);

    /// <summary>Legacy canonical GridMapUnits geometry-array export.</summary>
    [Obsolete("Use the overload accepting MapOutputOptions to select and label an output coordinate system.")]
    public static string WriteLandmasses(GeneratedMap map) => Serialize(map.Landmasses.Select(l => l.Shape));

    /// <summary>
    /// Serializes <see cref="GeneratedMap.Landmasses"/> as a CRS-labelled GeoJSON <c>FeatureCollection</c> transformed
    /// using <paramref name="options"/>.
    /// </summary>
    /// <param name="map">The generated map containing landmasses.</param>
    /// <param name="options">Output coordinate system, projection, and antimeridian policy.</param>
    /// <returns>The serialized GeoJSON string.</returns>
    public static string WriteLandmasses(GeneratedMap map, MapOutputOptions options) =>
        SerializeWithSpatialReference(map, map.Landmasses.Select(l => l.Shape), options);

    /// <summary>Legacy canonical GridMapUnits geometry-array export.</summary>
    [Obsolete("Use the overload accepting MapOutputOptions to select and label an output coordinate system.")]
    public static string WriteWaterBodies(GeneratedMap map) => Serialize(map.WaterBodies.Select(w => w.Shape));

    /// <summary>
    /// Serializes <see cref="GeneratedMap.WaterBodies"/> as a CRS-labelled GeoJSON <c>FeatureCollection</c>
    /// transformed using <paramref name="options"/>.
    /// </summary>
    /// <param name="map">The generated map containing water bodies.</param>
    /// <param name="options">Output coordinate system, projection, and antimeridian policy.</param>
    /// <returns>The serialized GeoJSON string.</returns>
    public static string WriteWaterBodies(GeneratedMap map, MapOutputOptions options) =>
        SerializeWithSpatialReference(map, map.WaterBodies.Select(w => w.Shape), options);

    /// <summary>
    /// Serializes <see cref="GeneratedMap.MaritimeZones"/> as a GeoJSON <c>FeatureCollection</c> via
    /// <see cref="MaritimeZoneJsonWriter"/>.
    /// </summary>
    /// <param name="map">The generated map with maritime zones populated.</param>
    /// <param name="options">Optional output coordinate system and projection settings.</param>
    /// <returns>The serialized GeoJSON string.</returns>
    public static string WriteMaritimeZones(GeneratedMap map, MapOutputOptions? options = null) =>
        MaritimeZoneJsonWriter.Write(map, options);

    /// <summary>Legacy canonical GridMapUnits export of regions to <paramref name="filePath"/>.</summary>
    [Obsolete("Use the overload accepting MapOutputOptions to select and label an output coordinate system.")]
    public static void WriteRegionsToFile(GeneratedMap map, string filePath) => File.WriteAllText(filePath, WriteRegions(map));

    /// <summary>Writes <see cref="GeneratedMap.Regions"/> as a CRS-labelled GeoJSON file.</summary>
    public static void WriteRegionsToFile(GeneratedMap map, string filePath, MapOutputOptions options) =>
        File.WriteAllText(filePath, WriteRegions(map, options));

    /// <summary>Legacy canonical GridMapUnits export of landmasses to <paramref name="filePath"/>.</summary>
    [Obsolete("Use the overload accepting MapOutputOptions to select and label an output coordinate system.")]
    public static void WriteLandmassesToFile(GeneratedMap map, string filePath) => File.WriteAllText(filePath, WriteLandmasses(map));

    /// <summary>Writes <see cref="GeneratedMap.Landmasses"/> as a CRS-labelled GeoJSON file.</summary>
    public static void WriteLandmassesToFile(GeneratedMap map, string filePath, MapOutputOptions options) =>
        File.WriteAllText(filePath, WriteLandmasses(map, options));

    /// <summary>Legacy canonical GridMapUnits export of water bodies to <paramref name="filePath"/>.</summary>
    [Obsolete("Use the overload accepting MapOutputOptions to select and label an output coordinate system.")]
    public static void WriteWaterBodiesToFile(GeneratedMap map, string filePath) => File.WriteAllText(filePath, WriteWaterBodies(map));

    /// <summary>Writes <see cref="GeneratedMap.WaterBodies"/> as a CRS-labelled GeoJSON file.</summary>
    public static void WriteWaterBodiesToFile(GeneratedMap map, string filePath, MapOutputOptions options) =>
        File.WriteAllText(filePath, WriteWaterBodies(map, options));

    /// <summary>Writes <see cref="GeneratedMap.MaritimeZones"/> as a GeoJSON file.</summary>
    public static void WriteMaritimeZonesToFile(GeneratedMap map, string filePath, MapOutputOptions? options = null) =>
        MaritimeZoneJsonWriter.WriteToFile(map, filePath, options);

    private static string SerializeWithSpatialReference(
        GeneratedMap map,
        IEnumerable<Geometry> geometries,
        MapOutputOptions options)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var reference = map.SpatialReference ?? CreateLegacyReference(map);
        var transformer = new MapCoordinateTransformer(reference, options);
        var features = geometries.Select(geometry =>
        {
            var transformed = transformer.Transform(geometry);
            return new JObject
            {
                ["type"] = "Feature",
                ["properties"] = new JObject(),
                ["geometry"] = JToken.Parse(SerializeSingle(transformed))
            };
        }).ToArray();

        var document = new JObject
        {
            ["type"] = "FeatureCollection",
            ["features"] = new JArray(features),
            ["spatialReference"] = SpatialReferenceJson(reference, options)
        };
        return document.ToString(Formatting.None);
    }

    private static string SerializeSingle(Geometry geometry)
    {
        var serializer = GeoJsonSerializer.Create();
        using var stringWriter = new StringWriter();
        using var jsonWriter = new JsonTextWriter(stringWriter);
        serializer.Serialize(jsonWriter, geometry);
        return stringWriter.ToString();
    }

    private static JObject SpatialReferenceJson(MapSpatialReference reference, MapOutputOptions options) =>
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
            ["projection"] = ProjectionName(options),
            ["latitudeOverflowPolicy"] = options.LatitudeOverflowPolicy.ToString(),
            ["antimeridianPolicy"] = options.AntimeridianPolicy.ToString(),
            ["effectiveAntimeridianPolicy"] = EffectiveAntimeridianPolicy(options).ToString(),
            ["adaptiveDensification"] = options.EnableAdaptiveDensification,
            ["projectionErrorTolerance"] = options.ProjectionErrorTolerance,
            ["maxDensificationDepth"] = options.MaxDensificationDepth,
            ["minDensificationSegmentLength"] = options.MinDensificationSegmentLength
        };

    private static string ProjectionName(MapOutputOptions options) =>
        options.CoordinateSystem is OutputCoordinateSystem.WebMercator or OutputCoordinateSystem.WebMercator3857
            ? nameof(OutputCoordinateSystem.WebMercator3857)
            : options.CoordinateSystem.ToString();

    private static AntimeridianOutputPolicy EffectiveAntimeridianPolicy(MapOutputOptions options) =>
        options.AntimeridianPolicy == AntimeridianOutputPolicy.Auto
            ? options.CoordinateSystem is OutputCoordinateSystem.WebMercator or OutputCoordinateSystem.WebMercator3857
                ? AntimeridianOutputPolicy.Split
                : AntimeridianOutputPolicy.Unwrap
            : options.AntimeridianPolicy;

    /// <summary>
    /// Compatibility spatial reference used when a generated map predates the
    /// canonical descriptor. Shared with other serialization adapters so all
    /// formats materialize the same historical semantics.
    /// </summary>
    internal static MapSpatialReference CreateLegacyReference(GeneratedMap map)
    {
        var width = map.Elevation?.Width ?? map.Climate?.Width ?? map.Hydrology?.Width ??
            (int)Math.Round(map.Bounds.Width / map.Bounds.UnitsPerCell);
        var height = map.Elevation?.Height ?? map.Climate?.Height ?? map.Hydrology?.Height ??
            (int)Math.Round(map.Bounds.Height / map.Bounds.UnitsPerCell);
        return new MapSpatialReference
        {
            GridWidth = Math.Max(1, width),
            GridHeight = Math.Max(1, height),
            UnitsPerCell = map.Bounds.UnitsPerCell,
            WorldModel = WorldModelDescriptor.Spherical(),
            Coverage = MapCoverage.Global(),
            GridMapping = GridMappingKind.Equirectangular,
            Topology = GridTopologyKind.CylindricalX
        };
    }

    private static string Serialize(IEnumerable<Geometry> geometries)
    {
        var serializer = GeoJsonSerializer.Create();
        using var stringWriter = new StringWriter();
        using var jsonWriter = new JsonTextWriter(stringWriter);
        serializer.Serialize(jsonWriter, geometries);
        return stringWriter.ToString();
    }
}
