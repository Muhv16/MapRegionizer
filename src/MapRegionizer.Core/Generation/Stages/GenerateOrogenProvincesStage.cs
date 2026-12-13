using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes multi-age orogenic fold-belt provinces (active collisional/subduction-arc belts and ancient
/// Wilson-cycle belts with exhumation depth and ophiolite sutures), producing
/// <see cref="MapDataKeys.OrogenProvinces"/>.
/// </summary>
public sealed class GenerateOrogenProvincesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateOrogenProvinces;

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
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.OrogenProvinces };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var generator = new OrogenProvinceGenerator();
        context.OrogenProvinces = generator.Generate(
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
