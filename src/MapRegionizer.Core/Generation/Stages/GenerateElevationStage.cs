using MapRegionizer.Core.Terrain;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Synthesizes land elevation and ocean bathymetry from tectonic layers and water-body topology, producing
/// <see cref="MapDataKeys.BaseTerrain"/> prior to lake-level and hydrology adjustments.
/// </summary>
public sealed class GenerateElevationStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateElevation;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.TectonicHistory,
        MapDataKeys.CrustFields,
        MapDataKeys.PlateDomains,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.OrogenProvinces,
        MapDataKeys.RiftProvinces,
        MapDataKeys.SedimentaryBasins,
        MapDataKeys.TectonicFeatures,
        MapDataKeys.WaterBodyTopology,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.BaseTerrain };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var crustalArchitecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var tectonicHistory = context.TectonicHistory ?? throw new InvalidOperationException("Tectonic history is required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var orogenProvinces = context.OrogenProvinces ?? throw new InvalidOperationException("Orogen provinces are required.");
        var riftProvinces = context.RiftProvinces ?? throw new InvalidOperationException("Rift provinces are required.");
        var sedimentaryBasins = context.SedimentaryBasins ?? throw new InvalidOperationException("Sedimentary basins are required.");
        var features = context.TectonicFeatures ?? throw new InvalidOperationException("Tectonic features are required.");
        var waterBodyTopology = context.WaterBodyTopology ?? throw new InvalidOperationException("Water body topology is required.");
        var generator = new ElevationGenerator(CreateElevationSeed(context));
        context.BaseTerrain = generator.Generate(
            context.Mask,
            crustFields,
            plateDomains,
            boundaries,
            orogenProvinces,
            riftProvinces,
            features,
            waterBodyTopology,
            context.Options.Elevation,
            context.SpatialContext.GridTopology,
            crustalArchitecture,
            tectonicHistory,
            sedimentaryBasins,
            context.SpatialContext);
    }

    private static int CreateElevationSeed(MapGenerationContext context)
    {
        if (!context.Options.Seed.HasValue)
            return context.Random.Next();

        unchecked
        {
            return context.Options.Seed.Value * 397 ^ 0x4D52454C;
        }
    }
}
