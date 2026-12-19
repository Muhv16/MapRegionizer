using MapRegionizer.Core.Domain;

namespace MapRegionizer.Runner;

/// <summary>
/// Result returned by <see cref="MapGenerationRunner"/> and <see cref="MapGenerationArtifactWriter"/>.
/// </summary>
/// <param name="Map">The generated map domain model.</param>
/// <param name="Artifacts">Absolute file paths of all artifacts written to disk.</param>
/// <param name="Summary">Structured metadata summary serialized to <c>summary.json</c>.</param>
public sealed record MapGenerationRunResult(
    GeneratedMap Map,
    MapGenerationArtifactPaths Artifacts,
    MapGenerationRunSummary Summary);

/// <summary>
/// Absolute file paths for all rendered images, GeoJSON/JSON exports, and metadata files emitted by a generation run.
/// Nullable paths are <see langword="null"/> when the corresponding stage or export was not produced.
/// </summary>
/// <param name="ResultImage">Base land/water and region-boundary image.</param>
/// <param name="TectonicPlatesImage">Tectonic plates image, or <see langword="null"/> if tectonics were not generated.</param>
/// <param name="TectonicCrustImage">Tectonic crust classification image, or <see langword="null"/> if tectonics were not generated.</param>
/// <param name="TectonicFeaturesImage">Tectonic features and scalar fields image, or <see langword="null"/> if tectonics were not generated.</param>
/// <param name="ElevationImage">Primary elevation and bathymetry image.</param>
/// <param name="ElevationFinalImage">Diagnostic final-elevation image.</param>
/// <param name="ElevationBaseImage">Diagnostic pre-tectonic base elevation image.</param>
/// <param name="ElevationTectonicImage">Diagnostic tectonic elevation contribution image.</param>
/// <param name="ElevationRoughnessImage">Diagnostic terrain roughness image.</param>
/// <param name="ElevationErosionImage">Diagnostic erosion mask image.</param>
/// <param name="ElevationTerrainZonesImage">Diagnostic terrain zone classification image.</param>
/// <param name="ElevationMountainImage">Diagnostic mountain influence image.</param>
/// <param name="ElevationBasinImage">Diagnostic basin influence image.</param>
/// <param name="ElevationRiversImage">River network overlay image.</param>
/// <param name="ClimateImage">Primary climate biome image (aliases <paramref name="ClimateBiomesPresentationImage"/>).</param>
/// <param name="ClimateBiomesDebugImage">Flat diagnostic biome image without overlays.</param>
/// <param name="ClimateBiomesPresentationImage">Presentation biome image with relief shading and rivers.</param>
/// <param name="ClimateTemperatureImage">Mean annual temperature heatmap image.</param>
/// <param name="ClimateMoistureImage">Surface moisture heatmap image.</param>
/// <param name="ClimatePrecipitationImage">Annual precipitation heatmap image.</param>
/// <param name="ClimateHabitabilityImage">Habitability index heatmap image.</param>
/// <param name="ClimateAgricultureImage">Agricultural potential heatmap image.</param>
/// <param name="ClimateIceImage">Ice and glaciation heatmap image.</param>
/// <param name="RegionsGeoJson">Regions vector GeoJSON file (<c>regions.geojson</c>).</param>
/// <param name="LandmassesGeoJson">Landmasses vector GeoJSON file (<c>landmasses.geojson</c>).</param>
/// <param name="WaterBodiesGeoJson">Water bodies vector GeoJSON file (<c>water-bodies.geojson</c>).</param>
/// <param name="TectonicPlatesJson">Tectonic plates JSON export (<c>tectonic-plates.json</c>).</param>
/// <param name="ElevationJson">Elevation raster JSON export (<c>elevation.json</c>).</param>
/// <param name="LakesJson">Lakes summary JSON export (<c>lakes.json</c>).</param>
/// <param name="RiversJson">Rivers vector JSON export (<c>rivers.json</c>).</param>
/// <param name="ClimateJson">Climate raster and summary JSON export (<c>climate.json</c>).</param>
/// <param name="RegionsBin">Binary region-ID raster (<c>regions.bin</c>) when region rasterization is enabled.</param>
/// <param name="RegionsSummaryJson">Region raster summary JSON (<c>regions.summary.json</c>) when region rasterization is enabled.</param>
/// <param name="SummaryJson">Run metadata summary JSON (<c>summary.json</c>).</param>
/// <param name="RegionDraftGeoJson">Optional exported region draft GeoJSON when draft export is requested.</param>
/// <param name="MapPackageJson">Unified map package JSON manifest (<c>map-package.json</c>).</param>
/// <param name="MaritimeZonesImage">Maritime zones image when maritime zones are generated.</param>
/// <param name="MaritimeZonesGeoJson">Maritime zones GeoJSON (<c>maritime-zones.geojson</c>) when maritime zones are generated.</param>
/// <param name="TectonicProvincesImage">Detailed geological/tectonic provinces image when detailed tectonic maps are enabled.</param>
/// <param name="TectonicOrogenyAgeImage">Detailed chronostratigraphic crust and last-orogeny age image when detailed tectonic maps are enabled.</param>
/// <param name="TectonicBasinsImage">Detailed sedimentary basins and thermal maturity image when detailed tectonic maps are enabled.</param>
/// <param name="TectonicMagmatismLithosphereImage">Detailed magmatism, plume tracks, and lithospheric thickness image when detailed tectonic maps are enabled.</param>
/// <param name="HydrologyAlluvialImage">Detailed alluvial sediment deposition and heavy-mineral placer transport image when detailed hydrology/climate maps are enabled.</param>
/// <param name="ClimateWeatheringImage">Detailed tropical chemical weathering (bauxite/laterite) diagnostic image when detailed hydrology/climate maps are enabled.</param>
/// <param name="ClimateEvaporiteImage">Detailed arid evaporite potential (Li/B/K/Na/gypsum) diagnostic image when detailed hydrology/climate maps are enabled.</param>
/// <param name="ClimateUpwellingImage">Detailed western-margin coastal upwelling (marine phosphorite) diagnostic image when detailed hydrology/climate maps are enabled.</param>
public sealed record MapGenerationArtifactPaths(
    string ResultImage,
    string? TectonicPlatesImage,
    string? TectonicCrustImage,
    string? TectonicFeaturesImage,
    string? ElevationImage,
    string? ElevationFinalImage,
    string? ElevationBaseImage,
    string? ElevationTectonicImage,
    string? ElevationRoughnessImage,
    string? ElevationErosionImage,
    string? ElevationTerrainZonesImage,
    string? ElevationMountainImage,
    string? ElevationBasinImage,
    string? ElevationRiversImage,
    string? ClimateImage,
    string? ClimateBiomesDebugImage,
    string? ClimateBiomesPresentationImage,
    string? ClimateTemperatureImage,
    string? ClimateMoistureImage,
    string? ClimatePrecipitationImage,
    string? ClimateHabitabilityImage,
    string? ClimateAgricultureImage,
    string? ClimateIceImage,
    string RegionsGeoJson,
    string LandmassesGeoJson,
    string WaterBodiesGeoJson,
    string? TectonicPlatesJson,
    string? ElevationJson,
    string? LakesJson,
    string? RiversJson,
    string? ClimateJson,
    string? RegionsBin,
    string? RegionsSummaryJson,
    string SummaryJson,
    string? RegionDraftGeoJson = null,
    string? MapPackageJson = null,
    string? MaritimeZonesImage = null,
    string? MaritimeZonesGeoJson = null,
    string? TectonicProvincesImage = null,
    string? TectonicOrogenyAgeImage = null,
    string? TectonicBasinsImage = null,
    string? TectonicMagmatismLithosphereImage = null,
    string? HydrologyAlluvialImage = null,
    string? ClimateWeatheringImage = null,
    string? ClimateEvaporiteImage = null,
    string? ClimateUpwellingImage = null);

/// <summary>
/// Top-level summary serialized to <c>summary.json</c> for a completed generation run.
/// </summary>
/// <param name="GeneratedAtUtc">UTC timestamp when the summary was written.</param>
/// <param name="MaskPath">Absolute path of the input land/water mask image.</param>
/// <param name="OutputDirectory">Absolute path of the output directory.</param>
/// <param name="Options">Key effective generation and export options used for the run.</param>
/// <param name="Map">Aggregate counts and ranges of the generated map layers.</param>
/// <param name="Artifacts">Paths to all generated artifacts.</param>
public sealed record MapGenerationRunSummary(
    DateTimeOffset GeneratedAtUtc,
    string MaskPath,
    string OutputDirectory,
    MapGenerationRunOptionSummary Options,
    MapGenerationMapSummary Map,
    MapGenerationArtifactPaths Artifacts);

/// <summary>
/// Flattened snapshot of effective generation and JSON export options recorded in <see cref="MapGenerationRunSummary"/>.
/// </summary>
/// <param name="PixelSize">World units per grid cell.</param>
/// <param name="SimplifyTolerance">Douglas-Peucker simplification tolerance for extracted polygons.</param>
/// <param name="TargetArea">Target region area in world units squared.</param>
/// <param name="PointsMultiplier">Seed-point density multiplier for region partitioning.</param>
/// <param name="MinAreaRatio">Minimum allowed region area ratio relative to <paramref name="TargetArea"/>.</param>
/// <param name="MaxAreaRatio">Maximum allowed region area ratio relative to <paramref name="TargetArea"/>.</param>
/// <param name="BoundaryDetail">Subdivision detail factor for boundary distortion.</param>
/// <param name="MaxOffset">Maximum perpendicular offset for distorted region borders.</param>
/// <param name="MinLineLengthToCurve">Minimum segment length eligible for boundary curving.</param>
/// <param name="Seed">Deterministic generation seed, or <see langword="null"/> if unspecified.</param>
/// <param name="ProjectionMode">Effective grid mapping/projection mode name.</param>
/// <param name="PlateCount">Configured tectonic plate count, or <see langword="null"/> for automatic sizing.</param>
/// <param name="HotspotCount">Configured hotspot count, or <see langword="null"/> for automatic sizing.</param>
/// <param name="GenerateSmallLakes">Whether small inland lakes are generated.</param>
/// <param name="SmallLakeCountMultiplier">Multiplier controlling small lake count.</param>
/// <param name="SmallLakeScatterMultiplier">Multiplier controlling small lake spatial scattering.</param>
/// <param name="SmallLakeSizeMultiplier">Multiplier controlling small lake size.</param>
/// <param name="RiverDensity">Overall river density setting.</param>
/// <param name="MountainRiverDensity">Mountain river source density setting.</param>
/// <param name="MaxMountainSourcesPerCluster">Maximum river sources allowed per mountain cluster.</param>
/// <param name="MinMountainSourceSpacing">Minimum grid spacing between mountain river sources.</param>
/// <param name="MajorRiverCountMultiplier">Multiplier for major river count.</param>
/// <param name="LongRiverCountMultiplier">Multiplier for long river count.</param>
/// <param name="TributaryDensity">Tributary density setting.</param>
/// <param name="MajorRiverTributaryMultiplier">Tributary multiplier along major rivers.</param>
/// <param name="LakeOutletInflowForceMultiplier">Weighting factor favoring lake outlet inflows.</param>
/// <param name="EndorheicBasinChance">Probability of forming endorheic (closed) drainage basins.</param>
/// <param name="MaxEndorheicBasins">Maximum number of endorheic basins.</param>
/// <param name="DeltaFrequency">Frequency setting for river deltas.</param>
/// <param name="MeanderStrength">River meandering amplitude.</param>
/// <param name="LakeOutletStrictness">Strictness threshold for lake outlet selection.</param>
/// <param name="PreserveRiverCoastline">Whether river routing preserves the original coastline mask.</param>
/// <param name="AllowRiverCarving">Whether rivers are allowed to carve elevation.</param>
/// <param name="ClimatePolarLatitudeMargin">Legacy polar latitude margin recorded for compatibility.</param>
/// <param name="ClimateEquatorTemperatureCelsius">Mean sea-level temperature at the equator in degrees Celsius.</param>
/// <param name="ClimatePoleCoolingCelsius">Temperature drop from equator to poles in degrees Celsius.</param>
/// <param name="ClimateLapseRateCelsiusPerMeter">Elevation temperature lapse rate in °C per meter.</param>
/// <param name="TectonicJsonMode">Export mode name used for <c>tectonic-plates.json</c>.</param>
/// <param name="ElevationJsonMode">Export mode name used for <c>elevation.json</c>.</param>
/// <param name="ClimateJsonMode">Export mode name used for <c>climate.json</c>.</param>
/// <param name="TectonicPlanetProfile">Macro-geological planetary profile name used by tectonics.</param>
/// <param name="TectonicSphericalKinematics">Whether spherical Euler-pole kinematics were enabled.</param>
/// <param name="TectonicCratonCoverage">Configured target craton area coverage factor.</param>
/// <param name="TectonicShieldRatio">Configured exposed crystalline shield ratio within cratons.</param>
/// <param name="TectonicFoldBeltDensity">Configured ancient fold-belt density multiplier.</param>
/// <param name="TectonicBasinDepth">Configured sedimentary basin thickness multiplier.</param>
/// <param name="TectonicLargeIgneousProvinceCount">Configured LIP target count, or <see langword="null"/> for automatic sizing.</param>
/// <param name="DetailedTectonicMaps">Whether detailed tectonic diagnostic maps were exported.</param>
/// <param name="DetailedHydrologyClimateMaps">Whether detailed hydrology alluvial/placer and climate ore-forming diagnostic maps were exported.</param>
/// <param name="TargetDiameterKm">Optional target mean region diameter in kilometers, or <see langword="null"/> when using <paramref name="TargetArea"/>.</param>
/// <param name="RegionTerrainGuidanceEnabled">Whether terrain- and river-guided region partitioning was enabled.</param>
/// <param name="BoundaryAlgorithm">Boundary distortion algorithm name (<c>Legacy</c> or <c>Organic</c>).</param>
/// <param name="MaxOffsetKm">Optional maximum boundary offset in kilometers, or <see langword="null"/> when using <paramref name="MaxOffset"/>.</param>
public sealed record MapGenerationRunOptionSummary(
    double PixelSize,
    double SimplifyTolerance,
    uint TargetArea,
    double PointsMultiplier,
    double MinAreaRatio,
    double MaxAreaRatio,
    double BoundaryDetail,
    double MaxOffset,
    double MinLineLengthToCurve,
    int? Seed,
    string ProjectionMode,
    int? PlateCount,
    int? HotspotCount,
    bool GenerateSmallLakes,
    double SmallLakeCountMultiplier,
    double SmallLakeScatterMultiplier,
    double SmallLakeSizeMultiplier,
    double RiverDensity,
    double MountainRiverDensity,
    int MaxMountainSourcesPerCluster,
    int MinMountainSourceSpacing,
    double MajorRiverCountMultiplier,
    double LongRiverCountMultiplier,
    double TributaryDensity,
    double MajorRiverTributaryMultiplier,
    double LakeOutletInflowForceMultiplier,
    double EndorheicBasinChance,
    int MaxEndorheicBasins,
    double DeltaFrequency,
    double MeanderStrength,
    double LakeOutletStrictness,
    bool PreserveRiverCoastline,
    bool AllowRiverCarving,
    double ClimatePolarLatitudeMargin,
    double ClimateEquatorTemperatureCelsius,
    double ClimatePoleCoolingCelsius,
    double ClimateLapseRateCelsiusPerMeter,
    string TectonicJsonMode,
    string ElevationJsonMode,
    string ClimateJsonMode,
    string? TectonicPlanetProfile = null,
    bool? TectonicSphericalKinematics = null,
    double? TectonicCratonCoverage = null,
    double? TectonicShieldRatio = null,
    double? TectonicFoldBeltDensity = null,
    double? TectonicBasinDepth = null,
    int? TectonicLargeIgneousProvinceCount = null,
    bool? DetailedTectonicMaps = null,
    bool? DetailedHydrologyClimateMaps = null,
    double? TargetDiameterKm = null,
    bool? RegionTerrainGuidanceEnabled = null,
    string? BoundaryAlgorithm = null,
    double? MaxOffsetKm = null);

/// <summary>
/// Aggregate dimensions, feature counts, and value ranges of a generated map recorded in <see cref="MapGenerationRunSummary"/>.
/// </summary>
/// <param name="Width">Map width in canonical world units.</param>
/// <param name="Height">Map height in canonical world units.</param>
/// <param name="LandmassCount">Number of extracted landmasses.</param>
/// <param name="WaterBodyCount">Number of extracted water bodies.</param>
/// <param name="RegionCount">Number of generated land regions.</param>
/// <param name="TectonicPlateCount">Number of tectonic plates, if tectonics were generated.</param>
/// <param name="TectonicBoundaryCount">Number of plate boundaries, if tectonics were generated.</param>
/// <param name="TectonicFeatureCount">Number of tectonic features, if tectonics were generated.</param>
/// <param name="TectonicIslandCount">Number of tectonic islands, if tectonics were generated.</param>
/// <param name="ElevationWidth">Elevation grid width in cells, if elevation was generated.</param>
/// <param name="ElevationHeight">Elevation grid height in cells, if elevation was generated.</param>
/// <param name="MinElevationMeters">Minimum elevation/depth in meters across the elevation grid.</param>
/// <param name="MaxElevationMeters">Maximum elevation in meters across the elevation grid.</param>
/// <param name="RiverCount">Total number of rivers, if hydrology was generated.</param>
/// <param name="MajorRiverCount">Number of rivers classified as major.</param>
/// <param name="EndorheicBasinCount">Number of closed endorheic dry basins.</param>
/// <param name="DeltaCount">Number of river mouths classified as deltas.</param>
/// <param name="ClimateWidth">Climate grid width in cells, if climate was generated.</param>
/// <param name="ClimateHeight">Climate grid height in cells, if climate was generated.</param>
/// <param name="MinMeanAnnualTemperature">Minimum mean annual temperature in °C across the climate grid.</param>
/// <param name="MaxMeanAnnualTemperature">Maximum mean annual temperature in °C across the climate grid.</param>
/// <param name="RegionRasterWidth">Region raster width in pixels, if rasterized.</param>
/// <param name="RegionRasterHeight">Region raster height in pixels, if rasterized.</param>
/// <param name="RegionRasterAssignedLandPixelCount">Count of region raster pixels assigned to a region ID (&gt; 0).</param>
/// <param name="RegionRasterWaterOrOutsidePixelCount">Count of region raster pixels representing water or outside land (&lt;= 0).</param>
/// <param name="MaritimeZoneCount">Total number of maritime zones, if generated.</param>
/// <param name="MaritimeOceanCount">Number of maritime zones classified as oceans.</param>
/// <param name="MaritimeSeaCount">Number of maritime zones classified as seas.</param>
/// <param name="MaritimeGulfCount">Number of maritime zones classified as gulfs.</param>
/// <param name="MaritimeStraitCount">Number of maritime zones classified as straits.</param>
/// <param name="TectonicCratonCount">Number of ancient continental craton cores, if tectonics were generated.</param>
/// <param name="TectonicOrogenProvinceCount">Total number of orogenic fold-belt provinces, if tectonics were generated.</param>
/// <param name="TectonicOrogenCountsByEpoch">Fold-belt province counts grouped by <see cref="OrogenicEpoch"/> name.</param>
/// <param name="TectonicSedimentaryBasinCount">Number of connected sedimentary basins, if generated.</param>
/// <param name="TectonicLargeIgneousProvinceCount">Number of large igneous provinces and intraplate magmatic complexes, if generated.</param>
/// <param name="TectonicPlumeTrackCount">Number of mantle plume hotspot tracks, if generated.</param>
/// <param name="MeanRegionDiameterKm">Mean equivalent diameter of generated land regions in kilometers, if spatial reference is available.</param>
/// <param name="MedianRegionDiameterKm">Median equivalent diameter of generated land regions in kilometers, if spatial reference is available.</param>
/// <param name="MeanRegionAreaKm2">Mean physical area of generated land regions in km², if spatial reference is available.</param>
public sealed record MapGenerationMapSummary(
    double Width,
    double Height,
    int LandmassCount,
    int WaterBodyCount,
    int RegionCount,
    int? TectonicPlateCount,
    int? TectonicBoundaryCount,
    int? TectonicFeatureCount,
    int? TectonicIslandCount,
    int? ElevationWidth,
    int? ElevationHeight,
    double? MinElevationMeters,
    double? MaxElevationMeters,
    int? RiverCount,
    int? MajorRiverCount,
    int? EndorheicBasinCount,
    int? DeltaCount,
    int? ClimateWidth,
    int? ClimateHeight,
    double? MinMeanAnnualTemperature,
    double? MaxMeanAnnualTemperature,
    int? RegionRasterWidth,
    int? RegionRasterHeight,
    int? RegionRasterAssignedLandPixelCount,
    int? RegionRasterWaterOrOutsidePixelCount,
    int? MaritimeZoneCount = null,
    int? MaritimeOceanCount = null,
    int? MaritimeSeaCount = null,
    int? MaritimeGulfCount = null,
    int? MaritimeStraitCount = null,
    int? TectonicCratonCount = null,
    int? TectonicOrogenProvinceCount = null,
    IReadOnlyDictionary<string, int>? TectonicOrogenCountsByEpoch = null,
    int? TectonicSedimentaryBasinCount = null,
    int? TectonicLargeIgneousProvinceCount = null,
    int? TectonicPlumeTrackCount = null,
    double? MeanRegionDiameterKm = null,
    double? MedianRegionDiameterKm = null,
    double? MeanRegionAreaKm2 = null);
