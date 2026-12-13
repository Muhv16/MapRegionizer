#pragma warning disable CS0618

namespace MapRegionizer.Core.Options;

/// <summary>
/// Root configuration object controlling spatial semantics, deterministic seeds,
/// and per-stage parameters for a map generation run.
/// </summary>
public sealed class MapGenerationOptions
{
    private MapSpatialOptions _spatial = MapSpatialOptions.LegacyDefault();
    private bool _spatialWasConfigured;

    /// <summary>Generation spatial semantics. Output coordinates are configured separately.</summary>
    public MapSpatialOptions Spatial
    {
        get => _spatial;
        init
        {
            _spatial = value ?? throw new ArgumentNullException(nameof(value));
            _spatialWasConfigured = true;
        }
    }

    /// <summary>
    /// Legacy alias for <see cref="MapSpatialOptions.UnitsPerCell"/>. It remains
    /// source-compatible while the spatial model migrates away from pixel terminology.
    /// </summary>
    [Obsolete("Use Spatial.UnitsPerCell. This alias is retained for compatibility.")]
    public double PixelSize
    {
        get => Spatial.UnitsPerCell;
        init => _spatial = _spatial with { UnitsPerCell = value };
    }
    /// <summary>
    /// Optional deterministic seed for local generation stages. When <see langword="null"/>,
    /// isolated runs pick a non-deterministic seed; automatic/custom runs fall back to <see cref="WorldSeed"/>.
    /// </summary>
    public int? Seed { get; init; }
    /// <summary>Enables extra diagnostic or debug metadata emission where supported by stages.</summary>
    public bool Debug { get; init; }
    /// <summary>Options controlling raster-to-vector landmass and water polygon extraction.</summary>
    public ShapeExtractionOptions ShapeExtraction { get; init; } = new();
    /// <summary>Options controlling ocean, inland sea, and lake classification.</summary>
    public WaterBodyClassificationOptions WaterBodies { get; init; } = new();
    /// <summary>Options controlling oceanic basin, marginal sea, gulf, and strait segmentation.</summary>
    public MaritimeZoneGenerationOptions MaritimeZones { get; init; } = new();
    /// <summary>Options controlling landmass partitioning into strategic regions.</summary>
    public RegionGenerationOptions Regions { get; init; } = new();
    /// <summary>Options controlling organic boundary distortion applied to canonical region edges.</summary>
    public BoundaryDistortionOptions Boundaries { get; init; } = new();
    /// <summary>Obsolete legacy projection selector retained for backward compatibility; use <see cref="Spatial"/> instead.</summary>
    [Obsolete("Use Spatial.Projection is represented by WorldModel, Coverage, GridMapping, and Topology.")]
    public MapProjectionMode ProjectionMode { get; init; } = MapProjectionMode.EquirectangularWorld;
    /// <summary>
    /// Stable seed for world-context generation.  Legacy callers may continue
    /// using <see cref="Seed"/>; when both are supplied WorldSeed governs
    /// automatic world identity while Seed keeps local compatibility paths
    /// reproducible.
    /// </summary>
    public int? WorldSeed { get; init; }
    /// <summary>Options controlling tectonic plate simulation, crust fields, and boundaries.</summary>
    public TectonicPlateGenerationOptions TectonicPlates { get; init; } = new();
    /// <summary>Options controlling terrain elevation synthesis and landform shaping.</summary>
    public ElevationGenerationOptions Elevation { get; init; } = new();
    /// <summary>Options controlling flow routing, drainage basins, rivers, and endorheic lakes.</summary>
    public HydrologyGenerationOptions Hydrology { get; init; } = new();
    /// <summary>Options controlling atmospheric circulation, temperature, precipitation, and biomes.</summary>
    public ClimateGenerationOptions Climate { get; init; } = new();

    /// <summary>
    /// Returns a copy with the supplied generation-space descriptor. Output
    /// coordinate choices are intentionally not part of this object.
    /// </summary>
    public MapGenerationOptions WithSpatial(MapSpatialOptions spatial)
    {
        ArgumentNullException.ThrowIfNull(spatial);
        return new MapGenerationOptions
        {
            Spatial = spatial,
            Seed = Seed,
            WorldSeed = WorldSeed,
            Debug = Debug,
            ShapeExtraction = ShapeExtraction,
            WaterBodies = WaterBodies,
            MaritimeZones = MaritimeZones,
            Regions = Regions,
            Boundaries = Boundaries,
            ProjectionMode = ProjectionMode,
            TectonicPlates = TectonicPlates,
            Elevation = Elevation,
            Hydrology = Hydrology,
            Climate = Climate
        };
    }

    /// <summary>
    /// Returns spatial options while honoring an explicitly supplied legacy
    /// projection when no new spatial configuration was provided.
    /// </summary>
    public MapSpatialOptions EffectiveSpatial =>
        !_spatialWasConfigured && ProjectionMode != MapProjectionMode.EquirectangularWorld
            ? MapSpatialOptions.FromLegacy(ProjectionMode, Spatial.UnitsPerCell)
            : Spatial;

    /// <summary>Validates <see cref="EffectiveSpatial"/> and every stage option group, throwing on out-of-range values.</summary>
    public void Validate()
    {
        EffectiveSpatial.Validate();
        ShapeExtraction.Validate();
        WaterBodies.Validate();
        MaritimeZones.Validate();
        Regions.Validate();
        Boundaries.Validate();
        TectonicPlates.Validate();
        Elevation.Validate();
        Hydrology.Validate();
        Climate.Validate();
    }
}
