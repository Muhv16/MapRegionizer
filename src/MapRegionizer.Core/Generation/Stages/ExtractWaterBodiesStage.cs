using MapRegionizer.Core.Shapes;
using System.Threading;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Extracts water body polygons (<see cref="MapDataKeys.WaterBodies"/>) as the complement of
/// <see cref="MapDataKeys.Landmasses"/> within the canonical map bounds.
/// </summary>
public sealed class ExtractWaterBodiesStage : ICancellableMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.ExtractWaterBodies;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Landmasses, MapDataKeys.SpatialContext };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.WaterBodies };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context) => Execute(context, CancellationToken.None);

    /// <inheritdoc />
    public void Execute(MapGenerationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var extractor = new WaterShapeExtractor(context.GeometryFactory);
        context.WaterBodies.AddRange(extractor.Extract(
            context.Landmasses,
            context.Mask.Width,
            context.Mask.Height,
            context.Options,
            cancellationToken));
    }
}
