using MapRegionizer.Core.Terrain;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Resolves water surface levels, bathymetric depths, and origins for inland lakes and inland seas, producing
/// <see cref="MapDataKeys.Elevation"/> and <see cref="MapDataKeys.WaterSurfaces"/>.
/// </summary>
public sealed class GenerateLakeLevelsStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateLakeLevels;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.BaseTerrain,
        MapDataKeys.GeneratedLakes,
        MapDataKeys.WaterBodies,
        MapDataKeys.WaterBodyTopology,
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.CrustFields,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.OrogenProvinces,
        MapDataKeys.RiftProvinces,
        MapDataKeys.SedimentaryBasins,
        MapDataKeys.TectonicFeatures,
        MapDataKeys.SpatialContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Elevation,
        MapDataKeys.WaterSurfaces
    };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var baseTerrain = context.BaseTerrain ?? throw new InvalidOperationException("Base terrain is required.");
        var generatedLakes = context.GeneratedLakes ?? throw new InvalidOperationException("Generated lakes are required.");
        var waterBodyTopology = context.WaterBodyTopology ?? throw new InvalidOperationException("Water body topology is required.");
        var crustalArchitecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var crustFields = context.CrustFields ?? throw new InvalidOperationException("Crust fields are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");
        var orogenProvinces = context.OrogenProvinces ?? throw new InvalidOperationException("Orogen provinces are required.");
        var riftProvinces = context.RiftProvinces ?? throw new InvalidOperationException("Rift provinces are required.");
        var sedimentaryBasins = context.SedimentaryBasins ?? throw new InvalidOperationException("Sedimentary basins are required.");
        var features = context.TectonicFeatures ?? throw new InvalidOperationException("Tectonic features are required.");
        var generator = new LakeLevelGenerator();
        var elevationSeed = context.Options.Seed.HasValue
            ? unchecked(context.Options.Seed.Value * 397 ^ 0x4D52454C)
            : 0x4D52454C;
        var elevation = generator.Generate(
            context.Mask,
            baseTerrain,
            crustFields,
            boundaries,
            riftProvinces,
            features,
            waterBodyTopology,
            generatedLakes,
            context.Options.Elevation,
            context.SpatialContext.GridTopology,
            crustalArchitecture,
            orogenProvinces,
            sedimentaryBasins,
            context.SpatialContext,
            elevationSeed);
        context.Elevation = elevation;
        context.WaterSurfaces = elevation.WaterSurfaces ?? throw new InvalidOperationException("Lake level generation did not produce water surfaces.");
    }
}
