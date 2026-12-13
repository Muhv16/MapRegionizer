namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling procedural temperature, atmospheric moisture transport, monsoon, snow/ice, and biome generation.
/// </summary>
public sealed class ClimateGenerationOptions
{
    /// <summary>Legacy polar latitude margin in <c>[0, 1)</c> honored only for legacy projection compatibility (default: <c>0.05</c>).</summary>
    [Obsolete("Latitude coverage belongs to MapSpatialOptions.Coverage. This value is honored only for legacy projection compatibility.")]
    public double PolarLatitudeMargin { get; init; } = 0.05;
    /// <summary>Mean annual sea-level temperature at the equator in °C (default: <c>28.0</c>).</summary>
    public double EquatorTemperatureCelsius { get; init; } = 28.0;
    /// <summary>Total sea-level cooling from equator to poles in °C (default: <c>55.0</c>).</summary>
    public double PoleCoolingCelsius { get; init; } = 55.0;
    /// <summary>Exponent (&gt; 0) shaping the latitude-to-temperature cooling curve (default: <c>1.35</c>).</summary>
    public double LatitudeCurveExponent { get; init; } = 1.35;
    /// <summary>Vertical temperature lapse rate in °C per meter of elevation (&gt;= 0, default: <c>0.0045</c>).</summary>
    public double LapseRateCelsiusPerMeter { get; init; } = 0.0045;
    /// <summary>Baseline annual temperature seasonality amplitude in °C (default: <c>6.0</c>).</summary>
    public double BaseSeasonalityCelsius { get; init; } = 6.0;
    /// <summary>Additional seasonality amplitude contributed by high latitude in °C (default: <c>18.0</c>).</summary>
    public double LatitudeSeasonalityCelsius { get; init; } = 18.0;
    /// <summary>Additional seasonality amplitude contributed by continental interiors in °C (default: <c>13.0</c>).</summary>
    public double ContinentalSeasonalityCelsius { get; init; } = 13.0;
    /// <summary>Extra summer warming in continental interiors in °C (default: <c>5.0</c>).</summary>
    public double ContinentalSummerBoostCelsius { get; init; } = 5.0;
    /// <summary>Extra winter cooling in continental interiors in °C (default: <c>8.0</c>).</summary>
    public double ContinentalWinterPenaltyCelsius { get; init; } = 8.0;
    /// <summary>Inland distance in grid cells (&gt; 0) at which continentality reaches full strength (default: <c>96</c>).</summary>
    public int ContinentalityDistanceCells { get; init; } = 96;
    /// <summary>Minimum cell count (&gt;= 0) for an inland lake to moderate local climate and supply moisture (default: <c>220</c>).</summary>
    public int LargeLakeMinCellCount { get; init; } = 220;
    /// <summary>Moisture source strength for ocean evaporation (&gt;= 0, default: <c>1.30</c>).</summary>
    public double OceanEvaporation { get; init; } = 1.30;
    /// <summary>Moisture source strength for large lake evaporation (&gt;= 0, default: <c>0.68</c>).</summary>
    public double LakeEvaporation { get; init; } = 0.68;
    /// <summary>Land evapotranspiration recycling factor (&gt;= 0, default: <c>0.08</c>).</summary>
    public double LandEvapotranspiration { get; init; } = 0.08;
    /// <summary>Atmospheric moisture retention factor per transport step in <c>[0, 1]</c> (default: <c>0.86</c>).</summary>
    public double MoistureRetention { get; init; } = 0.86;
    /// <summary>Baseline fraction of atmospheric moisture precipitated per step (&gt;= 0, default: <c>0.22</c>).</summary>
    public double BaseRainfallEfficiency { get; init; } = 0.22;
    /// <summary>Strength of orographic precipitation boost on windward slopes (&gt;= 0, default: <c>0.84</c>).</summary>
    public double OrographicStrength { get; init; } = 0.84;
    /// <summary>Rain-shadow drying strength on leeward descending slopes (&gt;= 0, default: <c>0.27</c>).</summary>
    public double DescentDrying { get; init; } = 0.27;
    /// <summary>Progressive drying rate over continental interiors (&gt;= 0, default: <c>0.17</c>).</summary>
    public double ContinentalDrying { get; init; } = 0.17;
    /// <summary>Local moisture bonus granted near river valleys (&gt;= 0, default: <c>0.26</c>).</summary>
    public double RiverMoistureBonus { get; init; } = 0.26;
    /// <summary>Agricultural potential bonus granted near river valleys (&gt;= 0, default: <c>0.54</c>).</summary>
    public double RiverAgricultureBonus { get; init; } = 0.54;
    /// <summary>Seasonal monsoon rainfall boost strength (&gt;= 0, default: <c>0.38</c>).</summary>
    public double MonsoonRainStrength { get; init; } = 0.38;
    /// <summary>Monsoon dry-season drying strength (&gt;= 0, default: <c>0.22</c>).</summary>
    public double DrySeasonStrength { get; init; } = 0.22;
    /// <summary>Maximum distance from the ocean in cells (&gt; 0) reached by monsoon influence (default: <c>30</c>).</summary>
    public int MonsoonOceanDistanceCells { get; init; } = 30;
    /// <summary>Coastline probe distance in cells (&gt;= 0) used to estimate monsoon wind exposure (default: <c>10</c>).</summary>
    public int MonsoonCoastProbeCells { get; init; } = 10;
    /// <summary>Temperature threshold in °C below which precipitation accumulates as snow/ice (default: <c>2.0</c>).</summary>
    public double SnowMeltThresholdCelsius { get; init; } = 2.0;
    /// <summary>Scaling factor (&gt; 0) converting cold precipitation into snow/ice score (default: <c>0.42</c>).</summary>
    public double SnowPrecipitationScale { get; init; } = 0.42;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
#pragma warning disable CS0618
        if (PolarLatitudeMargin < 0 || PolarLatitudeMargin >= 1) throw new ArgumentOutOfRangeException(nameof(PolarLatitudeMargin), "Polar latitude margin must be in [0, 1).");
#pragma warning restore CS0618
        if (LatitudeCurveExponent <= 0) throw new ArgumentOutOfRangeException(nameof(LatitudeCurveExponent), "Latitude curve exponent must be greater than zero.");
        if (LapseRateCelsiusPerMeter < 0) throw new ArgumentOutOfRangeException(nameof(LapseRateCelsiusPerMeter), "Lapse rate cannot be negative.");
        if (ContinentalityDistanceCells <= 0) throw new ArgumentOutOfRangeException(nameof(ContinentalityDistanceCells), "Continentality distance must be greater than zero.");
        if (LargeLakeMinCellCount < 0) throw new ArgumentOutOfRangeException(nameof(LargeLakeMinCellCount), "Large lake threshold cannot be negative.");
        if (OceanEvaporation < 0) throw new ArgumentOutOfRangeException(nameof(OceanEvaporation), "Ocean evaporation cannot be negative.");
        if (LakeEvaporation < 0) throw new ArgumentOutOfRangeException(nameof(LakeEvaporation), "Lake evaporation cannot be negative.");
        if (LandEvapotranspiration < 0) throw new ArgumentOutOfRangeException(nameof(LandEvapotranspiration), "Land evapotranspiration cannot be negative.");
        if (MoistureRetention < 0 || MoistureRetention > 1) throw new ArgumentOutOfRangeException(nameof(MoistureRetention), "Moisture retention must be in [0, 1].");
        if (BaseRainfallEfficiency < 0) throw new ArgumentOutOfRangeException(nameof(BaseRainfallEfficiency), "Base rainfall efficiency cannot be negative.");
        if (OrographicStrength < 0) throw new ArgumentOutOfRangeException(nameof(OrographicStrength), "Orographic strength cannot be negative.");
        if (DescentDrying < 0) throw new ArgumentOutOfRangeException(nameof(DescentDrying), "Descent drying cannot be negative.");
        if (ContinentalDrying < 0) throw new ArgumentOutOfRangeException(nameof(ContinentalDrying), "Continental drying cannot be negative.");
        if (RiverMoistureBonus < 0) throw new ArgumentOutOfRangeException(nameof(RiverMoistureBonus), "River moisture bonus cannot be negative.");
        if (RiverAgricultureBonus < 0) throw new ArgumentOutOfRangeException(nameof(RiverAgricultureBonus), "River agriculture bonus cannot be negative.");
        if (MonsoonRainStrength < 0) throw new ArgumentOutOfRangeException(nameof(MonsoonRainStrength), "Monsoon rain strength cannot be negative.");
        if (DrySeasonStrength < 0) throw new ArgumentOutOfRangeException(nameof(DrySeasonStrength), "Dry-season strength cannot be negative.");
        if (MonsoonOceanDistanceCells <= 0) throw new ArgumentOutOfRangeException(nameof(MonsoonOceanDistanceCells), "Monsoon ocean distance must be greater than zero.");
        if (MonsoonCoastProbeCells < 0) throw new ArgumentOutOfRangeException(nameof(MonsoonCoastProbeCells), "Monsoon coast probe cannot be negative.");
        if (SnowPrecipitationScale <= 0) throw new ArgumentOutOfRangeException(nameof(SnowPrecipitationScale), "Snow precipitation scale must be greater than zero.");
    }
}
