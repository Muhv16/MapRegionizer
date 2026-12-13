using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Assembles the unified <see cref="Domain.TectonicPlateMap"/> from plate domains, crust fields, boundaries,
/// orogen/rift provinces, and tectonic features, producing <see cref="MapDataKeys.TectonicPlates"/>.
/// </summary>
public sealed class AssembleTectonicPlateMapStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateTectonicPlates;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.TectonicHistory,
        MapDataKeys.CrustFields,
        MapDataKeys.PlateDomains,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.OrogenProvinces,
        MapDataKeys.RiftProvinces,
        MapDataKeys.SedimentaryBasins,
        MapDataKeys.TectonicFeatures
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicPlates };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var history = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var orogenProvinces = context.OrogenProvinces ?? throw new InvalidOperationException("Orogen provinces are required.");
        var riftProvinces = context.RiftProvinces ?? throw new InvalidOperationException("Rift provinces are required.");
        var sedimentaryBasins = context.SedimentaryBasins ?? throw new InvalidOperationException("Sedimentary basins are required.");
        var features = context.TectonicFeatures ?? throw new InvalidOperationException("Tectonic features are required.");
        var assembler = new TectonicPlateAssembler();
        context.TectonicPlates = assembler.Assemble(history, crustFields, plateDomains, boundaries, features, orogenProvinces, riftProvinces, context.CrustalArchitecture, sedimentaryBasins);
    }
}
