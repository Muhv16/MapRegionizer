using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes genetic sedimentary basins (passive margins, foreland troughs, intracratonic sags, rift grabens,
/// buried aulacogens, back-arc basins, and intermontane depressions) with sediment column thickness and thermal
/// maturity fields, producing <see cref="MapDataKeys.SedimentaryBasins"/>.
/// </summary>
public sealed class GenerateSedimentaryBasinsStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateSedimentaryBasins;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.PlateDomains,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.TectonicHistory,
        MapDataKeys.OrogenProvinces,
        MapDataKeys.RiftProvinces,
        MapDataKeys.SpatialContext,
        MapDataKeys.WorldSeed
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.SedimentaryBasins };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var orogenProvinces = context.OrogenProvinces ?? throw new InvalidOperationException("Orogen provinces are required.");
        var riftProvinces = context.RiftProvinces ?? throw new InvalidOperationException("Rift provinces are required.");

        var generator = new SedimentaryBasinGenerator();
        context.SedimentaryBasins = generator.Generate(
            context.Mask,
            architecture,
            plateDomains,
            boundaries,
            history,
            orogenProvinces,
            riftProvinces,
            context.SpatialContext,
            context.Options.TectonicPlates,
            context.WorldSeed);
    }
}
