using MapRegionizer.Core.Domain;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Optional stage that rasterizes <see cref="MapDataKeys.Regions"/> onto the map grid, producing
/// <see cref="MapDataKeys.RegionRaster"/>.
/// </summary>
public sealed class RasterizeRegionsStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.RasterizeRegions;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Mask, MapDataKeys.Regions, MapDataKeys.SpatialContext };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.RegionRaster };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var regionIds = new int[width * height];
        var regions = context.Regions.Where(r => !r.Shape.IsEmpty).ToArray();
        if (regions.Length == 0)
        {
            context.RegionRaster = new RegionRaster(width, height, regionIds);
            return;
        }

        var entries = new PreparedRegionEntry[regions.Length];
        var spatialIndex = new STRtree<PreparedRegionEntry>();
        for (var i = 0; i < regions.Length; i++)
        {
            var entry = new PreparedRegionEntry(regions[i], i, PreparedGeometryFactory.Prepare(regions[i].Shape));
            entries[i] = entry;
            spatialIndex.Insert(regions[i].Shape.EnvelopeInternal, entry);
        }

        spatialIndex.Build();

        var pixelSize = context.Options.EffectiveSpatial.UnitsPerCell;
        foreach (var point in context.Mask.LandPoints)
        {
            var sample = CreateSamplePoint(context.GeometryFactory, point, pixelSize);
            var region = FindCoveringRegion(spatialIndex, sample)
                ?? FindNearestRegion(spatialIndex, entries, sample, pixelSize);
            if (region is not null)
                regionIds[point.Y * width + point.X] = region.Id.Value;
        }

        context.RegionRaster = new RegionRaster(width, height, regionIds);
    }

    private static Point CreateSamplePoint(GeometryFactory geometryFactory, GridPoint point, double pixelSize)
    {
        return geometryFactory.CreatePoint(new Coordinate(
            (point.X + 0.5) * pixelSize,
            (point.Y + 0.5) * pixelSize));
    }

    private static MapRegion? FindCoveringRegion(STRtree<PreparedRegionEntry> spatialIndex, Point sample)
    {
        var candidates = spatialIndex.Query(sample.EnvelopeInternal);
        if (candidates.Count == 0)
            return null;

        PreparedRegionEntry? best = null;
        foreach (var candidate in candidates)
        {
            if (best is not null && candidate.Order >= best.Order)
                continue;

            if (candidate.Prepared.Covers(sample))
                best = candidate;
        }

        return best?.Region;
    }

    private static MapRegion? FindNearestRegion(
        STRtree<PreparedRegionEntry> spatialIndex,
        PreparedRegionEntry[] allEntries,
        Point sample,
        double pixelSize)
    {
        var searchRadius = Math.Max(pixelSize * 2.0, 1e-3);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var env = new Envelope(sample.Coordinate);
            env.ExpandBy(searchRadius);
            var candidates = spatialIndex.Query(env);
            if (candidates.Count > 0)
            {
                var found = SelectNearest(candidates, sample);
                if (found is not null)
                    return found;
            }

            searchRadius *= 4.0;
        }

        return SelectNearest(allEntries, sample);
    }

    private static MapRegion? SelectNearest(IEnumerable<PreparedRegionEntry> candidates, Point sample)
    {
        PreparedRegionEntry? nearest = null;
        var nearestDistance = double.PositiveInfinity;

        foreach (var candidate in candidates)
        {
            var envelope = candidate.Region.Shape.EnvelopeInternal;
            if (!envelope.Contains(sample.Coordinate) && DistanceToEnvelope(envelope, sample.Coordinate) > nearestDistance)
                continue;

            var distance = candidate.Region.Shape.Distance(sample);
            if (distance > nearestDistance)
                continue;
            if (distance == nearestDistance && nearest is not null && candidate.Order >= nearest.Order)
                continue;

            nearestDistance = distance;
            nearest = candidate;
        }

        return nearest?.Region;
    }

    private static double DistanceToEnvelope(Envelope envelope, Coordinate coordinate)
    {
        var dx = coordinate.X < envelope.MinX
            ? envelope.MinX - coordinate.X
            : coordinate.X > envelope.MaxX
                ? coordinate.X - envelope.MaxX
                : 0;
        var dy = coordinate.Y < envelope.MinY
            ? envelope.MinY - coordinate.Y
            : coordinate.Y > envelope.MaxY
                ? coordinate.Y - envelope.MaxY
                : 0;

        return Math.Sqrt(dx * dx + dy * dy);
    }

    private sealed record PreparedRegionEntry(MapRegion Region, int Order, IPreparedGeometry Prepared);
}
