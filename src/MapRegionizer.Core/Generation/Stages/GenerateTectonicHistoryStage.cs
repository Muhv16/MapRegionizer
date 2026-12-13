using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Builds a Wilson-cycle geological history (dated cratons, greenstone belts, multi-epoch paleo-sutures,
/// ancient aulacogens, Euler-pole mantle plume tracks, and large igneous provinces) to produce
/// <see cref="MapDataKeys.TectonicHistory"/>.
/// </summary>
public sealed class GenerateTectonicHistoryStage : IMapGenerationStage, ISpatialBoundaryAwareStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateTectonicHistory;

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Mask,
        MapDataKeys.CrustalArchitecture,
        MapDataKeys.PlateDomains,
        MapDataKeys.TectonicBoundaries,
        MapDataKeys.SpatialContext,
        MapDataKeys.TectonicWorldContext,
        MapDataKeys.WorldSeed
    };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.TectonicHistory };

    /// <inheritdoc />
    public StageBoundaryMetadata BoundaryMetadata => StageBoundaryMetadata.Global();

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var architecture = context.CrustalArchitecture ?? throw new InvalidOperationException("Crustal architecture is required.");
        var plateDomains = context.PlateDomains ?? throw new InvalidOperationException("Plate domains are required.");
        var boundaries = context.TectonicBoundaries ?? throw new InvalidOperationException("Tectonic boundaries are required.");

        IReadOnlyList<GridPoint>? worldHotspots = null;
        if ((context.WorldContextMode is WorldContextMode.Automatic or WorldContextMode.Custom) &&
            context.TectonicWorldContext is not null)
        {
            var window = context.WorkingDomain.Window;
            worldHotspots = context.TectonicWorldContext.Hotspots
                .Where(point => window.Contains(point.X, point.Y))
                .Select(point => new GridPoint(point.X - window.X, point.Y - window.Y))
                .ToArray();
        }

        var generator = new TectonicHistoryGenerator(context.CreateStageRandom(Id));
        context.TectonicHistory = generator.Generate(
            context.Mask,
            architecture,
            plateDomains,
            boundaries,
            context.SpatialContext,
            context.Options.TectonicPlates,
            context.WorldSeed,
            worldHotspots);
    }
}
