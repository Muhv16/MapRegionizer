using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;

namespace MapRegionizer.Core.Boundaries;

/// <summary>
/// Curves maximal shared interior arcs between pinned junction vertices using smooth multi-octave perpendicular
/// displacement with per-arc topology validation and fallback, scaling cleanly to thousands of micro-regions.
/// </summary>
internal sealed class OrganicBoundaryDistorter
{
    private static readonly double[] PerArcScales = [1.0, 0.5, 0.25];

    private readonly GeometryFactory _geometryFactory;
    private readonly Random _random;

    public OrganicBoundaryDistorter(GeometryFactory geometryFactory, Random random)
    {
        _geometryFactory = geometryFactory;
        _random = random;
    }

    public IReadOnlyList<Polygon> Distort(
        IReadOnlyList<Polygon> regions,
        Polygon landmass,
        BoundaryDistortionOptions options,
        PhysicalGridMetrics? physicalMetrics,
        out bool anyReduced)
    {
        anyReduced = false;
        if (regions.Count <= 1)
            return regions;

        var preparedLandmass = PreparedGeometryFactory.Prepare(landmass);
        var arcs = ExtractMaximalSharedArcs(regions);
        if (arcs.Count == 0)
            return regions;

        // Build spatial index of all initial arcs + landmass boundary segments for fast O(log E) crossing checks.
        var coastSegments = ExtractBoundarySegments(landmass);
        var coastTree = new STRtree<LineString>();
        foreach (var seg in coastSegments)
            coastTree.Insert(seg.EnvelopeInternal, seg);
        coastTree.Build();

        var arcGeometries = new LineString[arcs.Count];
        var arcTree = new STRtree<int>();
        for (var i = 0; i < arcs.Count; i++)
        {
            arcGeometries[i] = _geometryFactory.CreateLineString(arcs[i].Coordinates);
            arcTree.Insert(arcGeometries[i].EnvelopeInternal, i);
        }

        arcTree.Build();

        var acceptedLines = new LineString[arcs.Count];
        var acceptedEnvelopes = new Envelope[arcs.Count];
        for (var i = 0; i < arcs.Count; i++)
        {
            acceptedLines[i] = arcGeometries[i];
            acceptedEnvelopes[i] = arcGeometries[i].EnvelopeInternal;
        }

        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if (arc.IsClosedLoop || arc.Coordinates.Length < 2)
                continue;

            var rawLine = arcGeometries[i];
            var length = rawLine.Length;
            if (length <= 1e-6)
                continue;

            var midY = 0.5 * (rawLine.EnvelopeInternal.MinY + rawLine.EnvelopeInternal.MaxY);
            var configuredMaxOffset = options.MaxOffsetKm.HasValue && physicalMetrics is not null
                ? physicalMetrics.KmToMapUnitsAtMapY(options.MaxOffsetKm.Value, midY)
                : options.MaxOffset;

            if (configuredMaxOffset <= 0)
                continue;

            // Respect MinLineLengthToCurve, but when MaxOffsetKm is explicitly configured allow curving shorter micro-region edges.
            var minLength = options.MaxOffsetKm.HasValue
                ? Math.Min(options.MinLineLengthToCurve, configuredMaxOffset * 1.5)
                : options.MinLineLengthToCurve;
            if (length < minLength)
                continue;

            // Adaptive cap prevents narrow micro-region edges from folding over themselves.
            var adaptiveMaxOffset = Math.Min(configuredMaxOffset, length * 0.22);
            if (adaptiveMaxOffset <= 1e-5)
                continue;

            var waveParams = SampleWaveParams();
            var applied = false;

            foreach (var scale in PerArcScales)
            {
                var offset = adaptiveMaxOffset * scale;
                var candidate = BuildCurvedArc(arc.Coordinates, length, offset, options.Detail, waveParams);
                if (candidate is null)
                    continue;

                if (!IsCandidateArcSafe(i, candidate, arc.StartKey, arc.EndKey, preparedLandmass, coastTree, arcTree, acceptedLines, acceptedEnvelopes))
                    continue;

                acceptedLines[i] = candidate;
                acceptedEnvelopes[i] = candidate.EnvelopeInternal;
                if (scale < 1.0)
                    anyReduced = true;
                applied = true;
                break;
            }

            if (!applied)
                anyReduced = true;
        }

        // Rebuild polygons from accepted arc replacements; revert arcs of any individually invalid polygon.
        var updated = RebuildPolygons(regions, arcs, acceptedLines);
        var revertedAny = false;
        for (var p = 0; p < updated.Count; p++)
        {
            if (updated[p].IsValid && !updated[p].IsEmpty && updated[p].Area > 0)
                continue;

            // Revert every arc touching this invalid polygon.
            foreach (var arcIdx in FindIncidentArcs(regions[p], arcs))
            {
                if (!ReferenceEquals(acceptedLines[arcIdx], arcGeometries[arcIdx]))
                {
                    acceptedLines[arcIdx] = arcGeometries[arcIdx];
                    revertedAny = true;
                }
            }
        }

        if (revertedAny)
        {
            anyReduced = true;
            updated = RebuildPolygons(regions, arcs, acceptedLines);
        }

        return updated;
    }

    private LineString? BuildCurvedArc(
        Coordinate[] rawCoords,
        double length,
        double maxOffset,
        double detail,
        WaveParams wave)
    {
        var sampleCount = Math.Clamp((int)Math.Round(length * Math.Max(0.1, detail) * 1.5), 2, 48);
        var resampled = ResamplePolyline(rawCoords, sampleCount);
        if (resampled.Length < 3)
            return null;

        var result = new Coordinate[resampled.Length];
        result[0] = rawCoords[0].Copy();
        result[^1] = rawCoords[^1].Copy();

        var offsets = new double[resampled.Length];
        var maxAbs = 0.0;
        for (var i = 1; i < resampled.Length - 1; i++)
        {
            var t = i / (double)(resampled.Length - 1);
            var envelope = Math.Sin(Math.PI * t);
            var val =
                wave.A1 * Math.Sin(Math.PI * t + wave.P1) +
                wave.A2 * Math.Sin(2.0 * Math.PI * t + wave.P2) +
                wave.A3 * Math.Sin(3.0 * Math.PI * t + wave.P3) +
                wave.A4 * Math.Sin(5.0 * Math.PI * t + wave.P4);
            var disp = envelope * val;
            offsets[i] = disp;
            maxAbs = Math.Max(maxAbs, Math.Abs(disp));
        }

        var normScale = maxAbs > 1e-9 ? (maxOffset * wave.GlobalScale) / maxAbs : 0.0;

        for (var i = 1; i < resampled.Length - 1; i++)
        {
            var prev = resampled[i - 1];
            var next = resampled[i + 1];
            var tx = next.X - prev.X;
            var ty = next.Y - prev.Y;
            var tLen = Math.Sqrt(tx * tx + ty * ty);
            if (tLen <= 1e-9)
            {
                result[i] = resampled[i].Copy();
                continue;
            }

            // Perpendicular unit normal.
            var nx = -ty / tLen;
            var ny = tx / tLen;
            var d = Math.Clamp(offsets[i] * normScale, -maxOffset, maxOffset);

            var x = Math.Round((resampled[i].X + nx * d) * RegionGeometryPrecision.Scale) / RegionGeometryPrecision.Scale;
            var y = Math.Round((resampled[i].Y + ny * d) * RegionGeometryPrecision.Scale) / RegionGeometryPrecision.Scale;
            result[i] = new Coordinate(x, y);
        }

        var line = _geometryFactory.CreateLineString(result);
        return line.IsValid && line.IsSimple ? line : null;
    }

    private static bool IsCandidateArcSafe(
        int arcIndex,
        LineString candidate,
        string startKey,
        string endKey,
        IPreparedGeometry preparedLandmass,
        STRtree<LineString> coastTree,
        STRtree<int> arcTree,
        LineString[] acceptedLines,
        Envelope[] acceptedEnvelopes)
    {
        if (!preparedLandmass.Covers(candidate))
            return false;

        var candEnv = candidate.EnvelopeInternal;
        var expandedEnv = new Envelope(candEnv);
        expandedEnv.ExpandBy(RegionGeometryPrecision.LengthTolerance * 4.0);

        // Must not touch coastline except at its pinned endpoints.
        foreach (var coastSeg in coastTree.Query(expandedEnv))
        {
            if (!candidate.Intersects(coastSeg))
                continue;

            var inter = GeometryOverlayOps.RobustIntersection(candidate, coastSeg);
            if (!OnlyMatchesEndpoints(inter, candidate.StartPoint.Coordinate, candidate.EndPoint.Coordinate))
                return false;
        }

        // Query nearby arcs (expand search by candidate envelope extent so moved neighbors are caught).
        var neighborSearch = new Envelope(candEnv);
        neighborSearch.ExpandBy(Math.Max(candEnv.Width, candEnv.Height) * 0.35 + RegionGeometryPrecision.LengthTolerance * 4.0);
        foreach (var otherIdx in arcTree.Query(neighborSearch))
        {
            if (otherIdx == arcIndex)
                continue;
            if (!acceptedEnvelopes[otherIdx].Intersects(expandedEnv))
                continue;

            var otherLine = acceptedLines[otherIdx];
            if (!candidate.Intersects(otherLine))
                continue;

            var inter = GeometryOverlayOps.RobustIntersection(candidate, otherLine);
            if (!OnlyMatchesEndpoints(inter, candidate.StartPoint.Coordinate, candidate.EndPoint.Coordinate))
                return false;
        }

        return true;
    }

    private static bool OnlyMatchesEndpoints(Geometry intersection, Coordinate start, Coordinate end)
    {
        if (intersection.IsEmpty)
            return true;

        var tol = RegionGeometryPrecision.LengthTolerance * 2.0;
        if (intersection is Point pt)
            return pt.Coordinate.Distance(start) <= tol || pt.Coordinate.Distance(end) <= tol;

        if (intersection is MultiPoint mp)
        {
            for (var i = 0; i < mp.NumGeometries; i++)
            {
                var c = mp.GetGeometryN(i).Coordinate;
                if (c.Distance(start) > tol && c.Distance(end) > tol)
                    return false;
            }

            return true;
        }

        return false;
    }

    private IReadOnlyList<Polygon> RebuildPolygons(
        IReadOnlyList<Polygon> regions,
        List<SharedArc> arcs,
        LineString[] acceptedLines)
    {
        // Map the FIRST directed segment of each arc (both forward and reverse) to its full replacement sequence,
        // and mark all subsequent segments of that arc as consumed by the arc head.
        var arcByDirectedStart = new Dictionary<string, (LineString Replacement, int SegmentCount)>(arcs.Count * 2, StringComparer.Ordinal);
        var coveredDirectedSegments = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < arcs.Count; i++)
        {
            var raw = arcs[i].Coordinates;
            var rep = acceptedLines[i];
            var segCount = raw.Length - 1;
            if (segCount <= 0)
                continue;

            var fwdHead = BoundaryKey.MakeDirected(raw[0], raw[1]);
            arcByDirectedStart[fwdHead] = (rep, segCount);

            var revHead = BoundaryKey.MakeDirected(raw[^1], raw[^2]);
            arcByDirectedStart[revHead] = ((LineString)rep.Reverse(), segCount);

            for (var s = 0; s < segCount; s++)
            {
                coveredDirectedSegments.Add(BoundaryKey.MakeDirected(raw[s], raw[s + 1]));
                coveredDirectedSegments.Add(BoundaryKey.MakeDirected(raw[s + 1], raw[s]));
            }
        }

        return regions.Select(polygon =>
        {
            var ext = UpdateRing((LinearRing)polygon.ExteriorRing, arcByDirectedStart, coveredDirectedSegments);
            var holes = polygon.InteriorRings.Select(r => UpdateRing((LinearRing)r, arcByDirectedStart, coveredDirectedSegments)).ToArray();
            return _geometryFactory.CreatePolygon(ext, holes);
        }).ToList();
    }

    private LinearRing UpdateRing(
        LinearRing ring,
        Dictionary<string, (LineString Replacement, int SegmentCount)> arcByDirectedStart,
        HashSet<string> coveredDirectedSegments)
    {
        var coords = ring.Coordinates;
        var segCount = coords.Length - 1;
        if (segCount < 3)
            return ring;

        // Rotate start index to a vertex that is NOT strictly inside a multi-segment shared arc
        // so every arc starts cleanly at index 0 of its sequence.
        var startOffset = 0;
        for (var i = 0; i < segCount; i++)
        {
            var key = BoundaryKey.MakeDirected(coords[i], coords[i + 1]);
            if (!coveredDirectedSegments.Contains(key) || arcByDirectedStart.ContainsKey(key))
            {
                startOffset = i;
                break;
            }
        }

        var updated = new List<Coordinate>(coords.Length * 2);
        var consumed = 0;
        while (consumed < segCount)
        {
            var idx = (startOffset + consumed) % segCount;
            var nextIdx = (idx + 1) % segCount;
            var a = coords[idx];
            var b = coords[nextIdx];
            var key = BoundaryKey.MakeDirected(a, b);

            if (arcByDirectedStart.TryGetValue(key, out var arcEntry) && consumed + arcEntry.SegmentCount <= segCount)
            {
                var repCoords = arcEntry.Replacement.Coordinates;
                for (var k = 0; k < repCoords.Length - 1; k++)
                    updated.Add(repCoords[k].Copy());
                consumed += arcEntry.SegmentCount;
            }
            else
            {
                updated.Add(a.Copy());
                consumed++;
            }
        }

        if (updated.Count < 3)
            return ring;

        updated.Add(updated[0].Copy());
        return _geometryFactory.CreateLinearRing(updated.ToArray());
    }

    private static IEnumerable<int> FindIncidentArcs(Polygon polygon, List<SharedArc> arcs)
    {
        var polyEdges = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ring in GetRings(polygon))
        {
            var c = ring.Coordinates;
            for (var i = 0; i < c.Length - 1; i++)
                polyEdges.Add(BoundaryKey.MakeUndirected(c[i], c[i + 1]));
        }

        for (var i = 0; i < arcs.Count; i++)
        {
            var raw = arcs[i].Coordinates;
            if (raw.Length >= 2 && polyEdges.Contains(BoundaryKey.MakeUndirected(raw[0], raw[1])))
                yield return i;
        }
    }

    private static List<SharedArc> ExtractMaximalSharedArcs(IReadOnlyList<Polygon> polygons)
    {
        var edgeCounts = new Dictionary<string, (int Count, Coordinate A, Coordinate B)>(StringComparer.Ordinal);
        foreach (var polygon in polygons)
        {
            foreach (var ring in GetRings(polygon))
            {
                var coords = ring.Coordinates;
                for (var i = 0; i < coords.Length - 1; i++)
                {
                    var a = coords[i];
                    var b = coords[i + 1];
                    var key = BoundaryKey.MakeUndirected(a, b);
                    if (edgeCounts.TryGetValue(key, out var entry))
                        edgeCounts[key] = (entry.Count + 1, entry.A, entry.B);
                    else
                        edgeCounts[key] = (1, a.Copy(), b.Copy());
                }
            }
        }

        // Build adjacency of interior shared edges (Count == 2).
        var sharedEdges = new List<(string Key, string KeyA, string KeyB, Coordinate A, Coordinate B)>();
        var adj = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var (key, entry) in edgeCounts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (entry.Count != 2)
                continue;

            var edgeIdx = sharedEdges.Count;
            var ka = RegionGeometryPrecision.GetCoordinateKey(entry.A);
            var kb = RegionGeometryPrecision.GetCoordinateKey(entry.B);
            sharedEdges.Add((key, ka, kb, entry.A, entry.B));

            if (!adj.TryGetValue(ka, out var listA)) { listA = []; adj[ka] = listA; }
            if (!adj.TryGetValue(kb, out var listB)) { listB = []; adj[kb] = listB; }
            listA.Add(edgeIdx);
            listB.Add(edgeIdx);
        }

        // Also mark vertices touching any coastline edge (Count == 1) as pinned junctions.
        var coastVertices = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, entry) in edgeCounts)
        {
            if (entry.Count == 1)
            {
                coastVertices.Add(RegionGeometryPrecision.GetCoordinateKey(entry.A));
                coastVertices.Add(RegionGeometryPrecision.GetCoordinateKey(entry.B));
            }
        }

        bool IsJunction(string vertexKey) => adj[vertexKey].Count != 2 || coastVertices.Contains(vertexKey);

        var visited = new bool[sharedEdges.Count];
        var arcs = new List<SharedArc>();

        void TraceFrom(string startKey, int firstEdgeIdx, bool startsAtJunction)
        {
            var e0 = sharedEdges[firstEdgeIdx];
            visited[firstEdgeIdx] = true;
            var coords = new List<Coordinate>();
            string currKey;
            if (e0.KeyA == startKey)
            {
                coords.Add(e0.A.Copy());
                coords.Add(e0.B.Copy());
                currKey = e0.KeyB;
            }
            else
            {
                coords.Add(e0.B.Copy());
                coords.Add(e0.A.Copy());
                currKey = e0.KeyA;
            }

            while (true)
            {
                if (startsAtJunction && IsJunction(currKey))
                    break;
                if (!startsAtJunction && currKey == startKey)
                    break;

                var nextEdge = -1;
                foreach (var cand in adj[currKey])
                {
                    if (!visited[cand])
                    {
                        nextEdge = cand;
                        break;
                    }
                }

                if (nextEdge < 0)
                    break;

                visited[nextEdge] = true;
                var e = sharedEdges[nextEdge];
                if (e.KeyA == currKey)
                {
                    coords.Add(e.B.Copy());
                    currKey = e.KeyB;
                }
                else
                {
                    coords.Add(e.A.Copy());
                    currKey = e.KeyA;
                }
            }

            arcs.Add(new SharedArc(coords.ToArray(), startKey, currKey, !startsAtJunction && currKey == startKey));
        }

        // Pass 1: open chains from junctions.
        foreach (var (vKey, edges) in adj.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!IsJunction(vKey))
                continue;

            foreach (var edgeIdx in edges)
            {
                if (!visited[edgeIdx])
                    TraceFrom(vKey, edgeIdx, startsAtJunction: true);
            }
        }

        // Pass 2: closed interior loops.
        for (var i = 0; i < sharedEdges.Count; i++)
        {
            if (!visited[i])
                TraceFrom(sharedEdges[i].KeyA, i, startsAtJunction: false);
        }

        return arcs;
    }

    private List<LineString> ExtractBoundarySegments(Polygon landmass)
    {
        var result = new List<LineString>();
        foreach (var ring in GetRings(landmass))
        {
            var c = ring.Coordinates;
            for (var i = 0; i < c.Length - 1; i++)
                result.Add(_geometryFactory.CreateLineString([c[i].Copy(), c[i + 1].Copy()]));
        }

        return result;
    }

    private static IEnumerable<LineString> GetRings(Polygon polygon)
    {
        yield return polygon.ExteriorRing;
        for (var i = 0; i < polygon.NumInteriorRings; i++)
            yield return polygon.GetInteriorRingN(i);
    }

    private static Coordinate[] ResamplePolyline(Coordinate[] coords, int segments)
    {
        var cum = new double[coords.Length];
        for (var i = 1; i < coords.Length; i++)
            cum[i] = cum[i - 1] + coords[i - 1].Distance(coords[i]);

        var total = cum[^1];
        if (total <= 1e-9)
            return coords;

        var result = new Coordinate[segments + 1];
        result[0] = coords[0].Copy();
        result[^1] = coords[^1].Copy();

        var segIdx = 0;
        for (var i = 1; i < segments; i++)
        {
            var targetDist = total * (i / (double)segments);
            while (segIdx < coords.Length - 2 && cum[segIdx + 1] < targetDist)
                segIdx++;

            var segLen = cum[segIdx + 1] - cum[segIdx];
            var t = segLen > 1e-12 ? Math.Clamp((targetDist - cum[segIdx]) / segLen, 0.0, 1.0) : 0.0;
            var a = coords[segIdx];
            var b = coords[segIdx + 1];
            result[i] = new Coordinate(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }

        return result;
    }

    private WaveParams SampleWaveParams()
    {
        var sign = _random.Next(0, 2) == 0 ? -1.0 : 1.0;
        return new WaveParams(
            A1: sign * (0.45 + 0.55 * _random.NextDouble()),
            A2: (_random.NextDouble() - 0.5) * 0.9,
            A3: (_random.NextDouble() - 0.5) * 0.55,
            A4: (_random.NextDouble() - 0.5) * 0.30,
            P1: _random.NextDouble() * Math.PI * 2.0,
            P2: _random.NextDouble() * Math.PI * 2.0,
            P3: _random.NextDouble() * Math.PI * 2.0,
            P4: _random.NextDouble() * Math.PI * 2.0,
            GlobalScale: 0.55 + 0.45 * _random.NextDouble());
    }

    private sealed record SharedArc(Coordinate[] Coordinates, string StartKey, string EndKey, bool IsClosedLoop);

    private readonly record struct WaveParams(
        double A1, double A2, double A3, double A4,
        double P1, double P2, double P3, double P4,
        double GlobalScale);
}
