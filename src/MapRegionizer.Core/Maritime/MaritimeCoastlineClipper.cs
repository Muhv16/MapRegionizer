using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;

namespace MapRegionizer.Core.Maritime;

/// <summary>
/// Synchronizes maritime zone vector polygons with the canonical simplified <see cref="Landmass"/>
/// geometry so oceanic coastlines have zero overlap and zero gap against landmasses regardless of
/// <c>ShapeExtractionOptions.SimplifyTolerance</c>, while preserving Chaikin-smoothed water-water borders.
/// </summary>
internal static class MaritimeCoastlineClipper
{
    private static readonly (int Dx, int Dy)[] Offsets8Ordered =
    [
        (-1, 0), (1, 0), (0, -1), (0, 1),
        (-1, -1), (1, -1), (-1, 1), (1, 1)
    ];

    internal sealed record BlockerEntry(Geometry Shape, Envelope Envelope, IPreparedGeometry Prepared);

    public static int ComputeCollarRadius(double simplifyTolerance, double unitsPerCell)
    {
        var cellScale = Math.Max(1e-9, unitsPerCell);
        var cells = (int)Math.Ceiling(Math.Max(0.0, simplifyTolerance) / cellScale) + 2;
        return Math.Clamp(cells, 2, 16);
    }

    public static IReadOnlyList<BlockerEntry> BuildCoastlineBlockers(
        IReadOnlyList<Landmass> landmasses,
        bool[] fullOceanic,
        int width,
        int height,
        double unitsPerCell,
        GeometryFactory factory)
    {
        if (landmasses.Count == 0)
            return [];

        var blockers = new List<BlockerEntry>(landmasses.Count + 8);
        var landShapes = new List<Geometry>(landmasses.Count);

        foreach (var landmass in landmasses)
        {
            var shape = EnsureValid(landmass.Shape);
            if (shape is null || shape.IsEmpty || shape.Area <= 1e-9)
                continue;

            landShapes.Add(shape);
            blockers.Add(new BlockerEntry(shape, shape.EnvelopeInternal, PreparedGeometryFactory.Prepare(shape)));
        }

        if (landShapes.Count == 0)
            return blockers;

        // Also identify simplified inland water polygons (holes inside landmasses that are not oceanic)
        // so dilated coastal collars can never bleed into inland lakes or inland seas.
        var fullMap = factory.CreatePolygon(
        [
            new Coordinate(0, 0),
            new Coordinate(width * unitsPerCell, 0),
            new Coordinate(width * unitsPerCell, height * unitsPerCell),
            new Coordinate(0, height * unitsPerCell),
            new Coordinate(0, 0)
        ]);

        var landUnion = SafeUnion(landShapes, factory);
        if (landUnion is null || landUnion.IsEmpty)
            return blockers;

        var waterDomain = SafeDifference(fullMap, landUnion);
        if (waterDomain is null || waterDomain.IsEmpty)
            return blockers;

        foreach (var poly in ExtractPolygons(waterDomain))
        {
            if (poly.IsEmpty || poly.Area <= 1e-9)
                continue;

            if (!IsOceanicPolygon(poly, fullOceanic, width, height, unitsPerCell, factory))
            {
                var validInland = EnsureValid(poly);
                if (validInland is not null && !validInland.IsEmpty && validInland.Area > 1e-9)
                    blockers.Add(new BlockerEntry(validInland, validInland.EnvelopeInternal, PreparedGeometryFactory.Prepare(validInland)));
            }
        }

        return blockers;
    }

    /// <summary>
    /// Dilates nonzero oceanic labels into adjacent land cells up to Chebyshev distance
    /// <paramref name="radius"/> using deterministic simultaneous multi-source BFS.
    /// Inland water cells are never overwritten.
    /// </summary>
    public static int[] DilateLabelsIntoLand(
        int[] sourceLabels,
        bool[] fullOceanic,
        MapMask mask,
        int width,
        int height,
        bool wrapX,
        int radius)
    {
        var length = width * height;
        var dilated = new int[length];
        var dist = new int[length];
        Array.Fill(dist, -1);

        var queue = new Queue<int>();
        for (var i = 0; i < length; i++)
        {
            if (!fullOceanic[i])
                continue;

            var label = sourceLabels[i];
            if (label == 0)
                continue;

            dilated[i] = label;
            dist[i] = 0;
            queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            var currDist = dist[curr];
            if (currDist >= radius)
                continue;

            var label = dilated[curr];
            var cx = curr % width;
            var cy = curr / width;
            var nextDist = currDist + 1;

            foreach (var (dx, dy) in Offsets8Ordered)
            {
                var ny = cy + dy;
                if (ny < 0 || ny >= height)
                    continue;

                var nx = cx + dx;
                if (nx < 0 || nx >= width)
                {
                    if (!wrapX)
                        continue;
                    nx = (nx % width + width) % width;
                }

                var next = ny * width + nx;
                if (dist[next] >= 0 || fullOceanic[next])
                    continue;

                if (!mask.IsLand(new GridPoint(nx, ny)))
                    continue;

                dilated[next] = label;
                dist[next] = nextDist;
                queue.Enqueue(next);
            }
        }

        return dilated;
    }

    public static Dictionary<int, Geometry> ClipZonesToCoastline(
        Dictionary<int, Geometry> rawZones,
        IReadOnlyList<BlockerEntry> blockers,
        int[] originalLabels,
        int width,
        int height,
        double unitsPerCell,
        bool reassignOrphanSliversToNeighbor,
        GeometryFactory factory)
    {
        if (rawZones.Count == 0 || blockers.Count == 0)
            return rawZones;

        var clippedPolysByZone = new Dictionary<int, List<Polygon>>(rawZones.Count);

        foreach (var (zoneId, geom) in rawZones.OrderBy(p => p.Key))
        {
            var env = geom.EnvelopeInternal;
            var localBlockers = new List<Geometry>();
            foreach (var blocker in blockers)
            {
                if (blocker.Envelope.Intersects(env) && blocker.Prepared.Intersects(geom))
                    localBlockers.Add(blocker.Shape);
            }

            Geometry? clipped;
            if (localBlockers.Count == 0)
            {
                clipped = geom;
            }
            else if (localBlockers.Count == 1)
            {
                clipped = SafeDifference(geom, localBlockers[0]);
            }
            else
            {
                var mergedBlockers = SafeUnion(localBlockers, factory);
                clipped = mergedBlockers is not null && !mergedBlockers.IsEmpty
                    ? SafeDifference(geom, mergedBlockers)
                    : geom;
            }

            if (clipped is null || clipped.IsEmpty)
                continue;

            var polys = ExtractPolygons(clipped).Where(p => !p.IsEmpty && p.Area > 1e-9).ToList();
            if (polys.Count > 0)
                clippedPolysByZone[zoneId] = polys;
        }

        // Remove or reassign disconnected cross-peninsula slivers that contain zero original cells of
        // their zone (can occur when SimplifyTolerance shifts a 1-cell peninsula slightly past its pixel edge).
        var orphanSlivers = new List<(int SourceZoneId, Polygon Sliver)>();
        foreach (var (zoneId, polys) in clippedPolysByZone.OrderBy(p => p.Key))
        {
            if (polys.Count <= 1)
                continue;

            var keep = new List<Polygon>(polys.Count);
            var orphans = new List<Polygon>();

            foreach (var poly in polys)
            {
                if (ContainsAnyOriginalCell(poly, originalLabels, zoneId, width, height, unitsPerCell, factory))
                    keep.Add(poly);
                else
                    orphans.Add(poly);
            }

            if (keep.Count == 0)
            {
                // Safety fallback: never drop all components of a valid narrow zone.
                var largest = polys.OrderByDescending(p => p.Area).First();
                keep.Add(largest);
                orphans.Remove(largest);
            }

            clippedPolysByZone[zoneId] = keep;
            if (reassignOrphanSliversToNeighbor)
            {
                foreach (var orphan in orphans)
                    orphanSlivers.Add((zoneId, orphan));
            }
        }

        var modifiedZones = new HashSet<int>();
        if (reassignOrphanSliversToNeighbor && orphanSlivers.Count > 0)
        {
            var preparedZones = new Dictionary<int, (Envelope Env, IPreparedGeometry Prepared)>(clippedPolysByZone.Count);
            foreach (var (zid, polys) in clippedPolysByZone)
            {
                var g = WrapPolygons(polys, factory);
                if (g is not null)
                    preparedZones[zid] = (g.EnvelopeInternal, PreparedGeometryFactory.Prepare(g));
            }

            foreach (var (sourceId, sliver) in orphanSlivers)
            {
                var targetId = FindBestNeighborForSliver(sourceId, sliver, clippedPolysByZone, preparedZones, originalLabels, width, height, unitsPerCell);
                if (targetId > 0 && clippedPolysByZone.TryGetValue(targetId, out var targetPolys))
                {
                    targetPolys.Add(sliver);
                    modifiedZones.Add(targetId);
                }
                else if (clippedPolysByZone.TryGetValue(sourceId, out var sourcePolys))
                {
                    // Fallback: keep the sliver on its source ocean rather than leaving an uncovered hole.
                    sourcePolys.Add(sliver);
                    modifiedZones.Add(sourceId);
                }
            }
        }

        var result = new Dictionary<int, Geometry>(clippedPolysByZone.Count);
        foreach (var (zoneId, polys) in clippedPolysByZone)
        {
            Geometry? assembled;
            if (modifiedZones.Contains(zoneId) && polys.Count > 1)
            {
                assembled = SafeUnion(polys.Cast<Geometry>().ToList(), factory);
                assembled = assembled is not null
                    ? WrapPolygons(ExtractPolygons(assembled).Where(p => !p.IsEmpty && p.Area > 1e-9).ToList(), factory)
                    : null;
            }
            else
            {
                assembled = WrapPolygons(polys, factory);
            }

            assembled = EnsureValid(assembled);
            if (assembled is not null && !assembled.IsEmpty && assembled.Area > 1e-9)
                result[zoneId] = assembled;
        }

        return result;
    }

    private static int FindBestNeighborForSliver(
        int sourceId,
        Polygon sliver,
        Dictionary<int, List<Polygon>> clippedPolysByZone,
        Dictionary<int, (Envelope Env, IPreparedGeometry Prepared)> preparedZones,
        int[] originalLabels,
        int width,
        int height,
        double unitsPerCell)
    {
        var env = sliver.EnvelopeInternal;
        var expanded = new Envelope(env.MinX - 1e-4, env.MaxX + 1e-4, env.MinY - 1e-4, env.MaxY + 1e-4);
        var bestId = -1;
        var bestSharedLen = 0.0;

        foreach (var (candidateId, info) in preparedZones.OrderBy(p => p.Key))
        {
            if (candidateId == sourceId || !info.Env.Intersects(expanded))
                continue;

            if (!info.Prepared.Intersects(sliver))
                continue;

            var candidateGeom = WrapPolygons(clippedPolysByZone[candidateId], sliver.Factory);
            if (candidateGeom is null)
                continue;

            try
            {
                var shared = GeometryOverlayOps.RobustIntersection(sliver.Boundary, candidateGeom.Boundary);
                var len = shared.Length;
                if (len > bestSharedLen)
                {
                    bestSharedLen = len;
                    bestId = candidateId;
                }
            }
            catch (TopologyException)
            {
                if (bestId < 0)
                    bestId = candidateId;
            }
        }

        if (bestId > 0)
            return bestId;

        // Fallback: inspect original label at the sliver's interior point.
        var pt = sliver.InteriorPoint;
        var gx = Math.Clamp((int)Math.Floor(pt.X / unitsPerCell), 0, width - 1);
        var gy = Math.Clamp((int)Math.Floor(pt.Y / unitsPerCell), 0, height - 1);
        var lbl = originalLabels[gy * width + gx];
        if (lbl > 0 && lbl != sourceId && clippedPolysByZone.ContainsKey(lbl))
            return lbl;

        return -1;
    }

    private static bool ContainsAnyOriginalCell(
        Polygon poly,
        int[] originalLabels,
        int zoneId,
        int width,
        int height,
        double unitsPerCell,
        GeometryFactory factory)
    {
        var pt = poly.InteriorPoint;
        if (!pt.IsEmpty)
        {
            var gx = Math.Clamp((int)Math.Floor(pt.X / unitsPerCell), 0, width - 1);
            var gy = Math.Clamp((int)Math.Floor(pt.Y / unitsPerCell), 0, height - 1);
            if (originalLabels[gy * width + gx] == zoneId)
                return true;
        }

        var env = poly.EnvelopeInternal;
        var x0 = Math.Clamp((int)Math.Floor(env.MinX / unitsPerCell), 0, width - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(env.MaxX / unitsPerCell) - 1, 0, width - 1);
        var y0 = Math.Clamp((int)Math.Floor(env.MinY / unitsPerCell), 0, height - 1);
        var y1 = Math.Clamp((int)Math.Ceiling(env.MaxY / unitsPerCell) - 1, 0, height - 1);

        var spanX = x1 - x0 + 1;
        var spanY = y1 - y0 + 1;
        var step = Math.Max(1, Math.Max(spanX, spanY) / 64);
        var prepared = PreparedGeometryFactory.Prepare(poly);

        for (var y = y0; y <= y1; y += step)
        {
            var row = y * width;
            var cy = (y + 0.5) * unitsPerCell;
            for (var x = x0; x <= x1; x += step)
            {
                if (originalLabels[row + x] != zoneId)
                    continue;

                var probe = factory.CreatePoint(new Coordinate((x + 0.5) * unitsPerCell, cy));
                if (prepared.Covers(probe))
                    return true;
            }
        }

        return false;
    }

    private static bool IsOceanicPolygon(
        Polygon poly,
        bool[] fullOceanic,
        int width,
        int height,
        double unitsPerCell,
        GeometryFactory factory)
    {
        var pt = poly.InteriorPoint;
        if (!pt.IsEmpty)
        {
            var gx = Math.Clamp((int)Math.Floor(pt.X / unitsPerCell), 0, width - 1);
            var gy = Math.Clamp((int)Math.Floor(pt.Y / unitsPerCell), 0, height - 1);
            if (fullOceanic[gy * width + gx])
                return true;
        }

        var env = poly.EnvelopeInternal;
        var x0 = Math.Clamp((int)Math.Floor(env.MinX / unitsPerCell), 0, width - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(env.MaxX / unitsPerCell) - 1, 0, width - 1);
        var y0 = Math.Clamp((int)Math.Floor(env.MinY / unitsPerCell), 0, height - 1);
        var y1 = Math.Clamp((int)Math.Ceiling(env.MaxY / unitsPerCell) - 1, 0, height - 1);

        var spanX = x1 - x0 + 1;
        var spanY = y1 - y0 + 1;
        var step = Math.Max(1, Math.Max(spanX, spanY) / 64);
        var prepared = PreparedGeometryFactory.Prepare(poly);

        for (var y = y0; y <= y1; y += step)
        {
            var row = y * width;
            var cy = (y + 0.5) * unitsPerCell;
            for (var x = x0; x <= x1; x += step)
            {
                if (!fullOceanic[row + x])
                    continue;

                var probe = factory.CreatePoint(new Coordinate((x + 0.5) * unitsPerCell, cy));
                if (prepared.Covers(probe))
                    return true;
            }
        }

        return false;
    }

    private static Geometry? SafeUnion(List<Geometry> geometries, GeometryFactory factory)
    {
        if (geometries.Count == 0)
            return factory.CreateGeometryCollection([]);
        if (geometries.Count == 1)
            return EnsureValid(geometries[0]);

        try
        {
            return EnsureValid(GeometryOverlayOps.RobustUnaryUnion(geometries, factory));
        }
        catch (TopologyException)
        {
            var cleaned = geometries.Select(EnsureValid).Where(g => g is not null && !g.IsEmpty).Cast<Geometry>().ToList();
            return cleaned.Count == 0 ? factory.CreateGeometryCollection([]) : EnsureValid(GeometryOverlayOps.RobustUnaryUnion(cleaned, factory));
        }
    }

    private static Geometry? SafeDifference(Geometry a, Geometry b)
    {
        try
        {
            return EnsureValid(GeometryOverlayOps.RobustDifference(a, b));
        }
        catch (TopologyException)
        {
            var va = EnsureValid(a);
            var vb = EnsureValid(b);
            if (va is null || va.IsEmpty)
                return null;
            if (vb is null || vb.IsEmpty)
                return va;
            return EnsureValid(GeometryOverlayOps.RobustDifference(va, vb));
        }
    }

    private static Geometry? EnsureValid(Geometry? geometry)
    {
        if (geometry is null || geometry.IsEmpty)
            return geometry;

        return geometry.IsValid ? geometry : geometry.Buffer(0);
    }

    private static Geometry? WrapPolygons(List<Polygon> polys, GeometryFactory factory)
    {
        if (polys.Count == 0)
            return null;
        if (polys.Count == 1)
            return polys[0];
        return factory.CreateMultiPolygon(polys.ToArray());
    }

    private static IEnumerable<Polygon> ExtractPolygons(Geometry geometry) => geometry switch
    {
        Polygon polygon => [polygon],
        MultiPolygon multiPolygon => multiPolygon.Geometries.OfType<Polygon>(),
        GeometryCollection collection => collection.Geometries.OfType<Polygon>(),
        _ => []
    };
}
