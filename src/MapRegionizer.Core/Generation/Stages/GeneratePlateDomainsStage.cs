using MapRegionizer.Core.Tectonics;
using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Partitions the grid into tectonic plate domains with velocities and physical properties, producing
/// <see cref="MapDataKeys.PlateDomains"/>.
/// </summary>
public sealed class GeneratePlateDomainsStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GeneratePlateDomains;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.CrustFields,
        MapDataKeys.TectonicHistory,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.PlateDomains };

    /// <inheritdoc />
    public StageBoundaryMetadata BoundaryMetadata => StageBoundaryMetadata.Global();

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        if ((context.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom) &&
            context.TectonicWorldContext is not null)
        {
            context.PlateDomains = WorldPlateDomainSampler.Sample(context.Mask, crustFields, context.TectonicWorldContext, context.Options.TectonicPlates);
            return;
        }

        var generator = new PlateDomainGenerator(context.Random, context.SpatialContext.GridTopology);
        context.PlateDomains = generator.Generate(context.Mask, crustFields, history, context.Options.TectonicPlates);
    }
}
