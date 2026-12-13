namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling vector polygon extraction from the binary land/water mask.
/// </summary>
public sealed class ShapeExtractionOptions
{
    /// <summary>Douglas-Peucker simplification tolerance in canonical map units (&gt;= 0, default: <c>1</c>).</summary>
    public double SimplifyTolerance { get; init; } = 1;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="SimplifyTolerance"/> is negative.</exception>
    public void Validate()
    {
        if (SimplifyTolerance < 0) throw new ArgumentOutOfRangeException(nameof(SimplifyTolerance), "Simplify tolerance cannot be negative.");
    }
}
