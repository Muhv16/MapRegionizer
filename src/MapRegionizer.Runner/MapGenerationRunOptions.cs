#pragma warning disable CS0618

using MapRegionizer.Core.Options;
using MapRegionizer.Core.Domain;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;

namespace MapRegionizer.Runner;

/// <summary>
/// Flat configuration model used by CLI profiles and JSON presets, convertible to
/// <see cref="MapGenerationOptions"/>, <see cref="MapOutputOptions"/>, and <see cref="MapGenerationRequestOptions"/>.
/// </summary>
public sealed class MapGenerationRunOptions
{
    /// <summary>Path to the input land/water mask image file.</summary>
    public string MaskPath { get; set; } = string.Empty;
    /// <summary>Optional wider mask used to provide Automatic working-domain data.</summary>
    public string? WorldMaskPath { get; set; }
    /// <summary>World-grid X origin of the requested mask window.</summary>
    public int RequestedOriginX { get; set; }
    /// <summary>World-grid Y origin of the requested mask window.</summary>
    public int RequestedOriginY { get; set; }
    /// <summary>Destination directory for rendered images, GeoJSON/JSON exports, and <c>summary.json</c>.</summary>
    public string OutputDirectory { get; set; } = string.Empty;
    /// <summary>Legacy world units per mask pixel (used when <see cref="UsesLegacyCompatibility"/> is <see langword="true"/>).</summary>
    public double PixelSize { get; set; } = 1;
    /// <summary>Douglas-Peucker simplification tolerance for extracted landmass and water polygons.</summary>
    public double SimplifyTolerance { get; set; } = 1;
    /// <summary>Target land region area in world units squared.</summary>
    public uint TargetArea { get; set; } = 400;
    /// <summary>Optional target mean region diameter across in physical kilometers; overrides <see cref="TargetArea"/> when set.</summary>
    public double? TargetDiameterKm { get; set; }
    /// <summary>Seed-point density multiplier for Voronoi region partitioning.</summary>
    public double PointsMultiplier { get; set; } = 4;
    /// <summary>Minimum allowed region area ratio relative to <see cref="TargetArea"/>.</summary>
    public double MinAreaRatio { get; set; } = 0.75;
    /// <summary>Maximum allowed region area ratio relative to <see cref="TargetArea"/>.</summary>
    public double MaxAreaRatio { get; set; } = 1.75;
    /// <summary>Enables optional terrain- and river-guided region partitioning.</summary>
    public bool RegionTerrainGuidanceEnabled { get; set; }
    /// <summary>Dependency policy for optional Elevation and Hydrology inputs during region generation.</summary>
    public RegionTerrainDependencyMode RegionTerrainDependencyMode { get; set; } = RegionTerrainDependencyMode.UseIfAvailable;
    /// <summary>Strength of river-channel alignment for region borders.</summary>
    public double RegionRiverWeight { get; set; } = 1.0;
    /// <summary>Minimum river stream order considered as a region boundary barrier.</summary>
    public int RegionMinRiverOrder { get; set; } = 1;
    /// <summary>When <see langword="true"/>, only major rivers act as region boundary barriers.</summary>
    public bool RegionMajorRiversOnly { get; set; }
    /// <summary>When <see langword="true"/>, shared borders along rivers snap to continuous river polylines.</summary>
    public bool RegionSnapBordersToRivers { get; set; } = true;
    /// <summary>Strength of lowland/foothill-to-mountain transition alignment for region borders.</summary>
    public double RegionMountainTransitionWeight { get; set; } = 0.85;
    /// <summary>Strength of mountain ridge alignment for region borders.</summary>
    public double RegionRidgeWeight { get; set; } = 0.5;
    /// <summary>Strength of drainage-basin divide alignment for region borders.</summary>
    public double RegionWatershedWeight { get; set; } = 0.15;
    /// <summary>Amplitude of organic cost modulation across homogeneous plains in <c>[0, 1]</c>.</summary>
    public double RegionOrganicNoiseStrength { get; set; } = 0.25;
    /// <summary>Number of relaxation passes balancing terrain-guided region sizes.</summary>
    public int RegionRelaxationIterations { get; set; } = 1;
    /// <summary>Number of Chaikin smoothing passes applied to terrain-guided internal arcs.</summary>
    public int RegionBoundarySmoothingIterations { get; set; } = 2;
    /// <summary>Whether to apply organic boundary distortion to generated region borders.</summary>
    public bool BoundariesEnabled { get; set; } = true;
    /// <summary>Boundary distortion algorithm (<see cref="BoundaryDistortionAlgorithm.Legacy"/> or <see cref="BoundaryDistortionAlgorithm.Organic"/>).</summary>
    public BoundaryDistortionAlgorithm BoundaryAlgorithm { get; set; } = BoundaryDistortionAlgorithm.Legacy;
    /// <summary>Subdivision detail factor for region boundary distortion.</summary>
    public double BoundaryDetail { get; set; } = 0.25;
    /// <summary>Maximum perpendicular offset applied when distorting region boundaries.</summary>
    public double MaxOffset { get; set; } = 3.25;
    /// <summary>Optional maximum perpendicular boundary offset in physical kilometers.</summary>
    public double? MaxOffsetKm { get; set; }
    /// <summary>Minimum boundary segment length eligible for distortion curving.</summary>
    public double MinLineLengthToCurve { get; set; } = 7;
    /// <summary>Preserves borders already shaped by terrain-guided region generation during post-distortion.</summary>
    public bool PreserveTerrainAlignedBorders { get; set; } = true;
    /// <summary>Deterministic generation seed, or <see langword="null"/> for default seed selection.</summary>
    public int? Seed { get; set; }
    /// <summary>Legacy projection mode used when <see cref="UsesLegacyCompatibility"/> is <see langword="true"/>.</summary>
    public MapProjectionMode ProjectionMode { get; set; } = MapProjectionMode.EquirectangularWorld;

    // New spatial configuration.  SpatialConfigurationEnabled is intentionally
    // explicit so old JSON/CLI profiles continue to resolve their historical
    // MapProjectionMode semantics until a user opts into the independent model.
    /// <summary>Opt-in flag enabling explicit modern spatial configuration instead of legacy <see cref="ProjectionMode"/>.</summary>
    public bool SpatialConfigurationEnabled { get; set; }
    /// <summary>World geometry model (spherical or planar) when <see cref="SpatialConfigurationEnabled"/> is <see langword="true"/>.</summary>
    public WorldModelKind WorldModel { get; set; } = WorldModelKind.Spherical;
    /// <summary>Geographic coverage extent (global or regional).</summary>
    public MapCoverageKind CoverageKind { get; set; } = MapCoverageKind.Global;
    /// <summary>Grid-to-coordinate mapping projection.</summary>
    public GridMappingKind GridMapping { get; set; } = GridMappingKind.Equirectangular;
    /// <summary>Grid wrapping topology (for example, cylindrical X wrap or open rectangular).</summary>
    public GridTopologyKind Topology { get; set; } = GridTopologyKind.CylindricalX;
    /// <summary>Canonical world units per grid cell.</summary>
    public double UnitsPerCell { get; set; } = 1.0;
    /// <summary>Western longitude bound in degrees for regional coverage.</summary>
    public double WestLongitude { get; set; } = -180;
    /// <summary>Eastern longitude bound in degrees for regional coverage.</summary>
    public double EastLongitude { get; set; } = 180;
    /// <summary>Southern latitude bound in degrees.</summary>
    public double SouthLatitude { get; set; } = -90;
    /// <summary>Northern latitude bound in degrees.</summary>
    public double NorthLatitude { get; set; } = 90;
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

    /// <summary>Use the old MapMask adapter and its historical spatial semantics.</summary>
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

    /// <summary>Effective adapter selection after considering modern spatial flags.</summary>
    public bool UsesLegacyCompatibility => _legacyCompatibilityEnabled &&
        (_legacyCompatibilityExplicit || !SpatialConfigurationEnabled);
    /// <summary>Number of extra halo cells around the requested domain included in the working domain.</summary>
    public int WorkingHaloCells { get; set; }

    // Output is deliberately kept separate from generation options.
    /// <summary>Target coordinate system for exported vector GeoJSON files.</summary>
    public OutputCoordinateSystem OutputCoordinates { get; set; } = OutputCoordinateSystem.GridMapUnits;
    /// <summary>Policy for handling latitudes exceeding projected bounds (for example, Web Mercator poles).</summary>
    public LatitudeOverflowPolicy OutputLatitudeOverflowPolicy { get; set; } = LatitudeOverflowPolicy.Reject;
    /// <summary>Policy for handling geometries crossing the antimeridian.</summary>
    public AntimeridianOutputPolicy OutputAntimeridianPolicy { get; set; } = AntimeridianOutputPolicy.Auto;
    /// <summary>Whether to adaptively densify straight segments during non-linear coordinate projection.</summary>
    public bool OutputAdaptiveDensification { get; set; } = true;
    /// <summary>Maximum allowed projection error tolerance for adaptive segment densification.</summary>
    public double OutputProjectionErrorTolerance { get; set; } = 1.0;
    /// <summary>Maximum recursive subdivision depth for adaptive segment densification.</summary>
    public int OutputMaxDensificationDepth { get; set; } = 12;
    /// <summary>Minimum segment length below which adaptive densification stops subdividing.</summary>
    public double OutputMinDensificationSegmentLength { get; set; } = 0.01;
    /// <summary>Minimum area ratio for a water body to be classified as an ocean/sea.</summary>
    public double OceanSeaMinAreaRatio { get; set; } = 0.12;
    /// <summary>Minimum area ratio for an enclosed water body to be classified as an inland sea.</summary>
    public double InlandSeaMinAreaRatio { get; set; } = 0.015;
    /// <summary>Maximum distance in cells from an ocean for a water body to qualify as an ocean-adjacent sea.</summary>
    public int OceanSeaNearOceanMaxDistanceCells { get; set; } = 13;
    /// <summary>Minimum continent area ratio considered when partitioning ocean basins.</summary>
    public double MaritimeOceanMinContinentAreaRatio { get; set; } = 0.012;
    /// <summary>Constriction ratio threshold for merging adjacent candidate ocean basins.</summary>
    public double MaritimeOceanMergeConstrictionRatio { get; set; } = 0.72;
    /// <summary>Minimum area ratio required for a maritime zone to remain an independent ocean.</summary>
    public double MaritimeOceanMinAreaRatio { get; set; } = 0.09;
    /// <summary>Maximum throat width ratio for classifying a narrow passage as a strait.</summary>
    public double MaritimeMaxStraitWidthRatio { get; set; } = 0.028;
    /// <summary>Minimum coastline detour ratio required for a same-landmass strait.</summary>
    public double MaritimeSameLandmassStraitDetourRatio { get; set; } = 4.0;
    /// <summary>Minimum area ratio for an island to act as a maritime barrier.</summary>
    public double MaritimeMinBarrierIslandAreaRatio { get; set; } = 0.0010;
    /// <summary>Constriction ratio threshold for merging adjacent maritime sub-basins.</summary>
    public double MaritimeBasinMergeConstrictionRatio { get; set; } = 0.74;
    /// <summary>Minimum area ratio for a standalone maritime sub-basin.</summary>
    public double MaritimeMinBasinAreaRatio { get; set; } = 0.0035;
    /// <summary>Maximum area ratio for a maritime zone to be classified as a sea.</summary>
    public double MaritimeSeaMaxAreaRatio { get; set; } = 0.09;
    /// <summary>Maximum open-water clearance ratio for a marginal sea.</summary>
    public double MaritimeSeaMaxClearanceRatio { get; set; } = 0.088;
    /// <summary>Minimum mean land enclosure required to classify a zone as a sea.</summary>
    public double MaritimeSeaMinEnclosure { get; set; } = 0.56;
    /// <summary>High enclosure threshold that overrides area/clearance limits for classifying a sea.</summary>
    public double MaritimeSeaHighEnclosureOverride { get; set; } = 0.72;
    /// <summary>Maximum area ratio for a maritime zone to be classified as a gulf.</summary>
    public double MaritimeGulfMaxAreaRatio { get; set; } = 0.045;
    /// <summary>Minimum mean enclosure required to classify a zone as a gulf.</summary>
    public double MaritimeGulfMinEnclosure { get; set; } = 0.55;
    /// <summary>Minimum enclosure required to classify a sheltered coastal indentation as a bay/gulf.</summary>
    public double MaritimeShelteredBayMinEnclosure { get; set; } = 0.62;
    /// <summary>Ray-cast horizon distance ratio used when computing maritime land enclosure.</summary>
    public double MaritimeEnclosureHorizonRatio { get; set; } = 0.18;
    /// <summary>Maximum grid dimension used for maritime zone analysis before downsampling.</summary>
    public int MaritimeMaxAnalysisDimension { get; set; } = 1024;
    /// <summary>Number of smoothing iterations applied to internal maritime zone boundaries.</summary>
    public int MaritimeInternalBoundarySmoothingIterations { get; set; } = 2;
    /// <summary>Macro-geological planetary profile controlling tectonic age distributions and cratonic maturity.</summary>
    public TectonicPlanetProfile TectonicPlanetProfile { get; set; } = TectonicPlanetProfile.EarthLike;
    /// <summary>Target tectonic plate count, or <see langword="null"/> for automatic sizing.</summary>
    public int? PlateCount { get; set; }
    /// <summary>Target mantle hotspot count, or <see langword="null"/> for automatic sizing.</summary>
    public int? HotspotCount { get; set; }
    /// <summary>Fraction of tectonic plate seeds initialized as continental plates.</summary>
    public double ContinentalSeedRatio { get; set; } = 0.4;
    /// <summary>Amplitude of noise perturbing tectonic plate boundaries.</summary>
    public double BoundaryNoise { get; set; } = 0.2;
    /// <summary>Spatial scale of noise perturbing tectonic plate boundaries.</summary>
    public double BoundaryNoiseScale { get; set; } = 8.0;
    /// <summary>Cost penalty for plate growth crossing land-water transitions.</summary>
    public double LandWaterTransitionPenalty { get; set; } = 0.2;
    /// <summary>Global tectonic activity multiplier.</summary>
    public double Activity { get; set; } = 1.0;
    /// <summary>Bias toward Earth-like continental/oceanic plate proportions in <c>[0, 1]</c>.</summary>
    public double EarthLikeFactor { get; set; } = 0.8;
    /// <summary>Depth/intensity of simulated historical orogeny and rifting events in <c>[0, 1]</c>.</summary>
    public double HistoryDepth { get; set; } = 0.8;
    /// <summary>Target fraction of plates spawned as microplates.</summary>
    public double MicroplateRatio { get; set; } = 0.18;
    /// <summary>Minimum area ratio allowed for a microplate.</summary>
    public double MinMicroplateAreaRatio { get; set; } = 0.0005;
    /// <summary>Maximum area ratio allowed for a microplate.</summary>
    public double MaxMicroplateAreaRatio { get; set; } = 0.008;
    /// <summary>Minimum cell length for classifying distinct plate boundary segments.</summary>
    public int MinBoundarySegmentLength { get; set; } = 16;
    /// <summary>Target ratio of active continental margins versus passive margins.</summary>
    public double ActiveMarginRatio { get; set; } = 0.45;
    /// <summary>Width multiplier for continental shelf crust zones.</summary>
    public double ShelfWidthFactor { get; set; } = 1.0;
    /// <summary>Probability of forming continental rift provinces.</summary>
    public double RiftChance { get; set; } = 0.35;
    /// <summary>Whether to run tectonic plate geometry validation and repair passes.</summary>
    public bool ValidateGeometry { get; set; } = true;
    /// <summary>Maximum number of tectonic geometry validation repair cycles.</summary>
    public int MaxValidationCycles { get; set; } = 3;
    /// <summary>Minimum plate size in grid cells before merging small fragments.</summary>
    public int MinPlateSize { get; set; } = 100;
    /// <summary>Minimum plate area ratio relative to the full grid.</summary>
    public double MinPlateSizeRatio { get; set; } = 0.001;
    /// <summary>Whether spherical worlds use 3D Euler-pole plate kinematics and spherical surface metrics.</summary>
    public bool UseSphericalKinematics { get; set; } = true;
    /// <summary>Target area share of major continents occupied by stabilized craton cores in <c>[0, 1]</c>.</summary>
    public double CratonCoverageFactor { get; set; } = 0.55;
    /// <summary>Target area share of cratons exposed as crystalline shields versus covered platforms in <c>[0, 1]</c>.</summary>
    public double ShieldExposureRatio { get; set; } = 0.35;
    /// <summary>Density and preservation multiplier for pre-Alpine ancient fold belts.</summary>
    public double AncientFoldBeltDensity { get; set; } = 1.0;
    /// <summary>Thickness multiplier scaling synthesized sedimentary basins.</summary>
    public double SedimentaryBasinDepthFactor { get; set; } = 1.0;
    /// <summary>Target count of large igneous provinces and intraplate magmatic complexes, or <see langword="null"/> for automatic sizing.</summary>
    public int? LargeIgneousProvinceCount { get; set; }
    /// <summary>Global vertical relief amplitude multiplier.</summary>
    public double ReliefScale { get; set; } = 1.0;
    /// <summary>Mountain uplift intensity multiplier.</summary>
    public double Mountaininess { get; set; } = 0.8;
    /// <summary>Terrain erosion smoothing strength.</summary>
    public double Erosion { get; set; } = 0.35;
    /// <summary>High-frequency terrain roughness amplitude.</summary>
    public double Roughness { get; set; } = 0.45;
    /// <summary>Ocean bathymetry depth multiplier.</summary>
    public double SeaDepthScale { get; set; } = 1.0;
    /// <summary>Continental shelf width multiplier during bathymetry generation.</summary>
    public double ElevationShelfWidthFactor { get; set; } = 1.0;
    /// <summary>Strength of volcanic edifice uplift in elevation generation.</summary>
    public double VolcanismInfluence { get; set; } = 0.6;
    /// <summary>Relief scaling factor applied to small islands.</summary>
    public double SmallIslandReliefFactor { get; set; } = 0.55;
    /// <summary>Strength of rift graben subsidence and shoulder uplift in elevation generation.</summary>
    public double RiftInfluence { get; set; } = 0.5;
    /// <summary>Prominence multiplier for high orogenic and flood-basalt trap plateaus in elevation generation.</summary>
    public double PlateauInfluence { get; set; } = 1.0;
    /// <summary>Relief multiplier for eroded pre-Alpine ancient fold belts in elevation generation.</summary>
    public double AncientOrogenReliefFactor { get; set; } = 1.0;
    /// <summary>Whether to synthesize additional small inland lakes in depressions.</summary>
    public bool GenerateSmallLakes { get; set; } = false;
    /// <summary>Multiplier controlling the number of generated small lakes.</summary>
    public double SmallLakeCountMultiplier { get; set; } = 0.3;
    /// <summary>Multiplier controlling spatial scattering of generated small lakes.</summary>
    public double SmallLakeScatterMultiplier { get; set; } = 1.0;
    /// <summary>Multiplier controlling the area of generated small lakes.</summary>
    public double SmallLakeSizeMultiplier { get; set; } = 0.5;
    /// <summary>Whether elevation generation strictly preserves the input land/water mask coastline.</summary>
    public bool PreserveMaskCoastline { get; set; } = true;
    /// <summary>Whether ocean coastline cells are preserved above/below sea level according to the mask.</summary>
    public bool PreserveOceanCoastline { get; set; } = true;
    /// <summary>Whether inland water bodies from the input mask are preserved.</summary>
    public bool PreserveInlandWaterMask { get; set; } = true;
    /// <summary>Whether inland lakes may expand beyond their mask footprint.</summary>
    public bool AllowLakeExpansion { get; set; } = false;
    /// <summary>Whether inland lakes may be drained during depression resolution.</summary>
    public bool AllowLakeDrainage { get; set; } = false;
    /// <summary>Maximum allowed land elevation in meters.</summary>
    public double MaxElevationMeters { get; set; } = 8500;
    /// <summary>Minimum allowed ocean depth in meters (negative).</summary>
    public double MinOceanDepthMeters { get; set; } = -9000;
    /// <summary>Minimum allowed land elevation in meters.</summary>
    public double MinLandElevationMeters { get; set; } = 1;
    /// <summary>Maximum allowed sea/ocean elevation in meters (negative).</summary>
    public double MaxSeaElevationMeters { get; set; } = -1;
    /// <summary>Shoreline elevation percentile used to set a lake's water surface level.</summary>
    public double LakeSurfacePercentile { get; set; } = 0.05;
    /// <summary>Minimum elevation margin in meters below shoreline spill level for a lake surface.</summary>
    public double MinLakeSurfaceMarginMeters { get; set; } = 0.5;
    /// <summary>Maximum elevation margin in meters below shoreline spill level for a lake surface.</summary>
    public double MaxLakeSurfaceMarginMeters { get; set; } = 8.0;
    /// <summary>Minimum bathymetric depth in meters for inland lakes.</summary>
    public double MinLakeDepthMeters { get; set; } = 1.0;
    /// <summary>Maximum bathymetric depth in meters for standard inland lakes.</summary>
    public double MaxLakeDepthMeters { get; set; } = 80.0;
    /// <summary>Maximum bathymetric depth in meters for tectonic rift lakes.</summary>
    public double MaxRiftLakeDepthMeters { get; set; } = 320.0;
    /// <summary>Maximum bathymetric depth in meters for inland seas.</summary>
    public double MaxInlandSeaDepthMeters { get; set; } = 220.0;
    /// <summary>Elevation threshold in meters above which a lake is classified as a mountain lake.</summary>
    public double MountainLakeElevationMeters { get; set; } = 900.0;
    /// <summary>Elevation threshold in meters above which a lake is classified as a plateau lake.</summary>
    public double PlateauLakeElevationMeters { get; set; } = 1400.0;
    /// <summary>Shoreline relief threshold in meters for classifying mountain lakes.</summary>
    public double MountainLakeReliefMeters { get; set; } = 260.0;
    /// <summary>Tectonic influence threshold for classifying a lake as tectonic in origin.</summary>
    public double LakeTectonicFaultThreshold { get; set; } = 0.28;
    /// <summary>Volcanic influence threshold for classifying a lake as volcanic in origin.</summary>
    public double LakeVolcanicInfluenceThreshold { get; set; } = 0.34;
    /// <summary>Probability of classifying a lowland plain lake as karst in origin.</summary>
    public double PlainLakeKarstChance { get; set; } = 0.12;
    /// <summary>Lower bound of deterministic lake depth randomness multiplier.</summary>
    public double LakeDepthRandomnessMin { get; set; } = 0.8;
    /// <summary>Upper bound of deterministic lake depth randomness multiplier.</summary>
    public double LakeDepthRandomnessMax { get; set; } = 1.2;
    /// <summary>Minimum cell count for a lake to receive a broad large-lake depression profile.</summary>
    public int LargeLakeDepressionMinCellCount { get; set; } = 900;
    /// <summary>Overall river network density multiplier.</summary>
    public double RiverDensity { get; set; } = 1;
    /// <summary>River source density multiplier in mountain regions.</summary>
    public double MountainRiverDensity { get; set; } = 0.58;
    /// <summary>Maximum number of river sources allowed per mountain cluster (0 uses automatic default).</summary>
    public int MaxMountainSourcesPerCluster { get; set; }
    /// <summary>Minimum spacing in grid cells between mountain river sources (0 uses automatic default).</summary>
    public int MinMountainSourceSpacing { get; set; }
    /// <summary>Multiplier scaling the target number of major rivers.</summary>
    public double MajorRiverCountMultiplier { get; set; } = 1.5;
    /// <summary>Multiplier scaling the target number of long continental rivers.</summary>
    public double LongRiverCountMultiplier { get; set; } = 1.3;
    /// <summary>Overall tributary generation density multiplier.</summary>
    public double TributaryDensity { get; set; } = 1.0;
    /// <summary>Additional tributary density multiplier along major rivers.</summary>
    public double MajorRiverTributaryMultiplier { get; set; } = 1.0;
    /// <summary>Weighting factor favoring inflows into lakes that have active outlets.</summary>
    public double LakeOutletInflowForceMultiplier { get; set; } = 0.45;
    /// <summary>Probability of forming endorheic (closed) drainage basins.</summary>
    public double EndorheicBasinChance { get; set; } = 0.22;
    /// <summary>Maximum number of endorheic basins allowed on the map.</summary>
    public int MaxEndorheicBasins { get; set; } = 3;
    /// <summary>Frequency multiplier for generating river deltas at mouths.</summary>
    public double DeltaFrequency { get; set; } = 0.8;
    /// <summary>Amplitude of lowland river meandering.</summary>
    public double MeanderStrength { get; set; } = 0.65;
    /// <summary>Strictness threshold for selecting lake outlet spillways.</summary>
    public double LakeOutletStrictness { get; set; } = 0.35;
    /// <summary>Whether river routing preserves the original mask coastline.</summary>
    public bool PreserveRiverCoastline { get; set; } = true;
    /// <summary>Whether rivers are allowed to carve channels into the elevation grid.</summary>
    public bool AllowRiverCarving { get; set; } = false;
    /// <summary>Legacy polar latitude margin in <c>[0, 1]</c> retained for backward compatibility.</summary>
    public double ClimatePolarLatitudeMargin { get; set; } = 0.05;
    /// <summary>Mean annual sea-level temperature at the equator in °C.</summary>
    public double ClimateEquatorTemperatureCelsius { get; set; } = 28.0;
    /// <summary>Temperature drop from equator to poles in °C.</summary>
    public double ClimatePoleCoolingCelsius { get; set; } = 55.0;
    /// <summary>Exponent shaping the latitude-to-temperature cooling curve.</summary>
    public double ClimateLatitudeCurveExponent { get; set; } = 1.35;
    /// <summary>Vertical temperature lapse rate in °C per meter of elevation.</summary>
    public double ClimateLapseRateCelsiusPerMeter { get; set; } = 0.0045;
    /// <summary>Baseline annual temperature seasonality amplitude in °C.</summary>
    public double ClimateBaseSeasonalityCelsius { get; set; } = 6.0;
    /// <summary>Additional seasonality amplitude contributed by high latitude in °C.</summary>
    public double ClimateLatitudeSeasonalityCelsius { get; set; } = 18.0;
    /// <summary>Additional seasonality amplitude contributed by continental interiors in °C.</summary>
    public double ClimateContinentalSeasonalityCelsius { get; set; } = 13.0;
    /// <summary>Extra summer warming in continental interiors in °C.</summary>
    public double ClimateContinentalSummerBoostCelsius { get; set; } = 5.0;
    /// <summary>Extra winter cooling in continental interiors in °C.</summary>
    public double ClimateContinentalWinterPenaltyCelsius { get; set; } = 8.0;
    /// <summary>Inland distance in cells at which continentality reaches full effect.</summary>
    public int ClimateContinentalityDistanceCells { get; set; } = 96;
    /// <summary>Minimum cell count for an inland lake to moderate local climate and supply moisture.</summary>
    public int ClimateLargeLakeMinCellCount { get; set; } = 220;
    /// <summary>Moisture source strength for ocean evaporation.</summary>
    public double ClimateOceanEvaporation { get; set; } = 1.30;
    /// <summary>Moisture source strength for large lake evaporation.</summary>
    public double ClimateLakeEvaporation { get; set; } = 0.68;
    /// <summary>Land evapotranspiration recycling factor.</summary>
    public double ClimateLandEvapotranspiration { get; set; } = 0.08;
    /// <summary>Atmospheric moisture retention factor per transport step.</summary>
    public double ClimateMoistureRetention { get; set; } = 0.86;
    /// <summary>Baseline fraction of atmospheric moisture precipitated per step.</summary>
    public double ClimateBaseRainfallEfficiency { get; set; } = 0.22;
    /// <summary>Strength of orographic precipitation boost on windward slopes.</summary>
    public double ClimateOrographicStrength { get; set; } = 0.84;
    /// <summary>Rain-shadow drying strength on leeward descending slopes.</summary>
    public double ClimateDescentDrying { get; set; } = 0.27;
    /// <summary>Progressive drying rate over continental interiors.</summary>
    public double ClimateContinentalDrying { get; set; } = 0.17;
    /// <summary>Local moisture bonus granted near river valleys.</summary>
    public double ClimateRiverMoistureBonus { get; set; } = 0.26;
    /// <summary>Agricultural potential bonus granted near river valleys.</summary>
    public double ClimateRiverAgricultureBonus { get; set; } = 0.54;
    /// <summary>Seasonal monsoon rainfall boost strength.</summary>
    public double ClimateMonsoonRainStrength { get; set; } = 0.38;
    /// <summary>Monsoon dry-season drying strength.</summary>
    public double ClimateDrySeasonStrength { get; set; } = 0.22;
    /// <summary>Maximum distance from the ocean in cells reached by monsoon influence.</summary>
    public int ClimateMonsoonOceanDistanceCells { get; set; } = 30;
    /// <summary>Coastline probe distance in cells used to estimate monsoon wind exposure.</summary>
    public int ClimateMonsoonCoastProbeCells { get; set; } = 10;
    /// <summary>Temperature threshold in °C below which precipitation accumulates as snow/ice.</summary>
    public double ClimateSnowMeltThresholdCelsius { get; set; } = 2.0;
    /// <summary>Scaling factor converting cold precipitation into snow/ice score.</summary>
    public double ClimateSnowPrecipitationScale { get; set; } = 0.42;
    /// <summary>Detail level for <c>tectonic-plates.json</c>.</summary>
    public TectonicPlateJsonExportMode TectonicJsonMode { get; set; } = TectonicPlateJsonExportMode.Summary;
    /// <summary>
    /// Optional explicit toggle for exporting detailed tectonic diagnostic maps. When <see langword="null"/>,
    /// automatically enabled when <see cref="TectonicJsonMode"/> is not <see cref="TectonicPlateJsonExportMode.Summary"/>
    /// or <see cref="Debug"/> is <see langword="true"/>.
    /// </summary>
    public bool? DetailedTectonicMaps { get; set; }
    /// <summary>Detail level for <c>elevation.json</c>.</summary>
    public ElevationJsonExportMode ElevationJsonMode { get; set; } = ElevationJsonExportMode.Summary;
    /// <summary>Detail level for <c>climate.json</c>.</summary>
    public ClimateJsonExportMode ClimateJsonMode { get; set; } = ClimateJsonExportMode.Summary;
    /// <summary>
    /// Optional explicit toggle for exporting detailed hydrology alluvial/placer and climate ore-forming
    /// diagnostic maps. When <see langword="null"/>, automatically enabled when <see cref="ClimateJsonMode"/>
    /// is <see cref="ClimateJsonExportMode.Diagnostic"/> or <see cref="Debug"/> is <see langword="true"/>.
    /// </summary>
    public bool? DetailedHydrologyClimateMaps { get; set; }
    /// <summary>Output image format for rendered map artifacts (default: <see cref="RenderedImageFormat.Png"/>).</summary>
    public RenderedImageFormat ImageFormat { get; set; } = RenderedImageFormat.Png;
    /// <summary>AVIF lossy quality in <c>[0, 100]</c> when <see cref="ImageFormat"/> is <see cref="RenderedImageFormat.Avif"/>.</summary>
    public int AvifQuality { get; set; } = 80;
    /// <summary>Whether to encode AVIF output losslessly when <see cref="ImageFormat"/> is <see cref="RenderedImageFormat.Avif"/>.</summary>
    public bool AvifLossless { get; set; }
    /// <summary>Whether to emit memory and stage diagnostics to standard error.</summary>
    public bool Debug { get; set; }
    /// <summary>Whether to run the region rasterization stage and export <c>regions.bin</c> and <c>regions.summary.json</c>.</summary>
    public bool RasterizeRegions { get; set; }
    /// <summary>Optional path to an editable region draft GeoJSON file to import after landmass extraction.</summary>
    public string? RegionDraftPath { get; set; }
    /// <summary>Optional destination path for exporting a region draft GeoJSON file.</summary>
    public string? RegionDraftOutputPath { get; set; }
    /// <summary>Optional override controlling whether boundary distortion is applied to an imported region draft.</summary>
    public bool? RegionDraftDistortionEnabled { get; set; }

    /// <summary>Builds a structured Core <see cref="MapGenerationOptions"/> instance from these flat run options.</summary>
    public MapGenerationOptions ToGenerationOptions()
    {
        var useLegacyCompatibility = UsesLegacyCompatibility;
        var spatial = !useLegacyCompatibility
            ? BuildSpatialOptions()
            : MapSpatialOptions.FromLegacy(ProjectionMode, PixelSize);

        return new MapGenerationOptions
        {
            Spatial = spatial,
            // Keep the legacy property populated for old summary/config
            // consumers.  New generation code reads Spatial instead.
            Seed = Seed,
            Debug = Debug,
            ProjectionMode = ProjectionMode,
            ShapeExtraction = new ShapeExtractionOptions
            {
                SimplifyTolerance = SimplifyTolerance
            },
            Regions = new RegionGenerationOptions
            {
                TargetArea = TargetArea,
                TargetDiameterKm = TargetDiameterKm,
                PointsMultiplier = PointsMultiplier,
                MinAreaRatio = MinAreaRatio,
                MaxAreaRatio = MaxAreaRatio,
                TerrainGuidance = new RegionTerrainGuidanceOptions
                {
                    Enabled = RegionTerrainGuidanceEnabled,
                    DependencyMode = RegionTerrainDependencyMode,
                    RiverWeight = RegionRiverWeight,
                    MinRiverOrder = RegionMinRiverOrder,
                    MajorRiversOnly = RegionMajorRiversOnly,
                    SnapBordersToRivers = RegionSnapBordersToRivers,
                    MountainTransitionWeight = RegionMountainTransitionWeight,
                    RidgeWeight = RegionRidgeWeight,
                    WatershedWeight = RegionWatershedWeight,
                    OrganicNoiseStrength = RegionOrganicNoiseStrength,
                    RelaxationIterations = RegionRelaxationIterations,
                    BoundarySmoothingIterations = RegionBoundarySmoothingIterations
                }
            },
            WaterBodies = new WaterBodyClassificationOptions
            {
                OceanSeaMinAreaRatio = OceanSeaMinAreaRatio,
                InlandSeaMinAreaRatio = InlandSeaMinAreaRatio,
                OceanSeaNearOceanMaxDistanceCells = OceanSeaNearOceanMaxDistanceCells
            },
            MaritimeZones = new MaritimeZoneGenerationOptions
            {
                OceanMinContinentAreaRatio = MaritimeOceanMinContinentAreaRatio,
                OceanMergeConstrictionRatio = MaritimeOceanMergeConstrictionRatio,
                OceanMinAreaRatio = MaritimeOceanMinAreaRatio,
                MaxStraitWidthRatio = MaritimeMaxStraitWidthRatio,
                SameLandmassStraitDetourRatio = MaritimeSameLandmassStraitDetourRatio,
                MinBarrierIslandAreaRatio = MaritimeMinBarrierIslandAreaRatio,
                BasinMergeConstrictionRatio = MaritimeBasinMergeConstrictionRatio,
                MinBasinAreaRatio = MaritimeMinBasinAreaRatio,
                SeaMaxAreaRatio = MaritimeSeaMaxAreaRatio,
                SeaMaxClearanceRatio = MaritimeSeaMaxClearanceRatio,
                SeaMinEnclosure = MaritimeSeaMinEnclosure,
                SeaHighEnclosureOverride = MaritimeSeaHighEnclosureOverride,
                GulfMaxAreaRatio = MaritimeGulfMaxAreaRatio,
                GulfMinEnclosure = MaritimeGulfMinEnclosure,
                ShelteredBayMinEnclosure = MaritimeShelteredBayMinEnclosure,
                EnclosureHorizonRatio = MaritimeEnclosureHorizonRatio,
                MaxAnalysisDimension = MaritimeMaxAnalysisDimension,
                InternalBoundarySmoothingIterations = MaritimeInternalBoundarySmoothingIterations
            },
            Boundaries = new BoundaryDistortionOptions
            {
                Enabled = BoundariesEnabled,
                Algorithm = BoundaryAlgorithm,
                Detail = BoundaryDetail,
                MaxOffset = MaxOffset,
                MaxOffsetKm = MaxOffsetKm,
                MinLineLengthToCurve = MinLineLengthToCurve,
                PreserveTerrainAlignedBorders = PreserveTerrainAlignedBorders
            },
            TectonicPlates = new TectonicPlateGenerationOptions
            {
                PlanetProfile = TectonicPlanetProfile,
                PlateCount = PlateCount,
                HotspotCount = HotspotCount,
                ContinentalSeedRatio = ContinentalSeedRatio,
                BoundaryNoise = BoundaryNoise,
                BoundaryNoiseScale = BoundaryNoiseScale,
                LandWaterTransitionPenalty = LandWaterTransitionPenalty,
                Activity = Activity,
                EarthLikeFactor = EarthLikeFactor,
                HistoryDepth = HistoryDepth,
                MicroplateRatio = MicroplateRatio,
                MinMicroplateAreaRatio = MinMicroplateAreaRatio,
                MaxMicroplateAreaRatio = MaxMicroplateAreaRatio,
                MinBoundarySegmentLength = MinBoundarySegmentLength,
                ActiveMarginRatio = ActiveMarginRatio,
                ShelfWidthFactor = ShelfWidthFactor,
                RiftChance = RiftChance,
                ValidateGeometry = ValidateGeometry,
                MaxValidationCycles = MaxValidationCycles,
                MinPlateSize = MinPlateSize,
                MinPlateSizeRatio = MinPlateSizeRatio,
                UseSphericalKinematics = UseSphericalKinematics,
                CratonCoverageFactor = CratonCoverageFactor,
                ShieldExposureRatio = ShieldExposureRatio,
                AncientFoldBeltDensity = AncientFoldBeltDensity,
                SedimentaryBasinDepthFactor = SedimentaryBasinDepthFactor,
                LargeIgneousProvinceCount = LargeIgneousProvinceCount
            },
            Elevation = new ElevationGenerationOptions
            {
                ReliefScale = ReliefScale,
                Mountaininess = Mountaininess,
                Erosion = Erosion,
                Roughness = Roughness,
                SeaDepthScale = SeaDepthScale,
                ShelfWidthFactor = ElevationShelfWidthFactor,
                VolcanismInfluence = VolcanismInfluence,
                SmallIslandReliefFactor = SmallIslandReliefFactor,
                RiftInfluence = RiftInfluence,
                PlateauInfluence = PlateauInfluence,
                AncientOrogenReliefFactor = AncientOrogenReliefFactor,
                GenerateSmallLakes = GenerateSmallLakes,
                SmallLakeCountMultiplier = SmallLakeCountMultiplier,
                SmallLakeScatterMultiplier = SmallLakeScatterMultiplier,
                SmallLakeSizeMultiplier = SmallLakeSizeMultiplier,
                PreserveMaskCoastline = PreserveMaskCoastline,
                PreserveOceanCoastline = PreserveOceanCoastline,
                PreserveInlandWaterMask = PreserveInlandWaterMask,
                AllowLakeExpansion = AllowLakeExpansion,
                AllowLakeDrainage = AllowLakeDrainage,
                MaxElevationMeters = MaxElevationMeters,
                MinOceanDepthMeters = MinOceanDepthMeters,
                MinLandElevationMeters = MinLandElevationMeters,
                MaxSeaElevationMeters = MaxSeaElevationMeters,
                LakeSurfacePercentile = LakeSurfacePercentile,
                MinLakeSurfaceMarginMeters = MinLakeSurfaceMarginMeters,
                MaxLakeSurfaceMarginMeters = MaxLakeSurfaceMarginMeters,
                MinLakeDepthMeters = MinLakeDepthMeters,
                MaxLakeDepthMeters = MaxLakeDepthMeters,
                MaxRiftLakeDepthMeters = MaxRiftLakeDepthMeters,
                MaxInlandSeaDepthMeters = MaxInlandSeaDepthMeters,
                MountainLakeElevationMeters = MountainLakeElevationMeters,
                PlateauLakeElevationMeters = PlateauLakeElevationMeters,
                MountainLakeReliefMeters = MountainLakeReliefMeters,
                LakeTectonicFaultThreshold = LakeTectonicFaultThreshold,
                LakeVolcanicInfluenceThreshold = LakeVolcanicInfluenceThreshold,
                PlainLakeKarstChance = PlainLakeKarstChance,
                LakeDepthRandomnessMin = LakeDepthRandomnessMin,
                LakeDepthRandomnessMax = LakeDepthRandomnessMax,
                LargeLakeDepressionMinCellCount = LargeLakeDepressionMinCellCount
            },
            Hydrology = new HydrologyGenerationOptions
            {
                RiverDensity = RiverDensity,
                MountainRiverDensity = MountainRiverDensity,
                MaxMountainSourcesPerCluster = MaxMountainSourcesPerCluster,
                MinMountainSourceSpacing = MinMountainSourceSpacing,
                MajorRiverCountMultiplier = MajorRiverCountMultiplier,
                LongRiverCountMultiplier = LongRiverCountMultiplier,
                TributaryDensity = TributaryDensity,
                MajorRiverTributaryMultiplier = MajorRiverTributaryMultiplier,
                LakeOutletInflowForceMultiplier = LakeOutletInflowForceMultiplier,
                EndorheicBasinChance = EndorheicBasinChance,
                MaxEndorheicBasins = MaxEndorheicBasins,
                DeltaFrequency = DeltaFrequency,
                MeanderStrength = MeanderStrength,
                LakeOutletStrictness = LakeOutletStrictness,
                PreserveCoastline = PreserveRiverCoastline,
                AllowRiverCarving = AllowRiverCarving
            },
            Climate = new ClimateGenerationOptions
            {
                PolarLatitudeMargin = ClimatePolarLatitudeMargin,
                EquatorTemperatureCelsius = ClimateEquatorTemperatureCelsius,
                PoleCoolingCelsius = ClimatePoleCoolingCelsius,
                LatitudeCurveExponent = ClimateLatitudeCurveExponent,
                LapseRateCelsiusPerMeter = ClimateLapseRateCelsiusPerMeter,
                BaseSeasonalityCelsius = ClimateBaseSeasonalityCelsius,
                LatitudeSeasonalityCelsius = ClimateLatitudeSeasonalityCelsius,
                ContinentalSeasonalityCelsius = ClimateContinentalSeasonalityCelsius,
                ContinentalSummerBoostCelsius = ClimateContinentalSummerBoostCelsius,
                ContinentalWinterPenaltyCelsius = ClimateContinentalWinterPenaltyCelsius,
                ContinentalityDistanceCells = ClimateContinentalityDistanceCells,
                LargeLakeMinCellCount = ClimateLargeLakeMinCellCount,
                OceanEvaporation = ClimateOceanEvaporation,
                LakeEvaporation = ClimateLakeEvaporation,
                LandEvapotranspiration = ClimateLandEvapotranspiration,
                MoistureRetention = ClimateMoistureRetention,
                BaseRainfallEfficiency = ClimateBaseRainfallEfficiency,
                OrographicStrength = ClimateOrographicStrength,
                DescentDrying = ClimateDescentDrying,
                ContinentalDrying = ClimateContinentalDrying,
                RiverMoistureBonus = ClimateRiverMoistureBonus,
                RiverAgricultureBonus = ClimateRiverAgricultureBonus,
                MonsoonRainStrength = ClimateMonsoonRainStrength,
                DrySeasonStrength = ClimateDrySeasonStrength,
                MonsoonOceanDistanceCells = ClimateMonsoonOceanDistanceCells,
                MonsoonCoastProbeCells = ClimateMonsoonCoastProbeCells,
                SnowMeltThresholdCelsius = ClimateSnowMeltThresholdCelsius,
                SnowPrecipitationScale = ClimateSnowPrecipitationScale
            }
        };
    }

    /// <summary>Builds <see cref="MapOutputOptions"/> describing the target vector export coordinate system and projection.</summary>
    public MapOutputOptions ToOutputOptions() => new()
    {
        CoordinateSystem = OutputCoordinates,
        LatitudeOverflowPolicy = OutputLatitudeOverflowPolicy,
        AntimeridianPolicy = OutputAntimeridianPolicy,
        EnableAdaptiveDensification = OutputAdaptiveDensification,
        ProjectionErrorTolerance = OutputProjectionErrorTolerance,
        MaxDensificationDepth = OutputMaxDensificationDepth,
        MinDensificationSegmentLength = OutputMinDensificationSegmentLength
    };

    private MapSpatialOptions BuildSpatialOptions()
    {
        var coverage = CoverageKind == MapCoverageKind.Global
            ? MapCoverage.Global(SouthLatitude, NorthLatitude)
            : MapCoverage.Regional(WestLongitude, EastLongitude, SouthLatitude, NorthLatitude);
        var topology = Topology;
        if (CoverageKind == MapCoverageKind.Regional && topology == GridTopologyKind.CylindricalX)
            topology = GridTopologyKind.OpenRectangular;

        return new MapSpatialOptions
        {
            WorldModel = WorldModel == WorldModelKind.Spherical
                ? WorldModelDescriptor.Spherical()
                : WorldModelDescriptor.Planar(),
            Coverage = coverage,
            GridMapping = GridMapping,
            Topology = topology,
            UnitsPerCell = UnitsPerCell,
            LegacyCompatibility = LegacyCompatibilityProfile.None
        };
    }

    /// <summary>Converts these flat run options into structured <see cref="MapGenerationRequestOptions"/> for <see cref="MapGenerationRunner"/>.</summary>
    public MapGenerationRequestOptions ToRequestOptions()
    {
        return new MapGenerationRequestOptions
        {
            MaskPath = MaskPath,
            WorldMaskPath = WorldMaskPath,
            RequestedOriginX = RequestedOriginX,
            RequestedOriginY = RequestedOriginY,
            OutputDirectory = OutputDirectory,
            GenerationOptions = ToGenerationOptions(),
            WorldContextMode = WorldContextMode,
            LegacyCompatibilityEnabled = UsesLegacyCompatibility,
            WorkingHaloCells = WorkingHaloCells,
            SpatialConfigurationEnabled = SpatialConfigurationEnabled,
            OutputOptions = ToOutputOptions(),
            Debug = Debug,
            RasterizeRegions = RasterizeRegions,
            RegionDraftPath = RegionDraftPath,
            RegionDraftOutputPath = RegionDraftOutputPath,
            RegionDraftDistortionEnabled = RegionDraftDistortionEnabled,
            TectonicJsonMode = TectonicJsonMode,
            ElevationJsonMode = ElevationJsonMode,
            ClimateJsonMode = ClimateJsonMode,
            RenderOptions = new MapArtifactRenderOptions
            {
                ExportDetailedTectonicMaps = DetailedTectonicMaps
                    ?? (TectonicJsonMode != TectonicPlateJsonExportMode.Summary || Debug),
                ExportDetailedHydrologyAndClimateMaps = DetailedHydrologyClimateMaps
                    ?? (ClimateJsonMode == ClimateJsonExportMode.Diagnostic || Debug),
                ImageFormat = ImageFormat,
                AvifOptions = ImageFormat == RenderedImageFormat.Avif
                    ? new AvifEncodeOptions
                    {
                        Lossless = AvifLossless,
                        Quality = AvifQuality
                    }
                    : null
            }
        };
    }
}
