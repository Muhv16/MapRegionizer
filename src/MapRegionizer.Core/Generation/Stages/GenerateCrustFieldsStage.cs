using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Computes crust classifications, coastal zones, and crust-age fields, producing <see cref="MapDataKeys.CrustFields"/>.
/// </summary>
public sealed class GenerateCrustFieldsStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateCrustFields;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.TectonicHistory,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.CrustFields };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var generator = new CrustFieldGenerator(context.Random);
        context.CrustFields = generator.Generate(context.Mask, history, context.Options.TectonicPlates, context.SpatialContext.GridTopology);
    }
}
