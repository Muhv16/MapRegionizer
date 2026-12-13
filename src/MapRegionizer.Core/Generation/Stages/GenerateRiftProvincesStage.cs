using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes continental and oceanic rift provinces, grabens, and shoulder uplift masks, producing
/// <see cref="MapDataKeys.RiftProvinces"/>.
/// </summary>
public sealed class GenerateRiftProvincesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateRiftProvinces;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.TectonicHistory,
        MapDataKeys.CrustFields,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.RiftProvinces };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var generator = new RiftProvinceGenerator();
        context.RiftProvinces = generator.Generate(context.Mask, history, crustFields, boundaries, context.SpatialContext.GridTopology);
    }
}
