using MapRegionizer.Core.Options;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Terrain;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;

namespace MapRegionizer.Runner;

/// <summary>
/// Structured request options for <see cref="MapGenerationRunner.Run(MapGenerationRequestOptions)"/> combining input
/// mask paths, world-context settings, Core <see cref="MapGenerationOptions"/>, and output/rendering configuration.
/// </summary>
public sealed class MapGenerationRequestOptions
{
    /// <summary>Path to the input land/water mask image file.</summary>
    public string MaskPath { get; set; } = string.Empty;
    /// <summary>Optional wider world mask used by Automatic/Custom requests.</summary>
    public string? WorldMaskPath { get; set; }
    /// <summary>World-grid X origin of the requested mask window (default: <c>0</c>).</summary>
    public int RequestedOriginX { get; set; }
    /// <summary>World-grid Y origin of the requested mask window (default: <c>0</c>).</summary>
    public int RequestedOriginY { get; set; }
    /// <summary>Directory where generated images, GeoJSON/JSON exports, and <c>summary.json</c> are written.</summary>
    public string OutputDirectory { get; set; } = string.Empty;
    /// <summary>Core pipeline generation options.</summary>
    public MapGenerationOptions GenerationOptions { get; set; } = new();
    private WorldContextMode _worldContextMode = WorldContextMode.Isolated;
    private bool _legacyCompatibilityEnabled = true;
    private bool _legacyCompatibilityExplicit;

    /// <summary>Canonical policy for obtaining world and boundary context.</summary>
    public WorldContextMode WorldContextMode
    {
        get => _worldContextMode;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _worldContextMode = value;
            _legacyCompatibilityEnabled = false;
            _legacyCompatibilityExplicit = true;
        }
    }

    /// <summary>
    /// Whether the old MapMask compatibility adapter should be used. This is
    /// separate from world context so legacy spatial behavior cannot be
    /// mistaken for a context strategy.
    /// </summary>
    public bool LegacyCompatibilityEnabled
    {
        get => _legacyCompatibilityEnabled;
        set
        {
            _legacyCompatibilityEnabled = value;
            _legacyCompatibilityExplicit = true;
        }
    }

    /// <summary>Legacy generation mode property; use <see cref="WorldContextMode"/> and <see cref="LegacyCompatibilityEnabled"/> instead.</summary>
    [Obsolete("Use WorldContextMode and LegacyCompatibilityEnabled.")]
    public RegionalGenerationMode GenerationMode
    {
        get => _legacyCompatibilityEnabled
            ? RegionalGenerationMode.Legacy
            : _worldContextMode.ToRegionalGenerationMode();
        set
        {
            _worldContextMode = value.ToWorldContextMode();
            _legacyCompatibilityEnabled = value == RegionalGenerationMode.Legacy;
            _legacyCompatibilityExplicit = true;
        }
    }

    /// <summary>Gets whether the request resolves through the legacy <see cref="MapMask"/> compatibility adapter.</summary>
    public bool UsesLegacyCompatibility => _legacyCompatibilityEnabled &&
        (_legacyCompatibilityExplicit || !SpatialConfigurationEnabled);
    /// <summary>Number of extra halo cells around the requested domain included in the working domain (must be &gt;= 0).</summary>
    public int WorkingHaloCells { get; set; }
    /// <summary>Whether explicit modern spatial configuration is enabled instead of legacy projection defaults.</summary>
    public bool SpatialConfigurationEnabled { get; set; }
    /// <summary>Coordinate-system and projection options for exported vector GeoJSON files.</summary>
    public MapOutputOptions OutputOptions { get; set; } = new();
    /// <summary>Whether to emit memory and stage diagnostics to standard error.</summary>
    public bool Debug { get; set; }
    /// <summary>Whether to add the region rasterization stage (<c>regions.bin</c> and <c>regions.summary.json</c>).</summary>
    public bool RasterizeRegions { get; set; }
    /// <summary>Optional path to an existing region draft GeoJSON file to import after landmass extraction.</summary>
    public string? RegionDraftPath { get; set; }
    /// <summary>Optional destination path for exporting the generated/edited region draft GeoJSON.</summary>
    public string? RegionDraftOutputPath { get; set; }
    /// <summary>Optional override controlling whether boundary distortion is applied to an imported region draft.</summary>
    public bool? RegionDraftDistortionEnabled { get; set; }
    /// <summary>Export detail level for <c>tectonic-plates.json</c>.</summary>
    public TectonicPlateJsonExportMode TectonicJsonMode { get; set; } = TectonicPlateJsonExportMode.Summary;
    /// <summary>Export detail level for <c>elevation.json</c>.</summary>
    public ElevationJsonExportMode ElevationJsonMode { get; set; } = ElevationJsonExportMode.Summary;
    /// <summary>Export detail level for <c>climate.json</c>.</summary>
    public ClimateJsonExportMode ClimateJsonMode { get; set; } = ClimateJsonExportMode.Summary;
    /// <summary>Image rendering options applied when exporting raster artifacts.</summary>
    public MapArtifactRenderOptions RenderOptions { get; set; } = new();

    /// <summary>
    /// Builds the Core request from a materialized mask.  The Runner owns the
    /// file adapter; all spatial/topology semantics are still validated by
    /// Core request construction.
    /// </summary>
    public MapGenerationRequest ToGenerationRequest(
        MapMask mask,
        MapGenerationOptions? generationOptions = null,
        IMapMaskSource? worldMaskSource = null,
        IClimateBoundaryContext? climateBoundary = null,
        IHydrologyBoundaryContext? hydrologyBoundary = null)
    {
        ArgumentNullException.ThrowIfNull(mask);

        generationOptions ??= GenerationOptions;

        if (UsesLegacyCompatibility)
            return MapGenerationRequest.Legacy(mask, generationOptions);

        var requested = new RequestedDomain(mask.Window);
        if (WorkingHaloCells < 0)
            throw new ArgumentOutOfRangeException(nameof(mask), "Working halo cannot be negative.");
        var working = WorkingDomain.ForRequested(requested, WorkingHaloCells);
        var source = worldMaskSource ?? (!string.IsNullOrWhiteSpace(WorldMaskPath)
            ? new ImageMapMaskSource(WorldMaskPath)
            : null);

        return WorldContextMode switch
        {
            WorldContextMode.Isolated => MapGenerationRequest.Isolated(requested, mask, generationOptions),
            WorldContextMode.Automatic when source is not null => MapGenerationRequest.Automatic(
                requested,
                working,
                source,
                generationOptions,
                climateBoundary,
                hydrologyBoundary),
            WorldContextMode.Automatic => throw new InvalidOperationException("Automatic world context requires --world-mask or an explicit world mask source that covers the working domain."),
            WorldContextMode.Custom when source is not null && climateBoundary is not null && hydrologyBoundary is not null =>
                MapGenerationRequest.Custom(requested, working, source, climateBoundary, hydrologyBoundary, generationOptions),
            WorldContextMode.Custom => throw new InvalidOperationException("Custom world context requires a world mask source and both boundary contexts."),
            _ => throw new ArgumentOutOfRangeException(nameof(mask), "Unknown generation mode.")
        };
    }
}
