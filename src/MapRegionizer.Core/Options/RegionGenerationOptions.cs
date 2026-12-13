namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling Voronoi-based partitioning of landmasses into strategic land regions.
/// </summary>
public sealed class RegionGenerationOptions
{
    /// <summary>Target land region area in canonical world units squared (&gt; 0, default: <c>400</c>).</summary>
    public uint TargetArea { get; init; } = 400;
    /// <summary>Seed-point density multiplier (&gt; 0) relative to <see cref="TargetArea"/> before region merging (default: <c>4</c>).</summary>
    public double PointsMultiplier { get; init; } = 4;
    /// <summary>Minimum allowed region area ratio relative to <see cref="TargetArea"/> in <c>(0, 1]</c> (default: <c>0.75</c>).</summary>
    public double MinAreaRatio { get; init; } = 0.75;
    /// <summary>Maximum allowed region area ratio relative to <see cref="TargetArea"/> (&gt;= 1, default: <c>1.75</c>).</summary>
    public double MaxAreaRatio { get; init; } = 1.75;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (TargetArea == 0) throw new ArgumentOutOfRangeException(nameof(TargetArea), "Target area must be greater than zero.");
        if (PointsMultiplier <= 0) throw new ArgumentOutOfRangeException(nameof(PointsMultiplier), "Points multiplier must be greater than zero.");
        if (MinAreaRatio <= 0 || MinAreaRatio > 1) throw new ArgumentOutOfRangeException(nameof(MinAreaRatio), "Minimum area ratio must be in (0, 1].");
        if (MaxAreaRatio < 1) throw new ArgumentOutOfRangeException(nameof(MaxAreaRatio), "Maximum area ratio must be at least 1.");
    }
}
