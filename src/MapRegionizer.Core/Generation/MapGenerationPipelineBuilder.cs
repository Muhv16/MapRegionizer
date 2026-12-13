using MapRegionizer.Core.Generation.Stages;

namespace MapRegionizer.Core.Generation;

/// <summary>
/// Fluent builder for assembling default or customized <see cref="MapGenerationPipeline"/> instances.
/// </summary>
/// <remarks>
/// Typical usage:
/// <code>
/// var pipeline = MapGenerationPipelineBuilder.CreateDefault()
///     .AddRegionRasterization()
///     .Build();
/// var session = MapGenerationSession.Create(request, pipeline);
/// session.RunFull();
/// </code>
/// </remarks>
public sealed class MapGenerationPipelineBuilder
{
    private readonly List<IMapGenerationStage> _stages = [];

    /// <summary>
    /// Creates a builder pre-populated with the standard generation stages (shape extraction, water/maritime
    /// classification, tectonics, elevation, lakes, hydrology, climate, and regions).
    /// </summary>
    public static MapGenerationPipelineBuilder CreateDefault()
    {
        return new MapGenerationPipelineBuilder()
            .AddStage(new ExtractLandmassesStage())
            .AddStage(new ExtractWaterBodiesStage())
            .AddStage(new ClassifyWaterBodiesStage())
            .AddStage(new GenerateMaritimeZonesStage())
            .AddStage(new GenerateTectonicWorldContextStage())
            .AddStage(new GenerateCrustalArchitectureStage())
            .AddStage(new GeneratePlateDomainsStage())
            .AddStage(new GenerateTectonicBoundariesStage())
            .AddStage(new GenerateTectonicHistoryStage())
            .AddStage(new GenerateCrustFieldsStage())
            .AddStage(new GenerateOrogenProvincesStage())
            .AddStage(new GenerateRiftProvincesStage())
            .AddStage(new GenerateSedimentaryBasinsStage())
            .AddStage(new GenerateTectonicFeaturesStage())
            .AddStage(new GenerateElevationStage())
            .AddStage(new GenerateSmallLakesStage())
            .AddStage(new GenerateLakeLevelsStage())
            .AddStage(new GenerateClimateWorldContextStage())
            .AddStage(new GenerateHydrologyStage())
            .AddStage(new GenerateClimateStage())
            .AddStage(new AssembleTectonicPlateMapStage())
            .AddStage(new GenerateRegionsStage())
            .AddStage(new CanonicalizeRegionDraftStage())
            .AddStage(new DistortRegionBoundariesStage());
    }

    /// <summary>Appends <see cref="Stages.RasterizeRegionsStage"/> to produce <see cref="MapDataKeys.RegionRaster"/>.</summary>
    public MapGenerationPipelineBuilder AddRegionRasterization()
    {
        return AddStage(new RasterizeRegionsStage());
    }

    /// <summary>Appends a generation stage to the pipeline.</summary>
    /// <param name="stage">Stage to append; its <see cref="IMapGenerationStage.Id"/> must be unique.</param>
    /// <exception cref="InvalidOperationException">Thrown when a stage with the same ID is already registered.</exception>
    public MapGenerationPipelineBuilder AddStage(IMapGenerationStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        if (_stages.Any(s => s.Id == stage.Id))
            throw new InvalidOperationException($"Generation stage '{stage.Id}' is already registered.");

        _stages.Add(stage);
        return this;
    }

    /// <summary>Replaces an existing registered stage in-place by its <paramref name="stageId"/>.</summary>
    /// <param name="stageId">Identifier of the stage to replace.</param>
    /// <param name="replacement">Replacement stage instance.</param>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="stageId"/> is not registered.</exception>
    public MapGenerationPipelineBuilder ReplaceStage(string stageId, IMapGenerationStage replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        var index = _stages.FindIndex(s => s.Id == stageId);
        if (index < 0)
            throw new InvalidOperationException($"Generation stage '{stageId}' is not registered.");

        _stages[index] = replacement;
        return this;
    }

    /// <summary>Removes any registered stage matching <paramref name="stageId"/>.</summary>
    public MapGenerationPipelineBuilder RemoveStage(string stageId)
    {
        _stages.RemoveAll(s => s.Id == stageId);
        return this;
    }

    /// <summary>Builds an immutable <see cref="MapGenerationPipeline"/> from the configured stages.</summary>
    public MapGenerationPipeline Build() => new(_stages);
}
