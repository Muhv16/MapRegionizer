#pragma warning disable CS0618

using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;

namespace MapRegionizer.Runner;

/// <summary>
/// Orchestrates end-to-end map generation from an input land/water mask image through the
/// <see cref="MapGenerationPipeline"/> and writes all rendered images, GeoJSON/JSON exports, and run summaries to disk.
/// </summary>
/// <remarks>
/// <para>
/// Generation is deterministic for a fixed mask, option set, and seed. When
/// <see cref="MapGenerationRequestOptions.RegionDraftPath"/> is provided, the runner validates draft compatibility
/// after landmass extraction and injects the imported draft before running the remaining pipeline stages.
/// </para>
/// </remarks>
public sealed class MapGenerationRunner
{
    /// <summary>
    /// Executes map generation and artifact export using legacy <see cref="MapGenerationRunOptions"/>.
    /// </summary>
    /// <param name="options">Run options specifying input mask, output directory, and generation/export settings.</param>
    /// <returns>The generated map, written artifact paths, and structured run summary.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when required paths or option values are invalid.</exception>
    /// <exception cref="FileNotFoundException">Thrown when the mask, world mask, or region draft file does not exist.</exception>
    public MapGenerationRunResult Run(MapGenerationRunOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Run(options.ToRequestOptions());
    }

    /// <summary>
    /// Executes map generation and artifact export using <see cref="MapGenerationRequestOptions"/>.
    /// </summary>
    /// <param name="options">Request options specifying input mask, optional world mask, spatial window, output directory, and export modes.</param>
    /// <returns>The generated map, written artifact paths, and structured run summary.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when required paths or option values are invalid.</exception>
    /// <exception cref="FileNotFoundException">Thrown when the mask, world mask, or region draft file does not exist.</exception>
    public MapGenerationRunResult Run(MapGenerationRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateRunOptions(options);

        var maskPath = Path.GetFullPath(options.MaskPath);
        var outputDirectory = Path.GetFullPath(options.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var mask = ImageMaskReader.ReadAt(maskPath, options.RequestedOriginX, options.RequestedOriginY);
        var importedDocument = options.RegionDraftPath is null ? null : RegionDraftGeoJson.ReadFromFile(options.RegionDraftPath);
        var generationOptions = WithRegionDistortion(
            options.GenerationOptions,
            options.RegionDraftDistortionEnabled ?? importedDocument?.ApplyBoundaryDistortion);
        IMapMaskSource? worldMaskSource = !options.UsesLegacyCompatibility &&
            (options.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom)
            ? new ImageMapMaskSource(options.WorldMaskPath!)
            : null;
        var request = options.ToGenerationRequest(mask, generationOptions, worldMaskSource);
        if (worldMaskSource is not null)
        {
            // Fail before constructing the session when a requested origin or
            // finite halo lies outside the supplied world image. The same
            // source instance is then passed to Core, so this validation does
            // not hide a second, differently loaded world mask.
            _ = worldMaskSource.GetMask(request.WorkingDomain.Window);
        }
        // Request construction may normalize legacy/new topology combinations
        // at the Core boundary. Use that validated option set for artifacts and
        // draft identity so a caller cannot generate successfully and then
        // fail while exporting the same run.
        generationOptions = request.Options;
        if (options.Debug)
            return RunWithDiagnostics(options, generationOptions, request, importedDocument, mask, maskPath, outputDirectory);

        var session = Generate(request, options.RasterizeRegions, importedDocument);
        return WriteResults(
            session,
            maskPath,
            outputDirectory,
            generationOptions,
            options,
            importedDocument,
            mask);
    }

    private static MapGenerationRunResult RunWithDiagnostics(
        MapGenerationRequestOptions options,
        MapGenerationOptions generationOptions,
        MapGenerationRequest request,
        RegionDraftDocument? importedDocument,
        MapMask mask,
        string maskPath,
        string outputDirectory)
    {
        var baseline = MemorySnapshot.Capture();
        WriteMemLine("baseline", baseline, baseline);

        var afterGen = MemorySnapshot.Capture();
        var session = Generate(request, options.RasterizeRegions, importedDocument);
        WriteMemLine("generation", afterGen, MemorySnapshot.Capture());

        var afterArtifacts = MemorySnapshot.Capture();
        var result = WriteResults(
            session,
            maskPath,
            outputDirectory,
            generationOptions,
            options,
            importedDocument,
            mask);
        WriteMemLine("artifacts", afterArtifacts, MemorySnapshot.Capture());

        return result;
    }

    private static MapGenerationSession Generate(
        MapGenerationRequest request,
        bool rasterizeRegions,
        RegionDraftDocument? importedDocument)
    {
        var builder = MapGenerationPipelineBuilder.CreateDefault();
        if (rasterizeRegions)
            builder.AddRegionRasterization();
        var session = MapGenerationSession.Create(request, builder.Build());
        if (importedDocument is not null)
        {
            session.RunUntil(MapDataKeys.Landmasses);
            var requestedMask = request.MaskSource?.GetMask(request.RequestedDomain.Window)
                ?? throw new InvalidOperationException("A mask source is required for an imported region draft.");
            RegionDraftCompatibility.EnsureCompatible(
                importedDocument,
                requestedMask,
                request.Options,
                session.CurrentMap.Landmasses);
            session.SetRegionDraft(importedDocument.Draft);
        }
        session.RunFull();
        return session;
    }

    private static MapGenerationRunResult WriteResults(
        MapGenerationSession session,
        string maskPath,
        string outputDirectory,
        MapGenerationOptions generationOptions,
        MapGenerationRequestOptions requestOptions,
        RegionDraftDocument? importedDocument,
        MapMask mask)
    {
        var result = MapGenerationArtifactWriter.Write(
            session.CurrentMap,
            maskPath,
            outputDirectory,
            generationOptions,
            requestOptions.TectonicJsonMode,
            requestOptions.ElevationJsonMode,
            requestOptions.ClimateJsonMode,
            renderOptions: requestOptions.RenderOptions,
            outputOptions: requestOptions.OutputOptions);
        if (string.IsNullOrWhiteSpace(requestOptions.RegionDraftOutputPath))
            return result;

        var draftPath = Path.GetFullPath(requestOptions.RegionDraftOutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(draftPath)!);
        var document = RegionDraftCompatibility.CreateDocument(
            mask,
            generationOptions,
            session.Landmasses,
            CreateExportDraft(session.RawRegions, importedDocument),
            generationOptions.Boundaries.Enabled);
        RegionDraftGeoJson.WriteToFile(document, draftPath);
        var artifacts = result.Artifacts with { RegionDraftGeoJson = draftPath };
        var summary = result.Summary with { Artifacts = artifacts };
        MapGenerationArtifactWriter.WriteSummary(summary);
        return result with { Artifacts = artifacts, Summary = summary };
    }

    private static RegionDraft CreateExportDraft(IReadOnlyList<MapRegionizer.Core.Domain.MapRegion> regions, RegionDraftDocument? importedDocument)
    {
        var imported = importedDocument?.Draft.Regions.Where(region => region.Id.HasValue)
            .ToDictionary(region => region.Id!.Value) ?? [];
        return new RegionDraft(regions.Select(region =>
        {
            if (imported.TryGetValue(region.Id, out var existing))
                return existing with { Id = region.Id, LandmassId = region.LandmassId, Shape = region.Shape.Copy() };
            return new RegionDraftRegion(region.Id, region.LandmassId, region.Shape.Copy(), RegionDraftOrigin.Generated);
        }).ToList());
    }

    private static MapGenerationOptions WithRegionDistortion(MapGenerationOptions options, bool? enabled)
    {
        if (!enabled.HasValue || options.Boundaries.Enabled == enabled.Value)
            return options;
        return new MapGenerationOptions
        {
            Spatial = options.EffectiveSpatial,
            Seed = options.Seed,
            WorldSeed = options.WorldSeed,
            Debug = options.Debug,
            ShapeExtraction = options.ShapeExtraction,
            WaterBodies = options.WaterBodies,
            MaritimeZones = options.MaritimeZones,
            Regions = options.Regions,
            ProjectionMode = options.ProjectionMode,
            TectonicPlates = options.TectonicPlates,
            Elevation = options.Elevation,
            Hydrology = options.Hydrology,
            Climate = options.Climate,
            Boundaries = new BoundaryDistortionOptions
            {
                Enabled = enabled.Value,
                Algorithm = options.Boundaries.Algorithm,
                Detail = options.Boundaries.Detail,
                MaxOffset = options.Boundaries.MaxOffset,
                MaxOffsetKm = options.Boundaries.MaxOffsetKm,
                MinLineLengthToCurve = options.Boundaries.MinLineLengthToCurve,
                PreserveTerrainAlignedBorders = options.Boundaries.PreserveTerrainAlignedBorders
            }
        };
    }

    private static void WriteMemLine(string label, MemorySnapshot before, MemorySnapshot after)
    {
        var delta = after.DeltaFrom(before);
        Console.Error.WriteLine($"[MEM] {label,-20} | {delta.Format(after.ManagedBytes, after.WorkingSetBytes)}");
    }

    private static void ValidateRunOptions(MapGenerationRequestOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.MaskPath))
            throw new ArgumentException("Mask path is required.", nameof(options));

        if (!File.Exists(options.MaskPath))
            throw new FileNotFoundException("Mask file was not found.", options.MaskPath);

        if (!options.UsesLegacyCompatibility &&
            (options.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom))
        {
            if (string.IsNullOrWhiteSpace(options.WorldMaskPath))
                throw new ArgumentException("Automatic and custom world context require a world mask source (--world-mask).", nameof(options));
            if (!File.Exists(options.WorldMaskPath))
                throw new FileNotFoundException("World mask file was not found.", options.WorldMaskPath);
        }

        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
            throw new ArgumentException("Output directory is required.", nameof(options));

        if (!string.IsNullOrWhiteSpace(options.RegionDraftPath) && !File.Exists(options.RegionDraftPath))
            throw new FileNotFoundException("Region draft file was not found.", options.RegionDraftPath);
        options.GenerationOptions.Validate();
        options.OutputOptions.Validate();
        options.RenderOptions.AvifOptions?.Validate();
    }
}
