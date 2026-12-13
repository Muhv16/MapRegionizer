using MapRegionizer.Core.Tectonics;
using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Simulates ancient geological history (cratons, paleo-orogens, sutures, and rifts) to produce
/// <see cref="MapDataKeys.TectonicHistory"/>.
/// </summary>
public sealed class GenerateTectonicHistoryStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateTectonicHistory;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.Landmasses,
        MapDataKeys.WaterBodies,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicHistory };

    /// <inheritdoc />
    public StageBoundaryMetadata BoundaryMetadata => StageBoundaryMetadata.Global();

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        if ((context.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom) &&
            context.TectonicWorldContext is not null)
        {
            context.TectonicHistory = context.TectonicWorldContext.CreateHistory(context.WorkingDomain.Window);
            return;
        }

        var generator = new TectonicHistoryGenerator(context.Random, context.SpatialContext.GridTopology);
        context.TectonicHistory = generator.Generate(context.Mask, context.Landmasses, context.WaterBodies, context.Options.TectonicPlates);
    }
}
