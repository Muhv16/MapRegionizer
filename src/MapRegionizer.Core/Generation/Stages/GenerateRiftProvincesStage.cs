using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes continental rift, diffuse transtensional extension, steep-slab back-arc extension, and ancient
/// failed-rift (aulacogen) provinces along with their graben, shoulder uplift, and heat-flow rasters, producing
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
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.PlateDomains,
        MapDataKeys.TectonicHistory,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.SpatialContext,
        MapDataKeys.WorldSeed
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.RiftProvinces };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var generator = new RiftProvinceGenerator();
        context.RiftProvinces = generator.Generate(
            context.Mask,
            architecture,
            plateDomains,
            history,
            boundaries,
            context.SpatialContext,
            context.Options.TectonicPlates,
            context.WorldSeed);
    }
}
