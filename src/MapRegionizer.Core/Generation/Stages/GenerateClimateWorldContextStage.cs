using MapRegionizer.Core.Climate;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Computes world-scale atmospheric circulation and climate context shared across regional windows, producing
/// <see cref="MapDataKeys.ClimateWorldContext"/>.
/// </summary>
public sealed class GenerateClimateWorldContextStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateClimateWorldContext;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.SpatialContext,
        MapDataKeys.ClimateBoundaryContext,
        MapDataKeys.WorldSeed
    };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.ClimateWorldContext };
    /// <inheritdoc />
    public StageBoundaryMetadata BoundaryMetadata => StageBoundaryMetadata.Global();

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        context.ClimateWorldContext = ClimateWorldContext.Create(context.WorldSeed, context.WorldContextMode, context.ClimateBoundary);
    }
}
