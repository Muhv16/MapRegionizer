using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MapRegionizer.Core.Domain;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Serializes <see cref="ElevationMap"/> elevation, terrain classification, and optional diagnostic rasters to
/// run-length-encoded JSON.
/// </summary>
/// <remarks>
/// <para>
/// Each raster is encoded row-by-row as comma-separated <c>&lt;code&gt;x&lt;count&gt;</c> runs. In
/// <see cref="ElevationJsonExportMode.Summary"/> mode, <c>ElevationRows</c> are quantized to 10-meter bins; in
/// <see cref="ElevationJsonExportMode.Diagnostic"/> mode, elevation layers use 1-meter bins (with <c>"."</c> for
/// absent water surfaces) and normalized <c>[0, 1]</c> fields are quantized to <c>[0, 1000]</c>.
/// </para>
/// </remarks>
public static class ElevationJsonWriter
{
    /// <summary>
    /// Serializes an <see cref="ElevationMap"/> to JSON.
    /// </summary>
    /// <param name="elevation">The elevation map to serialize.</param>
    /// <param name="options">Optional export mode and formatting settings. Defaults to <see cref="ElevationJsonExportMode.Summary"/>.</param>
    /// <returns>The serialized JSON payload.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="elevation"/> is <see langword="null"/>.</exception>
    public static string Write(ElevationMap elevation, ElevationJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(elevation);
        options ??= new ElevationJsonExportOptions();
        return JsonSerializer.Serialize(ToDto(elevation, options), CreateSerializerOptions(options));
    }

    /// <summary>
    /// Serializes the <see cref="GeneratedMap.Elevation"/> layer of <paramref name="map"/> to JSON.
    /// </summary>
    /// <param name="map">The generated map containing elevation data.</param>
    /// <param name="options">Optional export mode and formatting settings.</param>
    /// <returns>The serialized JSON payload.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.Elevation"/> is <see langword="null"/>.</exception>
    public static string Write(GeneratedMap map, ElevationJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Elevation is null)
            throw new InvalidOperationException("The map does not contain elevation data.");

        return Write(map.Elevation, options);
    }

    /// <summary>
    /// Writes a serialized <see cref="ElevationMap"/> JSON payload to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="elevation">The elevation map to serialize.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional export mode and formatting settings.</param>
    public static void WriteToFile(ElevationMap elevation, string filePath, ElevationJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(elevation, options));

    /// <summary>
    /// Writes the serialized <see cref="GeneratedMap.Elevation"/> JSON payload of <paramref name="map"/> to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="map">The generated map containing elevation data.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional export mode and formatting settings.</param>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.Elevation"/> is <see langword="null"/>.</exception>
    public static void WriteToFile(GeneratedMap map, string filePath, ElevationJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(map, options));

    private static JsonSerializerOptions CreateSerializerOptions(ElevationJsonExportOptions options)
    {
        return new JsonSerializerOptions
        {
            WriteIndented = options.WriteIndented ?? options.Mode == ElevationJsonExportMode.Diagnostic,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };
    }

    private static ElevationMapDto ToDto(ElevationMap elevation, ElevationJsonExportOptions options)
    {
        var diagnostic = options.Mode == ElevationJsonExportMode.Diagnostic;
        return new ElevationMapDto(
            elevation.Width,
            elevation.Height,
            EncodeRows(elevation, elevation.GetElevation, diagnostic ? 1 : 10),
            EncodeZoneRows(elevation),
            EncodeTerrainClassRows(elevation),
            diagnostic ? EncodeRows(elevation, elevation.GetBedElevation, 1) : null,
            diagnostic ? EncodeOptionalRows(elevation, elevation.GetWaterSurface, 1) : null,
            diagnostic ? EncodeRows(elevation, elevation.GetBaseElevation, 1) : null,
            diagnostic ? EncodeRows(elevation, elevation.GetTectonicElevation, 1) : null,
            diagnostic ? EncodeUnitRows(elevation, elevation.GetRoughness, 1000) : null,
            diagnostic ? EncodeUnitRows(elevation, elevation.GetErosionMask, 1000) : null,
            diagnostic ? EncodeUnitRows(elevation, elevation.GetMountainPassPotential, 1000) : null,
            diagnostic ? EncodeUnitRows(elevation, elevation.GetRidgeContinuity, 1000) : null,
            diagnostic ? EncodeUnitRows(elevation, elevation.GetFoothillInfluence, 1000) : null,
            diagnostic ? EncodeUnitRows(elevation, elevation.GetBasinInfluence, 1000) : null);
    }

    private static IReadOnlyList<string> EncodeRows(ElevationMap elevation, Func<int, int, double> readValue, int binSize)
    {
        var rows = new string[elevation.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < elevation.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = HeightCode(readValue(0, y), binSize);

            for (var x = 1; x < elevation.Width; x++)
            {
                var value = HeightCode(readValue(x, y), binSize);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, elevation.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeUnitRows(ElevationMap elevation, Func<int, int, double> readValue, int multiplier)
    {
        var rows = new string[elevation.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < elevation.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = UnitCode(readValue(0, y), multiplier);

            for (var x = 1; x < elevation.Width; x++)
            {
                var value = UnitCode(readValue(x, y), multiplier);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, elevation.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeOptionalRows(ElevationMap elevation, Func<int, int, double> readValue, int binSize)
    {
        var rows = new string[elevation.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < elevation.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = OptionalHeightCode(readValue(0, y), binSize);

            for (var x = 1; x < elevation.Width; x++)
            {
                var value = OptionalHeightCode(readValue(x, y), binSize);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, elevation.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeZoneRows(ElevationMap elevation)
    {
        var rows = new string[elevation.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < elevation.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = ZoneCode(elevation.GetZone(0, y));

            for (var x = 1; x < elevation.Width; x++)
            {
                var value = ZoneCode(elevation.GetZone(x, y));
                if (value == current)
                    continue;

                AppendRun(sb, current.ToString(), x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current.ToString(), elevation.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeTerrainClassRows(ElevationMap elevation)
    {
        var rows = new string[elevation.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < elevation.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = TerrainClassCode(elevation.GetTerrainClass(0, y));

            for (var x = 1; x < elevation.Width; x++)
            {
                var value = TerrainClassCode(elevation.GetTerrainClass(x, y));
                if (value == current)
                    continue;

                AppendRun(sb, current.ToString(), x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current.ToString(), elevation.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static void AppendRun(StringBuilder sb, string value, int length)
    {
        if (sb.Length > 0)
            sb.Append(',');

        sb.Append(value).Append('x').Append(length);
    }

    private static string HeightCode(double value, int binSize)
    {
        var bin = (int)Math.Round(value / Math.Max(1, binSize));
        return bin.ToString(CultureInfo.InvariantCulture);
    }

    private static string OptionalHeightCode(double value, int binSize) =>
        double.IsNaN(value) ? "." : HeightCode(value, binSize);

    private static string UnitCode(double value, int multiplier)
    {
        var bin = (int)Math.Round(Math.Clamp(value, 0, 1) * multiplier);
        return bin.ToString(CultureInfo.InvariantCulture);
    }

    private static char ZoneCode(ElevationZoneKind zone) => zone switch
    {
        ElevationZoneKind.DeepOcean => 'D',
        ElevationZoneKind.ShelfSea => 'S',
        ElevationZoneKind.CoastalLowland => 'C',
        ElevationZoneKind.Lowland => 'L',
        ElevationZoneKind.Highland => 'H',
        ElevationZoneKind.Mountain => 'M',
        ElevationZoneKind.IceCapCandidate => 'I',
        _ => '?'
    };

    private static char TerrainClassCode(TerrainClassKind terrainClass) => terrainClass switch
    {
        TerrainClassKind.Ocean => 'O',
        TerrainClassKind.ShelfSea => 'S',
        TerrainClassKind.DeepChannel => 'C',
        TerrainClassKind.ShallowBank => 'K',
        TerrainClassKind.AbyssalBasin => 'Y',
        TerrainClassKind.SubmarineRidge => 'R',
        TerrainClassKind.Trench => 'N',
        TerrainClassKind.StraitDepth => 'Z',
        TerrainClassKind.InlandSeaDepth => 'W',
        TerrainClassKind.Beach => 'B',
        TerrainClassKind.CoastalPlain => 'L',
        TerrainClassKind.AlluvialPlain => 'A',
        TerrainClassKind.InteriorLowland => 'I',
        TerrainClassKind.SedimentaryBasin => 'E',
        TerrainClassKind.DryBasin => 'D',
        TerrainClassKind.DeltaCandidate => 'T',
        TerrainClassKind.DesertPlateauCandidate => 'P',
        TerrainClassKind.Highland => 'H',
        TerrainClassKind.Mountain => 'M',
        _ => '?'
    };

    private sealed record ElevationMapDto(
        int Width,
        int Height,
        IReadOnlyList<string> ElevationRows,
        IReadOnlyList<string> ZoneRows,
        IReadOnlyList<string> TerrainClassRows,
        IReadOnlyList<string>? BedElevationRows,
        IReadOnlyList<string>? WaterSurfaceRows,
        IReadOnlyList<string>? BaseElevationRows,
        IReadOnlyList<string>? TectonicElevationRows,
        IReadOnlyList<string>? RoughnessRows,
        IReadOnlyList<string>? ErosionMaskRows,
        IReadOnlyList<string>? MountainPassPotentialRows,
        IReadOnlyList<string>? RidgeContinuityRows,
        IReadOnlyList<string>? FoothillInfluenceRows,
        IReadOnlyList<string>? BasinInfluenceRows);
}

/// <summary>
/// Options controlling <see cref="ElevationJsonWriter"/> output detail and formatting.
/// </summary>
public sealed class ElevationJsonExportOptions
{
    /// <summary>Controls whether only summary elevation rasters or all diagnostic fields are exported (default: <see cref="ElevationJsonExportMode.Summary"/>).</summary>
    public ElevationJsonExportMode Mode { get; init; } = ElevationJsonExportMode.Summary;
    /// <summary>Overrides JSON indentation; when <see langword="null"/>, output is indented only in <see cref="ElevationJsonExportMode.Diagnostic"/> mode.</summary>
    public bool? WriteIndented { get; init; }
}

/// <summary>
/// Detail level for <see cref="ElevationJsonWriter"/> exports.
/// </summary>
public enum ElevationJsonExportMode
{
    /// <summary>Compact export with 10-meter quantized elevation, zone, and terrain-class rasters.</summary>
    Summary,
    /// <summary>Full diagnostic export with 1-meter elevation layers, bed/water surfaces, roughness, erosion, and influence rasters.</summary>
    Diagnostic
}
