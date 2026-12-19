namespace MapRegionizer.Core.Options;

/// <summary>
/// Controls how terrain-guided region generation interacts with optional <see cref="Generation.MapDataKeys.Elevation"/>
/// and <see cref="Generation.MapDataKeys.Hydrology"/> pipeline stages.
/// </summary>
public enum RegionTerrainDependencyMode
{
    /// <summary>
    /// Uses <see cref="Generation.MapDataKeys.Elevation"/> and <see cref="Generation.MapDataKeys.Hydrology"/> when they
    /// are already generated and up to date in the session context; otherwise falls back to geometry-only generation
    /// without running terrain stages.
    /// </summary>
    UseIfAvailable,
    /// <summary>
    /// Requests <see cref="Generation.MapDataKeys.Elevation"/> and <see cref="Generation.MapDataKeys.Hydrology"/> before
    /// generating regions whenever their producer stages are registered in the active pipeline, while still falling back
    /// cleanly on pipelines without terrain stages.
    /// </summary>
    EnsureIfRegistered
}

/// <summary>
/// Optional settings controlling how land region borders align with rivers, mountain transitions, ridges, and watersheds.
/// </summary>
public sealed class RegionTerrainGuidanceOptions
{
    /// <summary>Enables terrain- and hydrology-guided region partitioning (default: <see langword="false"/>).</summary>
    public bool Enabled { get; init; }
    /// <summary>Policy governing optional dependence on Elevation and Hydrology stages (default: <see cref="RegionTerrainDependencyMode.UseIfAvailable"/>).</summary>
    public RegionTerrainDependencyMode DependencyMode { get; init; } = RegionTerrainDependencyMode.UseIfAvailable;
    /// <summary>Strength of river-channel barrier penalty so region boundaries follow rivers (&gt;= 0, default: <c>1.0</c>).</summary>
    public double RiverWeight { get; init; } = 1.0;
    /// <summary>Minimum stream order (<see cref="Domain.RiverSegment.Order"/>) considered as a region boundary barrier (&gt;= 1, default: <c>1</c>).</summary>
    public int MinRiverOrder { get; init; } = 1;
    /// <summary>When <see langword="true"/>, only rivers with <see cref="Domain.RiverSegment.IsMajor"/> act as boundary barriers (default: <see langword="false"/>).</summary>
    public bool MajorRiversOnly { get; init; }
    /// <summary>When <see langword="true"/>, shared region arcs running along a river snap to its continuous simulated polyline (default: <see langword="true"/>).</summary>
    public bool SnapBordersToRivers { get; init; } = true;
    /// <summary>Strength of lowland/foothill-to-mountain transition barrier (&gt;= 0, default: <c>0.85</c>).</summary>
    public double MountainTransitionWeight { get; init; } = 0.85;
    /// <summary>Strength of mountain crest/ridge barrier attenuated at passes (&gt;= 0, default: <c>0.5</c>).</summary>
    public double RidgeWeight { get; init; } = 0.5;
    /// <summary>Strength of drainage-basin divide preference (&gt;= 0, default: <c>0.15</c>).</summary>
    public double WatershedWeight { get; init; } = 0.15;
    /// <summary>Amplitude of resolution-independent organic cost modulation across flat plains in <c>[0, 1]</c> (default: <c>0.25</c>).</summary>
    public double OrganicNoiseStrength { get; init; } = 0.25;
    /// <summary>Number of centroidal/medoid relaxation passes balancing region sizes in <c>[0, 5]</c> (default: <c>1</c>).</summary>
    public int RelaxationIterations { get; init; } = 1;
    /// <summary>Number of pinned Chaikin smoothing passes applied to internal shared arcs in <c>[0, 4]</c> (default: <c>2</c>).</summary>
    public int BoundarySmoothingIterations { get; init; } = 2;

    /// <summary>Validates all terrain-guidance option bounds.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(DependencyMode))
            throw new ArgumentOutOfRangeException(nameof(DependencyMode), "Unknown terrain dependency mode.");
        if (!double.IsFinite(RiverWeight) || RiverWeight < 0)
            throw new ArgumentOutOfRangeException(nameof(RiverWeight), "River weight must be finite and non-negative.");
        if (MinRiverOrder < 1)
            throw new ArgumentOutOfRangeException(nameof(MinRiverOrder), "Minimum river order must be at least 1.");
        if (!double.IsFinite(MountainTransitionWeight) || MountainTransitionWeight < 0)
            throw new ArgumentOutOfRangeException(nameof(MountainTransitionWeight), "Mountain transition weight must be finite and non-negative.");
        if (!double.IsFinite(RidgeWeight) || RidgeWeight < 0)
            throw new ArgumentOutOfRangeException(nameof(RidgeWeight), "Ridge weight must be finite and non-negative.");
        if (!double.IsFinite(WatershedWeight) || WatershedWeight < 0)
            throw new ArgumentOutOfRangeException(nameof(WatershedWeight), "Watershed weight must be finite and non-negative.");
        if (!double.IsFinite(OrganicNoiseStrength) || OrganicNoiseStrength < 0 || OrganicNoiseStrength > 1)
            throw new ArgumentOutOfRangeException(nameof(OrganicNoiseStrength), "Organic noise strength must be in [0, 1].");
        if (RelaxationIterations < 0 || RelaxationIterations > 5)
            throw new ArgumentOutOfRangeException(nameof(RelaxationIterations), "Relaxation iterations must be in [0, 5].");
        if (BoundarySmoothingIterations < 0 || BoundarySmoothingIterations > 4)
            throw new ArgumentOutOfRangeException(nameof(BoundarySmoothingIterations), "Boundary smoothing iterations must be in [0, 4].");
    }
}

/// <summary>
/// Options controlling partitioning of landmasses into strategic land regions.
/// </summary>
public sealed class RegionGenerationOptions
{
    /// <summary>Target land region area in canonical world units squared (&gt; 0, default: <c>400</c>). Used when <see cref="TargetDiameterKm"/> is <see langword="null"/>.</summary>
    public uint TargetArea { get; init; } = 400;
    /// <summary>
    /// Optional target mean region diameter across in physical kilometers (&gt; 0, default: <see langword="null"/>).
    /// When specified, physical target area is computed as <c>(pi / 4) * TargetDiameterKm^2</c> and overrides <see cref="TargetArea"/>.
    /// </summary>
    public double? TargetDiameterKm { get; init; }
    /// <summary>Seed-point density multiplier (&gt; 0) relative to target size before region merging (default: <c>4</c>).</summary>
    public double PointsMultiplier { get; init; } = 4;
    /// <summary>Minimum allowed region area ratio relative to target size in <c>(0, 1]</c> (default: <c>0.75</c>).</summary>
    public double MinAreaRatio { get; init; } = 0.75;
    /// <summary>Maximum allowed region area ratio relative to target size (&gt;= 1, default: <c>1.75</c>).</summary>
    public double MaxAreaRatio { get; init; } = 1.75;
    /// <summary>Optional settings aligning land region borders with rivers, mountain transitions, and ridges.</summary>
    public RegionTerrainGuidanceOptions TerrainGuidance { get; init; } = new();

    /// <summary>Gets the target physical area in km² derived from <see cref="TargetDiameterKm"/>, or <see langword="null"/> when using <see cref="TargetArea"/>.</summary>
    public double? TargetAreaKm2 => TargetDiameterKm is { } diameter ? Math.PI * 0.25 * diameter * diameter : null;

    /// <summary>Validates all option bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any property is outside its valid range.</exception>
    public void Validate()
    {
        if (TargetArea == 0) throw new ArgumentOutOfRangeException(nameof(TargetArea), "Target area must be greater than zero.");
        if (TargetDiameterKm.HasValue && (!double.IsFinite(TargetDiameterKm.Value) || TargetDiameterKm.Value <= 0))
            throw new ArgumentOutOfRangeException(nameof(TargetDiameterKm), "Target diameter in km must be finite and greater than zero.");
        if (!double.IsFinite(PointsMultiplier) || PointsMultiplier <= 0) throw new ArgumentOutOfRangeException(nameof(PointsMultiplier), "Points multiplier must be greater than zero.");
        if (!double.IsFinite(MinAreaRatio) || MinAreaRatio <= 0 || MinAreaRatio > 1) throw new ArgumentOutOfRangeException(nameof(MinAreaRatio), "Minimum area ratio must be in (0, 1].");
        if (!double.IsFinite(MaxAreaRatio) || MaxAreaRatio < 1) throw new ArgumentOutOfRangeException(nameof(MaxAreaRatio), "Maximum area ratio must be at least 1.");
        ArgumentNullException.ThrowIfNull(TerrainGuidance);
        TerrainGuidance.Validate();
    }
}
