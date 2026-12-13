using System.Text.Json;
using System.Text.Json.Serialization;
using MapRegionizer.Core.Domain;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Serializes inland lake and inland sea metadata from a <see cref="WaterSurfaceMap"/> to JSON.
/// </summary>
/// <remarks>
/// Exports water bodies whose <see cref="WaterBodySurface.Kind"/> is <see cref="WaterBodyKind.InlandLake"/> or
/// <see cref="WaterBodyKind.InlandSea"/>, ordered deterministically by water body ID, including surface/spill
/// elevations, maximum depth, shoreline relief, and tectonic/volcanic influence scores.
/// </remarks>
public static class LakeJsonWriter
{
    /// <summary>
    /// Serializes lake entries from <paramref name="waterSurfaces"/> to JSON.
    /// </summary>
    /// <param name="waterSurfaces">The water surface map containing lake measurements.</param>
    /// <param name="options">Optional filtering and indentation settings.</param>
    /// <returns>The serialized JSON payload.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="waterSurfaces"/> is <see langword="null"/>.</exception>
    public static string Write(WaterSurfaceMap waterSurfaces, LakeJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(waterSurfaces);
        options ??= new LakeJsonExportOptions();
        return JsonSerializer.Serialize(ToDto(waterSurfaces, options), CreateSerializerOptions(options));
    }

    /// <summary>
    /// Serializes lake entries from <see cref="GeneratedMap.WaterSurfaces"/> (or <see cref="ElevationMap.WaterSurfaces"/>) to JSON.
    /// </summary>
    /// <param name="map">The generated map containing water surface data.</param>
    /// <param name="options">Optional filtering and indentation settings.</param>
    /// <returns>The serialized JSON payload.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when neither <see cref="GeneratedMap.WaterSurfaces"/> nor <see cref="ElevationMap.WaterSurfaces"/> is populated.</exception>
    public static string Write(GeneratedMap map, LakeJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var waterSurfaces = map.WaterSurfaces ?? map.Elevation?.WaterSurfaces;
        if (waterSurfaces is null)
            throw new InvalidOperationException("The map does not contain lake surface data.");

        return Write(waterSurfaces, options);
    }

    /// <summary>
    /// Writes serialized lake metadata from <paramref name="waterSurfaces"/> to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="waterSurfaces">The water surface map containing lake measurements.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional filtering and indentation settings.</param>
    public static void WriteToFile(WaterSurfaceMap waterSurfaces, string filePath, LakeJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(waterSurfaces, options));

    /// <summary>
    /// Writes serialized lake metadata from <paramref name="map"/> to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="map">The generated map containing water surface data.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional filtering and indentation settings.</param>
    /// <exception cref="InvalidOperationException">Thrown when the map contains no lake surface data.</exception>
    public static void WriteToFile(GeneratedMap map, string filePath, LakeJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(map, options));

    private static JsonSerializerOptions CreateSerializerOptions(LakeJsonExportOptions options) =>
        new()
        {
            WriteIndented = options.WriteIndented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

    private static LakeMapDto ToDto(WaterSurfaceMap waterSurfaces, LakeJsonExportOptions options)
    {
        var lakes = waterSurfaces.Bodies
            .Where(body => body.Kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea)
            .Where(body => options.IncludeUnclassified || body.LakeOrigin.HasValue)
            .OrderBy(body => body.Id.Value)
            .Select(ToLakeDto)
            .ToList();

        return new LakeMapDto(waterSurfaces.Width, waterSurfaces.Height, lakes);
    }

    private static LakeDto ToLakeDto(WaterBodySurface body)
    {
        var centroid = body.Centroid;
        return new LakeDto(
            body.Id.Value,
            body.Kind,
            body.CellCount,
            centroid?.X,
            centroid?.Y,
            body.LakeLocation,
            body.LakeOrigin,
            body.LakeProfile,
            Math.Round(body.SurfaceElevationMeters, 2),
            Math.Round(body.SpillElevationMeters, 2),
            Math.Round(body.MarginMeters, 2),
            Math.Round(body.MaxDepthMeters, 2),
            body.ShorelineCellCount,
            Math.Round(body.MeanShorelineElevationMeters, 2),
            Math.Round(body.ShorelineReliefMeters, 2),
            Math.Round(body.TectonicInfluence, 3),
            Math.Round(body.VolcanicInfluence, 3));
    }

    private sealed record LakeMapDto(int Width, int Height, IReadOnlyList<LakeDto> Lakes);

    private sealed record LakeDto(
        int Id,
        WaterBodyKind Kind,
        int CellCount,
        int? CentroidX,
        int? CentroidY,
        LakeLocationKind? Location,
        LakeOriginKind? Origin,
        LakeProfileKind? Profile,
        double SurfaceElevationMeters,
        double SpillElevationMeters,
        double MarginMeters,
        double MaxDepthMeters,
        int ShorelineCellCount,
        double MeanShorelineElevationMeters,
        double ShorelineReliefMeters,
        double TectonicInfluence,
        double VolcanicInfluence);
}

/// <summary>
/// Options controlling <see cref="LakeJsonWriter"/> filtering and formatting.
/// </summary>
public sealed class LakeJsonExportOptions
{
    /// <summary>Whether to format the JSON output with indentation (default: <see langword="true"/>).</summary>
    public bool WriteIndented { get; init; } = true;
    /// <summary>Whether to include inland lakes/seas that do not have a classified <see cref="WaterBodySurface.LakeOrigin"/>.</summary>
    public bool IncludeUnclassified { get; init; }
}
