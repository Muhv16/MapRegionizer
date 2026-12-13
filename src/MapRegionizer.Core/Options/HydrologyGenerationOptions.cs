namespace MapRegionizer.Core.Options;

/// <summary>
/// Options controlling river network generation, tributaries, endorheic basins, deltas, and meandering.
/// </summary>
public sealed class HydrologyGenerationOptions
{
    /// <summary>Overall river network density multiplier (&gt;= 0, default: <c>1</c>).</summary>
    public double RiverDensity { get; init; } = 1;
    /// <summary>River source density multiplier in mountain regions (&gt;= 0, default: <c>0.58</c>).</summary>
    public double MountainRiverDensity { get; init; } = 0.58;
    /// <summary>Maximum number of river sources per mountain cluster (&gt;= 0; <c>0</c> uses automatic default).</summary>
    public int MaxMountainSourcesPerCluster { get; init; } = 0;
    /// <summary>Minimum spacing in grid cells between mountain river sources (&gt;= 0; <c>0</c> uses automatic default).</summary>
    public int MinMountainSourceSpacing { get; init; } = 0;
    /// <summary>Multiplier scaling the target count of major rivers (&gt;= 0, default: <c>1.5</c>).</summary>
    public double MajorRiverCountMultiplier { get; init; } = 1.5;
    /// <summary>Multiplier scaling the target count of long continental rivers (&gt;= 0, default: <c>1.3</c>).</summary>
    public double LongRiverCountMultiplier { get; init; } = 1.3;
    /// <summary>Overall tributary generation density multiplier (&gt;= 0, default: <c>1.0</c>).</summary>
    public double TributaryDensity { get; init; } = 1.0;
    /// <summary>Additional tributary density multiplier along major rivers (&gt;= 0, default: <c>1.0</c>).</summary>
    public double MajorRiverTributaryMultiplier { get; init; } = 1.0;
    /// <summary>Weighting factor favoring inflows into lakes with active outlets (&gt;= 0, default: <c>0.45</c>).</summary>
    public double LakeOutletInflowForceMultiplier { get; init; } = 0.45;
    /// <summary>Probability in <c>[0, 1]</c> of forming endorheic (closed) drainage basins (default: <c>0.22</c>).</summary>
    public double EndorheicBasinChance { get; init; } = 0.22;
    /// <summary>Maximum number of endorheic basins allowed on the map (&gt;= 0, default: <c>3</c>).</summary>
    public int MaxEndorheicBasins { get; init; } = 3;
    /// <summary>Frequency multiplier for generating river deltas at mouths (&gt;= 0, default: <c>0.8</c>).</summary>
    public double DeltaFrequency { get; init; } = 0.8;
    /// <summary>Lowland river meandering amplitude in <c>[0, 1]</c> (default: <c>0.65</c>).</summary>
    public double MeanderStrength { get; init; } = 0.65;
    /// <summary>Strictness threshold in <c>[0, 1]</c> for selecting lake outlet spillways (default: <c>0.35</c>).</summary>
    public double LakeOutletStrictness { get; init; } = 0.35;
    /// <summary>Whether river routing preserves the original mask coastline (default: <see langword="true"/>).</summary>
    public bool PreserveCoastline { get; init; } = true;
    /// <summary>Whether rivers are allowed to carve channels into the elevation grid (default: <see langword="true"/>).</summary>
    public bool AllowRiverCarving { get; init; } = true;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (RiverDensity < 0) throw new ArgumentOutOfRangeException(nameof(RiverDensity), "River density cannot be negative.");
        if (MountainRiverDensity < 0) throw new ArgumentOutOfRangeException(nameof(MountainRiverDensity), "Mountain river density cannot be negative.");
        if (MaxMountainSourcesPerCluster < 0) throw new ArgumentOutOfRangeException(nameof(MaxMountainSourcesPerCluster), "Mountain source cluster cap cannot be negative.");
        if (MinMountainSourceSpacing < 0) throw new ArgumentOutOfRangeException(nameof(MinMountainSourceSpacing), "Mountain source spacing cannot be negative.");
        if (MajorRiverCountMultiplier < 0) throw new ArgumentOutOfRangeException(nameof(MajorRiverCountMultiplier), "Major river count multiplier cannot be negative.");
        if (LongRiverCountMultiplier < 0) throw new ArgumentOutOfRangeException(nameof(LongRiverCountMultiplier), "Long river count multiplier cannot be negative.");
        if (TributaryDensity < 0) throw new ArgumentOutOfRangeException(nameof(TributaryDensity), "Tributary density cannot be negative.");
        if (MajorRiverTributaryMultiplier < 0) throw new ArgumentOutOfRangeException(nameof(MajorRiverTributaryMultiplier), "Major river tributary multiplier cannot be negative.");
        if (LakeOutletInflowForceMultiplier < 0) throw new ArgumentOutOfRangeException(nameof(LakeOutletInflowForceMultiplier), "Lake outlet inflow force multiplier cannot be negative.");
        if (EndorheicBasinChance < 0 || EndorheicBasinChance > 1) throw new ArgumentOutOfRangeException(nameof(EndorheicBasinChance), "Endorheic basin chance must be in [0, 1].");
        if (MaxEndorheicBasins < 0) throw new ArgumentOutOfRangeException(nameof(MaxEndorheicBasins), "Max endorheic basins cannot be negative.");
        if (DeltaFrequency < 0) throw new ArgumentOutOfRangeException(nameof(DeltaFrequency), "Delta frequency cannot be negative.");
        if (MeanderStrength < 0 || MeanderStrength > 1) throw new ArgumentOutOfRangeException(nameof(MeanderStrength), "Meander strength must be in [0, 1].");
        if (LakeOutletStrictness < 0 || LakeOutletStrictness > 1) throw new ArgumentOutOfRangeException(nameof(LakeOutletStrictness), "Lake outlet strictness must be in [0, 1].");
    }
}
