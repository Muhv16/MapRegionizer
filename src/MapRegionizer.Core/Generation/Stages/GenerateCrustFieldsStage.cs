using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes authoritative crust classifications, coastal zones, coherent continental and oceanic ages,
/// physical crustal/lithospheric thicknesses, magmatic associations, ophiolite intensities, and tectonic provinces,
/// producing <see cref="MapDataKeys.CrustFields"/>.
/// </summary>
public sealed class GenerateCrustFieldsStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateCrustFields;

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
        MapDataKeys.SedimentaryBasins,
        MapDataKeys.SpatialContext,
        MapDataKeys.WorldSeed
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.CrustFields };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var orogenProvinces = context.OrogenProvinces ?? throw new InvalidOperationException("Orogen provinces are required.");
        var riftProvinces = context.RiftProvinces ?? throw new InvalidOperationException("Rift provinces are required.");
        var sedimentaryBasins = context.SedimentaryBasins ?? throw new InvalidOperationException("Sedimentary basins are required.");

        var generator = new CrustFieldGenerator();
        context.CrustFields = generator.Generate(
            context.Mask,
            architecture,
            plateDomains,
            boundaries,
            history,
            orogenProvinces,
            riftProvinces,
            sedimentaryBasins,
            context.SpatialContext,
            context.Options.TectonicPlates,
            context.WorldSeed);
    }
}
