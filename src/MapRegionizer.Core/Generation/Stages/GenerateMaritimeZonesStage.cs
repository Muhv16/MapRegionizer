using MapRegionizer.Core.Maritime;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Partitions oceanic water into named maritime zones (oceans, seas, gulfs, straits) and builds their connectivity
/// graph, producing <see cref="MapDataKeys.MaritimeZones"/>.
/// </summary>
public sealed class GenerateMaritimeZonesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateMaritimeZones;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.Landmasses,
        MapDataKeys.WaterBodyTopology,
        MapDataKeys.SpatialContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.MaritimeZones
    };

    /// <inheritdoc />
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
