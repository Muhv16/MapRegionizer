using MapRegionizer.Core.Shapes;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Extracts simplified land polygons (<see cref="MapDataKeys.Landmasses"/>) from the input land/water mask
/// (<see cref="MapDataKeys.Mask"/>) using <see cref="MapDataKeys.SpatialContext"/>.
/// </summary>
public sealed class ExtractLandmassesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.ExtractLandmasses;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Mask, MapDataKeys.SpatialContext };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.Landmasses };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        if (context.ExternalLandmasses is not null)
        {
            context.Landmasses.AddRange(context.ExternalLandmasses);
            return;
        }

        var extractor = new LandShapeExtractor(context.GeometryFactory);
        context.Landmasses.AddRange(extractor.Extract(context.Mask, context.Options));
    }
}
