using MapRegionizer.Core.Maritime;

namespace MapRegionizer.Core.Generation.Stages;

public sealed class GenerateMaritimeZonesStage : IMapGenerationStage
{
    public string Id => MapStageIds.GenerateMaritimeZones;

    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.Landmasses,
        MapDataKeys.WaterBodyTopology,
        MapDataKeys.SpatialContext
    };

    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.MaritimeZones
    };

    public void Execute(MapGenerationContext context)
    {
        if (context.WaterBodyTopology is null)
            throw new InvalidOperationException("WaterBodyTopology is required to generate maritime zones.");

        context.MaritimeZones = MaritimeZoneGenerator.Generate(
            context.Mask,
            context.Landmasses,
            context.WaterBodyTopology,
            context.Options,
            context.SpatialContext,
            context.GeometryFactory);
    }
}
