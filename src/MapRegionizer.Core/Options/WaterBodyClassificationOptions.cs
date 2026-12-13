namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling classification of extracted water bodies into oceans, ocean-adjacent seas, inland seas, and inland lakes.
/// </summary>
public sealed class WaterBodyClassificationOptions
{
    /// <summary>Minimum area ratio relative to total water in <c>[0, 1]</c> for a water body to be classified as an ocean/sea (default: <c>0.12</c>).</summary>
    public double OceanSeaMinAreaRatio { get; init; } = 0.12;
    /// <summary>Minimum area ratio relative to total water in <c>[0, 1]</c> for an enclosed water body to be classified as an inland sea (default: <c>0.015</c>).</summary>
    public double InlandSeaMinAreaRatio { get; init; } = 0.015;
    /// <summary>Maximum distance in grid cells (&gt;= 0) from an ocean for a water body to qualify as an ocean-adjacent sea (default: <c>13</c>).</summary>
    public int OceanSeaNearOceanMaxDistanceCells { get; init; } = 13;

    /// <summary>Validates all option bounds and cross-property invariants.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (OceanSeaMinAreaRatio < 0 || OceanSeaMinAreaRatio > 1) throw new ArgumentOutOfRangeException(nameof(OceanSeaMinAreaRatio), "Ocean-sea minimum area ratio must be in [0, 1].");
        if (InlandSeaMinAreaRatio < 0 || InlandSeaMinAreaRatio > 1) throw new ArgumentOutOfRangeException(nameof(InlandSeaMinAreaRatio), "Inland-sea minimum area ratio must be in [0, 1].");
        if (OceanSeaMinAreaRatio < InlandSeaMinAreaRatio) throw new ArgumentOutOfRangeException(nameof(OceanSeaMinAreaRatio), "Ocean-sea minimum area ratio should be greater than or equal to inland-sea minimum area ratio.");
        if (OceanSeaNearOceanMaxDistanceCells < 0) throw new ArgumentOutOfRangeException(nameof(OceanSeaNearOceanMaxDistanceCells), "Ocean-sea near-ocean distance cannot be negative.");
    }
}
