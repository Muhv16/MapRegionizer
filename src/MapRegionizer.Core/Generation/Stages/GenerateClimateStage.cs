using MapRegionizer.Core.Climate;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Generates temperature, moisture, precipitation, habitability, agricultural potential, ice score, and biome
/// classifications, producing <see cref="MapDataKeys.Climate"/>.
/// </summary>
public sealed class GenerateClimateStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateClimate;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.CrustFields,
        MapDataKeys.SedimentaryBasins,
        MapDataKeys.Elevation,
        MapDataKeys.WaterSurfaces,
        MapDataKeys.WaterBodyTopology,
        MapDataKeys.Hydrology,
        MapDataKeys.SpatialContext,
        MapDataKeys.ClimateWorldContext,
        MapDataKeys.ClimateBoundaryContext
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Climate
    };

    /// <inheritdoc />
    public StageBoundaryMetadata BoundaryMetadata => StageBoundaryMetadata.Propagating();

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var elevation = context.Elevation ?? throw new InvalidOperationException("Elevation is required.");
        var waterSurfaces = context.WaterSurfaces ?? throw new InvalidOperationException("Water surfaces are required.");
        var waterBodyTopology = context.WaterBodyTopology ?? throw new InvalidOperationException("Water body topology is required.");
        var hydrology = context.Hydrology ?? throw new InvalidOperationException("Hydrology is required.");
        var seed = context.Options.Seed ?? 0;
        var generator = new ClimateGenerator(unchecked(seed * 397 ^ 0x5C11A7E));
        context.Climate = generator.Generate(
            context.Mask,
            elevation,
            waterBodyTopology,
            waterSurfaces,
            hydrology,
            context.SpatialContext,
            context.Options.Climate,
            context.ClimateWorldContext?.Boundary ?? context.ClimateBoundary,
            context.WorldOriginX,
            context.WorldOriginY,
            context.CrustFields,
            context.SedimentaryBasins);
    }
}
