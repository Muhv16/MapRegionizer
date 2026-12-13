using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Partitions the grid into tectonic plate domains with Euler-pole or planar kinematics and physical properties,
/// producing <see cref="MapDataKeys.PlateDomains"/>.
/// </summary>
public sealed class GeneratePlateDomainsStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GeneratePlateDomains;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.CrustalArchitecture,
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
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        if ((context.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom) &&
            context.TectonicWorldContext is not null)
        {
            context.PlateDomains = WorldPlateDomainSampler.Sample(
                context.Mask,
                architecture,
                context.TectonicWorldContext,
                context.SpatialContext,
                context.Options.TectonicPlates);
            return;
        }

        var generator = new PlateDomainGenerator(context.CreateStageRandom(Id), context.SpatialContext.GridTopology);
        context.PlateDomains = generator.Generate(
            context.Mask,
            architecture,
            context.SpatialContext,
            context.Options.TectonicPlates);
    }
}
