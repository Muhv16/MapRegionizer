using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.Triangulate;

namespace MapRegionizer.Core.Regions;

internal sealed class VoronoiRegionGenerator
{
    private readonly GeometryFactory _geometryFactory;
    private readonly Random _random;
    private readonly RegionMerger _regionMerger = new();

    public VoronoiRegionGenerator(GeometryFactory geometryFactory, Random random)
    {
        _geometryFactory = geometryFactory;
        _random = random;
    }

    public IReadOnlyList<Polygon> Generate(
        Polygon landmass,
        RegionGenerationOptions options,
        PhysicalGridMetrics? physicalMetrics = null)
    {
        var usePhysicalKm = options.TargetAreaKm2.HasValue && physicalMetrics is not null;
        if (usePhysicalKm)
        {
            var targetAreaKm2 = options.TargetAreaKm2!.Value;
            var landmassAreaKm2 = physicalMetrics!.EstimatePolygonAreaKm2(landmass);
            if (landmassAreaKm2 < targetAreaKm2)
                return [landmass];

            var diagram = FormPhysicalVoronoiDiagram(landmass, landmassAreaKm2, targetAreaKm2, options, physicalMetrics);
            var regions = ClipRegions(landmass, diagram);
            _regionMerger.MergeSmallRegions(regions, options, physicalMetrics, targetAreaKm2);
            return regions;
        }

        if (landmass.Area < options.TargetArea)
            return [landmass];

        var legacyDiagram = FormVoronoiDiagram(landmass, options);
        var legacyRegions = ClipRegions(landmass, legacyDiagram);
        _regionMerger.MergeSmallRegions(legacyRegions, options, physicalMetrics: null, targetAreaKm2: null);
        return legacyRegions;
    }

    private GeometryCollection FormVoronoiDiagram(Polygon shape, RegionGenerationOptions options)
    {
        var pointCount = Math.Max(1, (int)(shape.Area * options.PointsMultiplier / options.TargetArea));
        var points = new Coordinate[pointCount];
        var preparedShape = PreparedGeometryFactory.Prepare(shape);
        var envelope = shape.EnvelopeInternal;

        for (var i = 0; i < points.Length; i++)
        {
            Coordinate candidate;
            do
            {
                var x = envelope.MinX + _random.NextDouble() * envelope.Width;
                var y = envelope.MinY + _random.NextDouble() * envelope.Height;
                candidate = new Coordinate(x, y);
            }
            while (!preparedShape.Contains(_geometryFactory.CreatePoint(candidate)));

            points[i] = candidate;
        }

        var builder = new VoronoiDiagramBuilder();
        builder.SetSites(points);
        builder.ClipEnvelope = envelope;
        return builder.GetDiagram(_geometryFactory);
    }

    private GeometryCollection FormPhysicalVoronoiDiagram(
        Polygon shape,
        double landmassAreaKm2,
        double targetAreaKm2,
        RegionGenerationOptions options,
        PhysicalGridMetrics metrics)
    {
        var pointCount = Math.Max(1, (int)Math.Round(landmassAreaKm2 * options.PointsMultiplier / targetAreaKm2));
        var points = new Coordinate[pointCount];
        var preparedShape = PreparedGeometryFactory.Prepare(shape);
        var envelope = shape.EnvelopeInternal;

        var unitsPerCell = Math.Max(1e-9, metrics.UnitsPerCell);
        var rowStart = Math.Clamp((int)Math.Floor(envelope.MinY / unitsPerCell), 0, metrics.Height - 1);
        var rowEnd = Math.Clamp((int)Math.Floor(envelope.MaxY / unitsPerCell), rowStart, metrics.Height - 1);
        var rowCount = rowEnd - rowStart + 1;

        // Build row CDF weighted by physical row AreaKm2 * vertical overlap with the landmass envelope
        // so seed density is physically uniform in km² across latitudes and projections.
        var rowCdf = new double[rowCount];
        var rowMinY = new double[rowCount];
        var rowMaxY = new double[rowCount];
        var cumulative = 0.0;
        for (var r = 0; r < rowCount; r++)
        {
            var gridY = rowStart + r;
            var y0 = Math.Max(envelope.MinY, gridY * unitsPerCell);
            var y1 = Math.Min(envelope.MaxY, (gridY + 1) * unitsPerCell);
            rowMinY[r] = y0;
            rowMaxY[r] = Math.Max(y0, y1);
            var span = Math.Max(0.0, y1 - y0);
            cumulative += span * metrics.GetRow(gridY).AreaKm2;
            rowCdf[r] = cumulative;
        }

        var maxAttemptsPerPoint = 4096;
        var fallbackPoint = shape.InteriorPoint.Coordinate;

        for (var i = 0; i < points.Length; i++)
        {
            Coordinate accepted = fallbackPoint;
            var found = false;

            for (var attempt = 0; attempt < maxAttemptsPerPoint; attempt++)
            {
                double y;
                if (cumulative > 0 && rowCount > 1)
                {
                    var target = _random.NextDouble() * cumulative;
                    var r = BinarySearchCdf(rowCdf, target);
                    y = rowMinY[r] + _random.NextDouble() * (rowMaxY[r] - rowMinY[r]);
                }
                else
                {
                    y = envelope.MinY + _random.NextDouble() * envelope.Height;
                }

                var x = envelope.MinX + _random.NextDouble() * envelope.Width;
                var candidate = new Coordinate(x, y);
                if (preparedShape.Contains(_geometryFactory.CreatePoint(candidate)))
                {
                    accepted = candidate;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                // Deterministic jitter around interior point if polygon is extremely thin.
                accepted = new Coordinate(
                    fallbackPoint.X + (_random.NextDouble() - 0.5) * 1e-4 * unitsPerCell,
                    fallbackPoint.Y + (_random.NextDouble() - 0.5) * 1e-4 * unitsPerCell);
            }

            points[i] = accepted;
        }

        var builder = new VoronoiDiagramBuilder();
        builder.SetSites(points);
        builder.ClipEnvelope = envelope;
        return builder.GetDiagram(_geometryFactory);
    }

    private static int BinarySearchCdf(double[] cdf, double target)
    {
        var lo = 0;
        var hi = cdf.Length - 1;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (cdf[mid] < target)
                lo = mid + 1;
            else
                hi = mid;
        }

        return lo;
    }

    private static List<Polygon> ClipRegions(Polygon shape, GeometryCollection diagram)
    {
        var clippedRegions = new List<Polygon>(diagram.NumGeometries);
        var preparedShape = PreparedGeometryFactory.Prepare(shape);

        foreach (var geometry in diagram.Geometries)
        {
            if (geometry is not Polygon voronoiPolygon)
                continue;

            if (!preparedShape.Intersects(voronoiPolygon))
                continue;

            if (preparedShape.Covers(voronoiPolygon))
            {
                clippedRegions.Add(voronoiPolygon);
                continue;
            }

            var clipped = GeometryOverlayOps.RobustIntersection(voronoiPolygon, shape);
            if (clipped.IsEmpty)
                continue;

            switch (clipped)
            {
                case Polygon polygon:
                    clippedRegions.Add(polygon);
                    break;
                case MultiPolygon multiPolygon:
                    clippedRegions.AddRange(multiPolygon.Geometries.OfType<Polygon>());
                    break;
                case GeometryCollection collection:
                    clippedRegions.AddRange(collection.Geometries.OfType<Polygon>());
                    break;
            }
        }

        return clippedRegions;
    }
}

internal sealed class RegionMerger
{
    public void MergeSmallRegions(
        List<Polygon> regions,
        RegionGenerationOptions options,
        PhysicalGridMetrics? physicalMetrics = null,
        double? targetAreaKm2 = null)
    {
        if (regions.Count <= 1)
            return;

        var usePhysical = physicalMetrics is not null && targetAreaKm2.HasValue;
        var minArea = usePhysical ? targetAreaKm2!.Value * options.MinAreaRatio : options.TargetArea * options.MinAreaRatio;
        var maxArea = usePhysical ? targetAreaKm2!.Value * options.MaxAreaRatio : options.TargetArea * options.MaxAreaRatio;

        var count = regions.Count;
        var active = new Polygon?[count];
        var areas = new double[count];
        var neighbors = new HashSet<int>[count];

        var spatialIndex = new STRtree<int>();
        for (var i = 0; i < count; i++)
        {
            var poly = regions[i];
            active[i] = poly;
            areas[i] = usePhysical ? physicalMetrics!.EstimatePolygonAreaKm2(poly) : poly.Area;
            neighbors[i] = [];
            spatialIndex.Insert(poly.EnvelopeInternal, i);
        }

        spatialIndex.Build();

        // Build initial shared-boundary adjacency graph once in O(N log N) instead of rebuilding STRtree per merge.
        for (var i = 0; i < count; i++)
        {
            var poly = active[i]!;
            foreach (var j in spatialIndex.Query(poly.EnvelopeInternal))
            {
                if (j <= i)
                    continue;

                var other = active[j]!;
                if (poly.Touches(other) && RegionGeometryContract.ShareBoundary(poly, other))
                {
                    neighbors[i].Add(j);
                    neighbors[j].Add(i);
                }
            }
        }

        bool mergedAny;
        do
        {
            mergedAny = false;

            for (var i = 0; i < count; i++)
            {
                var current = active[i];
                if (current is null || areas[i] >= minArea)
                    continue;

                var candidateIds = neighbors[i];
                if (candidateIds.Count == 0)
                    continue;

                // Evaluate candidate neighbors in deterministic order, preferring longest shared boundary.
                var ranked = new List<(int Index, double SharedLength)>(candidateIds.Count);
                foreach (var neighborIdx in candidateIds)
                {
                    var neighborPoly = active[neighborIdx];
                    if (neighborPoly is null)
                        continue;

                    var sharedLength = GeometryOverlayOps.RobustIntersection(current.Boundary, neighborPoly.Boundary).Length;
                    if (sharedLength > 0)
                        ranked.Add((neighborIdx, sharedLength));
                }

                if (ranked.Count == 0)
                    continue;

                ranked.Sort((a, b) =>
                {
                    var cmp = b.SharedLength.CompareTo(a.SharedLength);
                    return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
                });

                var chosenIndex = -1;
                foreach (var candidate in ranked)
                {
                    if (areas[candidate.Index] + areas[i] < maxArea)
                    {
                        chosenIndex = candidate.Index;
                        break;
                    }
                }

                if (chosenIndex < 0)
                    chosenIndex = ranked[0].Index;

                var neighbor = active[chosenIndex]!;
                var merged = GeometryOverlayOps.RobustUnion(current, neighbor);
                if (merged is not Polygon mergedPolygon)
                    continue;

                active[chosenIndex] = mergedPolygon;
                areas[chosenIndex] += areas[i];
                active[i] = null;

                // Incrementally update adjacency graph: transfer i's neighbors to chosenIndex.
                neighbors[chosenIndex].Remove(i);
                foreach (var other in neighbors[i])
                {
                    if (other == chosenIndex || active[other] is null)
                        continue;

                    neighbors[other].Remove(i);
                    neighbors[other].Add(chosenIndex);
                    neighbors[chosenIndex].Add(other);
                }

                neighbors[i].Clear();
                mergedAny = true;
            }
        }
        while (mergedAny);

        regions.Clear();
        for (var i = 0; i < count; i++)
        {
            if (active[i] is { } poly)
                regions.Add(poly);
        }
    }
}
