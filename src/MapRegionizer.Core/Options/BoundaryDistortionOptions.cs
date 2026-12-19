namespace MapRegionizer.Core.Options;

/// <summary>Algorithm used by <see cref="Generation.Stages.DistortRegionBoundariesStage"/> to curve shared interior borders.</summary>
public enum BoundaryDistortionAlgorithm
{
    /// <summary>Historical per-segment parabolic distortion preserving legacy fixed-seed compatibility.</summary>
    Legacy,
    /// <summary>Multi-octave perpendicular displacement over maximal shared arcs with per-arc topology fallback.</summary>
    Organic
}

/// <summary>
/// Options controlling organic distortion of shared interior boundaries between generated land regions.
/// </summary>
public sealed class BoundaryDistortionOptions
{
    /// <summary>Whether to apply boundary distortion to generated regions (default: <see langword="true"/>).</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Boundary curving algorithm (default: <see cref="BoundaryDistortionAlgorithm.Legacy"/>).</summary>
    public BoundaryDistortionAlgorithm Algorithm { get; init; } = BoundaryDistortionAlgorithm.Legacy;
    /// <summary>Subdivision detail factor in <c>(0, 1]</c> controlling curve sampling density (default: <c>0.25</c>).</summary>
    public double Detail { get; init; } = 0.25;
    /// <summary>Maximum perpendicular displacement in canonical map units (&gt;= 0, default: <c>3.25</c>). Overridden by <see cref="MaxOffsetKm"/> when specified.</summary>
    public double MaxOffset { get; init; } = 3.25;
    /// <summary>Optional maximum perpendicular displacement in physical kilometers (&gt;= 0, default: <see langword="null"/>).</summary>
    public double? MaxOffsetKm { get; init; }
    /// <summary>Minimum straight boundary length in canonical map units eligible for curving (&gt;= 0, default: <c>7</c>).</summary>
    public double MinLineLengthToCurve { get; init; } = 7;
    /// <summary>
    /// When <see langword="true"/> (default), borders already shaped by terrain-guided region generation are preserved
    /// so random post-distortion does not pull borders off rivers or mountain transitions.
    /// </summary>
    public bool PreserveTerrainAlignedBorders { get; init; } = true;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(Algorithm)) throw new ArgumentOutOfRangeException(nameof(Algorithm), "Unknown boundary distortion algorithm.");
        if (!double.IsFinite(Detail) || Detail <= 0 || Detail > 1) throw new ArgumentOutOfRangeException(nameof(Detail), "Detail must be in (0, 1].");
        if (!double.IsFinite(MaxOffset) || MaxOffset < 0) throw new ArgumentOutOfRangeException(nameof(MaxOffset), "Max offset cannot be negative.");
        if (MaxOffsetKm.HasValue && (!double.IsFinite(MaxOffsetKm.Value) || MaxOffsetKm.Value < 0))
            throw new ArgumentOutOfRangeException(nameof(MaxOffsetKm), "Max offset in km must be finite and non-negative.");
        if (!double.IsFinite(MinLineLengthToCurve) || MinLineLengthToCurve < 0) throw new ArgumentOutOfRangeException(nameof(MinLineLengthToCurve), "Minimum line length cannot be negative.");
    }
}
