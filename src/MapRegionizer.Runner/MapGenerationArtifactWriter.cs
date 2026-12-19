using System.Text.Json;
using System.Text.Json.Serialization;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;

namespace MapRegionizer.Runner;

/// <summary>
/// Writes all rendered map images, GeoJSON/JSON exports, optional binary region rasters, map package manifests,
/// and <c>summary.json</c> for a <see cref="GeneratedMap"/>.
/// </summary>
public static class MapGenerationArtifactWriter
{
    private static readonly JsonSerializerOptions SummaryJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Exports all available layers of <paramref name="map"/> into <paramref name="outputDirectory"/> and writes
    /// <c>summary.json</c> describing the run.
    /// </summary>
    /// <param name="map">The generated map to export.</param>
    /// <param name="maskPath">Path to the source mask image recorded in the run summary.</param>
    /// <param name="outputDirectory">Destination directory (created automatically if it does not exist).</param>
    /// <param name="options">Effective generation options recorded in the run summary.</param>
    /// <param name="tectonicJsonMode">Detail level for <c>tectonic-plates.json</c>.</param>
    /// <param name="elevationJsonMode">Detail level for <c>elevation.json</c>.</param>
    /// <param name="climateJsonMode">Detail level for <c>climate.json</c>.</param>
    /// <param name="renderOptions">Optional image rendering settings (scale, overlays, image format, AVIF options).</param>
    /// <param name="outputOptions">Optional coordinate-system and projection settings for vector GeoJSON exports.</param>
    /// <returns>The <see cref="MapGenerationRunResult"/> containing the map, resolved artifact paths, and summary.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="map"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    public static MapGenerationRunResult Write(
        GeneratedMap map,
        string maskPath,
        string outputDirectory,
        MapGenerationOptions options,
        TectonicPlateJsonExportMode tectonicJsonMode = TectonicPlateJsonExportMode.Summary,
        ElevationJsonExportMode elevationJsonMode = ElevationJsonExportMode.Summary,
        ClimateJsonExportMode climateJsonMode = ClimateJsonExportMode.Summary,
        MapArtifactRenderOptions? renderOptions = null,
        MapOutputOptions? outputOptions = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(options);
        renderOptions ??= new MapArtifactRenderOptions
        {
            ExportDetailedTectonicMaps = tectonicJsonMode != TectonicPlateJsonExportMode.Summary,
            ExportDetailedHydrologyAndClimateMaps = climateJsonMode == ClimateJsonExportMode.Diagnostic
        };
        renderOptions.AvifOptions?.Validate();
        outputOptions ??= new MapOutputOptions();
        outputOptions.Validate();

        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var artifacts = BuildArtifactPaths(
            outputDirectory,
            map,
            renderOptions.ImageFormat,
            renderOptions.ExportDetailedTectonicMaps,
            renderOptions.ExportDetailedHydrologyAndClimateMaps);
        WriteArtifacts(map, artifacts, outputDirectory, tectonicJsonMode, elevationJsonMode, climateJsonMode, renderOptions, outputOptions);

        var summary = BuildSummary(
            map,
            artifacts,
            Path.GetFullPath(maskPath),
            outputDirectory,
            options,
            tectonicJsonMode,
            elevationJsonMode,
            climateJsonMode,
            renderOptions.ExportDetailedTectonicMaps,
            renderOptions.ExportDetailedHydrologyAndClimateMaps);
        WriteSummary(summary);

        return new MapGenerationRunResult(map, artifacts, summary);
    }

    /// <summary>
    /// Serializes <paramref name="summary"/> to <see cref="MapGenerationArtifactPaths.SummaryJson"/> as indented JSON.
    /// </summary>
    /// <param name="summary">The run summary to write.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="summary"/> is <see langword="null"/>.</exception>
    public static void WriteSummary(MapGenerationRunSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        File.WriteAllText(summary.Artifacts.SummaryJson, JsonSerializer.Serialize(summary, SummaryJsonOptions));
    }

    /// <summary>
    /// Computes the deterministic set of output file paths that will be produced for <paramref name="map"/>.
    /// Optional layer paths are <see langword="null"/> when the corresponding layer is absent from <paramref name="map"/>.
    /// </summary>
    /// <param name="outputDirectory">Target output directory.</param>
    /// <param name="map">Generated map whose populated layers determine which artifacts are planned.</param>
    /// <param name="imageFormat">Image format used to choose the file extension (<c>.png</c> or <c>.avif</c>).</param>
    /// <param name="exportDetailedTectonicMaps">Whether detailed tectonic diagnostic maps (provinces, orogeny age, basins, magmatism/lithosphere) are planned.</param>
    /// <param name="exportDetailedHydrologyAndClimateMaps">Whether detailed hydrology alluvial/placer and climate ore-forming diagnostic maps are planned.</param>
    /// <returns>A <see cref="MapGenerationArtifactPaths"/> record describing all output paths.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="imageFormat"/> is unsupported.</exception>
    public static MapGenerationArtifactPaths BuildArtifactPaths(
        string outputDirectory,
        GeneratedMap map,
        RenderedImageFormat imageFormat = RenderedImageFormat.Png,
        bool exportDetailedTectonicMaps = false,
        bool exportDetailedHydrologyAndClimateMaps = false)
    {
        var hasTectonics = map.TectonicPlates is not null;
        var hasDetailedCrustFields = hasTectonics && exportDetailedTectonicMaps && map.TectonicPlates?.CrustFields is not null;
        var hasDetailedBasins = hasTectonics && exportDetailedTectonicMaps && map.TectonicPlates?.SedimentaryBasins is not null;
        var hasElevation = map.Elevation is not null;
        var hasLakes = map.WaterSurfaces is not null || map.Elevation?.WaterSurfaces is not null;
        var hasHydrology = map.Hydrology is not null;
        var hasDetailedAlluvial = hasHydrology && exportDetailedHydrologyAndClimateMaps && map.Hydrology!.HasAlluvialTransportRasters;
        var hasClimate = map.Climate is not null;
        var hasDetailedClimateOre = hasClimate && exportDetailedHydrologyAndClimateMaps && map.Climate!.HasOreFormingIndices;
        var hasRegionRaster = map.RegionRaster is not null;
        var hasMaritimeZones = map.MaritimeZones is not null;
        var imageExtension = imageFormat switch
        {
            RenderedImageFormat.Png => ".png",
            RenderedImageFormat.Avif => ".avif",
            _ => throw new ArgumentOutOfRangeException(nameof(imageFormat), imageFormat, "Unsupported rendered image format.")
        };

        return new MapGenerationArtifactPaths(
            ResultImage: Path.Combine(outputDirectory, $"result{imageExtension}"),
            TectonicPlatesImage: hasTectonics ? Path.Combine(outputDirectory, $"tectonic-plates{imageExtension}") : null,
            TectonicCrustImage: hasTectonics ? Path.Combine(outputDirectory, $"tectonic-crust{imageExtension}") : null,
            TectonicFeaturesImage: hasTectonics ? Path.Combine(outputDirectory, $"tectonic-features{imageExtension}") : null,
            ElevationImage: hasElevation ? Path.Combine(outputDirectory, $"elevation{imageExtension}") : null,
            ElevationFinalImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-final{imageExtension}") : null,
            ElevationBaseImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-base{imageExtension}") : null,
            ElevationTectonicImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-tectonic{imageExtension}") : null,
            ElevationRoughnessImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-roughness{imageExtension}") : null,
            ElevationErosionImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-erosion{imageExtension}") : null,
            ElevationTerrainZonesImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-terrain-zones{imageExtension}") : null,
            ElevationMountainImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-mountain{imageExtension}") : null,
            ElevationBasinImage: hasElevation ? Path.Combine(outputDirectory, $"elevation-basin{imageExtension}") : null,
            ElevationRiversImage: hasHydrology ? Path.Combine(outputDirectory, $"elevation-rivers{imageExtension}") : null,
            ClimateImage: hasClimate ? Path.Combine(outputDirectory, $"climate-biomes-presentation{imageExtension}") : null,
            ClimateBiomesDebugImage: hasClimate ? Path.Combine(outputDirectory, $"climate-biomes-debug{imageExtension}") : null,
            ClimateBiomesPresentationImage: hasClimate ? Path.Combine(outputDirectory, $"climate-biomes-presentation{imageExtension}") : null,
            ClimateTemperatureImage: hasClimate ? Path.Combine(outputDirectory, $"climate-temperature{imageExtension}") : null,
            ClimateMoistureImage: hasClimate ? Path.Combine(outputDirectory, $"climate-moisture{imageExtension}") : null,
            ClimatePrecipitationImage: hasClimate ? Path.Combine(outputDirectory, $"climate-precipitation{imageExtension}") : null,
            ClimateHabitabilityImage: hasClimate ? Path.Combine(outputDirectory, $"climate-habitability{imageExtension}") : null,
            ClimateAgricultureImage: hasClimate ? Path.Combine(outputDirectory, $"climate-agriculture{imageExtension}") : null,
            ClimateIceImage: hasClimate ? Path.Combine(outputDirectory, $"climate-ice{imageExtension}") : null,
            RegionsGeoJson: Path.Combine(outputDirectory, "regions.geojson"),
            LandmassesGeoJson: Path.Combine(outputDirectory, "landmasses.geojson"),
            WaterBodiesGeoJson: Path.Combine(outputDirectory, "water-bodies.geojson"),
            TectonicPlatesJson: hasTectonics ? Path.Combine(outputDirectory, "tectonic-plates.json") : null,
            ElevationJson: hasElevation ? Path.Combine(outputDirectory, "elevation.json") : null,
            LakesJson: hasLakes ? Path.Combine(outputDirectory, "lakes.json") : null,
            RiversJson: hasHydrology ? Path.Combine(outputDirectory, "rivers.json") : null,
            ClimateJson: hasClimate ? Path.Combine(outputDirectory, "climate.json") : null,
            RegionsBin: hasRegionRaster ? Path.Combine(outputDirectory, "regions.bin") : null,
            RegionsSummaryJson: hasRegionRaster ? Path.Combine(outputDirectory, "regions.summary.json") : null,
            SummaryJson: Path.Combine(outputDirectory, "summary.json"),
            MapPackageJson: Path.Combine(outputDirectory, "map-package.json"),
            MaritimeZonesImage: hasMaritimeZones ? Path.Combine(outputDirectory, $"maritime-zones{imageExtension}") : null,
            MaritimeZonesGeoJson: hasMaritimeZones ? Path.Combine(outputDirectory, "maritime-zones.geojson") : null,
            TectonicProvincesImage: hasDetailedCrustFields ? Path.Combine(outputDirectory, $"tectonic-provinces{imageExtension}") : null,
            TectonicOrogenyAgeImage: hasDetailedCrustFields ? Path.Combine(outputDirectory, $"tectonic-orogeny-age{imageExtension}") : null,
            TectonicBasinsImage: hasDetailedBasins ? Path.Combine(outputDirectory, $"tectonic-basins{imageExtension}") : null,
            TectonicMagmatismLithosphereImage: hasDetailedCrustFields ? Path.Combine(outputDirectory, $"tectonic-magmatism-lithosphere{imageExtension}") : null,
            HydrologyAlluvialImage: hasDetailedAlluvial ? Path.Combine(outputDirectory, $"hydrology-alluvial{imageExtension}") : null,
            ClimateWeatheringImage: hasDetailedClimateOre ? Path.Combine(outputDirectory, $"climate-weathering{imageExtension}") : null,
            ClimateEvaporiteImage: hasDetailedClimateOre ? Path.Combine(outputDirectory, $"climate-evaporite{imageExtension}") : null,
            ClimateUpwellingImage: hasDetailedClimateOre ? Path.Combine(outputDirectory, $"climate-upwelling{imageExtension}") : null);
    }

    private static void WriteArtifacts(
        GeneratedMap map,
        MapGenerationArtifactPaths artifacts,
        string outputDirectory,
        TectonicPlateJsonExportMode tectonicJsonMode,
        ElevationJsonExportMode elevationJsonMode,
        ClimateJsonExportMode climateJsonMode,
        MapArtifactRenderOptions renderOptions,
        MapOutputOptions outputOptions)
    {
        var avifOptions = renderOptions.AvifOptions;
        MapImageRenderer.RenderToFile(map, artifacts.ResultImage, new MapRenderOptions
        {
            Scale = renderOptions.Scale,
            BorderWidth = renderOptions.RegionBorderWidth
        }, avifOptions);

        if (map.TectonicPlates is not null)
        {
            MapImageRenderer.RenderTectonicPlatesToFile(map, artifacts.TectonicPlatesImage!, new TectonicPlateRenderOptions
            {
                Scale = renderOptions.Scale,
                PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth,
                ColorBoundariesByMode = renderOptions.ExportDetailedTectonicMaps,
                DrawVelocityArrows = renderOptions.ExportDetailedTectonicMaps
            }, avifOptions);
            MapImageRenderer.RenderCrustToFile(map, artifacts.TectonicCrustImage!, new CrustRenderOptions
            {
                Scale = renderOptions.Scale,
                PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth,
                DrawPlateBoundaries = renderOptions.DrawCrustPlateBoundaries
            }, avifOptions);
            MapImageRenderer.RenderTectonicFeaturesToFile(map, artifacts.TectonicFeaturesImage!, new TectonicFeatureRenderOptions
            {
                Scale = renderOptions.Scale,
                PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth,
                DrawPlateBoundaries = renderOptions.DrawFeaturePlateBoundaries
            }, avifOptions);

            if (artifacts.TectonicProvincesImage is not null)
            {
                MapImageRenderer.RenderTectonicProvincesToFile(map, artifacts.TectonicProvincesImage, new TectonicProvincesRenderOptions
                {
                    Scale = renderOptions.Scale,
                    PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth,
                    DrawPlateBoundaries = renderOptions.DrawCrustPlateBoundaries
                }, avifOptions);
            }

            if (artifacts.TectonicOrogenyAgeImage is not null)
            {
                MapImageRenderer.RenderTectonicOrogenyAgeToFile(map, artifacts.TectonicOrogenyAgeImage, new TectonicOrogenyAgeRenderOptions
                {
                    Scale = renderOptions.Scale,
                    PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth
                }, avifOptions);
            }

            if (artifacts.TectonicBasinsImage is not null)
            {
                MapImageRenderer.RenderTectonicBasinsToFile(map, artifacts.TectonicBasinsImage, new TectonicBasinsRenderOptions
                {
                    Scale = renderOptions.Scale,
                    PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth
                }, avifOptions);
            }

            if (artifacts.TectonicMagmatismLithosphereImage is not null)
            {
                MapImageRenderer.RenderTectonicMagmatismLithosphereToFile(map, artifacts.TectonicMagmatismLithosphereImage, new TectonicMagmatismLithosphereRenderOptions
                {
                    Scale = renderOptions.Scale,
                    PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth
                }, avifOptions);
            }

            TectonicPlateJsonWriter.WriteToFile(map, artifacts.TectonicPlatesJson!, new TectonicPlateJsonExportOptions
            {
                Mode = tectonicJsonMode
            });
        }

        if (map.Elevation is not null)
        {
            var elevationOptions = new ElevationRenderOptions
            {
                Scale = renderOptions.Scale,
                DrawHillshade = renderOptions.DrawElevationHillshade,
                DrawPlateBoundaries = renderOptions.DrawElevationPlateBoundaries,
                PlateBoundaryWidth = renderOptions.TectonicBoundaryWidth
            };
            var riverOptions = new RiverRenderOptions { Scale = renderOptions.Scale };

            MapImageRenderer.RenderElevationToFile(map, artifacts.ElevationImage!, elevationOptions, avifOptions);
            MapImageRenderer.RenderElevationDebugToFiles(map, outputDirectory, options: elevationOptions, riverOptions: riverOptions, format: renderOptions.ImageFormat, avifOptions: avifOptions);
            ElevationJsonWriter.WriteToFile(map, artifacts.ElevationJson!, new ElevationJsonExportOptions
            {
                Mode = elevationJsonMode
            });
        }

        if (artifacts.LakesJson is not null)
            LakeJsonWriter.WriteToFile(map, artifacts.LakesJson);

        if (artifacts.RiversJson is not null)
        {
            MapImageRenderer.RenderElevationRiversToFile(map, artifacts.ElevationRiversImage!, new RiverRenderOptions
            {
                Scale = renderOptions.Scale
            }, avifOptions);
            if (artifacts.HydrologyAlluvialImage is not null)
            {
                MapImageRenderer.RenderHydrologyAlluvialToFile(map, artifacts.HydrologyAlluvialImage, new HydrologyAlluvialRenderOptions
                {
                    Scale = renderOptions.Scale,
                    DrawHillshade = renderOptions.DrawElevationHillshade
                }, avifOptions);
            }

            RiverJsonWriter.WriteToFile(map, artifacts.RiversJson, outputOptions, new RiverJsonExportOptions
            {
                IncludeDiagnosticRasters = renderOptions.ExportDetailedHydrologyAndClimateMaps || climateJsonMode == ClimateJsonExportMode.Diagnostic
            });
        }

        if (artifacts.ClimateJson is not null)
        {
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Biomes), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateBiomesDebugImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.DebugBiomes, drawRivers: false, drawHillshade: false), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateTemperatureImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Temperature), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateMoistureImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Moisture), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimatePrecipitationImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Precipitation), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateHabitabilityImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Habitability), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateAgricultureImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Agriculture), avifOptions);
            MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateIceImage!, CreateClimateOptions(renderOptions, ClimateRenderMode.Ice), avifOptions);
            if (artifacts.ClimateWeatheringImage is not null)
                MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateWeatheringImage, CreateClimateOptions(renderOptions, ClimateRenderMode.ChemicalWeathering, drawRivers: false), avifOptions);
            if (artifacts.ClimateEvaporiteImage is not null)
                MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateEvaporiteImage, CreateClimateOptions(renderOptions, ClimateRenderMode.EvaporitePotential, drawRivers: false), avifOptions);
            if (artifacts.ClimateUpwellingImage is not null)
                MapImageRenderer.RenderClimateToFile(map, artifacts.ClimateUpwellingImage, CreateClimateOptions(renderOptions, ClimateRenderMode.CoastalUpwelling, drawRivers: false), avifOptions);
            ClimateJsonWriter.WriteToFile(map, artifacts.ClimateJson, new ClimateJsonExportOptions
            {
                Mode = climateJsonMode
            });
        }

        GeoJsonMapWriter.WriteRegionsToFile(map, artifacts.RegionsGeoJson, outputOptions);
        GeoJsonMapWriter.WriteLandmassesToFile(map, artifacts.LandmassesGeoJson, outputOptions);
        GeoJsonMapWriter.WriteWaterBodiesToFile(map, artifacts.WaterBodiesGeoJson, outputOptions);
        if (map.MaritimeZones is not null)
        {
            MapImageRenderer.RenderMaritimeZonesToFile(map, artifacts.MaritimeZonesImage!, new MaritimeZoneRenderOptions
            {
                Scale = renderOptions.Scale
            }, avifOptions);
            GeoJsonMapWriter.WriteMaritimeZonesToFile(map, artifacts.MaritimeZonesGeoJson!, outputOptions);
        }
        MapPackageWriter.WriteToFile(map, artifacts.MapPackageJson!);

        if (map.RegionRaster is not null)
            RegionRasterArtifactWriter.Write(map, artifacts.RegionsBin!, artifacts.RegionsSummaryJson!);
    }

    private static ClimateRenderOptions CreateClimateOptions(
        MapArtifactRenderOptions renderOptions,
        ClimateRenderMode mode,
        bool? drawRivers = null,
        bool? drawHillshade = null)
    {
        return new ClimateRenderOptions
        {
            Scale = renderOptions.Scale,
            Mode = mode,
            DrawHillshade = drawHillshade ?? renderOptions.DrawClimateHillshade,
            DrawRivers = drawRivers ?? renderOptions.DrawClimateRivers,
            DrawRiverValleyAccents = renderOptions.DrawClimateRiverValleyAccents,
            Elevation = new ElevationRenderOptions
            {
                Scale = renderOptions.Scale,
                DrawHillshade = drawHillshade ?? renderOptions.DrawClimateHillshade
            }
        };
    }

    private static MapGenerationRunSummary BuildSummary(
        GeneratedMap map,
        MapGenerationArtifactPaths artifacts,
        string maskPath,
        string outputDirectory,
        MapGenerationOptions options,
        TectonicPlateJsonExportMode tectonicJsonMode,
        ElevationJsonExportMode elevationJsonMode,
        ClimateJsonExportMode climateJsonMode,
        bool detailedTectonicMaps,
        bool detailedHydrologyClimateMaps)
    {
        var (minElevation, maxElevation) = GetElevationRange(map.Elevation);
        var (minTemperature, maxTemperature) = GetTemperatureRange(map.Climate);
        var (assignedRegionPixels, waterOrOutsidePixels) = GetRegionRasterCounts(map.RegionRaster);
        var hydrology = map.Hydrology;

        return new MapGenerationRunSummary(
            DateTimeOffset.UtcNow,
            maskPath,
            outputDirectory,
            new MapGenerationRunOptionSummary(
                options.EffectiveSpatial.UnitsPerCell,
                options.ShapeExtraction.SimplifyTolerance,
                options.Regions.TargetArea,
                options.Regions.PointsMultiplier,
                options.Regions.MinAreaRatio,
                options.Regions.MaxAreaRatio,
                options.Boundaries.Detail,
                options.Boundaries.MaxOffset,
                options.Boundaries.MinLineLengthToCurve,
                options.Seed,
                options.EffectiveSpatial.GridMapping.ToString(),
                options.TectonicPlates.PlateCount,
                options.TectonicPlates.HotspotCount,
                options.Elevation.GenerateSmallLakes,
                options.Elevation.SmallLakeCountMultiplier,
                options.Elevation.SmallLakeScatterMultiplier,
                options.Elevation.SmallLakeSizeMultiplier,
                options.Hydrology.RiverDensity,
                options.Hydrology.MountainRiverDensity,
                options.Hydrology.MaxMountainSourcesPerCluster,
                options.Hydrology.MinMountainSourceSpacing,
                options.Hydrology.MajorRiverCountMultiplier,
                options.Hydrology.LongRiverCountMultiplier,
                options.Hydrology.TributaryDensity,
                options.Hydrology.MajorRiverTributaryMultiplier,
                options.Hydrology.LakeOutletInflowForceMultiplier,
                options.Hydrology.EndorheicBasinChance,
                options.Hydrology.MaxEndorheicBasins,
                options.Hydrology.DeltaFrequency,
                options.Hydrology.MeanderStrength,
                options.Hydrology.LakeOutletStrictness,
                options.Hydrology.PreserveCoastline,
                options.Hydrology.AllowRiverCarving,
#pragma warning disable CS0618
                options.Climate.PolarLatitudeMargin,
#pragma warning restore CS0618
                options.Climate.EquatorTemperatureCelsius,
                options.Climate.PoleCoolingCelsius,
                options.Climate.LapseRateCelsiusPerMeter,
                tectonicJsonMode.ToString(),
                elevationJsonMode.ToString(),
                climateJsonMode.ToString(),
                options.TectonicPlates.PlanetProfile.ToString(),
                options.TectonicPlates.UseSphericalKinematics,
                options.TectonicPlates.CratonCoverageFactor,
                options.TectonicPlates.ShieldExposureRatio,
                options.TectonicPlates.AncientFoldBeltDensity,
                options.TectonicPlates.SedimentaryBasinDepthFactor,
                options.TectonicPlates.LargeIgneousProvinceCount,
                detailedTectonicMaps,
                detailedHydrologyClimateMaps,
                options.Regions.TargetDiameterKm,
                options.Regions.TerrainGuidance.Enabled,
                options.Boundaries.Algorithm.ToString(),
                options.Boundaries.MaxOffsetKm),
            BuildMapSummary(map, minElevation, maxElevation, hydrology, minTemperature, maxTemperature, assignedRegionPixels, waterOrOutsidePixels),
            artifacts);
    }

    private static MapGenerationMapSummary BuildMapSummary(
        GeneratedMap map,
        double? minElevation,
        double? maxElevation,
        HydrologyMap? hydrology,
        double? minTemperature,
        double? maxTemperature,
        int? assignedRegionPixels,
        int? waterOrOutsidePixels)
    {
        var (meanDiameterKm, medianDiameterKm, meanAreaKm2) = ComputeRegionPhysicalStats(map);
        return new MapGenerationMapSummary(
            map.Bounds.Width,
            map.Bounds.Height,
            map.Landmasses.Count,
            map.WaterBodies.Count,
            map.Regions.Count,
            map.TectonicPlates?.Plates.Count,
            map.TectonicPlates?.Boundaries.Count,
            map.TectonicPlates?.Features?.Features.Count,
            map.TectonicPlates?.Features?.Islands.Count,
            map.Elevation?.Width,
            map.Elevation?.Height,
            minElevation,
            maxElevation,
            hydrology?.Rivers.Count,
            hydrology?.Rivers.Count(r => r.IsMajor),
            hydrology?.Basins.Count(b => b.TargetKind == DrainageTargetKind.EndorheicDryBasin),
            hydrology?.Mouths.Count(m => m.Kind is RiverMouthKind.Delta or RiverMouthKind.MarshDelta or RiverMouthKind.InlandDelta),
            map.Climate?.Width,
            map.Climate?.Height,
            minTemperature,
            maxTemperature,
            map.RegionRaster?.Width,
            map.RegionRaster?.Height,
            assignedRegionPixels,
            waterOrOutsidePixels,
            map.MaritimeZones?.Zones.Count,
            map.MaritimeZones?.Zones.Count(z => z.Kind == MaritimeZoneKind.Ocean),
            map.MaritimeZones?.Zones.Count(z => z.Kind == MaritimeZoneKind.Sea),
            map.MaritimeZones?.Zones.Count(z => z.Kind == MaritimeZoneKind.Gulf),
            map.MaritimeZones?.Zones.Count(z => z.Kind == MaritimeZoneKind.Strait),
            map.TectonicPlates?.CrustalArchitecture?.Cratons.Count,
            map.TectonicPlates?.OrogenProvinces?.Provinces.Count,
            BuildOrogenCountsByEpoch(map.TectonicPlates?.OrogenProvinces),
            map.TectonicPlates?.SedimentaryBasins?.Basins.Count,
            map.TectonicPlates?.History?.LargeIgneousProvinces?.Count,
            map.TectonicPlates?.History?.PlumeTracks?.Count,
            meanDiameterKm,
            medianDiameterKm,
            meanAreaKm2);
    }

    private static (double? MeanDiameterKm, double? MedianDiameterKm, double? MeanAreaKm2) ComputeRegionPhysicalStats(GeneratedMap map)
    {
        if (map.Regions.Count == 0 || map.SpatialReference is null)
            return (null, null, null);

        var metrics = PhysicalGridMetrics.Create(map.SpatialReference);
        var diameters = new double[map.Regions.Count];
        var areaSum = 0.0;
        var diameterSum = 0.0;

        for (var i = 0; i < map.Regions.Count; i++)
        {
            var area = metrics.EstimatePolygonAreaKm2(map.Regions[i].Shape);
            var diameter = PhysicalGridMetrics.AreaKm2ToEquivalentDiameterKm(area);
            diameters[i] = diameter;
            areaSum += area;
            diameterSum += diameter;
        }

        Array.Sort(diameters);
        var mid = diameters.Length / 2;
        var median = diameters.Length % 2 == 1
            ? diameters[mid]
            : 0.5 * (diameters[mid - 1] + diameters[mid]);

        return (diameterSum / diameters.Length, median, areaSum / diameters.Length);
    }

    private static IReadOnlyDictionary<string, int>? BuildOrogenCountsByEpoch(OrogenProvinceMap? orogens)
    {
        if (orogens is null)
            return null;

        var counts = new Dictionary<string, int>(6, StringComparer.Ordinal)
        {
            [nameof(OrogenicEpoch.Alpine)] = 0,
            [nameof(OrogenicEpoch.Mesozoic)] = 0,
            [nameof(OrogenicEpoch.Hercynian)] = 0,
            [nameof(OrogenicEpoch.Caledonian)] = 0,
            [nameof(OrogenicEpoch.Baikalian)] = 0,
            [nameof(OrogenicEpoch.Precambrian)] = 0
        };

        foreach (var province in orogens.Provinces)
        {
            if (province.Epoch == OrogenicEpoch.None)
                continue;

            var key = province.Epoch.ToString();
            counts[key] = counts.TryGetValue(key, out var existing) ? existing + 1 : 1;
        }

        return counts;
    }

    private static (int? AssignedRegionPixels, int? WaterOrOutsidePixels) GetRegionRasterCounts(RegionRaster? raster)
    {
        if (raster is null)
            return (null, null);

        var assigned = 0;
        var waterOrOutside = 0;
        foreach (var value in raster.RegionIdsSpan)
        {
            if (value > 0)
                assigned++;
            else
                waterOrOutside++;
        }

        return (assigned, waterOrOutside);
    }

    private static (double? Min, double? Max) GetElevationRange(ElevationMap? elevation)
    {
        if (elevation is null)
            return (null, null);

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        for (var y = 0; y < elevation.Height; y++)
        {
            for (var x = 0; x < elevation.Width; x++)
            {
                var value = elevation.GetElevation(x, y);
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
        }

        return (min, max);
    }

    private static (double? Min, double? Max) GetTemperatureRange(ClimateMap? climate)
    {
        if (climate is null)
            return (null, null);

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        for (var y = 0; y < climate.Height; y++)
        {
            for (var x = 0; x < climate.Width; x++)
            {
                var value = climate.GetMeanAnnualTemperature(x, y);
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
        }

        return (min, max);
    }
}

/// <summary>
/// Rendering settings applied by <see cref="MapGenerationArtifactWriter"/> when exporting map images.
/// </summary>
public sealed class MapArtifactRenderOptions
{
    /// <summary>Output pixel scale factor applied across all rendered images (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Stroke width in pixels for region boundaries on the base map image (default: <c>2</c>).</summary>
    public float RegionBorderWidth { get; init; } = 2;
    /// <summary>Stroke width in pixels for tectonic plate boundaries (default: <c>1</c>).</summary>
    public float TectonicBoundaryWidth { get; init; } = 1;
    /// <summary>Whether to overlay plate boundaries on the crust image.</summary>
    public bool DrawCrustPlateBoundaries { get; init; }
    /// <summary>Whether to overlay plate boundaries on the tectonic features image.</summary>
    public bool DrawFeaturePlateBoundaries { get; init; }
    /// <summary>
    /// Whether to export detailed tectonic diagnostic maps (<c>tectonic-provinces</c>, <c>tectonic-orogeny-age</c>,
    /// <c>tectonic-basins</c>, and <c>tectonic-magmatism-lithosphere</c>) and enable velocity arrows plus boundary-mode
    /// colors on <c>tectonic-plates</c> (default: <see langword="false"/>).
    /// </summary>
    public bool ExportDetailedTectonicMaps { get; init; }
    /// <summary>
    /// Whether to export detailed hydrology alluvial/placer (<c>hydrology-alluvial</c>) and climate ore-forming
    /// diagnostic maps (<c>climate-weathering</c>, <c>climate-evaporite</c>, <c>climate-upwelling</c>) alongside
    /// diagnostic hydrology rasters in <c>rivers.json</c> (default: <see langword="false"/>).
    /// </summary>
    public bool ExportDetailedHydrologyAndClimateMaps { get; init; }
    /// <summary>Whether to apply hillshading on elevation images (default: <see langword="true"/>).</summary>
    public bool DrawElevationHillshade { get; init; } = true;
    /// <summary>Whether to overlay plate boundaries on elevation images.</summary>
    public bool DrawElevationPlateBoundaries { get; init; }
    /// <summary>Whether to apply hillshading on climate images (default: <see langword="true"/>).</summary>
    public bool DrawClimateHillshade { get; init; } = true;
    /// <summary>Whether to overlay rivers on climate biome images (default: <see langword="true"/>).</summary>
    public bool DrawClimateRivers { get; init; } = true;
    /// <summary>Whether to draw river-valley vegetation accents on climate biome images (default: <see langword="true"/>).</summary>
    public bool DrawClimateRiverValleyAccents { get; init; } = true;
    /// <summary>Output image format for all rendered artifacts (default: <see cref="RenderedImageFormat.Png"/>).</summary>
    public RenderedImageFormat ImageFormat { get; init; } = RenderedImageFormat.Png;
    /// <summary>Optional AVIF encoding parameters used when <see cref="ImageFormat"/> is <see cref="RenderedImageFormat.Avif"/>.</summary>
    public AvifEncodeOptions? AvifOptions { get; init; }
}
