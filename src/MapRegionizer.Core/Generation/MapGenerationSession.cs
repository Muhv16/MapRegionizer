using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Tectonics;
using MapRegionizer.Core.Terrain;
using NetTopologySuite.Geometries;
using System.Threading;

namespace MapRegionizer.Core.Generation;

/// <summary>
/// Stateful handle for running, inspecting, and incrementally regenerating a
/// <see cref="MapGenerationPipeline"/> over a <see cref="MapGenerationRequest"/>.
/// </summary>
public sealed class MapGenerationSession
{
    private readonly MapGenerationPipeline _pipeline;
    private readonly MapGenerationContext _context;
    private readonly MapGenerationRequest _request;

    private MapGenerationSession(MapGenerationContext context, MapGenerationPipeline pipeline, MapGenerationRequest request)
    {
        _context = context;
        _pipeline = pipeline;
        _request = request;
    }

    /// <summary>
    /// Creates an isolated legacy-compatible session directly from a <see cref="MapMask"/>.
    /// </summary>
    /// <param name="mask">Binary land/water raster covering the map.</param>
    /// <param name="options">Optional generation options; defaults to <see cref="MapGenerationOptions"/>.</param>
    /// <param name="pipeline">Optional custom pipeline; defaults to the standard built-in pipeline.</param>
    /// <param name="geometryFactory">Optional NetTopologySuite geometry factory.</param>
    public static MapGenerationSession Create(MapMask mask, MapGenerationOptions? options = null, MapGenerationPipeline? pipeline = null, GeometryFactory? geometryFactory = null)
    {
        ArgumentNullException.ThrowIfNull(mask);
        var request = MapGenerationRequest.Legacy(mask, options);
        return Create(request, pipeline, geometryFactory);
    }

    /// <summary>
    /// Creates a session for the specified world-aligned <paramref name="request"/>.
    /// </summary>
    /// <param name="request">Immutable generation request specifying domains, mask source, options, and world context.</param>
    /// <param name="pipeline">Optional custom pipeline; defaults to the standard built-in pipeline.</param>
    /// <param name="geometryFactory">Optional NetTopologySuite geometry factory.</param>
    public static MapGenerationSession Create(MapGenerationRequest request, MapGenerationPipeline? pipeline = null, GeometryFactory? geometryFactory = null)
    {
        return Create(request, geometrySeed: null, pipeline: pipeline, geometryFactory: geometryFactory);
    }

    /// <summary>
    /// Creates a session from a raster mask plus explicit authoritative vector
    /// geometry. Supplied geometry is installed as available pipeline data, so
    /// the normal landmass and region producers are skipped automatically.
    /// </summary>
    public static MapGenerationSession Create(
        MapGenerationRequest request,
        MapGeometrySeed? geometrySeed,
        MapGenerationPipeline? pipeline = null,
        GeometryFactory? geometryFactory = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        geometryFactory ??= new GeometryFactory();
        pipeline ??= MapGenerationPipelineBuilder.CreateDefault().Build();
        request.ValidateFiniteHalo(pipeline);
        var mask = request.MaskSource?.GetMask(request.WorkingDomain.Window)
            ?? throw new InvalidOperationException("A mask source is required to materialize the working domain.");
        if (!mask.Window.Equals(request.WorkingDomain.Window))
            throw new ArgumentException($"Mask source returned {mask.Window}; expected {request.WorkingDomain.Window}.", nameof(request));

        var requestedSpatial = request.Options.EffectiveSpatial;
        var workingOptions = PrepareWorkingOptions(request, requestedSpatial);
        var randomSeed = workingOptions.Seed ?? (request.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom
            ? request.WorldSeed
            : Random.Shared.Next());
        var context = new MapGenerationContext(
            mask,
            workingOptions,
            geometryFactory,
            randomSeed,
            request.RequestedDomain,
            request.WorkingDomain,
            request.WorldContextMode,
            request.ClimateBoundary,
            request.HydrologyBoundary,
            requestedSpatial,
            request.IsLegacyCompatibilityRequest,
            geometrySeed);

        return new MapGenerationSession(context, pipeline, request);
    }

    /// <summary>Snapshot of the generated map cropped to <see cref="RequestedDomain"/>.</summary>
    public GeneratedMap CurrentMap => _context.ToGeneratedMap();
    /// <summary>Working-domain land/water mask materialized from the request.</summary>
    public MapMask Mask => _context.Mask;
    /// <summary>Alias for <see cref="Mask"/> emphasizing that it spans <see cref="WorkingDomain"/>.</summary>
    public MapMask WorkingMask => _context.Mask;
    /// <summary>Final requested output window within the world grid.</summary>
    public RequestedDomain RequestedDomain => _context.RequestedDomain;
    /// <summary>Expanded world-aligned execution window containing <see cref="RequestedDomain"/>.</summary>
    public WorkingDomain WorkingDomain => _context.WorkingDomain;
    /// <summary>World-context policy governing boundaries outside <see cref="WorkingDomain"/>.</summary>
    public WorldContextMode WorldContextMode => _context.WorldContextMode;
    /// <summary>Alias for <see cref="WorldContextMode"/>.</summary>
    public WorldContextMode ContextMode => WorldContextMode;
    /// <summary>Obsolete projection of <see cref="WorldContextMode"/>.</summary>
    [Obsolete("Use WorldContextMode. Legacy maps to Isolated plus legacy compatibility semantics.")]
    public RegionalGenerationMode GenerationMode => _context.GenerationMode;
    /// <summary>Effective deterministic seed used for world-scale context.</summary>
    public int WorldSeed => _context.WorldSeed;
    /// <summary>Climate boundary conditions applied at the edges of <see cref="WorkingDomain"/>.</summary>
    public IClimateBoundaryContext ClimateBoundary => _context.ClimateBoundary;
    /// <summary>Hydrology boundary conditions applied at the edges of <see cref="WorkingDomain"/>.</summary>
    public IHydrologyBoundaryContext HydrologyBoundary => _context.HydrologyBoundary;
    /// <summary>Alias for <see cref="ClimateBoundary"/>.</summary>
    public IClimateBoundaryContext ClimateBoundaryContext => _context.ClimateBoundary;
    /// <summary>Alias for <see cref="HydrologyBoundary"/>.</summary>
    public IHydrologyBoundaryContext HydrologyBoundaryContext => _context.HydrologyBoundary;
    /// <summary>World-scale tectonic identity, if generated.</summary>
    public TectonicWorldContext? TectonicWorldContext => _context.TectonicWorldContext;
    /// <summary>World-scale climate context, if generated.</summary>
    public ClimateWorldContext? ClimateWorldContext => _context.ClimateWorldContext;
    /// <summary>Active working-domain generation options.</summary>
    public MapGenerationOptions Options => _context.Options;
    /// <summary>Immutable spatial services for the working domain.</summary>
    public MapSpatialContext SpatialContext => _context.SpatialContext;
    /// <summary>Canonical spatial reference descriptor for the working domain.</summary>
    public MapSpatialReference SpatialReference => _context.SpatialReference;
    /// <summary>Current working-domain landmass polygons.</summary>
    public IReadOnlyList<Landmass> Landmasses => _context.Landmasses;
    /// <summary>Current working-domain water body polygons.</summary>
    public IReadOnlyList<WaterBody> WaterBodies => _context.WaterBodies;
    /// <summary>Current water body connectivity topology, if generated.</summary>
    public WaterBodyTopology? WaterBodyTopology => _context.WaterBodyTopology;
    /// <summary>Current maritime zones (oceans, seas, gulfs, straits), if generated.</summary>
    public MaritimeZoneMap? MaritimeZones => _context.MaritimeZones;
    /// <summary>Current canonicalized pre-distortion regions.</summary>
    public IReadOnlyList<MapRegion> RawRegions => _context.RawRegions;
    /// <summary>Current intermediate region draft, if available.</summary>
    public RegionDraft? RegionDraft => _context.RegionDraft;
    /// <summary>Indicates whether an external caller-supplied region draft is active.</summary>
    public bool UsesExternalRegionDraft => _context.ExternalRegionDraft is not null;
    /// <summary>Diagnostics from the most recent region draft canonicalization.</summary>
    public IReadOnlyList<RegionDiagnostic> RegionDiagnostics => _context.RegionDiagnostics;
    /// <summary>Current final distorted region polygons.</summary>
    public IReadOnlyList<MapRegion> Regions => _context.Regions;
    /// <summary>Current macro-crustal architecture, if generated.</summary>
    public CrustalArchitectureMap? CrustalArchitecture => _context.CrustalArchitecture;
    /// <summary>Current tectonic history, if generated.</summary>
    public TectonicHistory? TectonicHistory => _context.TectonicHistory;
    /// <summary>Current crustal field map, if generated.</summary>
    public CrustFieldMap? CrustFields => _context.CrustFields;
    /// <summary>Current tectonic plate domain map, if generated.</summary>
    public PlateDomainMap? PlateDomains => _context.PlateDomains;
    /// <summary>Current tectonic boundary map, if generated.</summary>
    public TectonicBoundaryMap? TectonicBoundaries => _context.TectonicBoundaries;
    /// <summary>Current orogen province map, if generated.</summary>
    public OrogenProvinceMap? OrogenProvinces => _context.OrogenProvinces;
    /// <summary>Current rift province map, if generated.</summary>
    public RiftProvinceMap? RiftProvinces => _context.RiftProvinces;
    /// <summary>Current sedimentary basin map, if generated.</summary>
    public SedimentaryBasinMap? SedimentaryBasins => _context.SedimentaryBasins;
    /// <summary>Current tectonic feature map, if generated.</summary>
    public TectonicFeatureMap? TectonicFeatures => _context.TectonicFeatures;
    /// <summary>Current pre-hydrology base terrain map, if generated.</summary>
    public ElevationMap? BaseTerrain => _context.BaseTerrain;
    /// <summary>Current generated lake map, if generated.</summary>
    public GeneratedLakeMap? GeneratedLakes => _context.GeneratedLakes;
    /// <summary>Current final elevation map, if generated.</summary>
    public ElevationMap? Elevation => _context.Elevation;
    /// <summary>Current water surface elevation map, if generated.</summary>
    public WaterSurfaceMap? WaterSurfaces => _context.WaterSurfaces;
    /// <summary>Current hydrology map, if generated.</summary>
    public HydrologyMap? Hydrology => _context.Hydrology;
    /// <summary>Current climate map, if generated.</summary>
    public ClimateMap? Climate => _context.Climate;
    /// <summary>Current rasterized tectonic plate map, if generated.</summary>
    public TectonicPlateMap? TectonicPlates => _context.TectonicPlates;
    /// <summary>Current rasterized region ID grid, if generated.</summary>
    public RegionRaster? RegionRaster => _context.RegionRaster;

    /// <summary>Returns <see langword="true"/> when <paramref name="key"/> has been populated, even if currently dirty.</summary>
    public bool IsAvailable(MapDataKey key) => _context.IsAvailable(key);
    /// <summary>Returns <see langword="true"/> when <paramref name="key"/> is marked dirty and requires regeneration.</summary>
    public bool IsDirty(MapDataKey key) => _context.IsDirty(key);
    /// <summary>Returns <see langword="true"/> when <paramref name="key"/> is available and up to date.</summary>
    public bool Has(MapDataKey key) => _context.Has(key);

    /// <summary>Executes all stages in the pipeline that are missing or dirty.</summary>
    public void RunFull() => _pipeline.RunFull(_context);

    /// <summary>Executes only the dependency subgraph required to produce <paramref name="target"/>.</summary>
    public void RunUntil(MapDataKey target) => _pipeline.RunUntil(_context, target);

    /// <summary>Executes the dependency subgraph required to produce <paramref name="target"/>, observing <paramref name="cancellationToken"/> between stages.</summary>
    public void RunUntil(MapDataKey target, CancellationToken cancellationToken) =>
        _pipeline.RunUntil(_context, target, cancellationToken);

    /// <summary>Marks <paramref name="target"/> and its downstream dependents dirty, then runs until <paramref name="target"/> is rebuilt.</summary>
    public void Regenerate(MapDataKey target) => _pipeline.Regenerate(_context, target);

    /// <summary>
    /// Applies updated generation options and marks <paramref name="dirtyRoots"/> (plus spatial or world-seed roots when changed) and their downstream dependents dirty.
    /// </summary>
    /// <param name="options">Updated generation options for the requested domain.</param>
    /// <param name="dirtyRoots">Data keys whose producers should be invalidated due to the option change.</param>
    public void UpdateOptions(MapGenerationOptions options, IEnumerable<MapDataKey> dirtyRoots)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dirtyRoots);

        var spatialChanged = !Equals(_context.RequestedSpatialOptions, options.EffectiveSpatial);
        var worldSeedChanged = _context.Options.WorldSeed != options.WorldSeed || _context.Options.Seed != options.Seed;
        var workingOptions = PrepareWorkingOptions(options, _request, options.EffectiveSpatial);
        _context.UpdateOptions(workingOptions, options.EffectiveSpatial);
        var roots = dirtyRoots.ToHashSet();
        if (spatialChanged)
            roots.Add(MapDataKeys.SpatialContext);
        if (worldSeedChanged)
            roots.Add(MapDataKeys.WorldSeed);

        _pipeline.MarkDirty(_context, roots);
    }

    /// <summary>
    /// Uses a user/imported draft as the single source of future raw regions.
    /// Only the region branch becomes dirty; terrain and climate remain available.
    /// Pass <see langword="null"/> to return to automatic region drafts.
    /// </summary>
    public void SetRegionDraft(RegionDraft? draft)
    {
        _context.SetExternalRegionDraft(draft);
        _pipeline.MarkDirty(_context, [MapDataKeys.RegionDraft]);
    }

    private static MapGenerationOptions PrepareWorkingOptions(MapGenerationRequest request, MapSpatialOptions requestedSpatial) =>
        PrepareWorkingOptions(request.Options, request, requestedSpatial);

    private static MapGenerationOptions PrepareWorkingOptions(MapGenerationOptions options, MapGenerationRequest request, MapSpatialOptions requestedSpatial)
    {
        var spatial = requestedSpatial;
        if (spatial.Coverage.Kind == MapCoverageKind.Regional &&
            spatial.Topology == GridTopologyKind.CylindricalX &&
            spatial.LegacyCompatibility == LegacyCompatibilityProfile.None)
        {
            spatial = spatial with { Topology = GridTopologyKind.OpenRectangular };
        }

        if (!request.RequestedDomain.Window.Equals(request.WorkingDomain.Window) && spatial.Coverage.Kind == MapCoverageKind.Regional)
            spatial = ExpandRegionalCoverage(spatial, request.RequestedDomain, request.WorkingDomain);

        return options.WithSpatial(spatial);
    }

    private static MapSpatialOptions ExpandRegionalCoverage(MapSpatialOptions spatial, RequestedDomain requested, WorkingDomain working)
    {
        var (offsetX, offsetY) = working.OffsetOf(requested);
        var coverage = spatial.Coverage;
        var lonCell = coverage.Longitude.SpanDegrees / requested.Width;
        var latCell = coverage.LatitudeSpan / requested.Height;
        var start = coverage.Longitude.StartLongitudeDegrees - offsetX * lonCell;
        var span = working.Width * lonCell;
        var north = coverage.NorthLatitude + offsetY * latCell;
        var south = north - working.Height * latCell;
        return spatial with
        {
            Coverage = MapCoverage.Regional(new LongitudeInterval(start, span), south, north)
        };
    }
}
