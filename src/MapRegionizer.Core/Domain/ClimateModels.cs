namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) rasters of temperature (°C), normalized moisture/precipitation/index fields
/// (<c>[0, 1]</c>), climate zones, and biome classifications.
/// </summary>
public sealed class ClimateMap
{
    private readonly double[] _latitudeNorm;
    private readonly double[] _meanAnnualTemperature;
    private readonly double[] _summerTemperature;
    private readonly double[] _winterTemperature;
    private readonly double[] _seasonality;
    private readonly double[] _atmosphericMoisture;
    private readonly double[] _precipitation;
    private readonly double[] _moisture;
    private readonly double[] _biomeMoisture;
    private readonly double[] _rainShadow;
    private readonly double[] _monsoonInfluence;
    private readonly double[] _riverValleyInfluence;
    private readonly double[] _wetlandInfluence;
    private readonly double[] _snowOverlay;
    private readonly double[] _mountainOverlay;
    private readonly double[] _iceScore;
    private readonly double[] _habitability;
    private readonly double[] _agriculturalPotential;
    private readonly byte[] _climateClasses;
    private readonly byte[] _biomes;
    private readonly double[]? _chemicalWeathering;
    private readonly double[]? _evaporitePotential;
    private readonly double[]? _coastalUpwelling;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Whether optional ore-forming climate diagnostic indices (weathering, evaporites, upwelling) are populated.</summary>
    public bool HasOreFormingIndices =>
        _chemicalWeathering is not null ||
        _evaporitePotential is not null ||
        _coastalUpwelling is not null;

    /// <summary>Initializes a new <see cref="ClimateMap"/> from row-major arrays of length <c>width * height</c>.</summary>
    public ClimateMap(
        int width,
        int height,
        double[] latitudeNorm,
        double[] meanAnnualTemperature,
        double[] summerTemperature,
        double[] winterTemperature,
        double[] seasonality,
        double[] atmosphericMoisture,
        double[] precipitation,
        double[] moisture,
        double[] biomeMoisture,
        double[] rainShadow,
        double[] monsoonInfluence,
        double[] riverValleyInfluence,
        double[] wetlandInfluence,
        double[] snowOverlay,
        double[] mountainOverlay,
        double[] iceScore,
        double[] habitability,
        double[] agriculturalPotential,
        byte[] climateClasses,
        byte[] biomes,
        double[]? chemicalWeathering = null,
        double[]? evaporitePotential = null,
        double[]? coastalUpwelling = null)
    {
        var expectedLength = width * height;
        ValidateLength(latitudeNorm, expectedLength, nameof(latitudeNorm));
        ValidateLength(meanAnnualTemperature, expectedLength, nameof(meanAnnualTemperature));
        ValidateLength(summerTemperature, expectedLength, nameof(summerTemperature));
        ValidateLength(winterTemperature, expectedLength, nameof(winterTemperature));
        ValidateLength(seasonality, expectedLength, nameof(seasonality));
        ValidateLength(atmosphericMoisture, expectedLength, nameof(atmosphericMoisture));
        ValidateLength(precipitation, expectedLength, nameof(precipitation));
        ValidateLength(moisture, expectedLength, nameof(moisture));
        ValidateLength(biomeMoisture, expectedLength, nameof(biomeMoisture));
        ValidateLength(rainShadow, expectedLength, nameof(rainShadow));
        ValidateLength(monsoonInfluence, expectedLength, nameof(monsoonInfluence));
        ValidateLength(riverValleyInfluence, expectedLength, nameof(riverValleyInfluence));
        ValidateLength(wetlandInfluence, expectedLength, nameof(wetlandInfluence));
        ValidateLength(snowOverlay, expectedLength, nameof(snowOverlay));
        ValidateLength(mountainOverlay, expectedLength, nameof(mountainOverlay));
        ValidateLength(iceScore, expectedLength, nameof(iceScore));
        ValidateLength(habitability, expectedLength, nameof(habitability));
        ValidateLength(agriculturalPotential, expectedLength, nameof(agriculturalPotential));
        ValidateLength(climateClasses, expectedLength, nameof(climateClasses));
        ValidateLength(biomes, expectedLength, nameof(biomes));
        if (chemicalWeathering is not null)
            ValidateLength(chemicalWeathering, expectedLength, nameof(chemicalWeathering));
        if (evaporitePotential is not null)
            ValidateLength(evaporitePotential, expectedLength, nameof(evaporitePotential));
        if (coastalUpwelling is not null)
            ValidateLength(coastalUpwelling, expectedLength, nameof(coastalUpwelling));

        Width = width;
        Height = height;
        _latitudeNorm = latitudeNorm;
        _meanAnnualTemperature = meanAnnualTemperature;
        _summerTemperature = summerTemperature;
        _winterTemperature = winterTemperature;
        _seasonality = seasonality;
        _atmosphericMoisture = atmosphericMoisture;
        _precipitation = precipitation;
        _moisture = moisture;
        _biomeMoisture = biomeMoisture;
        _rainShadow = rainShadow;
        _monsoonInfluence = monsoonInfluence;
        _riverValleyInfluence = riverValleyInfluence;
        _wetlandInfluence = wetlandInfluence;
        _snowOverlay = snowOverlay;
        _mountainOverlay = mountainOverlay;
        _iceScore = iceScore;
        _habitability = habitability;
        _agriculturalPotential = agriculturalPotential;
        _climateClasses = climateClasses;
        _biomes = biomes;
        _chemicalWeathering = chemicalWeathering;
        _evaporitePotential = evaporitePotential;
        _coastalUpwelling = coastalUpwelling;
    }

    /// <summary>Returns normalized absolute latitude in <c>[0, 1]</c> (0 = equator, 1 = pole) at <c>(x, y)</c>.</summary>
    public double GetLatitudeNorm(int x, int y) => _latitudeNorm[y * Width + x];

    /// <summary>Returns mean annual temperature in °C at <c>(x, y)</c>.</summary>
    public double GetMeanAnnualTemperature(int x, int y) => _meanAnnualTemperature[y * Width + x];

    /// <summary>Returns summer peak temperature in °C at <c>(x, y)</c>.</summary>
    public double GetSummerTemperature(int x, int y) => _summerTemperature[y * Width + x];

    /// <summary>Returns winter minimum temperature in °C at <c>(x, y)</c>.</summary>
    public double GetWinterTemperature(int x, int y) => _winterTemperature[y * Width + x];

    /// <summary>Returns annual temperature seasonality amplitude in °C at <c>(x, y)</c>.</summary>
    public double GetSeasonality(int x, int y) => _seasonality[y * Width + x];

    /// <summary>Returns normalized atmospheric moisture in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetAtmosphericMoisture(int x, int y) => _atmosphericMoisture[y * Width + x];

    /// <summary>Returns normalized annual precipitation in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetPrecipitation(int x, int y) => _precipitation[y * Width + x];

    /// <summary>Returns normalized effective surface moisture in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetMoisture(int x, int y) => _moisture[y * Width + x];

    /// <summary>Returns normalized biome-adjusted moisture in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetBiomeMoisture(int x, int y) => _biomeMoisture[y * Width + x];

    /// <summary>Returns normalized orographic rain-shadow intensity in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetRainShadow(int x, int y) => _rainShadow[y * Width + x];

    /// <summary>Returns normalized monsoon influence in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetMonsoonInfluence(int x, int y) => _monsoonInfluence[y * Width + x];

    /// <summary>Returns normalized river-valley moisture/vegetation influence in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetRiverValleyInfluence(int x, int y) => _riverValleyInfluence[y * Width + x];

    /// <summary>Returns normalized wetland influence in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetWetlandInfluence(int x, int y) => _wetlandInfluence[y * Width + x];

    /// <summary>Returns normalized snow-cover overlay strength in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetSnowOverlay(int x, int y) => _snowOverlay[y * Width + x];

    /// <summary>Returns normalized mountain biome overlay strength in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetMountainOverlay(int x, int y) => _mountainOverlay[y * Width + x];

    /// <summary>Returns normalized glaciation/ice-sheet score in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetIceScore(int x, int y) => _iceScore[y * Width + x];

    /// <summary>Returns normalized human habitability index in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetHabitability(int x, int y) => _habitability[y * Width + x];

    /// <summary>Returns normalized agricultural potential index in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetAgriculturalPotential(int x, int y) => _agriculturalPotential[y * Width + x];

    /// <summary>Returns the macro <see cref="ClimateClassKind"/> at <c>(x, y)</c>.</summary>
    public ClimateClassKind GetClimateClass(int x, int y) => (ClimateClassKind)_climateClasses[y * Width + x];

    /// <summary>Returns the ecological <see cref="BiomeKind"/> at <c>(x, y)</c>.</summary>
    public BiomeKind GetBiome(int x, int y) => (BiomeKind)_biomes[y * Width + x];

    /// <summary>Returns normalized chemical weathering / lateritization index (bauxite Al, lateritic Ni-Co, kaolin) in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetChemicalWeathering(int x, int y) => _chemicalWeathering is null ? 0.0 : _chemicalWeathering[y * Width + x];

    /// <summary>Returns normalized chemical weathering / lateritization index in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetChemicalWeathering(GridPoint point) => GetChemicalWeathering(point.X, point.Y);

    /// <summary>Returns normalized evaporite accumulation potential (Li-brines, B, K, Na, gypsum) in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetEvaporitePotential(int x, int y) => _evaporitePotential is null ? 0.0 : _evaporitePotential[y * Width + x];

    /// <summary>Returns normalized evaporite accumulation potential in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetEvaporitePotential(GridPoint point) => GetEvaporitePotential(point.X, point.Y);

    /// <summary>Returns normalized coastal Ekman upwelling / marine phosphorite potential in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetCoastalUpwelling(int x, int y) => _coastalUpwelling is null ? 0.0 : _coastalUpwelling[y * Width + x];

    /// <summary>Returns normalized coastal Ekman upwelling / marine phosphorite potential in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetCoastalUpwelling(GridPoint point) => GetCoastalUpwelling(point.X, point.Y);

    /// <summary>Row-major span of normalized latitudes.</summary>
    public ReadOnlySpan<double> LatitudeNormSpan => _latitudeNorm;
    /// <summary>Row-major span of mean annual temperatures (°C).</summary>
    public ReadOnlySpan<double> MeanAnnualTemperatureSpan => _meanAnnualTemperature;
    /// <summary>Row-major span of summer temperatures (°C).</summary>
    public ReadOnlySpan<double> SummerTemperatureSpan => _summerTemperature;
    /// <summary>Row-major span of winter temperatures (°C).</summary>
    public ReadOnlySpan<double> WinterTemperatureSpan => _winterTemperature;
    /// <summary>Row-major span of temperature seasonality (°C).</summary>
    public ReadOnlySpan<double> SeasonalitySpan => _seasonality;
    /// <summary>Row-major span of atmospheric moisture values.</summary>
    public ReadOnlySpan<double> AtmosphericMoistureSpan => _atmosphericMoisture;
    /// <summary>Row-major span of precipitation values.</summary>
    public ReadOnlySpan<double> PrecipitationSpan => _precipitation;
    /// <summary>Row-major span of surface moisture values.</summary>
    public ReadOnlySpan<double> MoistureSpan => _moisture;
    /// <summary>Row-major span of biome-adjusted moisture values.</summary>
    public ReadOnlySpan<double> BiomeMoistureSpan => _biomeMoisture;
    /// <summary>Row-major span of rain-shadow values.</summary>
    public ReadOnlySpan<double> RainShadowSpan => _rainShadow;
    /// <summary>Row-major span of monsoon influence values.</summary>
    public ReadOnlySpan<double> MonsoonInfluenceSpan => _monsoonInfluence;
    /// <summary>Row-major span of river-valley influence values.</summary>
    public ReadOnlySpan<double> RiverValleyInfluenceSpan => _riverValleyInfluence;
    /// <summary>Row-major span of wetland influence values.</summary>
    public ReadOnlySpan<double> WetlandInfluenceSpan => _wetlandInfluence;
    /// <summary>Row-major span of snow overlay values.</summary>
    public ReadOnlySpan<double> SnowOverlaySpan => _snowOverlay;
    /// <summary>Row-major span of mountain overlay values.</summary>
    public ReadOnlySpan<double> MountainOverlaySpan => _mountainOverlay;
    /// <summary>Row-major span of ice score values.</summary>
    public ReadOnlySpan<double> IceScoreSpan => _iceScore;
    /// <summary>Row-major span of habitability index values.</summary>
    public ReadOnlySpan<double> HabitabilitySpan => _habitability;
    /// <summary>Row-major span of agricultural potential values.</summary>
    public ReadOnlySpan<double> AgriculturalPotentialSpan => _agriculturalPotential;
    /// <summary>Row-major span of raw <see cref="ClimateClassKind"/> byte values.</summary>
    public ReadOnlySpan<byte> ClimateClassSpan => _climateClasses;
    /// <summary>Row-major span of raw <see cref="BiomeKind"/> byte values.</summary>
    public ReadOnlySpan<byte> BiomeSpan => _biomes;
    /// <summary>Optional row-major span of normalized chemical weathering values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> ChemicalWeatheringSpan => _chemicalWeathering;
    /// <summary>Optional row-major span of normalized evaporite potential values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> EvaporitePotentialSpan => _evaporitePotential;
    /// <summary>Optional row-major span of normalized coastal upwelling values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> CoastalUpwellingSpan => _coastalUpwelling;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Macro-scale climate zone classification.</summary>
public enum ClimateClassKind
{
    /// <summary>Ocean or open water cell.</summary>
    Ocean,
    /// <summary>Year-round hot and humid equatorial climate.</summary>
    TropicalWet,
    /// <summary>Warm tropical climate with wet/dry seasons.</summary>
    TropicalSeasonal,
    /// <summary>Hot arid desert climate.</summary>
    HotArid,
    /// <summary>Semi-arid steppe climate.</summary>
    SemiArid,
    /// <summary>Mild warm-temperate or Mediterranean climate.</summary>
    WarmTemperate,
    /// <summary>Humid oceanic or temperate rainforest climate.</summary>
    TemperateWet,
    /// <summary>Four-season continental climate.</summary>
    Continental,
    /// <summary>Cold subarctic/boreal climate.</summary>
    Boreal,
    /// <summary>Cold treeless tundra climate.</summary>
    Tundra,
    /// <summary>Frigid arid polar desert climate.</summary>
    PolarDesert,
    /// <summary>Permanent ice-cap climate.</summary>
    IceCap,
    /// <summary>High-altitude alpine climate.</summary>
    Alpine
}

/// <summary>Ecological biome classification assigned to each grid cell.</summary>
public enum BiomeKind
{
    /// <summary>Ocean or open water.</summary>
    Ocean,
    /// <summary>Dense equatorial tropical rainforest.</summary>
    TropicalRainforest,
    /// <summary>Seasonal tropical monsoon forest.</summary>
    MonsoonForest,
    /// <summary>Dry tropical woodland and forest.</summary>
    DryTropicalForest,
    /// <summary>Seasonal deciduous tropical forest.</summary>
    TropicalSeasonalForest,
    /// <summary>Tropical grassland with scattered trees.</summary>
    Savanna,
    /// <summary>Sparse warm woodland.</summary>
    OpenWoodland,
    /// <summary>Hot sandy or arid desert.</summary>
    HotDesert,
    /// <summary>Sparse semi-desert transition zone.</summary>
    SemiDesert,
    /// <summary>Arid rocky desert and hamada.</summary>
    RockyDesert,
    /// <summary>Evaporitic endorheic salt flat.</summary>
    SaltFlat,
    /// <summary>High-latitude or high-altitude cold desert.</summary>
    ColdDesert,
    /// <summary>Semi-arid temperate steppe.</summary>
    Steppe,
    /// <summary>Dry xeric shrubland.</summary>
    XericShrubland,
    /// <summary>Mediterranean scrub and chaparral.</summary>
    MediterraneanShrubland,
    /// <summary>Temperate prairie and grassland.</summary>
    TemperateGrassland,
    /// <summary>Temperate deciduous and mixed forest.</summary>
    TemperateForest,
    /// <summary>Humid coastal temperate rainforest.</summary>
    TemperateRainforest,
    /// <summary>Subarctic coniferous boreal forest (taiga).</summary>
    BorealForest,
    /// <summary>Cold Arctic tundra.</summary>
    Tundra,
    /// <summary>Frigid polar desert.</summary>
    PolarDesert,
    /// <summary>Permanent continental or polar ice sheet.</summary>
    IceSheet,
    /// <summary>High-elevation alpine tundra.</summary>
    AlpineTundra,
    /// <summary>Inland wetland and bog.</summary>
    Wetland,
    /// <summary>Fertile alluvial river floodplain.</summary>
    Floodplain,
    /// <summary>Herbaceous marshland.</summary>
    Marsh,
    /// <summary>Tropical coastal mangrove swamp.</summary>
    Mangrove,
    /// <summary>Mountain slope montane forest.</summary>
    MontaneForest,
    /// <summary>Humid high-elevation tropical cloud forest.</summary>
    CloudForest,
    /// <summary>Snow-capped high mountain terrain.</summary>
    SnowyMountain,
    /// <summary>Volcanic ash and lava badlands.</summary>
    VolcanicBadlands
}
