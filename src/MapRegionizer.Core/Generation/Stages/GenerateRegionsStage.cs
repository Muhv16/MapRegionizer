using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Regions;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Partitions each valid landmass into initial Voronoi-based region polygons, producing
/// <see cref="MapDataKeys.RegionDraft"/>.
/// </summary>
public sealed class GenerateRegionsStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.GenerateRegions;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Landmasses };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.RegionDraft };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        if (context.ExternalRegionDraft is not null)
        {
            context.RegionDraft = context.ExternalRegionDraft;
            return;
        }

        var generator = new VoronoiRegionGenerator(context.GeometryFactory, context.CreateStageRandom(Id));
        var regions = new List<MapRegion>();

        foreach (var landmass in context.Landmasses.Where(l => l.Shape.IsValid))
        {
            var regionPolygons = generator.Generate(landmass.Shape, context.Options.Regions);
            regions.AddRange(regionPolygons.Select(p => new MapRegion(context.CreateRegionId(), landmass.Id, p)));
        }

        context.RegionDraft = RegionDraft.FromRegions(regions, RegionDraftOrigin.Generated);
    }
}
