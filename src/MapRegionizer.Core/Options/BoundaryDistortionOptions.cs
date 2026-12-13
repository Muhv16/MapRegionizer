namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling organic distortion of shared interior boundaries between generated land regions.
/// </summary>
public sealed class BoundaryDistortionOptions
{
    /// <summary>Whether to apply boundary distortion to generated regions (default: <see langword="true"/>).</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Subdivision detail factor in <c>(0, 1]</c> controlling curve sampling density (default: <c>0.25</c>).</summary>
    public double Detail { get; init; } = 0.25;
    /// <summary>Maximum perpendicular displacement in canonical map units (&gt;= 0, default: <c>3.25</c>).</summary>
    public double MaxOffset { get; init; } = 3.25;
    /// <summary>Minimum straight boundary length in canonical map units eligible for curving (&gt;= 0, default: <c>7</c>).</summary>
    public double MinLineLengthToCurve { get; init; } = 7;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (Detail <= 0 || Detail > 1) throw new ArgumentOutOfRangeException(nameof(Detail), "Detail must be in (0, 1].");
        if (MaxOffset < 0) throw new ArgumentOutOfRangeException(nameof(MaxOffset), "Max offset cannot be negative.");
        if (MinLineLengthToCurve < 0) throw new ArgumentOutOfRangeException(nameof(MinLineLengthToCurve), "Minimum line length cannot be negative.");
    }
}
