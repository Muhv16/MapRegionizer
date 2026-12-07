namespace MapRegionizer.Core.Options;

public sealed class MaritimeZoneGenerationOptions
{
    /// <summary>
    /// Maximum width of a narrow water channel classified as a strait, expressed as a fraction
    /// of the map's characteristic dimension <c>sqrt(width * height)</c>.
    /// </summary>
    public double MaxStraitWidthRatio { get; init; } = 0.042;

    /// <summary>
    /// Minimum ratio between coastline arc distance and straight-line water width required for
    /// a constriction between two points on the same landmass to be considered a strait.
    /// </summary>
    public double SameLandmassStraitDetourRatio { get; init; } = 4.0;

    /// <summary>
    /// Maximum expansion ratio relative to the narrowest throat width when growing a strait body
    /// along its medial axis.
    /// </summary>
    public double StraitGrowthWidthMultiplier { get; init; } = 1.55;

    /// <summary>
    /// Minimum island area (as a fraction of oceanic water cells) required for an island to act
    /// as a macro-scale barrier during clearance and strait detection.
    /// </summary>
    public double MinBarrierIslandAreaRatio { get; init; } = 0.0004;

    /// <summary>
    /// Saddle-to-peak clearance ratio above which two adjacent water basins are merged during
    /// persistence-filtered watershed segmentation. Lower values produce fewer, broader basins.
    /// </summary>
    public double BasinMergeConstrictionRatio { get; init; } = 0.74;

    /// <summary>
    /// Minimum area of a standalone non-strait basin (sea or gulf) as a fraction of total oceanic
    /// water cells. Smaller pockets are merged into their widest neighbor.
    /// </summary>
    public double MinBasinAreaRatio { get; init; } = 0.0035;

    /// <summary>
    /// Minimum area share of total oceanic water required for a basin to be classified as an ocean.
    /// </summary>
    public double OceanMinAreaRatio { get; init; } = 0.10;

    /// <summary>
    /// Minimum peak clearance radius (as a fraction of <c>sqrt(width * height)</c>) required for
    /// a basin to be classified as an ocean.
    /// </summary>
    public double OceanMinClearanceRatio { get; init; } = 0.075;

    /// <summary>
    /// Maximum mean angular land enclosure allowed for a basin to be classified as an ocean.
    /// </summary>
    public double OceanMaxEnclosure { get; init; } = 0.56;

    /// <summary>
    /// Maximum area share of total oceanic water for a single-exit enclosed basin to be classified
    /// as a gulf rather than a sea.
    /// </summary>
    public double GulfMaxAreaRatio { get; init; } = 0.065;

    /// <summary>
    /// Minimum mean angular land enclosure for a single-exit basin to be classified as a gulf.
    /// </summary>
    public double GulfMinEnclosure { get; init; } = 0.45;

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

    public void Validate()
    {
        if (MaxStraitWidthRatio <= 0 || MaxStraitWidthRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(MaxStraitWidthRatio), "Max strait width ratio must be in (0, 0.5].");
        if (SameLandmassStraitDetourRatio < 1.5)
            throw new ArgumentOutOfRangeException(nameof(SameLandmassStraitDetourRatio), "Same-landmass strait detour ratio must be at least 1.5.");
        if (StraitGrowthWidthMultiplier < 1.0 || StraitGrowthWidthMultiplier > 4.0)
            throw new ArgumentOutOfRangeException(nameof(StraitGrowthWidthMultiplier), "Strait growth width multiplier must be in [1.0, 4.0].");
        if (MinBarrierIslandAreaRatio < 0 || MinBarrierIslandAreaRatio > 0.2)
            throw new ArgumentOutOfRangeException(nameof(MinBarrierIslandAreaRatio), "Min barrier island area ratio must be in [0, 0.2].");
        if (BasinMergeConstrictionRatio <= 0 || BasinMergeConstrictionRatio >= 1)
            throw new ArgumentOutOfRangeException(nameof(BasinMergeConstrictionRatio), "Basin merge constriction ratio must be in (0, 1).");
        if (MinBasinAreaRatio < 0 || MinBasinAreaRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(MinBasinAreaRatio), "Min basin area ratio must be in [0, 0.5].");
        if (OceanMinAreaRatio <= 0 || OceanMinAreaRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(OceanMinAreaRatio), "Ocean minimum area ratio must be in (0, 1].");
        if (OceanMinClearanceRatio <= 0 || OceanMinClearanceRatio > 0.5)
            throw new ArgumentOutOfRangeException(nameof(OceanMinClearanceRatio), "Ocean minimum clearance ratio must be in (0, 0.5].");
        if (OceanMaxEnclosure < 0 || OceanMaxEnclosure > 1)
            throw new ArgumentOutOfRangeException(nameof(OceanMaxEnclosure), "Ocean max enclosure must be in [0, 1].");
        if (GulfMaxAreaRatio < 0 || GulfMaxAreaRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(GulfMaxAreaRatio), "Gulf max area ratio must be in [0, 1].");
        if (GulfMinEnclosure < 0 || GulfMinEnclosure > 1)
            throw new ArgumentOutOfRangeException(nameof(GulfMinEnclosure), "Gulf min enclosure must be in [0, 1].");
        if (EnclosureHorizonRatio <= 0 || EnclosureHorizonRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(EnclosureHorizonRatio), "Enclosure horizon ratio must be in (0, 1].");
        if (MaxAnalysisDimension < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxAnalysisDimension), "Max analysis dimension cannot be negative.");
        if (InternalBoundarySmoothingIterations < 0 || InternalBoundarySmoothingIterations > 6)
            throw new ArgumentOutOfRangeException(nameof(InternalBoundarySmoothingIterations), "Internal boundary smoothing iterations must be in [0, 6].");
    }
}
