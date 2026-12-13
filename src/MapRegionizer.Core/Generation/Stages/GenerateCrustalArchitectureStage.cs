using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Extracts physical distances, shelves, oceanic medial axes, major continents, craton cores, and candidate
/// paleo-sutures from the input mask, producing <see cref="MapDataKeys.CrustalArchitecture"/>.
/// </summary>
public sealed class GenerateCrustalArchitectureStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateCrustalArchitecture;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.WaterBodyTopology,
        MapDataKeys.SpatialContext,
        MapDataKeys.WorldSeed
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.CrustalArchitecture
    };

    /// <inheritdoc />
    public StageBoundaryMetadata BoundaryMetadata => StageBoundaryMetadata.Global();

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var generator = new CrustalArchitectureGenerator(context.CreateStageRandom(Id));
        context.CrustalArchitecture = generator.Generate(
            context.Mask,
            context.WaterBodyTopology,
            context.SpatialContext,
            context.Options.TectonicPlates,
            context.WorldSeed);
    }
}
