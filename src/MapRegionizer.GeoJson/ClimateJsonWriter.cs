using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MapRegionizer.Core.Domain;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Serializes <see cref="ClimateMap"/> raster fields and aggregate statistics to a compact run-length-encoded JSON format.
/// </summary>
/// <remarks>
/// <para>
/// Each raster layer is serialized as an array of row strings (<c>Height</c> rows from top to bottom) using
/// comma-separated <c>&lt;code&gt;x&lt;count&gt;</c> runs. Normalized <c>[0, 1]</c> fields are quantized to integers in
/// <c>[0, 1000]</c>, while temperatures are rounded to integer degrees Celsius.
/// </para>
/// <para>
/// <see cref="ClimateJsonExportMode.Summary"/> emits core classification, temperature, moisture, habitability, and
/// agricultural fields; <see cref="ClimateJsonExportMode.Diagnostic"/> additionally includes seasonal temperatures,
/// precipitation, rain shadow, monsoon, river-valley, wetland, snow, mountain, ice, and optional ore-forming
/// (chemical weathering, evaporite potential, coastal upwelling) fields.
/// </para>
/// </remarks>
public static class ClimateJsonWriter
{
    /// <summary>
    /// Serializes a <see cref="ClimateMap"/> to JSON.
    /// </summary>
    /// <param name="climate">The climate map to serialize.</param>
    /// <param name="options">Optional export mode and formatting settings. Defaults to <see cref="ClimateJsonExportMode.Summary"/>.</param>
    /// <returns>The serialized JSON payload.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="climate"/> is <see langword="null"/>.</exception>
    public static string Write(ClimateMap climate, ClimateJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(climate);
        options ??= new ClimateJsonExportOptions();
        return JsonSerializer.Serialize(ToDto(climate, options), CreateSerializerOptions(options));
    }

    /// <summary>
    /// Serializes the <see cref="GeneratedMap.Climate"/> layer of <paramref name="map"/> to JSON.
    /// </summary>
    /// <param name="map">The generated map containing climate data.</param>
    /// <param name="options">Optional export mode and formatting settings.</param>
    /// <returns>The serialized JSON payload.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.Climate"/> is <see langword="null"/>.</exception>
    public static string Write(GeneratedMap map, ClimateJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Climate is null)
            throw new InvalidOperationException("The map does not contain climate data.");

        return Write(map.Climate, options);
    }

    /// <summary>
    /// Writes a serialized <see cref="ClimateMap"/> JSON payload to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="climate">The climate map to serialize.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional export mode and formatting settings.</param>
    public static void WriteToFile(ClimateMap climate, string filePath, ClimateJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(climate, options));

    /// <summary>
    /// Writes the serialized <see cref="GeneratedMap.Climate"/> JSON payload of <paramref name="map"/> to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="map">The generated map containing climate data.</param>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="options">Optional export mode and formatting settings.</param>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.Climate"/> is <see langword="null"/>.</exception>
    public static void WriteToFile(GeneratedMap map, string filePath, ClimateJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(map, options));

    private static JsonSerializerOptions CreateSerializerOptions(ClimateJsonExportOptions options) =>
        new()
        {
            WriteIndented = options.WriteIndented ?? options.Mode == ClimateJsonExportMode.Diagnostic,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

    private static ClimateMapDto ToDto(ClimateMap climate, ClimateJsonExportOptions options)
    {
        var diagnostic = options.Mode == ClimateJsonExportMode.Diagnostic;
        var includeOreIndices = diagnostic && climate.HasOreFormingIndices;
        return new ClimateMapDto(
            climate.Width,
            climate.Height,
            BuildSummary(climate),
            EncodeClimateClassRows(climate),
            EncodeBiomeRows(climate),
            EncodeRows(climate, climate.GetMeanAnnualTemperature, 1),
            EncodeUnitRows(climate, climate.GetMoisture, 1000),
            EncodeUnitRows(climate, climate.GetBiomeMoisture, 1000),
            EncodeUnitRows(climate, climate.GetHabitability, 1000),
            EncodeUnitRows(climate, climate.GetAgriculturalPotential, 1000),
            diagnostic ? EncodeRows(climate, climate.GetSummerTemperature, 1) : null,
            diagnostic ? EncodeRows(climate, climate.GetWinterTemperature, 1) : null,
            diagnostic ? EncodeRows(climate, climate.GetSeasonality, 1) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetLatitudeNorm, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetAtmosphericMoisture, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetPrecipitation, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetRainShadow, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetMonsoonInfluence, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetRiverValleyInfluence, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetWetlandInfluence, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetSnowOverlay, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetMountainOverlay, 1000) : null,
            diagnostic ? EncodeUnitRows(climate, climate.GetIceScore, 1000) : null,
            includeOreIndices ? EncodeUnitRows(climate, climate.GetChemicalWeathering, 1000) : null,
            includeOreIndices ? EncodeUnitRows(climate, climate.GetEvaporitePotential, 1000) : null,
            includeOreIndices ? EncodeUnitRows(climate, climate.GetCoastalUpwelling, 1000) : null);
    }

    private static ClimateSummaryDto BuildSummary(ClimateMap climate)
    {
        var biomeCounts = Enum.GetValues<BiomeKind>().ToDictionary(k => k, _ => 0);
        var classCounts = Enum.GetValues<ClimateClassKind>().ToDictionary(k => k, _ => 0);
        var minTemp = double.PositiveInfinity;
        var maxTemp = double.NegativeInfinity;
        var maxIce = 0.0;
        var hasOreIndices = climate.HasOreFormingIndices;
        var maxChem = 0.0;
        var maxEvap = 0.0;
        var maxUpwelling = 0.0;
        var highChemCells = 0;
        var highEvapCells = 0;
        var highUpwellingCells = 0;

        for (var y = 0; y < climate.Height; y++)
        {
            for (var x = 0; x < climate.Width; x++)
            {
                var biome = climate.GetBiome(x, y);
                var climateClass = climate.GetClimateClass(x, y);
                biomeCounts[biome]++;
                classCounts[climateClass]++;
                var temp = climate.GetMeanAnnualTemperature(x, y);
                minTemp = Math.Min(minTemp, temp);
                maxTemp = Math.Max(maxTemp, temp);
                maxIce = Math.Max(maxIce, climate.GetIceScore(x, y));

                if (!hasOreIndices)
                    continue;

                var chem = climate.GetChemicalWeathering(x, y);
                var evap = climate.GetEvaporitePotential(x, y);
                var upw = climate.GetCoastalUpwelling(x, y);
                if (chem > maxChem) maxChem = chem;
                if (evap > maxEvap) maxEvap = evap;
                if (upw > maxUpwelling) maxUpwelling = upw;
                if (chem >= 0.45) highChemCells++;
                if (evap >= 0.45) highEvapCells++;
                if (upw >= 0.45) highUpwellingCells++;
            }
        }

        return new ClimateSummaryDto(
            Math.Round(minTemp, 2),
            Math.Round(maxTemp, 2),
            Math.Round(maxIce, 3),
            biomeCounts.Where(pair => pair.Value > 0).OrderBy(pair => pair.Key.ToString()).ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            classCounts.Where(pair => pair.Value > 0).OrderBy(pair => pair.Key.ToString()).ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            hasOreIndices ? Math.Round(maxChem, 3) : null,
            hasOreIndices ? Math.Round(maxEvap, 3) : null,
            hasOreIndices ? Math.Round(maxUpwelling, 3) : null,
            hasOreIndices ? highChemCells : null,
            hasOreIndices ? highEvapCells : null,
            hasOreIndices ? highUpwellingCells : null);
    }

    private static IReadOnlyList<string> EncodeRows(ClimateMap climate, Func<int, int, double> readValue, int binSize)
    {
        var rows = new string[climate.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < climate.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = Code(readValue(0, y), binSize);

            for (var x = 1; x < climate.Width; x++)
            {
                var value = Code(readValue(x, y), binSize);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, climate.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeUnitRows(ClimateMap climate, Func<int, int, double> readValue, int multiplier)
    {
        var rows = new string[climate.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < climate.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = UnitCode(readValue(0, y), multiplier);

            for (var x = 1; x < climate.Width; x++)
            {
                var value = UnitCode(readValue(x, y), multiplier);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, climate.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeClimateClassRows(ClimateMap climate)
    {
        var rows = new string[climate.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < climate.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = ClimateClassCode(climate.GetClimateClass(0, y));

            for (var x = 1; x < climate.Width; x++)
            {
                var value = ClimateClassCode(climate.GetClimateClass(x, y));
                if (value == current)
                    continue;

                AppendRun(sb, current.ToString(), x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current.ToString(), climate.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeBiomeRows(ClimateMap climate)
    {
        var rows = new string[climate.Height];
        var sb = new StringBuilder();

        for (var y = 0; y < climate.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = BiomeCode(climate.GetBiome(0, y));

            for (var x = 1; x < climate.Width; x++)
            {
                var value = BiomeCode(climate.GetBiome(x, y));
                if (value == current)
                    continue;

                AppendRun(sb, current.ToString(), x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current.ToString(), climate.Width - runStart);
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

    private static string Code(double value, int binSize)
    {
        var bin = (int)Math.Round(value / Math.Max(1, binSize));
        return bin.ToString(CultureInfo.InvariantCulture);
    }

    private static string UnitCode(double value, int multiplier)
    {
        var bin = (int)Math.Round(Math.Clamp(value, 0, 1) * multiplier);
        return bin.ToString(CultureInfo.InvariantCulture);
    }

    private static char ClimateClassCode(ClimateClassKind climateClass) => climateClass switch
    {
        ClimateClassKind.Ocean => 'O',
        ClimateClassKind.TropicalWet => 'W',
        ClimateClassKind.TropicalSeasonal => 'T',
        ClimateClassKind.HotArid => 'A',
        ClimateClassKind.SemiArid => 'S',
        ClimateClassKind.WarmTemperate => 'M',
        ClimateClassKind.TemperateWet => 'E',
        ClimateClassKind.Continental => 'C',
        ClimateClassKind.Boreal => 'B',
        ClimateClassKind.Tundra => 'U',
        ClimateClassKind.PolarDesert => 'P',
        ClimateClassKind.IceCap => 'I',
        ClimateClassKind.Alpine => 'L',
        _ => '?'
    };

    private static char BiomeCode(BiomeKind biome) => biome switch
    {
        BiomeKind.Ocean => 'O',
        BiomeKind.TropicalRainforest => 'R',
        BiomeKind.MonsoonForest => 'M',
        BiomeKind.DryTropicalForest => 'Y',
        BiomeKind.TropicalSeasonalForest => 'F',
        BiomeKind.Savanna => 'S',
        BiomeKind.OpenWoodland => 'V',
        BiomeKind.HotDesert => 'D',
        BiomeKind.SemiDesert => 'Q',
        BiomeKind.RockyDesert => 'K',
        BiomeKind.SaltFlat => 'Z',
        BiomeKind.ColdDesert => 'C',
        BiomeKind.Steppe => 'P',
        BiomeKind.XericShrubland => 'X',
        BiomeKind.MediterraneanShrubland => 'H',
        BiomeKind.TemperateGrassland => 'G',
        BiomeKind.TemperateForest => 'T',
        BiomeKind.TemperateRainforest => 'W',
        BiomeKind.BorealForest => 'B',
        BiomeKind.Tundra => 'U',
        BiomeKind.PolarDesert => 'A',
        BiomeKind.IceSheet => 'I',
        BiomeKind.AlpineTundra => 'L',
        BiomeKind.Wetland => 'N',
        BiomeKind.Floodplain => 'J',
        BiomeKind.Marsh => 'e',
        BiomeKind.Mangrove => 'm',
        BiomeKind.MontaneForest => 'o',
        BiomeKind.CloudForest => 'c',
        BiomeKind.SnowyMountain => 's',
        BiomeKind.VolcanicBadlands => 'v',
        _ => '?'
    };

    private sealed record ClimateMapDto(
        int Width,
        int Height,
        ClimateSummaryDto Summary,
        IReadOnlyList<string> ClimateClassRows,
        IReadOnlyList<string> BiomeRows,
        IReadOnlyList<string> MeanAnnualTemperatureRows,
        IReadOnlyList<string> MoistureRows,
        IReadOnlyList<string> BiomeMoistureRows,
        IReadOnlyList<string> HabitabilityRows,
        IReadOnlyList<string> AgriculturalPotentialRows,
        IReadOnlyList<string>? SummerTemperatureRows,
        IReadOnlyList<string>? WinterTemperatureRows,
        IReadOnlyList<string>? SeasonalityRows,
        IReadOnlyList<string>? LatitudeNormRows,
        IReadOnlyList<string>? AtmosphericMoistureRows,
        IReadOnlyList<string>? PrecipitationRows,
        IReadOnlyList<string>? RainShadowRows,
        IReadOnlyList<string>? MonsoonInfluenceRows,
        IReadOnlyList<string>? RiverValleyInfluenceRows,
        IReadOnlyList<string>? WetlandInfluenceRows,
        IReadOnlyList<string>? SnowOverlayRows,
        IReadOnlyList<string>? MountainOverlayRows,
        IReadOnlyList<string>? IceScoreRows,
        IReadOnlyList<string>? ChemicalWeatheringRows = null,
        IReadOnlyList<string>? EvaporitePotentialRows = null,
        IReadOnlyList<string>? CoastalUpwellingRows = null);

    private sealed record ClimateSummaryDto(
        double MinMeanAnnualTemperature,
        double MaxMeanAnnualTemperature,
        double MaxIceScore,
        IReadOnlyDictionary<string, int> BiomeCounts,
        IReadOnlyDictionary<string, int> ClimateClassCounts,
        double? MaxChemicalWeathering = null,
        double? MaxEvaporitePotential = null,
        double? MaxCoastalUpwelling = null,
        int? HighChemicalWeatheringCellCount = null,
        int? HighEvaporitePotentialCellCount = null,
        int? HighCoastalUpwellingCellCount = null);
}

/// <summary>
/// Options controlling <see cref="ClimateJsonWriter"/> output detail and formatting.
/// </summary>
public sealed class ClimateJsonExportOptions
{
    /// <summary>Controls whether only summary fields or all diagnostic climate fields are exported (default: <see cref="ClimateJsonExportMode.Summary"/>).</summary>
    public ClimateJsonExportMode Mode { get; init; } = ClimateJsonExportMode.Summary;
    /// <summary>Overrides JSON indentation; when <see langword="null"/>, output is indented only in <see cref="ClimateJsonExportMode.Diagnostic"/> mode.</summary>
    public bool? WriteIndented { get; init; }
}

/// <summary>
/// Detail level for <see cref="ClimateJsonWriter"/> exports.
/// </summary>
public enum ClimateJsonExportMode
{
    /// <summary>Compact export containing summary statistics and primary climate/biome rasters.</summary>
    Summary,
    /// <summary>Full diagnostic export including all intermediate seasonal, moisture, and overlay rasters.</summary>
    Diagnostic
}
