using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Extracts and classifies convergent, divergent, and transform tectonic plate boundaries and segments, producing
/// <see cref="MapDataKeys.TectonicBoundaries"/>.
/// </summary>
public sealed class GenerateTectonicBoundariesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateTectonicBoundaries;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.PlateDomains,
        MapDataKeys.CrustFields,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicBoundaries };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        var generator = new TectonicBoundaryGenerator();
        context.TectonicBoundaries = generator.Generate(plateDomains, crustFields, context.Options.TectonicPlates, context.SpatialContext.GridTopology);
    }
}
