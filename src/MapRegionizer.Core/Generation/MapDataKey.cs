namespace MapRegionizer.Core.Generation;

/// <summary>
/// Strongly typed identifier for a named data artifact produced or consumed inside a <see cref="MapGenerationPipeline"/>.
/// </summary>
/// <param name="Value">Canonical string key name.</param>
public readonly record struct MapDataKey(string Value)
{
    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>
/// Well-known <see cref="MapDataKey"/> values exchanged between standard pipeline stages.
/// </summary>
public static class MapDataKeys
{
    /// <summary>Input land/water <see cref="Domain.MapMask"/>.</summary>
    public static readonly MapDataKey Mask = new("mask");
    /// <summary>Resolved spatial context and coordinate reference.</summary>
    public static readonly MapDataKey SpatialContext = new("spatialContext");
    /// <summary>Deterministic world-level seed.</summary>
    public static readonly MapDataKey WorldSeed = new("worldSeed");
    /// <summary>Requested output window domain.</summary>
    public static readonly MapDataKey RequestedDomain = new("requestedDomain");
    /// <summary>Expanded working domain including any boundary halo.</summary>
    public static readonly MapDataKey WorkingDomain = new("workingDomain");
    /// <summary>World-scale tectonic context shared across regional windows.</summary>
    public static readonly MapDataKey TectonicWorldContext = new("tectonicWorldContext");
    /// <summary>World-scale climate context shared across regional windows.</summary>
    public static readonly MapDataKey ClimateWorldContext = new("climateWorldContext");
    /// <summary>Climate boundary conditions supplied for regional generation.</summary>
    public static readonly MapDataKey ClimateBoundaryContext = new("climateBoundaryContext");
    /// <summary>Hydrology boundary conditions supplied for regional generation.</summary>
    public static readonly MapDataKey HydrologyBoundaryContext = new("hydrologyBoundaryContext");
    /// <summary>Extracted land polygons (<see cref="Domain.Landmass"/>).</summary>
    public static readonly MapDataKey Landmasses = new("landmasses");
    /// <summary>Extracted water polygons (<see cref="Domain.WaterBody"/>).</summary>
    public static readonly MapDataKey WaterBodies = new("waterBodies");
    /// <summary>Classified water-body topology (oceans, seas, inland lakes).</summary>
    public static readonly MapDataKey WaterBodyTopology = new("waterBodyTopology");
    /// <summary>Partitioned maritime zones (oceans, seas, gulfs, straits).</summary>
    public static readonly MapDataKey MaritimeZones = new("maritimeZones");
    /// <summary>Editable or imported <see cref="Regions.RegionDraft"/> before canonicalization.</summary>
    public static readonly MapDataKey RegionDraft = new("regionDraft");
    /// <summary>Undistorted canonical regions prior to organic boundary distortion.</summary>
    public static readonly MapDataKey RawRegions = new("rawRegions");
    /// <summary>Final land regions (distorted when boundary distortion is enabled).</summary>
    public static readonly MapDataKey Regions = new("regions");
    /// <summary>Optional rasterized region-ID grid (<see cref="Domain.RegionRaster"/>).</summary>
    public static readonly MapDataKey RegionRaster = new("regionRaster");
    /// <summary>Macro-crustal architecture extracted from the input mask (shelves, oceanic medial axes, cratons, sutures).</summary>
    public static readonly MapDataKey CrustalArchitecture = new("crustalArchitecture");
    /// <summary>Simulated geological history (ancient orogens, rifts, sutures).</summary>
    public static readonly MapDataKey TectonicHistory = new("tectonicHistory");
    /// <summary>Crust type, coastal zone, and crust-age fields.</summary>
    public static readonly MapDataKey CrustFields = new("crustFields");
    /// <summary>Partitioned tectonic plate domains and motions.</summary>
    public static readonly MapDataKey PlateDomains = new("plateDomains");
    /// <summary>Classified tectonic plate boundaries and segments.</summary>
    public static readonly MapDataKey TectonicBoundaries = new("tectonicBoundaries");
    /// <summary>Orogeny mountain-belt provinces and scalar influence fields.</summary>
    public static readonly MapDataKey OrogenProvinces = new("orogenProvinces");
    /// <summary>Continental and oceanic rift provinces and graben/uplift masks.</summary>
    public static readonly MapDataKey RiftProvinces = new("riftProvinces");
    /// <summary>Genetic sedimentary basins, sediment column thickness, and thermal maturity fields.</summary>
    public static readonly MapDataKey SedimentaryBasins = new("sedimentaryBasins");
    /// <summary>Synthesized tectonic features, islands, and stress/uplift/volcanism fields.</summary>
    public static readonly MapDataKey TectonicFeatures = new("tectonicFeatures");
    /// <summary>Intermediate base terrain prior to lake and hydrology refinements.</summary>
    public static readonly MapDataKey BaseTerrain = new("baseTerrain");
    /// <summary>Synthesized small inland lakes added on top of the input mask.</summary>
    public static readonly MapDataKey GeneratedLakes = new("generatedLakes");
    /// <summary>Final land elevation and ocean bathymetry (<see cref="Domain.ElevationMap"/>).</summary>
    public static readonly MapDataKey Elevation = new("elevation");
    /// <summary>Computed lake and inland sea water surface levels (<see cref="Domain.WaterSurfaceMap"/>).</summary>
    public static readonly MapDataKey WaterSurfaces = new("waterSurfaces");
    /// <summary>Generated river network, drainage basins, and deltas (<see cref="Domain.HydrologyMap"/>).</summary>
    public static readonly MapDataKey Hydrology = new("hydrology");
    /// <summary>Generated temperature, moisture, precipitation, and biome fields (<see cref="Domain.ClimateMap"/>).</summary>
    public static readonly MapDataKey Climate = new("climate");
    /// <summary>Assembled <see cref="Domain.TectonicPlateMap"/> combining plates, boundaries, crust, provinces, and features.</summary>
    public static readonly MapDataKey TectonicPlates = new("tectonicPlates");
}

/// <summary>
/// Canonical stage identifier constants used by the default <see cref="MapGenerationPipeline"/>.
/// </summary>
public static class MapStageIds
{
    /// <summary>Stage ID for <see cref="Stages.ExtractLandmassesStage"/>.</summary>
    public const string ExtractLandmasses = "extractLandmasses";
    /// <summary>Stage ID for <see cref="Stages.ExtractWaterBodiesStage"/>.</summary>
    public const string ExtractWaterBodies = "extractWaterBodies";
    /// <summary>Stage ID for <see cref="Stages.ClassifyWaterBodiesStage"/>.</summary>
    public const string ClassifyWaterBodies = "classifyWaterBodies";
    /// <summary>Stage ID for <see cref="Stages.GenerateMaritimeZonesStage"/>.</summary>
    public const string GenerateMaritimeZones = "generateMaritimeZones";
    /// <summary>Stage ID for <see cref="Stages.GenerateRegionsStage"/>.</summary>
    public const string GenerateRegions = "generateRegions";
    /// <summary>Stage ID for <see cref="Stages.CanonicalizeRegionDraftStage"/>.</summary>
    public const string CanonicalizeRegionDraft = "canonicalizeRegionDraft";
    /// <summary>Stage ID for <see cref="Stages.DistortRegionBoundariesStage"/>.</summary>
    public const string DistortRegionBoundaries = "distortRegionBoundaries";
    /// <summary>Stage ID for <see cref="Stages.RasterizeRegionsStage"/>.</summary>
    public const string RasterizeRegions = "rasterizeRegions";
    /// <summary>Stage ID for <see cref="Stages.GenerateCrustalArchitectureStage"/>.</summary>
    public const string GenerateCrustalArchitecture = "generateCrustalArchitecture";
    /// <summary>Stage ID for <see cref="Stages.GenerateTectonicHistoryStage"/>.</summary>
    public const string GenerateTectonicHistory = "generateTectonicHistory";
    /// <summary>Stage ID for <see cref="Stages.GenerateTectonicWorldContextStage"/>.</summary>
    public const string GenerateTectonicWorldContext = "generateTectonicWorldContext";
    /// <summary>Stage ID for <see cref="Stages.GenerateCrustFieldsStage"/>.</summary>
    public const string GenerateCrustFields = "generateCrustFields";
    /// <summary>Stage ID for <see cref="Stages.GeneratePlateDomainsStage"/>.</summary>
    public const string GeneratePlateDomains = "generatePlateDomains";
    /// <summary>Stage ID for <see cref="Stages.GenerateTectonicBoundariesStage"/>.</summary>
    public const string GenerateTectonicBoundaries = "generateTectonicBoundaries";
    /// <summary>Stage ID for <see cref="Stages.GenerateOrogenProvincesStage"/>.</summary>
    public const string GenerateOrogenProvinces = "generateOrogenProvinces";
    /// <summary>Stage ID for <see cref="Stages.GenerateRiftProvincesStage"/>.</summary>
    public const string GenerateRiftProvinces = "generateRiftProvinces";
    /// <summary>Stage ID for <see cref="Stages.GenerateSedimentaryBasinsStage"/>.</summary>
    public const string GenerateSedimentaryBasins = "generateSedimentaryBasins";
    /// <summary>Stage ID for <see cref="Stages.GenerateTectonicFeaturesStage"/>.</summary>
    public const string GenerateTectonicFeatures = "generateTectonicFeatures";
    /// <summary>Stage ID for <see cref="Stages.GenerateElevationStage"/>.</summary>
    public const string GenerateElevation = "generateElevation";
    /// <summary>Stage ID for <see cref="Stages.GenerateSmallLakesStage"/>.</summary>
    public const string GenerateSmallLakes = "generateSmallLakes";
    /// <summary>Stage ID for <see cref="Stages.GenerateLakeLevelsStage"/>.</summary>
    public const string GenerateLakeLevels = "generateLakeLevels";
    /// <summary>Stage ID for <see cref="Stages.GenerateHydrologyStage"/>.</summary>
    public const string GenerateHydrology = "generateHydrology";
    /// <summary>Stage ID for <see cref="Stages.GenerateClimateStage"/>.</summary>
    public const string GenerateClimate = "generateClimate";
    /// <summary>Stage ID for <see cref="Stages.GenerateClimateWorldContextStage"/>.</summary>
    public const string GenerateClimateWorldContext = "generateClimateWorldContext";
    /// <summary>Stage ID for <see cref="Stages.AssembleTectonicPlateMapStage"/>.</summary>
    public const string GenerateTectonicPlates = "generateTectonicPlates";
}
