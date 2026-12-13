namespace MapRegionizer.Core.Options;

/// <summary>
/// Configuration parameters for two-layer maritime zone segmentation: macro ocean basins
/// (Layer 1) and nested marginal seas, gulfs, sheltered bays, and straits (Layer 2).
/// </summary>
public sealed class MaritimeZoneGenerationOptions
{
    // --- Layer 1: Macro Ocean Basins (100% oceanic partition) ---

    /// <summary>
    /// Minimum landmass area (as a fraction of total map cells) required for a landmass to act
    /// as a continental-scale barrier when dividing macro ocean basins. Smaller islands do not
    /// split ocean basins.
    /// </summary>
    public double OceanMinContinentAreaRatio { get; init; } = 0.012;

    /// <summary>
    /// Saddle-to-peak clearance ratio above which two macro ocean basins merge during Layer 1
    /// ocean segmentation. Lower values produce fewer, larger oceans.
    /// </summary>
    public double OceanMergeConstrictionRatio { get; init; } = 0.72;

    /// <summary>
    /// Minimum area share of total oceanic water required for a standalone macro ocean basin.
    /// Smaller pockets merge into their widest neighboring ocean.
    /// </summary>
    public double OceanMinAreaRatio { get; init; } = 0.09;

    // --- Layer 2: Nested Seas, Gulfs, and Straits (partial overlay inside Oceans) ---

    /// <summary>
    /// Maximum width of a narrow water channel classified as a strait, expressed as a fraction
    /// of the map's characteristic dimension <c>sqrt(width * height)</c>.
    /// </summary>
    public double MaxStraitWidthRatio { get; init; } = 0.028;

    /// <summary>
    /// Minimum ratio between coastline arc distance and straight-line water width required for
    /// a constriction between two points on the same landmass to be considered a strait.
    /// </summary>
    public double SameLandmassStraitDetourRatio { get; init; } = 4.0;

    /// <summary>
    /// Minimum island area (as a fraction of oceanic water cells) required for an island to act
    /// as a barrier during Layer 2 strait, sea, and gulf detection.
    /// </summary>
    public double MinBarrierIslandAreaRatio { get; init; } = 0.0010;

    /// <summary>
    /// Saddle-to-peak clearance ratio above which two adjacent Layer 2 candidate basins merge.
    /// </summary>
    public double BasinMergeConstrictionRatio { get; init; } = 0.74;

    /// <summary>
    /// Minimum area of a standalone Layer 2 sea or gulf as a fraction of total oceanic water.
    /// </summary>
    public double MinBasinAreaRatio { get; init; } = 0.0035;

    /// <summary>
    /// Maximum area share of total oceanic water for a basin to be classified as a marginal sea
    /// rather than open ocean.
    /// </summary>
    public double SeaMaxAreaRatio { get; init; } = 0.09;

    /// <summary>
    /// Maximum peak clearance radius (as a fraction of <c>sqrt(width * height)</c>) for a basin
    /// to be classified as a marginal sea unless its land enclosure exceeds <see cref="SeaHighEnclosureOverride"/>.
    /// </summary>
    public double SeaMaxClearanceRatio { get; init; } = 0.088;

    /// <summary>
    /// Minimum mean angular land enclosure required for a basin to be classified as a sea or gulf
    /// rather than open ocean.
    /// </summary>
    public double SeaMinEnclosure { get; init; } = 0.56;

    /// <summary>
    /// High angular enclosure threshold above which a strongly land-locked basin remains a sea
    /// even if its clearance exceeds <see cref="SeaMaxClearanceRatio"/>.
    /// </summary>
    public double SeaHighEnclosureOverride { get; init; } = 0.72;

    /// <summary>
    /// Maximum area share of total oceanic water for a single-exit enclosed basin to be classified
    /// as a gulf rather than a sea.
    /// </summary>
    public double GulfMaxAreaRatio { get; init; } = 0.045;

    /// <summary>
    /// Minimum mean angular land enclosure for a single-exit basin to be classified as a gulf.
    /// </summary>
    public double GulfMinEnclosure { get; init; } = 0.55;

    /// <summary>
    /// Minimum local angular land enclosure required to carve concave bays and island-sheltered
    /// marginal seas out of otherwise open ocean basins. Values above <c>0.50</c> exclude straight
    /// or convex open coastlines. Set to <c>1.0</c> to disable sheltered-bay extraction.
    /// </summary>
    public double ShelteredBayMinEnclosure { get; init; } = 0.62;

    /// <summary>
    /// Horizon distance (as a fraction of <c>sqrt(width * height)</c>) used when measuring angular
    /// land enclosure via sphere-traced rays.
    /// </summary>
    public double EnclosureHorizonRatio { get; init; } = 0.18;

    /// <summary>
    /// Maximum working grid dimension used during topological segmentation on very large maps.
    /// Set to <c>0</c> to always analyze at full mask resolution.
    /// </summary>
    public int MaxAnalysisDimension { get; init; } = 1024;

    /// <summary>
    /// Number of Chaikin smoothing passes applied to shared internal water-water boundary arcs
    /// during vector polygonization. Set to <c>0</c> to keep unsmoothed simplified grid arcs.
    /// </summary>
    public int InternalBoundarySmoothingIterations { get; init; } = 2;

    /// <summary>Validates all ratio, enclosure, dimension, and smoothing bounds, throwing <see cref="ArgumentOutOfRangeException"/> on invalid values.</summary>
    public void Validate()
    {
        if (OceanMinContinentAreaRatio < 0 || OceanMinContinentAreaRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(OceanMinContinentAreaRatio), "Ocean min continent area ratio must be in [0, 0.5].");
        if (OceanMergeConstrictionRatio <= 0 || OceanMergeConstrictionRatio >= 1)
            throw new ArgumentOutOfRangeException(nameof(OceanMergeConstrictionRatio), "Ocean merge constriction ratio must be in (0, 1).");
        if (OceanMinAreaRatio <= 0 || OceanMinAreaRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(OceanMinAreaRatio), "Ocean minimum area ratio must be in (0, 1].");
        if (MaxStraitWidthRatio <= 0 || MaxStraitWidthRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(MaxStraitWidthRatio), "Max strait width ratio must be in (0, 0.5].");
        if (SameLandmassStraitDetourRatio < 1.5)
            throw new ArgumentOutOfRangeException(nameof(SameLandmassStraitDetourRatio), "Same-landmass strait detour ratio must be at least 1.5.");
        if (MinBarrierIslandAreaRatio < 0 || MinBarrierIslandAreaRatio > 0.2)
            throw new ArgumentOutOfRangeException(nameof(MinBarrierIslandAreaRatio), "Min barrier island area ratio must be in [0, 0.2].");
        if (BasinMergeConstrictionRatio <= 0 || BasinMergeConstrictionRatio >= 1)
            throw new ArgumentOutOfRangeException(nameof(BasinMergeConstrictionRatio), "Basin merge constriction ratio must be in (0, 1).");
        if (MinBasinAreaRatio < 0 || MinBasinAreaRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(MinBasinAreaRatio), "Min basin area ratio must be in [0, 0.5].");
        if (SeaMaxAreaRatio <= 0 || SeaMaxAreaRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(SeaMaxAreaRatio), "Sea max area ratio must be in (0, 1].");
        if (SeaMaxClearanceRatio <= 0 || SeaMaxClearanceRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(SeaMaxClearanceRatio), "Sea max clearance ratio must be in (0, 0.5].");
        if (SeaMinEnclosure < 0 || SeaMinEnclosure > 1)
            throw new ArgumentOutOfRangeException(nameof(SeaMinEnclosure), "Sea min enclosure must be in [0, 1].");
        if (SeaHighEnclosureOverride < 0 || SeaHighEnclosureOverride > 1)
            throw new ArgumentOutOfRangeException(nameof(SeaHighEnclosureOverride), "Sea high enclosure override must be in [0, 1].");
        if (GulfMaxAreaRatio < 0 || GulfMaxAreaRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(GulfMaxAreaRatio), "Gulf max area ratio must be in [0, 1].");
        if (GulfMinEnclosure < 0 || GulfMinEnclosure > 1)
            throw new ArgumentOutOfRangeException(nameof(GulfMinEnclosure), "Gulf min enclosure must be in [0, 1].");
        if (ShelteredBayMinEnclosure < 0.5 || ShelteredBayMinEnclosure > 1)
            throw new ArgumentOutOfRangeException(nameof(ShelteredBayMinEnclosure), "Sheltered bay min enclosure must be in [0.5, 1].");
        if (EnclosureHorizonRatio <= 0 || EnclosureHorizonRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(EnclosureHorizonRatio), "Enclosure horizon ratio must be in (0, 1].");
        if (MaxAnalysisDimension < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxAnalysisDimension), "Max analysis dimension cannot be negative.");
        if (InternalBoundarySmoothingIterations < 0 || InternalBoundarySmoothingIterations > 6)
            throw new ArgumentOutOfRangeException(nameof(InternalBoundarySmoothingIterations), "Internal boundary smoothing iterations must be in [0, 6].");
    }
}
