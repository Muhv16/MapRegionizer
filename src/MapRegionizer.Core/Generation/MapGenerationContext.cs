using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Terrain;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Generation;

/// <summary>
/// Mutable execution state shared across stages during a map generation run,
/// holding inputs, intermediate stage artifacts, deterministic random streams,
/// and data availability/invalidation tracking.
/// </summary>
public sealed class MapGenerationContext
{
    private int _nextRegionId = 1;
    private int _randomSeed;
    private Random _random;
    private readonly bool _climateBoundaryIsDefault;
    private readonly HashSet<MapDataKey> _availableData =
    [
        MapDataKeys.Mask,
        MapDataKeys.SpatialContext,
        MapDataKeys.WorldSeed,
        MapDataKeys.RequestedDomain,
        MapDataKeys.WorkingDomain,
        MapDataKeys.ClimateBoundaryContext,
        MapDataKeys.HydrologyBoundaryContext
    ];
    private readonly HashSet<MapDataKey> _dirtyData = [];

    /// <summary>
    /// Creates an isolated generation context with legacy spatial compatibility
    /// over the full bounds of <paramref name="mask"/>.
    /// </summary>
    /// <param name="mask">Binary land/water raster defining the working domain.</param>
    /// <param name="options">Generation options governing pipeline stages.</param>
    /// <param name="geometryFactory">NetTopologySuite factory used for vector geometry construction.</param>
    /// <param name="randomSeed">Seed initializing the shared legacy random stream and derived stage streams.</param>
    public MapGenerationContext(MapMask mask, MapGenerationOptions options, GeometryFactory geometryFactory, int randomSeed)
        : this(
            mask,
            options,
            geometryFactory,
            randomSeed,
            new RequestedDomain(mask.Window),
            new WorkingDomain(mask.Window),
            WorldContextMode.Isolated,
            IsolatedClimateBoundaryContext.Instance,
            IsolatedHydrologyBoundaryContext.Instance,
            options.EffectiveSpatial,
            legacyCompatibilityRequest: true)
    {
    }

    /// <summary>Creates a generation context using the canonical world-context model.</summary>
    public MapGenerationContext(
        MapMask mask,
        MapGenerationOptions options,
        GeometryFactory geometryFactory,
        int randomSeed,
        RequestedDomain requestedDomain,
        WorkingDomain workingDomain,
        WorldContextMode WorldContextMode,
        IClimateBoundaryContext? climateBoundary = null,
        IHydrologyBoundaryContext? hydrologyBoundary = null,
        MapSpatialOptions? requestedSpatialOptions = null)
        : this(
            mask,
            options,
            geometryFactory,
            randomSeed,
            requestedDomain,
            workingDomain,
            WorldContextMode,
            climateBoundary,
            hydrologyBoundary,
            requestedSpatialOptions,
            legacyCompatibilityRequest: false)
    {
    }

    /// <summary>Compatibility constructor for the old regional-mode enum.</summary>
    [Obsolete("Use WorldContextMode. Legacy maps to Isolated plus legacy compatibility semantics.")]
    public MapGenerationContext(
        MapMask mask,
        MapGenerationOptions options,
        GeometryFactory geometryFactory,
        int randomSeed,
        RequestedDomain requestedDomain,
        WorkingDomain workingDomain,
        RegionalGenerationMode generationMode,
        IClimateBoundaryContext? climateBoundary = null,
        IHydrologyBoundaryContext? hydrologyBoundary = null,
        MapSpatialOptions? requestedSpatialOptions = null)
        : this(
            mask,
            options,
            geometryFactory,
            randomSeed,
            requestedDomain,
            workingDomain,
            generationMode.ToWorldContextMode(),
            climateBoundary,
            hydrologyBoundary,
            requestedSpatialOptions,
            legacyCompatibilityRequest: generationMode == RegionalGenerationMode.Legacy)
    {
    }

    internal MapGenerationContext(
        MapMask mask,
        MapGenerationOptions options,
        GeometryFactory geometryFactory,
        int randomSeed,
        RequestedDomain requestedDomain,
        WorkingDomain workingDomain,
        WorldContextMode worldContextMode,
        IClimateBoundaryContext? climateBoundary,
        IHydrologyBoundaryContext? hydrologyBoundary,
        MapSpatialOptions? requestedSpatialOptions,
        bool legacyCompatibilityRequest,
        MapGeometrySeed? geometrySeed = null)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(geometryFactory);
        ArgumentNullException.ThrowIfNull(requestedDomain);
        ArgumentNullException.ThrowIfNull(workingDomain);
        if (!workingDomain.Contains(requestedDomain))
            throw new ArgumentException("Working domain must contain requested domain.", nameof(workingDomain));

        Mask = mask;
        Options = options;
        GeometryFactory = geometryFactory;
        _randomSeed = randomSeed;
        _random = new Random(randomSeed);
        RequestedDomain = requestedDomain;
        WorkingDomain = workingDomain;
        if (!Enum.IsDefined(worldContextMode))
            throw new ArgumentOutOfRangeException(nameof(worldContextMode));

        WorldContextMode = worldContextMode;
        IsLegacyCompatibilityRequest = legacyCompatibilityRequest;
        RequestedSpatialOptions = requestedSpatialOptions ?? options.EffectiveSpatial;
        if (climateBoundary is not null)
        {
            ClimateBoundary = climateBoundary;
            _climateBoundaryIsDefault = false;
        }
        else if (worldContextMode == WorldContextMode.Isolated)
        {
            ClimateBoundary = IsolatedClimateBoundaryContext.Instance;
            _climateBoundaryIsDefault = true;
        }
        else if (worldContextMode == WorldContextMode.Automatic)
        {
            ClimateBoundary = new AnalyticalClimateBoundaryContext(options.WorldSeed ?? options.Seed ?? randomSeed);
            _climateBoundaryIsDefault = true;
        }
        else
        {
            throw new ArgumentException("Custom world context requires an explicit climate boundary context.", nameof(climateBoundary));
        }

        if (hydrologyBoundary is not null)
        {
            HydrologyBoundary = hydrologyBoundary;
        }
        else if (worldContextMode == WorldContextMode.Isolated)
        {
            HydrologyBoundary = IsolatedHydrologyBoundaryContext.Instance;
        }
        else if (worldContextMode == WorldContextMode.Automatic)
        {
            HydrologyBoundary = new HydrologyBoundaryContext();
        }
        else
        {
            throw new ArgumentException("Custom world context requires an explicit hydrology boundary context.", nameof(hydrologyBoundary));
        }
        SpatialContext = MapSpatialContext.Create(mask.Width, mask.Height, options.EffectiveSpatial);
        Bounds = new MapBounds(SpatialContext.SpatialReference.WidthInMapUnits, SpatialContext.SpatialReference.HeightInMapUnits, SpatialContext.SpatialReference.UnitsPerCell);

        if (geometrySeed is not null)
        {
            ExternalLandmasses = geometrySeed.Landmasses;
            ExternalRegionDraft = geometrySeed.RegionDraft;
            Landmasses.AddRange(geometrySeed.Landmasses);
            RegionDraft = geometrySeed.RegionDraft;
            _availableData.Add(MapDataKeys.Landmasses);
            _availableData.Add(MapDataKeys.RegionDraft);
            _nextRegionId = geometrySeed.RegionDraft.Regions
                .Where(region => region.Id is { Value: > 0 })
                .Select(region => region.Id!.Value.Value)
                .DefaultIfEmpty(0)
                .Max() + 1;
        }
    }

    /// <summary>The working-domain binary land/water raster mask.</summary>
    public MapMask Mask { get; }
    /// <summary>The final crop requested by the caller.</summary>
    public RequestedDomain RequestedDomain { get; }
    /// <summary>The world-aligned raster on which all stages execute.</summary>
    public WorkingDomain WorkingDomain { get; }
    /// <summary>Policy governing how world-scale and boundary context outside the working domain is supplied.</summary>
    public WorldContextMode WorldContextMode { get; }
    /// <summary>Alias for <see cref="WorldContextMode"/>.</summary>
    public WorldContextMode ContextMode => WorldContextMode;
    internal bool IsLegacyCompatibilityRequest { get; }
    /// <summary>Obsolete projection of <see cref="WorldContextMode"/> preserving legacy semantics.</summary>
    [Obsolete("Use WorldContextMode. Legacy maps to Isolated plus legacy compatibility semantics.")]
    public RegionalGenerationMode GenerationMode => IsLegacyCompatibilityRequest
        ? RegionalGenerationMode.Legacy
        : WorldContextMode.ToRegionalGenerationMode();
    internal MapSpatialOptions RequestedSpatialOptions { get; private set; }
    /// <summary>World-grid X origin of <see cref="WorkingDomain"/> in cells.</summary>
    public int WorldOriginX => WorkingDomain.X;
    /// <summary>World-grid Y origin of <see cref="WorkingDomain"/> in cells.</summary>
    public int WorldOriginY => WorkingDomain.Y;
    /// <summary>Effective deterministic seed for world-scale context, falling back from <see cref="MapGenerationOptions.WorldSeed"/> to <see cref="MapGenerationOptions.Seed"/> to the context random seed.</summary>
    public int WorldSeed => Options.WorldSeed ?? Options.Seed ?? _randomSeed;
    /// <summary>Boundary conditions supplying climate state outside the working domain.</summary>
    public IClimateBoundaryContext ClimateBoundary { get; private set; }
    /// <summary>Boundary conditions supplying hydrological state outside the working domain.</summary>
    public IHydrologyBoundaryContext HydrologyBoundary { get; private set; }
    /// <summary>Alias for <see cref="ClimateBoundary"/>.</summary>
    public IClimateBoundaryContext ClimateBoundaryContext => ClimateBoundary;
    /// <summary>Alias for <see cref="HydrologyBoundary"/>.</summary>
    public IHydrologyBoundaryContext HydrologyBoundaryContext => HydrologyBoundary;
    /// <summary>World-scale tectonic identity derived from <see cref="WorldSeed"/>, if generated.</summary>
    public TectonicWorldContext? TectonicWorldContext { get; set; }
    /// <summary>World-scale climate context derived from <see cref="WorldSeed"/>, if generated.</summary>
    public ClimateWorldContext? ClimateWorldContext { get; set; }
    /// <summary>Active generation options adjusted for the working domain.</summary>
    public MapGenerationOptions Options { get; private set; }
    /// <summary>NetTopologySuite geometry factory shared across vector-producing stages.</summary>
    public GeometryFactory GeometryFactory { get; }
    /// <summary>
    /// The legacy shared random stream. New generation stages should use
    /// <see cref="CreateStageRandom"/> with their stable stage id.
    /// </summary>
    public Random Random => _random;
    /// <summary>Dimensions of the working domain in canonical grid map units.</summary>
    public MapBounds Bounds { get; private set; }
    /// <summary>Immutable spatial services shared by all generation stages.</summary>
    public MapSpatialContext SpatialContext { get; private set; }
    /// <summary>Canonical spatial reference descriptor for the working domain.</summary>
    public MapSpatialReference SpatialReference => SpatialContext.SpatialReference;
    /// <summary>Extracted or externally seeded landmass polygons in working-domain map units.</summary>
    public List<Landmass> Landmasses { get; } = [];
    /// <summary>Authoritative geometry supplied before pipeline execution.</summary>
    public IReadOnlyList<Landmass>? ExternalLandmasses { get; private set; }
    /// <summary>Extracted water body polygons (oceans, seas, lakes) in working-domain map units.</summary>
    public List<WaterBody> WaterBodies { get; } = [];
    /// <summary>Topological connectivity graph of extracted water bodies, if computed.</summary>
    public WaterBodyTopology? WaterBodyTopology { get; set; }
    /// <summary>Segmented oceanic basins, seas, gulfs, and straits, if generated.</summary>
    public MaritimeZoneMap? MaritimeZones { get; set; }
    /// <summary>Canonicalized pre-distortion region polygons covering <see cref="Landmasses"/>.</summary>
    public List<MapRegion> RawRegions { get; } = [];
    /// <summary>Intermediate region partition draft awaiting canonicalization, if available.</summary>
    public RegionDraft? RegionDraft { get; set; }
    /// <summary>Caller-supplied region draft overriding automatic region drafting, if set.</summary>
    public RegionDraft? ExternalRegionDraft { get; private set; }
    /// <summary>Validation and canonicalization diagnostics emitted for the current region draft.</summary>
    public IReadOnlyList<RegionDiagnostic> RegionDiagnostics { get; set; } = [];
    /// <summary>Tracks diagnostics emitted during region drafting before canonicalization.</summary>
    internal IReadOnlyList<RegionDiagnostic> RegionDraftDiagnostics { get; set; } = [];
    /// <summary>Indicates whether the current automatic region draft was produced with terrain-guided borders.</summary>
    internal bool RegionDraftUsesTerrainGuidance { get; set; }
    /// <summary>Final generated region polygons after boundary distortion.</summary>
    public List<MapRegion> Regions { get; } = [];
    /// <summary>Macro-crustal architecture extracted from the input mask, if generated.</summary>
    public CrustalArchitectureMap? CrustalArchitecture { get; set; }
    /// <summary>Simulated tectonic plate history and event timeline, if generated.</summary>
    public TectonicHistory? TectonicHistory { get; set; }
    /// <summary>Continuous crustal thickness, age, and density fields, if generated.</summary>
    public CrustFieldMap? CrustFields { get; set; }
    /// <summary>Partitioned tectonic plate domain grid, if generated.</summary>
    public PlateDomainMap? PlateDomains { get; set; }
    /// <summary>Classified convergent, divergent, and transform plate boundaries, if generated.</summary>
    public TectonicBoundaryMap? TectonicBoundaries { get; set; }
    /// <summary>Orogenic mountain belt provinces derived from convergent boundaries, if generated.</summary>
    public OrogenProvinceMap? OrogenProvinces { get; set; }
    /// <summary>Continental and oceanic rift provinces derived from divergent boundaries, if generated.</summary>
    public RiftProvinceMap? RiftProvinces { get; set; }
    /// <summary>Genetic sedimentary basins, sediment thickness, and thermal maturity fields, if generated.</summary>
    public SedimentaryBasinMap? SedimentaryBasins { get; set; }
    /// <summary>Aggregated tectonic landforms and structural features, if generated.</summary>
    public TectonicFeatureMap? TectonicFeatures { get; set; }
    /// <summary>Pre-hydrology base terrain elevation field, if generated.</summary>
    public ElevationMap? BaseTerrain { get; set; }
    /// <summary>Endorheic and depression-filled lakes generated during terrain/hydrology stages, if any.</summary>
    public GeneratedLakeMap? GeneratedLakes { get; set; }
    /// <summary>Final elevation field over the working domain, if generated.</summary>
    public ElevationMap? Elevation { get; set; }
    internal ElevationMap? PreHydrologyElevation { get; set; }
    /// <summary>Water surface elevation map across oceans and lakes, if generated.</summary>
    public WaterSurfaceMap? WaterSurfaces { get; set; }
    /// <summary>Flow direction, accumulation, drainage basins, and river network, if generated.</summary>
    public HydrologyMap? Hydrology { get; set; }
    /// <summary>Temperature, precipitation, wind, and biome classification fields, if generated.</summary>
    public ClimateMap? Climate { get; set; }
    /// <summary>Rasterized tectonic plate assignment map, if generated.</summary>
    public TectonicPlateMap? TectonicPlates { get; set; }
    /// <summary>Rasterized region ID grid aligned with the working domain, if generated.</summary>
    public RegionRaster? RegionRaster { get; set; }
    /// <summary>Data keys that have been populated at least once (including keys currently marked dirty).</summary>
    public IReadOnlySet<MapDataKey> AvailableData => _availableData;
    /// <summary>Data keys whose values are stale due to option or upstream changes and must be regenerated.</summary>
    public IReadOnlySet<MapDataKey> DirtyData => _dirtyData;

    /// <summary>Allocates the next monotonically increasing positive <see cref="RegionId"/>.</summary>
    public RegionId CreateRegionId() => new(_nextRegionId++);

    /// <summary>
    /// Creates an independent deterministic random stream for one generation stage.
    /// This keeps a stage's output stable when the pipeline is run incrementally.
    /// </summary>
    public Random CreateStageRandom(string stageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageId);
        return new Random(CombineSeed(_randomSeed, stageId));
    }

    /// <summary>Sets or clears the external region draft override.</summary>
    public void SetExternalRegionDraft(RegionDraft? draft) => ExternalRegionDraft = draft;

    /// <summary>Crops the current working-domain artifacts to <see cref="RequestedDomain"/> as a <see cref="GeneratedMap"/> snapshot.</summary>
    public GeneratedMap ToGeneratedMap() => GeneratedMapCropper.Create(this);

    /// <summary>Returns <see langword="true"/> when <paramref name="key"/> is available and not dirty.</summary>
    public bool Has(MapDataKey key) => _availableData.Contains(key) && !_dirtyData.Contains(key);

    /// <summary>Returns <see langword="true"/> when <paramref name="key"/> has been populated, even if currently dirty.</summary>
    public bool IsAvailable(MapDataKey key) => _availableData.Contains(key);

    /// <summary>Returns <see langword="true"/> when <paramref name="key"/> is marked stale and pending regeneration.</summary>
    public bool IsDirty(MapDataKey key) => _dirtyData.Contains(key);

    /// <summary>Records <paramref name="key"/> as freshly produced and clears any dirty flag on it.</summary>
    public void MarkProduced(MapDataKey key)
    {
        _availableData.Add(key);
        _dirtyData.Remove(key);
    }

    /// <summary>
    /// Marks an already-available generated artifact <paramref name="key"/> as dirty.
    /// Immutable input keys (such as spatial context, domains, world seed, and boundary contexts) are ignored.
    /// </summary>
    public void MarkDirty(MapDataKey key)
    {
        // SpatialContext is an initial input, not a generated artifact.  A
        // spatial options update replaces the immutable context in-place and
        // dirties its consumers, but the input itself must remain available
        // because there is no producer stage for it.
        if (key == MapDataKeys.SpatialContext ||
            key == MapDataKeys.WorldSeed ||
            key == MapDataKeys.RequestedDomain ||
            key == MapDataKeys.WorkingDomain ||
            key == MapDataKeys.ClimateBoundaryContext ||
            key == MapDataKeys.HydrologyBoundaryContext)
            return;

        if (_availableData.Contains(key))
            _dirtyData.Add(key);
    }

    /// <summary>
    /// Validates and applies updated generation options, rebuilding spatial context,
    /// bounds, random streams (when <see cref="MapGenerationOptions.Seed"/> changes),
    /// and default analytical climate boundary context as needed.
    /// </summary>
    /// <param name="options">New working-domain generation options.</param>
    /// <param name="requestedSpatialOptions">Optional unexpanded spatial options originally requested by the caller.</param>
    public void UpdateOptions(MapGenerationOptions options, MapSpatialOptions? requestedSpatialOptions = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        if (Options.Seed != options.Seed)
        {
            _randomSeed = options.Seed ?? Random.Shared.Next();
            _random = new Random(_randomSeed);
        }

        Options = options;
        SpatialContext = MapSpatialContext.Create(Mask.Width, Mask.Height, options.EffectiveSpatial);
        RequestedSpatialOptions = requestedSpatialOptions ?? options.EffectiveSpatial;
        Bounds = new MapBounds(SpatialContext.SpatialReference.WidthInMapUnits, SpatialContext.SpatialReference.HeightInMapUnits, SpatialContext.SpatialReference.UnitsPerCell);
        // An explicitly supplied boundary adapter is part of the request's
        // immutable world context.  Options updates may rebuild the default
        // analytical adapter when its seed changes, but must never discard a
        // caller-provided coarse/custom boundary source.
        if (WorldContextMode == WorldContextMode.Automatic &&
            _climateBoundaryIsDefault &&
            ClimateBoundary is AnalyticalClimateBoundaryContext)
        {
            ClimateBoundary = new AnalyticalClimateBoundaryContext(options.WorldSeed ?? options.Seed ?? _randomSeed);
        }
    }

    private static int CombineSeed(int seed, string stageId)
    {
        unchecked
        {
            uint hash = 2166136261;
            hash = (hash ^ (uint)seed) * 16777619;

            foreach (var character in stageId)
                hash = (hash ^ character) * 16777619;

            return (int)hash;
        }
    }

    /// <summary>Resets the stored artifact corresponding to <paramref name="key"/> before a producer stage re-executes.</summary>
    public void ClearData(MapDataKey key)
    {
        if (key == MapDataKeys.Landmasses)
            Landmasses.Clear();
        else if (key == MapDataKeys.WaterBodies)
            WaterBodies.Clear();
        else if (key == MapDataKeys.WaterBodyTopology)
            WaterBodyTopology = null;
        else if (key == MapDataKeys.MaritimeZones)
            MaritimeZones = null;
        else if (key == MapDataKeys.RawRegions)
        {
            RawRegions.Clear();
        }
        else if (key == MapDataKeys.RegionDraft)
        {
            RegionDraft = null;
            RegionDiagnostics = [];
            RegionDraftDiagnostics = [];
            RegionDraftUsesTerrainGuidance = false;
            _nextRegionId = 1;
        }
        else if (key == MapDataKeys.Regions)
            Regions.Clear();
        else if (key == MapDataKeys.RegionRaster)
            RegionRaster = null;
        else if (key == MapDataKeys.CrustalArchitecture)
            CrustalArchitecture = null;
        else if (key == MapDataKeys.TectonicHistory)
            TectonicHistory = null;
        else if (key == MapDataKeys.TectonicWorldContext)
            TectonicWorldContext = null;
        else if (key == MapDataKeys.ClimateWorldContext)
            ClimateWorldContext = null;
        else if (key == MapDataKeys.CrustFields)
            CrustFields = null;
        else if (key == MapDataKeys.PlateDomains)
            PlateDomains = null;
        else if (key == MapDataKeys.TectonicBoundaries)
            TectonicBoundaries = null;
        else if (key == MapDataKeys.OrogenProvinces)
            OrogenProvinces = null;
        else if (key == MapDataKeys.RiftProvinces)
            RiftProvinces = null;
        else if (key == MapDataKeys.SedimentaryBasins)
            SedimentaryBasins = null;
        else if (key == MapDataKeys.TectonicFeatures)
            TectonicFeatures = null;
        else if (key == MapDataKeys.BaseTerrain)
            BaseTerrain = null;
        else if (key == MapDataKeys.GeneratedLakes)
            GeneratedLakes = null;
        else if (key == MapDataKeys.Elevation)
        {
            Elevation = null;
            PreHydrologyElevation = null;
        }
        else if (key == MapDataKeys.WaterSurfaces)
            WaterSurfaces = null;
        else if (key == MapDataKeys.Hydrology)
            Hydrology = null;
        else if (key == MapDataKeys.Climate)
            Climate = null;
        else if (key == MapDataKeys.TectonicPlates)
            TectonicPlates = null;
    }
}
