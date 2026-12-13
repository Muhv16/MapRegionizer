using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes tectonic features (ridges, trenches, arcs, rifts, sedimentary basins, hotspots, large igneous
/// provinces, classified islands) and uplift/subsidence/volcanism/seismicity/heat-flow/sediment-supply scalar
/// fields, producing <see cref="MapDataKeys.TectonicFeatures"/>.
/// </summary>
public sealed class GenerateTectonicFeaturesStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateTectonicFeatures;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.Landmasses,
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.TectonicHistory,
        MapDataKeys.CrustFields,
        MapDataKeys.PlateDomains,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.OrogenProvinces,
        MapDataKeys.RiftProvinces,
        MapDataKeys.SedimentaryBasins,
        MapDataKeys.SpatialContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicFeatures };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var orogenProvinces = context.OrogenProvinces ?? throw new InvalidOperationException("Orogen provinces are required.");
        var riftProvinces = context.RiftProvinces ?? throw new InvalidOperationException("Rift provinces are required.");
        var sedimentaryBasins = context.SedimentaryBasins ?? throw new InvalidOperationException("Sedimentary basins are required.");

        var generator = new TectonicFeatureGenerator();
        context.TectonicFeatures = generator.Generate(
            context.Mask,
            architecture,
            history,
            crustFields,
            plateDomains,
            boundaries,
            orogenProvinces,
            riftProvinces,
            sedimentaryBasins,
            context.Landmasses,
            context.SpatialContext,
            context.Options.TectonicPlates);
    }
}
