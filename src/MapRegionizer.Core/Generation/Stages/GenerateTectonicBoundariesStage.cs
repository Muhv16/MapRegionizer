using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Extracts ordered plate boundary polylines, evaluates Euler-pole or planar relative velocities against
/// physically smoothed normals, classifies boundary regimes, and projects volcanic arc axes onto overriding
/// subduction plates, producing <see cref="MapDataKeys.TectonicBoundaries"/>.
/// </summary>
public sealed class GenerateTectonicBoundariesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateTectonicBoundaries;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.PlateDomains,
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicBoundaries };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var generator = new TectonicBoundaryGenerator();
        context.TectonicBoundaries = generator.Generate(
            plateDomains,
            architecture,
            context.SpatialContext,
            context.Options.TectonicPlates);
    }
}
