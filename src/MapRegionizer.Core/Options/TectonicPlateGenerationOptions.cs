namespace MapRegionizer.Core.Options;

/// <summary>Macro-geological planetary profile governing Wilson-cycle age distributions and cratonic maturity.</summary>
public enum TectonicPlanetProfile
{
    /// <summary>Balanced Earth-like distribution of cratons, Phanerozoic fold belts, active margins, and LIPs.</summary>
    EarthLike,
    /// <summary>Younger, more tectonically active planet with younger fold belts, stronger volcanism, and more LIPs.</summary>
    YoungActive,
    /// <summary>Older, heavily stabilized cratonic planet with more Precambrian/Paleozoic fold belts and deep keels.</summary>
    AncientCratonic,
    /// <summary>Direct parameter control without planetary profile biases.</summary>
    Custom
}

/// <summary>
/// Options controlling tectonic plate partitioning, boundary noise, microplates, historical tectonics, and geometry validation.
/// </summary>
public sealed class TectonicPlateGenerationOptions
{
    /// <summary>Macro-geological planetary profile controlling age distributions and cratonic maturity (default: <see cref="TectonicPlanetProfile.EarthLike"/>).</summary>
    public TectonicPlanetProfile PlanetProfile { get; init; } = TectonicPlanetProfile.EarthLike;
    /// <summary>Target tectonic plate count (&gt; 0), or <see langword="null"/> for automatic sizing from grid dimensions.</summary>
    public int? PlateCount { get; init; }
    /// <summary>Fraction of plate seeds initialized as continental plates in <c>[0, 1]</c> (default: <c>0.4</c>).</summary>
    public double ContinentalSeedRatio { get; init; } = 0.4;
    /// <summary>Amplitude of noise perturbing plate boundaries in <c>[0, 1]</c> (default: <c>0.2</c>).</summary>
    public double BoundaryNoise { get; init; } = 0.2;
    /// <summary>Spatial scale of boundary noise in grid cells (&gt;= 0, default: <c>8.0</c>).</summary>
    public double BoundaryNoiseScale { get; init; } = 8.0;
    /// <summary>Cost penalty for plate growth crossing land-water transitions (&gt;= 0, default: <c>0.2</c>).</summary>
    public double LandWaterTransitionPenalty { get; init; } = 0.2;
    /// <summary>Global tectonic activity multiplier (&gt;= 0, default: <c>1.0</c>).</summary>
    public double Activity { get; init; } = 1.0;
    /// <summary>Bias toward Earth-like continental/oceanic proportions in <c>[0, 1]</c> (default: <c>0.8</c>).</summary>
    public double EarthLikeFactor { get; init; } = 0.8;
    /// <summary>Intensity of simulated historical orogeny and rifting events in <c>[0, 1]</c> (default: <c>0.8</c>).</summary>
    public double HistoryDepth { get; init; } = 0.8;
    /// <summary>Target fraction of plates spawned as microplates in <c>[0, 1]</c> (default: <c>0.18</c>).</summary>
    public double MicroplateRatio { get; init; } = 0.18;
    /// <summary>Minimum microplate area ratio relative to the grid in <c>[0, 1]</c> (default: <c>0.0005</c>).</summary>
    public double MinMicroplateAreaRatio { get; init; } = 0.0005;
    /// <summary>Maximum microplate area ratio relative to the grid in <c>[0, 1]</c> (default: <c>0.008</c>).</summary>
    public double MaxMicroplateAreaRatio { get; init; } = 0.008;
    /// <summary>Minimum cell length (&gt;= 1) for classifying distinct plate boundary segments (default: <c>16</c>).</summary>
    public int MinBoundarySegmentLength { get; init; } = 16;
    /// <summary>Target ratio of active continental margins versus passive margins in <c>[0, 1]</c> (default: <c>0.45</c>).</summary>
    public double ActiveMarginRatio { get; init; } = 0.45;
    /// <summary>Width multiplier for continental shelf crust zones (&gt;= 0, default: <c>1.0</c>).</summary>
    public double ShelfWidthFactor { get; init; } = 1.0;
    /// <summary>Target mantle hotspot count (&gt;= 0), or <see langword="null"/> for automatic sizing.</summary>
    public int? HotspotCount { get; init; }
    /// <summary>Probability of forming continental rift provinces in <c>[0, 1]</c> (default: <c>0.35</c>).</summary>
    public double RiftChance { get; init; } = 0.35;
    /// <summary>Whether to run tectonic plate geometry validation and repair passes (default: <see langword="true"/>).</summary>
    public bool ValidateGeometry { get; init; } = true;
    /// <summary>Maximum number of tectonic geometry validation repair cycles (&gt;= 0, default: <c>3</c>).</summary>
    public int MaxValidationCycles { get; init; } = 3;
    /// <summary>Minimum plate size in grid cells (&gt;= 0) before merging small fragments (default: <c>100</c>).</summary>
    public int MinPlateSize { get; init; } = 100;
    /// <summary>Minimum plate area ratio relative to the full grid in <c>[0, 1]</c> (default: <c>0.001</c>).</summary>
    public double MinPlateSizeRatio { get; init; } = 0.001;
    /// <summary>Whether spherical worlds use 3D Euler-pole plate kinematics and spherical surface metrics (default: <see langword="true"/>).</summary>
    public bool UseSphericalKinematics { get; init; } = true;
    /// <summary>Target fraction of major-continent area occupied by stabilized craton cores in <c>[0, 1]</c> (default: <c>0.55</c>).</summary>
    public double CratonCoverageFactor { get; init; } = 0.55;
    /// <summary>Target fraction of craton cores dominated by exposed shields versus sediment-covered platforms in <c>[0, 1]</c> (default: <c>0.35</c>).</summary>
    public double ShieldExposureRatio { get; init; } = 0.35;
    /// <summary>Multiplier controlling the density and preservation of ancient pre-Alpine fold belts (&gt;= 0, default: <c>1.0</c>).</summary>
    public double AncientFoldBeltDensity { get; init; } = 1.0;
    /// <summary>Multiplier scaling the sediment thickness of synthesized sedimentary basins (&gt;= 0, default: <c>1.0</c>).</summary>
    public double SedimentaryBasinDepthFactor { get; init; } = 1.0;
    /// <summary>Target count of large igneous provinces and intraplate complexes (&gt;= 0), or <see langword="null"/> for automatic sizing.</summary>
    public int? LargeIgneousProvinceCount { get; init; }

    /// <summary>Validates all option bounds and cross-property invariants.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(PlanetProfile)) throw new ArgumentOutOfRangeException(nameof(PlanetProfile), "Planet profile is not defined.");
        if (PlateCount <= 0) throw new ArgumentOutOfRangeException(nameof(PlateCount), "Plate count must be greater than zero.");
        if (ContinentalSeedRatio < 0 || ContinentalSeedRatio > 1) throw new ArgumentOutOfRangeException(nameof(ContinentalSeedRatio), "Continental seed ratio must be in [0, 1].");
        if (BoundaryNoise < 0 || BoundaryNoise > 1) throw new ArgumentOutOfRangeException(nameof(BoundaryNoise), "Boundary noise must be in [0, 1].");
        if (BoundaryNoiseScale < 0) throw new ArgumentOutOfRangeException(nameof(BoundaryNoiseScale), "Boundary noise scale cannot be negative.");
        if (LandWaterTransitionPenalty < 0) throw new ArgumentOutOfRangeException(nameof(LandWaterTransitionPenalty), "Land-water transition penalty cannot be negative.");
        if (Activity < 0) throw new ArgumentOutOfRangeException(nameof(Activity), "Activity cannot be negative.");
        if (EarthLikeFactor < 0 || EarthLikeFactor > 1) throw new ArgumentOutOfRangeException(nameof(EarthLikeFactor), "Earth-like factor must be in [0, 1].");
        if (HistoryDepth < 0 || HistoryDepth > 1) throw new ArgumentOutOfRangeException(nameof(HistoryDepth), "History depth must be in [0, 1].");
        if (MicroplateRatio < 0 || MicroplateRatio > 1) throw new ArgumentOutOfRangeException(nameof(MicroplateRatio), "Microplate ratio must be in [0, 1].");
        if (MinMicroplateAreaRatio < 0 || MinMicroplateAreaRatio > 1) throw new ArgumentOutOfRangeException(nameof(MinMicroplateAreaRatio), "Minimum microplate area ratio must be in [0, 1].");
        if (MaxMicroplateAreaRatio < 0 || MaxMicroplateAreaRatio > 1) throw new ArgumentOutOfRangeException(nameof(MaxMicroplateAreaRatio), "Maximum microplate area ratio must be in [0, 1].");
        if (MaxMicroplateAreaRatio > 0 && MaxMicroplateAreaRatio < MinMicroplateAreaRatio) throw new ArgumentOutOfRangeException(nameof(MaxMicroplateAreaRatio), "Maximum microplate area ratio must be greater than or equal to minimum microplate area ratio.");
        if (MinBoundarySegmentLength < 1) throw new ArgumentOutOfRangeException(nameof(MinBoundarySegmentLength), "Minimum boundary segment length must be at least 1.");
        if (ActiveMarginRatio < 0 || ActiveMarginRatio > 1) throw new ArgumentOutOfRangeException(nameof(ActiveMarginRatio), "Active margin ratio must be in [0, 1].");
        if (ShelfWidthFactor < 0) throw new ArgumentOutOfRangeException(nameof(ShelfWidthFactor), "Shelf width factor cannot be negative.");
        if (HotspotCount < 0) throw new ArgumentOutOfRangeException(nameof(HotspotCount), "Hotspot count cannot be negative.");
        if (RiftChance < 0 || RiftChance > 1) throw new ArgumentOutOfRangeException(nameof(RiftChance), "Rift chance must be in [0, 1].");
        if (MaxValidationCycles < 0) throw new ArgumentOutOfRangeException(nameof(MaxValidationCycles), "Max validation cycles cannot be negative.");
        if (MinPlateSize < 0) throw new ArgumentOutOfRangeException(nameof(MinPlateSize), "Minimum plate size cannot be negative.");
        if (MinPlateSizeRatio < 0 || MinPlateSizeRatio > 1) throw new ArgumentOutOfRangeException(nameof(MinPlateSizeRatio), "Min plate size ratio must be in [0, 1].");
        if (CratonCoverageFactor < 0 || CratonCoverageFactor > 1) throw new ArgumentOutOfRangeException(nameof(CratonCoverageFactor), "Craton coverage factor must be in [0, 1].");
        if (ShieldExposureRatio < 0 || ShieldExposureRatio > 1) throw new ArgumentOutOfRangeException(nameof(ShieldExposureRatio), "Shield exposure ratio must be in [0, 1].");
        if (AncientFoldBeltDensity < 0) throw new ArgumentOutOfRangeException(nameof(AncientFoldBeltDensity), "Ancient fold belt density cannot be negative.");
        if (SedimentaryBasinDepthFactor < 0) throw new ArgumentOutOfRangeException(nameof(SedimentaryBasinDepthFactor), "Sedimentary basin depth factor cannot be negative.");
        if (LargeIgneousProvinceCount < 0) throw new ArgumentOutOfRangeException(nameof(LargeIgneousProvinceCount), "Large igneous province count cannot be negative.");
    }
}
