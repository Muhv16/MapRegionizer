using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Partitions each valid landmass into initial region polygons (using Voronoi or optional terrain/river-guided
/// partitioning), producing <see cref="MapDataKeys.RegionDraft"/>.
/// </summary>
public sealed class GenerateRegionsStage : IConditionalDependencyStage
{
    private static readonly IReadOnlySet<MapDataKey> EmptyKeys = new HashSet<MapDataKey>();
    private static readonly IReadOnlySet<MapDataKey> TerrainKeys = new HashSet<MapDataKey>
    {
        MapDataKeys.Elevation,
        MapDataKeys.Hydrology
    };

    /// <inheritdoc />
    public string Id => MapStageIds.GenerateRegions;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Landmasses,
        MapDataKeys.SpatialContext
    };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.RegionDraft };

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> GetAdditionalRequires(MapGenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ExternalRegionDraft is not null)
            return EmptyKeys;

        var guidance = context.Options.Regions.TerrainGuidance;
        if (!guidance.Enabled || guidance.DependencyMode != RegionTerrainDependencyMode.EnsureIfRegistered)
            return EmptyKeys;

        return TerrainKeys;
    }

    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> GetInvalidationDependencies(MapGenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ExternalRegionDraft is not null)
            return EmptyKeys;

        return context.Options.Regions.TerrainGuidance.Enabled ? TerrainKeys : EmptyKeys;
    }

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        if (context.ExternalRegionDraft is not null)
        {
            context.RegionDraftUsesTerrainGuidance = false;
            context.RegionDraftDiagnostics = [];
            context.RegionDraft = context.ExternalRegionDraft;
            return;
        }

        var options = context.Options.Regions;
        var guidance = options.TerrainGuidance;
        var stageRandom = context.CreateStageRandom(Id);
        var physicalMetrics = options.TargetAreaKm2.HasValue || guidance.Enabled
            ? PhysicalGridMetrics.Create(context.SpatialContext)
            : null;

        var elevation = context.Has(MapDataKeys.Elevation) ? context.Elevation : null;
        var hydrology = context.Has(MapDataKeys.Hydrology) ? context.Hydrology : null;
        var hasTerrainInputs = elevation is not null || hydrology is not null;

        var diagnostics = new List<RegionDiagnostic>();
        var useTerrainGenerator = guidance.Enabled && hasTerrainInputs;
        if (guidance.Enabled && !hasTerrainInputs)
        {
            diagnostics.Add(new RegionDiagnostic(
                "terrain-guidance-unavailable",
                RegionDiagnosticSeverity.Info,
                "Terrain-guided region generation was requested, but neither Elevation nor Hydrology is available in the current session. Falling back to geometry-only partitioning."));
        }

        var voronoi = new VoronoiRegionGenerator(context.GeometryFactory, stageRandom);
        var terrainGenerator = useTerrainGenerator
            ? new TerrainAwareRegionGenerator(context.GeometryFactory, stageRandom)
            : null;

        var regions = new List<MapRegion>();
        var anyUsedTerrain = false;

        foreach (var landmass in context.Landmasses.Where(l => l.Shape.IsValid))
        {
            IReadOnlyList<NetTopologySuite.Geometries.Polygon>? regionPolygons = null;

            if (terrainGenerator is not null && physicalMetrics is not null)
            {
                regionPolygons = terrainGenerator.TryGenerate(
                    landmass,
                    context.Mask,
                    context.SpatialContext,
                    physicalMetrics,
                    elevation,
                    hydrology,
                    options,
                    context.Options.ShapeExtraction.SimplifyTolerance,
                    out var resolutionTooCoarse);

                if (regionPolygons is not null)
                {
                    anyUsedTerrain = true;
                }
                else if (resolutionTooCoarse)
                {
                    diagnostics.Add(new RegionDiagnostic(
                        "region-resolution-too-coarse",
                        RegionDiagnosticSeverity.Warning,
                        $"Grid resolution is too coarse for terrain-guided partitioning of landmass {landmass.Id.Value} at the requested target size; fell back to continuous Voronoi partitioning.",
                        LandmassId: landmass.Id));
                }
            }

            regionPolygons ??= voronoi.Generate(landmass.Shape, options, physicalMetrics);
            regions.AddRange(regionPolygons.Select(p => new MapRegion(context.CreateRegionId(), landmass.Id, p)));
        }

        context.RegionDraftUsesTerrainGuidance = anyUsedTerrain;
        context.RegionDraftDiagnostics = diagnostics;
        context.RegionDraft = RegionDraft.FromRegions(regions, RegionDraftOrigin.Generated);
    }
}
