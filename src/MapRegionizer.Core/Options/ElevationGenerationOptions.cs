namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling land elevation, ocean bathymetry, terrain roughness, coastline preservation, and lake surface/depth modeling.
/// </summary>
public sealed class ElevationGenerationOptions
{
    /// <summary>Global vertical relief amplitude multiplier (&gt;= 0, default: <c>1.0</c>).</summary>
    public double ReliefScale { get; init; } = 1.0;
    /// <summary>Mountain uplift intensity multiplier (&gt;= 0, default: <c>0.8</c>).</summary>
    public double Mountaininess { get; init; } = 0.8;
    /// <summary>Terrain erosion smoothing strength in <c>[0, 1]</c> (default: <c>0.35</c>).</summary>
    public double Erosion { get; init; } = 0.35;
    /// <summary>High-frequency terrain roughness amplitude in <c>[0, 1]</c> (default: <c>0.45</c>).</summary>
    public double Roughness { get; init; } = 0.45;
    /// <summary>Ocean bathymetry depth multiplier (&gt;= 0, default: <c>1.0</c>).</summary>
    public double SeaDepthScale { get; init; } = 1.0;
    /// <summary>Continental shelf width multiplier during bathymetry generation (&gt;= 0, default: <c>1.0</c>).</summary>
    public double ShelfWidthFactor { get; init; } = 1.0;
    /// <summary>Strength of volcanic edifice uplift (&gt;= 0, default: <c>0.6</c>).</summary>
    public double VolcanismInfluence { get; init; } = 0.6;
    /// <summary>Relief scaling factor applied to small islands (&gt;= 0, default: <c>0.55</c>).</summary>
    public double SmallIslandReliefFactor { get; init; } = 0.55;
    /// <summary>Strength of rift graben subsidence and shoulder uplift (&gt;= 0, default: <c>0.5</c>).</summary>
    public double RiftInfluence { get; init; } = 0.5;
    /// <summary>Prominence multiplier for high orogenic and flood-basalt trap plateaus (&gt;= 0, default: <c>1.0</c>).</summary>
    public double PlateauInfluence { get; init; } = 1.0;
    /// <summary>Relief multiplier for eroded pre-Alpine ancient fold belts (&gt;= 0, default: <c>1.0</c>).</summary>
    public double AncientOrogenReliefFactor { get; init; } = 1.0;
    /// <summary>Whether to synthesize additional small inland lakes in depressions (default: <see langword="false"/>).</summary>
    public bool GenerateSmallLakes { get; init; } = false;
    /// <summary>Multiplier controlling the count of generated small lakes (&gt;= 0, default: <c>0.3</c>).</summary>
    public double SmallLakeCountMultiplier { get; init; } = 0.3;
    /// <summary>Multiplier controlling spatial scattering of generated small lakes (&gt;= 0, default: <c>1.0</c>).</summary>
    public double SmallLakeScatterMultiplier { get; init; } = 1.0;
    /// <summary>Multiplier controlling the area of generated small lakes (&gt; 0, default: <c>0.5</c>).</summary>
    public double SmallLakeSizeMultiplier { get; init; } = 0.5;
    /// <summary>Whether elevation generation strictly preserves the input land/water mask coastline (default: <see langword="true"/>).</summary>
    public bool PreserveMaskCoastline { get; init; } = true;
    /// <summary>Whether ocean coastline cells are preserved above/below sea level according to the mask (default: <see langword="true"/>).</summary>
    public bool PreserveOceanCoastline { get; init; } = true;
    /// <summary>Whether inland water bodies from the input mask are preserved (default: <see langword="true"/>).</summary>
    public bool PreserveInlandWaterMask { get; init; } = true;
    /// <summary>Whether inland lakes may expand beyond their mask footprint (default: <see langword="false"/>).</summary>
    public bool AllowLakeExpansion { get; init; } = false;
    /// <summary>Whether inland lakes may be drained during depression resolution (default: <see langword="false"/>).</summary>
    public bool AllowLakeDrainage { get; init; } = false;
    /// <summary>Maximum allowed land elevation in meters (&gt; 0, default: <c>8500</c>).</summary>
    public double MaxElevationMeters { get; init; } = 8500;
    /// <summary>Minimum allowed ocean depth in meters (&lt; 0, default: <c>-9000</c>).</summary>
    public double MinOceanDepthMeters { get; init; } = -9000;
    /// <summary>Minimum allowed land elevation in meters (&gt;= 0 and &lt;= <see cref="MaxElevationMeters"/>, default: <c>1</c>).</summary>
    public double MinLandElevationMeters { get; init; } = 1;
    /// <summary>Maximum allowed sea/ocean elevation in meters (&lt;= 0 and &gt;= <see cref="MinOceanDepthMeters"/>, default: <c>-1</c>).</summary>
    public double MaxSeaElevationMeters { get; init; } = -1;
    /// <summary>Shoreline elevation percentile in <c>[0, 1]</c> used to compute a lake's water surface level (default: <c>0.05</c>).</summary>
    public double LakeSurfacePercentile { get; init; } = 0.05;
    /// <summary>Minimum elevation margin in meters below shoreline spill level for a lake surface (&gt;= 0, default: <c>0.5</c>).</summary>
    public double MinLakeSurfaceMarginMeters { get; init; } = 0.5;
    /// <summary>Maximum elevation margin in meters below shoreline spill level (&gt;= <see cref="MinLakeSurfaceMarginMeters"/>, default: <c>8.0</c>).</summary>
    public double MaxLakeSurfaceMarginMeters { get; init; } = 8.0;
    /// <summary>Minimum bathymetric depth in meters for inland lakes (&gt; 0, default: <c>1.0</c>).</summary>
    public double MinLakeDepthMeters { get; init; } = 1.0;
    /// <summary>Maximum bathymetric depth in meters for standard inland lakes (&gt;= <see cref="MinLakeDepthMeters"/>, default: <c>80.0</c>).</summary>
    public double MaxLakeDepthMeters { get; init; } = 80.0;
    /// <summary>Maximum bathymetric depth in meters for tectonic rift lakes (&gt;= <see cref="MaxLakeDepthMeters"/>, default: <c>320.0</c>).</summary>
    public double MaxRiftLakeDepthMeters { get; init; } = 320.0;
    /// <summary>Maximum bathymetric depth in meters for inland seas (&gt;= <see cref="MaxLakeDepthMeters"/>, default: <c>220.0</c>).</summary>
    public double MaxInlandSeaDepthMeters { get; init; } = 220.0;
    /// <summary>Elevation threshold in meters (&gt;= 0) above which a lake is classified as a mountain lake (default: <c>900.0</c>).</summary>
    public double MountainLakeElevationMeters { get; init; } = 900.0;
    /// <summary>Elevation threshold in meters (&gt;= <see cref="MountainLakeElevationMeters"/>) for plateau lakes (default: <c>1400.0</c>).</summary>
    public double PlateauLakeElevationMeters { get; init; } = 1400.0;
    /// <summary>Shoreline relief threshold in meters (&gt;= 0) for classifying mountain lakes (default: <c>260.0</c>).</summary>
    public double MountainLakeReliefMeters { get; init; } = 260.0;
    /// <summary>Tectonic influence threshold in <c>[0, 1]</c> for classifying a lake as tectonic in origin (default: <c>0.28</c>).</summary>
    public double LakeTectonicFaultThreshold { get; init; } = 0.28;
    /// <summary>Volcanic influence threshold in <c>[0, 1]</c> for classifying a lake as volcanic in origin (default: <c>0.34</c>).</summary>
    public double LakeVolcanicInfluenceThreshold { get; init; } = 0.34;
    /// <summary>Probability in <c>[0, 1]</c> of classifying a lowland plain lake as karst in origin (default: <c>0.12</c>).</summary>
    public double PlainLakeKarstChance { get; init; } = 0.12;
    /// <summary>Lower bound (&gt; 0) of deterministic lake depth randomness multiplier (default: <c>0.8</c>).</summary>
    public double LakeDepthRandomnessMin { get; init; } = 0.8;
    /// <summary>Upper bound (&gt;= <see cref="LakeDepthRandomnessMin"/>) of deterministic lake depth randomness multiplier (default: <c>1.2</c>).</summary>
    public double LakeDepthRandomnessMax { get; init; } = 1.2;
    /// <summary>Minimum cell count (&gt;= 0) for a lake to receive a broad large-lake depression profile (default: <c>900</c>).</summary>
    public int LargeLakeDepressionMinCellCount { get; init; } = 900;

    /// <summary>Validates all option bounds and cross-property invariants.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (ReliefScale < 0) throw new ArgumentOutOfRangeException(nameof(ReliefScale), "Relief scale cannot be negative.");
        if (Mountaininess < 0) throw new ArgumentOutOfRangeException(nameof(Mountaininess), "Mountaininess cannot be negative.");
        if (Erosion < 0 || Erosion > 1) throw new ArgumentOutOfRangeException(nameof(Erosion), "Erosion must be in [0, 1].");
        if (Roughness < 0 || Roughness > 1) throw new ArgumentOutOfRangeException(nameof(Roughness), "Roughness must be in [0, 1].");
        if (SeaDepthScale < 0) throw new ArgumentOutOfRangeException(nameof(SeaDepthScale), "Sea depth scale cannot be negative.");
        if (ShelfWidthFactor < 0) throw new ArgumentOutOfRangeException(nameof(ShelfWidthFactor), "Shelf width factor cannot be negative.");
        if (VolcanismInfluence < 0) throw new ArgumentOutOfRangeException(nameof(VolcanismInfluence), "Volcanism influence cannot be negative.");
        if (SmallIslandReliefFactor < 0) throw new ArgumentOutOfRangeException(nameof(SmallIslandReliefFactor), "Small island relief factor cannot be negative.");
        if (RiftInfluence < 0) throw new ArgumentOutOfRangeException(nameof(RiftInfluence), "Rift influence cannot be negative.");
        if (PlateauInfluence < 0) throw new ArgumentOutOfRangeException(nameof(PlateauInfluence), "Plateau influence cannot be negative.");
        if (AncientOrogenReliefFactor < 0) throw new ArgumentOutOfRangeException(nameof(AncientOrogenReliefFactor), "Ancient orogen relief factor cannot be negative.");
        if (SmallLakeCountMultiplier < 0) throw new ArgumentOutOfRangeException(nameof(SmallLakeCountMultiplier), "Small lake count multiplier cannot be negative.");
        if (SmallLakeScatterMultiplier < 0) throw new ArgumentOutOfRangeException(nameof(SmallLakeScatterMultiplier), "Small lake scatter multiplier cannot be negative.");
        if (SmallLakeSizeMultiplier <= 0) throw new ArgumentOutOfRangeException(nameof(SmallLakeSizeMultiplier), "Small lake size multiplier must be greater than zero.");
        if (LakeSurfacePercentile < 0 || LakeSurfacePercentile > 1) throw new ArgumentOutOfRangeException(nameof(LakeSurfacePercentile), "Lake surface percentile must be in [0, 1].");
        if (MinLakeSurfaceMarginMeters < 0) throw new ArgumentOutOfRangeException(nameof(MinLakeSurfaceMarginMeters), "Minimum lake surface margin cannot be negative.");
        if (MaxLakeSurfaceMarginMeters < MinLakeSurfaceMarginMeters) throw new ArgumentOutOfRangeException(nameof(MaxLakeSurfaceMarginMeters), "Maximum lake surface margin cannot be below minimum margin.");
        if (MinLakeDepthMeters <= 0) throw new ArgumentOutOfRangeException(nameof(MinLakeDepthMeters), "Minimum lake depth must be greater than zero.");
        if (MaxLakeDepthMeters < MinLakeDepthMeters) throw new ArgumentOutOfRangeException(nameof(MaxLakeDepthMeters), "Maximum lake depth cannot be below minimum lake depth.");
        if (MaxRiftLakeDepthMeters < MaxLakeDepthMeters) throw new ArgumentOutOfRangeException(nameof(MaxRiftLakeDepthMeters), "Maximum rift lake depth cannot be below maximum lake depth.");
        if (MaxInlandSeaDepthMeters < MaxLakeDepthMeters) throw new ArgumentOutOfRangeException(nameof(MaxInlandSeaDepthMeters), "Maximum inland sea depth cannot be below maximum lake depth.");
        if (MountainLakeElevationMeters < 0) throw new ArgumentOutOfRangeException(nameof(MountainLakeElevationMeters), "Mountain lake elevation threshold cannot be negative.");
        if (PlateauLakeElevationMeters < MountainLakeElevationMeters) throw new ArgumentOutOfRangeException(nameof(PlateauLakeElevationMeters), "Plateau lake elevation threshold should be greater than or equal to mountain lake elevation threshold.");
        if (MountainLakeReliefMeters < 0) throw new ArgumentOutOfRangeException(nameof(MountainLakeReliefMeters), "Mountain lake relief threshold cannot be negative.");
        if (LakeTectonicFaultThreshold < 0 || LakeTectonicFaultThreshold > 1) throw new ArgumentOutOfRangeException(nameof(LakeTectonicFaultThreshold), "Lake tectonic fault threshold must be in [0, 1].");
        if (LakeVolcanicInfluenceThreshold < 0 || LakeVolcanicInfluenceThreshold > 1) throw new ArgumentOutOfRangeException(nameof(LakeVolcanicInfluenceThreshold), "Lake volcanic influence threshold must be in [0, 1].");
        if (PlainLakeKarstChance < 0 || PlainLakeKarstChance > 1) throw new ArgumentOutOfRangeException(nameof(PlainLakeKarstChance), "Plain lake karst chance must be in [0, 1].");
        if (LakeDepthRandomnessMin <= 0) throw new ArgumentOutOfRangeException(nameof(LakeDepthRandomnessMin), "Minimum lake depth randomness must be greater than zero.");
        if (LakeDepthRandomnessMax < LakeDepthRandomnessMin) throw new ArgumentOutOfRangeException(nameof(LakeDepthRandomnessMax), "Maximum lake depth randomness cannot be below minimum randomness.");
        if (LargeLakeDepressionMinCellCount < 0) throw new ArgumentOutOfRangeException(nameof(LargeLakeDepressionMinCellCount), "Large lake depression threshold cannot be negative.");
        if (MaxElevationMeters <= 0) throw new ArgumentOutOfRangeException(nameof(MaxElevationMeters), "Maximum elevation must be greater than zero.");
        if (MinOceanDepthMeters >= 0) throw new ArgumentOutOfRangeException(nameof(MinOceanDepthMeters), "Minimum ocean depth must be below zero.");
        if (MinLandElevationMeters < 0) throw new ArgumentOutOfRangeException(nameof(MinLandElevationMeters), "Minimum land elevation cannot be negative.");
        if (MaxSeaElevationMeters > 0) throw new ArgumentOutOfRangeException(nameof(MaxSeaElevationMeters), "Maximum sea elevation cannot be above zero.");
        if (MinLandElevationMeters > MaxElevationMeters) throw new ArgumentOutOfRangeException(nameof(MinLandElevationMeters), "Minimum land elevation cannot exceed maximum elevation.");
        if (MaxSeaElevationMeters < MinOceanDepthMeters) throw new ArgumentOutOfRangeException(nameof(MaxSeaElevationMeters), "Maximum sea elevation cannot be below minimum ocean depth.");
    }
}
