using NetTopologySuite.Algorithm.Locate;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Regions;

/// <summary>
/// Converts a 2D integer region-label raster into topologically consistent vector polygons in canonical
/// <c>GridMapUnits</c> by extracting maximal shared boundary arcs between junction vertices, smoothing or snapping
/// each arc exactly once, and assembling polygons from matching forward/reverse arc coordinates.
/// </summary>
internal static class SharedArcGridPolygonizer
{
    internal sealed class TracedArc
    {
        public required int RightLabel { get; init; }
        public required int LeftLabel { get; init; }
        public required List<GridVertex> GridVertices { get; init; }
        public required bool IsClosedLoop { get; init; }
        public Coordinate[] Coordinates { get; set; } = [];
    }

    internal readonly record struct GridVertex(int X, int Y);

    private readonly record struct DirectedHalfEdge(
        int ArcIndex,
        bool Forward,
        GridVertex Start,
        GridVertex End,
        int InitialDir,
        int FinalDir);

    public delegate Coordinate[]? ArcTransformDelegate(TracedArc arc, Coordinate[] rawCoordinates);

    public static Dictionary<int, Geometry> Polygonize(
        int width,
        int height,
        int[] labels,
        double originXMapUnits,
        double originYMapUnits,
        double unitsPerCell,
        int internalSmoothingIterations,
        double simplifyTolerance,
        GeometryFactory geometryFactory,
        ArcTransformDelegate? customInteriorArcTransform = null)
    {
        var arcs = TraceArcs(width, height, labels);
        if (arcs.Count == 0)
            return [];

        var internalTolerance = Math.Max(0.18 * unitsPerCell, Math.Min(Math.Max(0.0, simplifyTolerance), 0.5 * unitsPerCell));
        var outerTolerance = Math.Max(0.0, simplifyTolerance);

        var rawCoordsByArc = new Coordinate[arcs.Count][];
        var smoothedCoordsByArc = new Coordinate[arcs.Count][];

        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            var raw = CollapseCollinear(arc.GridVertices, originXMapUnits, originYMapUnits, unitsPerCell);
            rawCoordsByArc[i] = raw;

            var isInterior = arc.RightLabel > 0 && arc.LeftLabel > 0;
            Coordinate[] smoothCoords;
            if (isInterior && !arc.IsClosedLoop && internalSmoothingIterations > 0 && raw.Length >= 3)
            {
                var smoothed = ChaikinSmoothPinned(raw, internalSmoothingIterations);
                smoothCoords = SimplifyPinnedPolyline(smoothed, internalTolerance);
            }
            else if (arc.IsClosedLoop)
            {
                smoothCoords = outerTolerance > 0 ? SimplifyClosedRing(raw, outerTolerance) : raw;
            }
            else
            {
                smoothCoords = outerTolerance > 0 ? SimplifyPinnedPolyline(raw, outerTolerance) : raw;
            }

            smoothedCoordsByArc[i] = smoothCoords;

            if (isInterior && !arc.IsClosedLoop && customInteriorArcTransform is not null)
            {
                var custom = customInteriorArcTransform(arc, raw);
                arc.Coordinates = custom is { Length: >= 2 } ? custom : smoothCoords;
            }
            else
            {
                arc.Coordinates = smoothCoords;
            }
        }

        var result = AssembleAll(arcs, geometryFactory, out var invalidLabels);
        if (invalidLabels.Count == 0)
            return result;

        // First fallback: revert custom-transformed arcs incident to any invalid label back to Chaikin-smoothed arcs.
        var changedAny = false;
        if (customInteriorArcTransform is not null)
        {
            for (var i = 0; i < arcs.Count; i++)
            {
                var arc = arcs[i];
                if ((invalidLabels.Contains(arc.RightLabel) || invalidLabels.Contains(arc.LeftLabel)) &&
                    !ReferenceEquals(arc.Coordinates, smoothedCoordsByArc[i]))
                {
                    arc.Coordinates = smoothedCoordsByArc[i];
                    changedAny = true;
                }
            }

            if (changedAny)
            {
                result = AssembleAll(arcs, geometryFactory, out invalidLabels);
                if (invalidLabels.Count == 0)
                    return result;
            }
        }

        // Second fallback: revert smoothed arcs incident to remaining invalid labels back to exact unsmoothed grid arcs.
        changedAny = false;
        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if ((invalidLabels.Contains(arc.RightLabel) || invalidLabels.Contains(arc.LeftLabel)) &&
                !ReferenceEquals(arc.Coordinates, rawCoordsByArc[i]))
            {
                arc.Coordinates = rawCoordsByArc[i];
                changedAny = true;
            }
        }

        if (changedAny)
            result = AssembleAll(arcs, geometryFactory, out _);

        return result;
    }

    private static List<TracedArc> TraceArcs(int width, int height, int[] labels)
    {
        var vw = width + 1;
        var vh = height + 1;

        int CellLabel(int x, int y)
        {
            if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                return -1;
            return labels[y * width + x];
        }

        var isJunction = new bool[vw * vh];
        for (var vy = 0; vy < vh; vy++)
        {
            for (var vx = 0; vx < vw; vx++)
            {
                var tl = CellLabel(vx - 1, vy - 1);
                var tr = CellLabel(vx, vy - 1);
                var bl = CellLabel(vx - 1, vy);
                var br = CellLabel(vx, vy);

                if (tl == tr && tr == bl && bl == br)
                    continue;
                if (tl <= 0 && tr <= 0 && bl <= 0 && br <= 0)
                    continue;

                if (tl == br && tr == bl && tl != tr)
                {
                    isJunction[vy * vw + vx] = true;
                    continue;
                }

                var distinct = 1;
                if (tr != tl) distinct++;
                if (bl != tl && bl != tr) distinct++;
                if (br != tl && br != tr && br != bl) distinct++;

                if (distinct >= 3)
                    isJunction[vy * vw + vx] = true;
            }
        }

        var stepDx = new[] { 1, 0, -1, 0 };
        var stepDy = new[] { 0, 1, 0, -1 };

        (int Right, int Left) EdgeSides(int vx, int vy, int dir) => dir switch
        {
            0 => (CellLabel(vx, vy), CellLabel(vx, vy - 1)),
            1 => (CellLabel(vx - 1, vy), CellLabel(vx, vy)),
            2 => (CellLabel(vx - 1, vy - 1), CellLabel(vx - 1, vy)),
            _ => (CellLabel(vx, vy - 1), CellLabel(vx - 1, vy - 1))
        };

        bool IsBoundaryEdge(int vx, int vy, int dir, out int rightLabel, out int leftLabel)
        {
            var nx = vx + stepDx[dir];
            var ny = vy + stepDy[dir];
            if ((uint)nx >= (uint)vw || (uint)ny >= (uint)vh)
            {
                rightLabel = 0;
                leftLabel = 0;
                return false;
            }

            (rightLabel, leftLabel) = EdgeSides(vx, vy, dir);
            if (rightLabel == leftLabel)
                return false;
            if (rightLabel <= 0 && leftLabel <= 0)
                return false;
            return true;
        }

        var hEdgeCount = (height + 1) * width;
        var vEdgeCount = height * (width + 1);
        var edgeVisited = new bool[hEdgeCount + vEdgeCount];

        int UndirectedEdgeId(int vx, int vy, int dir) => dir switch
        {
            0 => vy * width + vx,
            2 => vy * width + (vx - 1),
            1 => hEdgeCount + vy * vw + vx,
            _ => hEdgeCount + (vy - 1) * vw + vx
        };

        var arcs = new List<TracedArc>();

        void TraceArc(int startX, int startY, int startDir, int rightLabel, int leftLabel, bool startsAtJunction)
        {
            var vertices = new List<GridVertex>(16) { new(startX, startY) };
            var cx = startX;
            var cy = startY;
            var dir = startDir;

            while (true)
            {
                var eid = UndirectedEdgeId(cx, cy, dir);
                edgeVisited[eid] = true;

                cx += stepDx[dir];
                cy += stepDy[dir];
                vertices.Add(new GridVertex(cx, cy));

                if (startsAtJunction && isJunction[cy * vw + cx])
                    break;
                if (!startsAtJunction && cx == startX && cy == startY)
                    break;

                var nextDir = -1;
                var turnStart = (dir + 1) & 3;
                for (var t = 0; t < 4; t++)
                {
                    var cand = (turnStart - t) & 3;
                    if (!IsBoundaryEdge(cx, cy, cand, out var r, out var l))
                        continue;
                    if (r != rightLabel || l != leftLabel)
                        continue;

                    var nextEid = UndirectedEdgeId(cx, cy, cand);
                    if (!edgeVisited[nextEid])
                    {
                        nextDir = cand;
                        break;
                    }
                }

                if (nextDir < 0)
                    break;

                dir = nextDir;
            }

            var isClosed = !startsAtJunction && vertices.Count >= 4 && vertices[0] == vertices[^1];
            arcs.Add(new TracedArc
            {
                RightLabel = rightLabel,
                LeftLabel = leftLabel,
                GridVertices = vertices,
                IsClosedLoop = isClosed
            });
        }

        for (var vy = 0; vy < vh; vy++)
        {
            for (var vx = 0; vx < vw; vx++)
            {
                if (!isJunction[vy * vw + vx])
                    continue;

                for (var dir = 0; dir < 4; dir++)
                {
                    if (!IsBoundaryEdge(vx, vy, dir, out var r, out var l))
                        continue;
                    if (edgeVisited[UndirectedEdgeId(vx, vy, dir)])
                        continue;

                    TraceArc(vx, vy, dir, r, l, startsAtJunction: true);
                }
            }
        }

        for (var vy = 0; vy < vh; vy++)
        {
            for (var vx = 0; vx < vw; vx++)
            {
                for (var dir = 0; dir < 4; dir++)
                {
                    if (!IsBoundaryEdge(vx, vy, dir, out var r, out var l))
                        continue;
                    if (edgeVisited[UndirectedEdgeId(vx, vy, dir)])
                        continue;

                    TraceArc(vx, vy, dir, r, l, startsAtJunction: false);
                }
            }
        }

        return arcs;
    }

    private static Dictionary<int, Geometry> AssembleAll(
        List<TracedArc> arcs,
        GeometryFactory geometryFactory,
        out HashSet<int> invalidLabels)
    {
        invalidLabels = [];
        var labelEdges = new Dictionary<int, List<DirectedHalfEdge>>();

        void AddHalfEdge(int label, int arcIndex, bool forward, List<GridVertex> gv)
        {
            if (label <= 0)
                return;

            if (!labelEdges.TryGetValue(label, out var list))
            {
                list = [];
                labelEdges[label] = list;
            }

            if (forward)
            {
                list.Add(new DirectedHalfEdge(
                    arcIndex,
                    true,
                    gv[0],
                    gv[^1],
                    DirectionBetween(gv[0], gv[1]),
                    DirectionBetween(gv[^2], gv[^1])));
            }
            else
            {
                list.Add(new DirectedHalfEdge(
                    arcIndex,
                    false,
                    gv[^1],
                    gv[0],
                    DirectionBetween(gv[^1], gv[^2]),
                    DirectionBetween(gv[1], gv[0])));
            }
        }

        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if (arc.RightLabel > 0)
                AddHalfEdge(arc.RightLabel, i, forward: true, arc.GridVertices);
            if (arc.LeftLabel > 0)
                AddHalfEdge(arc.LeftLabel, i, forward: false, arc.GridVertices);
        }

        var geometries = new Dictionary<int, Geometry>(labelEdges.Count);
        foreach (var (label, edges) in labelEdges)
        {
            var outgoing = new Dictionary<GridVertex, List<int>>();
            for (var i = 0; i < edges.Count; i++)
            {
                var start = edges[i].Start;
                if (!outgoing.TryGetValue(start, out var list))
                {
                    list = [];
                    outgoing[start] = list;
                }

                list.Add(i);
            }

            var used = new bool[edges.Count];
            var shells = new List<(LinearRing Ring, double Area, Envelope Env)>();
            var holes = new List<(LinearRing Ring, double Area, Envelope Env)>();

            for (var i = 0; i < edges.Count; i++)
            {
                if (used[i])
                    continue;

                var ringCoords = new List<Coordinate>();
                var currentIdx = i;

                while (true)
                {
                    used[currentIdx] = true;
                    var he = edges[currentIdx];
                    var arcCoords = arcs[he.ArcIndex].Coordinates;

                    if (he.Forward)
                    {
                        var startK = ringCoords.Count == 0 ? 0 : 1;
                        for (var k = startK; k < arcCoords.Length; k++)
                            ringCoords.Add(arcCoords[k].Copy());
                    }
                    else
                    {
                        var startK = ringCoords.Count == 0 ? arcCoords.Length - 1 : arcCoords.Length - 2;
                        for (var k = startK; k >= 0; k--)
                            ringCoords.Add(arcCoords[k].Copy());
                    }

                    if (he.End == edges[i].Start && ringCoords.Count >= 4)
                    {
                        if (!outgoing.TryGetValue(he.End, out var startCandidates) ||
                            !HasTighterUnusedRightTurn(startCandidates, used, edges, he.FinalDir, edges[i].InitialDir))
                        {
                            break;
                        }
                    }

                    if (!outgoing.TryGetValue(he.End, out var candidates))
                        break;

                    var nextIdx = PickRightMostUnusedEdge(candidates, used, edges, he.FinalDir);
                    if (nextIdx < 0)
                        break;

                    currentIdx = nextIdx;
                }

                if (ringCoords.Count < 4)
                    continue;

                if (!ringCoords[0].Equals2D(ringCoords[^1]))
                    ringCoords.Add(ringCoords[0].Copy());

                var cleanRingCoords = RemoveConsecutiveDuplicates(ringCoords);
                if (cleanRingCoords.Length < 4)
                    continue;

                var signedArea = ComputeSignedArea(cleanRingCoords);
                if (Math.Abs(signedArea) <= 1e-9)
                    continue;

                var ring = geometryFactory.CreateLinearRing(cleanRingCoords);
                if (signedArea > 0)
                    shells.Add((ring, signedArea, ring.EnvelopeInternal));
                else
                    holes.Add((ring, Math.Abs(signedArea), ring.EnvelopeInternal));
            }

            if (shells.Count == 0)
                continue;

            var geom = AssembleGeometry(shells, holes, geometryFactory, out var hadInvalid);
            if (hadInvalid)
                invalidLabels.Add(label);

            if (geom is not null && !geom.IsEmpty)
                geometries[label] = geom;
        }

        return geometries;
    }

    private static Geometry? AssembleGeometry(
        List<(LinearRing Ring, double Area, Envelope Env)> shells,
        List<(LinearRing Ring, double Area, Envelope Env)> holes,
        GeometryFactory factory,
        out bool hadInvalid)
    {
        hadInvalid = false;
        shells.Sort((a, b) => a.Area.CompareTo(b.Area));
        var shellHoles = new List<LinearRing>[shells.Count];
        for (var i = 0; i < shells.Count; i++)
            shellHoles[i] = [];

        var shellPolygons = shells.Select(s => factory.CreatePolygon(s.Ring)).ToArray();

        foreach (var hole in holes)
        {
            var probe = hole.Ring.GetCoordinateN(0);
            var ownerIndex = -1;

            for (var s = 0; s < shells.Count; s++)
            {
                if (shells[s].Area <= hole.Area || !shells[s].Env.Covers(hole.Env))
                    continue;

                if (SimplePointInAreaLocator.Locate(probe, shellPolygons[s]) == Location.Interior)
                {
                    ownerIndex = s;
                    break;
                }
            }

            if (ownerIndex >= 0)
                shellHoles[ownerIndex].Add(hole.Ring);
        }

        var polygons = new List<Polygon>(shells.Count);
        for (var s = 0; s < shells.Count; s++)
        {
            var poly = factory.CreatePolygon(shells[s].Ring, shellHoles[s].ToArray());
            if (!poly.IsValid)
            {
                hadInvalid = true;
                var fixedGeom = poly.Buffer(0);
                foreach (var fixedPoly in ExtractPolygons(fixedGeom))
                {
                    if (!fixedPoly.IsEmpty && fixedPoly.Area > 1e-9)
                        polygons.Add(fixedPoly);
                }
            }
            else if (!poly.IsEmpty && poly.Area > 1e-9)
            {
                polygons.Add(poly);
            }
        }

        if (polygons.Count == 0)
            return null;
        if (polygons.Count == 1)
            return polygons[0];

        var multi = factory.CreateMultiPolygon(polygons.ToArray());
        if (!multi.IsValid)
        {
            hadInvalid = true;
            var fixedMulti = multi.Buffer(0);
            var validPolys = ExtractPolygons(fixedMulti).Where(p => !p.IsEmpty && p.Area > 1e-9).ToArray();
            if (validPolys.Length == 0)
                return null;
            return validPolys.Length == 1 ? validPolys[0] : factory.CreateMultiPolygon(validPolys);
        }

        return multi;
    }

    internal static IEnumerable<Polygon> ExtractPolygons(Geometry geometry) => geometry switch
    {
        Polygon polygon => [polygon],
        MultiPolygon multiPolygon => multiPolygon.Geometries.OfType<Polygon>(),
        GeometryCollection collection => collection.Geometries.OfType<Polygon>(),
        _ => []
    };

    private static bool HasTighterUnusedRightTurn(
        List<int> candidates,
        bool[] used,
        List<DirectedHalfEdge> edges,
        int incomingDir,
        int closingInitialDir)
    {
        var closingRank = TurnRankRightMost(incomingDir, closingInitialDir);
        foreach (var cand in candidates)
        {
            if (!used[cand] && TurnRankRightMost(incomingDir, edges[cand].InitialDir) < closingRank)
                return true;
        }

        return false;
    }

    private static int PickRightMostUnusedEdge(
        List<int> candidates,
        bool[] used,
        List<DirectedHalfEdge> edges,
        int incomingDir)
    {
        var bestIdx = -1;
        var bestRank = int.MaxValue;
        foreach (var cand in candidates)
        {
            if (used[cand])
                continue;

            var rank = TurnRankRightMost(incomingDir, edges[cand].InitialDir);
            if (rank < bestRank)
            {
                bestRank = rank;
                bestIdx = cand;
            }
        }

        return bestIdx;
    }

    private static int TurnRankRightMost(int incomingDir, int outgoingDir) => ((outgoingDir - incomingDir) & 3) switch
    {
        1 => 0,
        0 => 1,
        3 => 2,
        _ => 3
    };

    private static int DirectionBetween(GridVertex a, GridVertex b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (dx > 0) return 0;
        if (dy > 0) return 1;
        if (dx < 0) return 2;
        return 3;
    }

    private static Coordinate[] CollapseCollinear(
        List<GridVertex> vertices,
        double originX,
        double originY,
        double unitsPerCell)
    {
        if (vertices.Count <= 2)
            return vertices.Select(v => new Coordinate(originX + v.X * unitsPerCell, originY + v.Y * unitsPerCell)).ToArray();

        var result = new List<Coordinate>(vertices.Count)
        {
            new(originX + vertices[0].X * unitsPerCell, originY + vertices[0].Y * unitsPerCell)
        };

        for (var i = 1; i < vertices.Count - 1; i++)
        {
            var prev = vertices[i - 1];
            var curr = vertices[i];
            var next = vertices[i + 1];

            var dx1 = curr.X - prev.X;
            var dy1 = curr.Y - prev.Y;
            var dx2 = next.X - curr.X;
            var dy2 = next.Y - curr.Y;
            if (dx1 * dy2 - dy1 * dx2 == 0)
                continue;

            result.Add(new Coordinate(originX + curr.X * unitsPerCell, originY + curr.Y * unitsPerCell));
        }

        result.Add(new Coordinate(originX + vertices[^1].X * unitsPerCell, originY + vertices[^1].Y * unitsPerCell));
        return result.ToArray();
    }

    internal static Coordinate[] ChaikinSmoothPinned(Coordinate[] points, int iterations)
    {
        var current = points;
        for (var iter = 0; iter < iterations; iter++)
        {
            if (current.Length < 3)
                break;

            var next = new List<Coordinate>(current.Length * 2) { current[0].Copy() };
            for (var i = 0; i < current.Length - 1; i++)
            {
                var p0 = current[i];
                var p1 = current[i + 1];

                var q = new Coordinate(0.75 * p0.X + 0.25 * p1.X, 0.75 * p0.Y + 0.25 * p1.Y);
                var r = new Coordinate(0.25 * p0.X + 0.75 * p1.X, 0.25 * p0.Y + 0.75 * p1.Y);

                if (i > 0)
                    next.Add(q);
                if (i < current.Length - 2)
                    next.Add(r);
            }

            next.Add(current[^1].Copy());
            current = next.ToArray();
        }

        return current;
    }

    internal static Coordinate[] SimplifyPinnedPolyline(Coordinate[] points, double tolerance)
    {
        if (points.Length <= 2 || tolerance <= 0)
            return points;

        var keep = new bool[points.Length];
        keep[0] = true;
        keep[^1] = true;
        var tolSq = tolerance * tolerance;

        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, points.Length - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end <= start + 1)
                continue;

            var a = points[start];
            var b = points[end];
            var maxDistSq = -1.0;
            var splitIdx = -1;

            for (var i = start + 1; i < end; i++)
            {
                var distSq = PointToSegmentDistSq(points[i], a, b);
                if (distSq > maxDistSq)
                {
                    maxDistSq = distSq;
                    splitIdx = i;
                }
            }

            if (splitIdx > start && maxDistSq > tolSq)
            {
                keep[splitIdx] = true;
                stack.Push((start, splitIdx));
                stack.Push((splitIdx, end));
            }
        }

        var result = new List<Coordinate>(points.Length);
        for (var i = 0; i < points.Length; i++)
        {
            if (keep[i])
                result.Add(points[i]);
        }

        return result.ToArray();
    }

    private static Coordinate[] SimplifyClosedRing(Coordinate[] ring, double tolerance)
    {
        if (ring.Length <= 4 || tolerance <= 0)
            return ring;

        var lastUnique = ring.Length - 1;
        var farthestIdx = 1;
        var maxDistSq = -1.0;
        for (var i = 1; i < lastUnique; i++)
        {
            var dx = ring[i].X - ring[0].X;
            var dy = ring[i].Y - ring[0].Y;
            var dSq = dx * dx + dy * dy;
            if (dSq > maxDistSq)
            {
                maxDistSq = dSq;
                farthestIdx = i;
            }
        }

        var firstHalf = new Coordinate[farthestIdx + 1];
        Array.Copy(ring, 0, firstHalf, 0, farthestIdx + 1);
        var secondHalf = new Coordinate[ring.Length - farthestIdx];
        Array.Copy(ring, farthestIdx, secondHalf, 0, ring.Length - farthestIdx);

        var simp1 = SimplifyPinnedPolyline(firstHalf, tolerance);
        var simp2 = SimplifyPinnedPolyline(secondHalf, tolerance);

        var combined = new List<Coordinate>(simp1.Length + simp2.Length);
        combined.AddRange(simp1);
        for (var i = 1; i < simp2.Length; i++)
            combined.Add(simp2[i]);

        return combined.Count < 4 ? ring : combined.ToArray();
    }

    private static double PointToSegmentDistSq(Coordinate p, Coordinate a, Coordinate b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq <= 1e-18)
        {
            var px = p.X - a.X;
            var py = p.Y - a.Y;
            return px * px + py * py;
        }

        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        var ex = p.X - (a.X + t * dx);
        var ey = p.Y - (a.Y + t * dy);
        return ex * ex + ey * ey;
    }

    private static Coordinate[] RemoveConsecutiveDuplicates(List<Coordinate> coords)
    {
        var result = new List<Coordinate>(coords.Count);
        foreach (var c in coords)
        {
            if (result.Count == 0 || !result[^1].Equals2D(c, 1e-9))
                result.Add(c);
        }

        if (result.Count >= 2 && !result[0].Equals2D(result[^1], 1e-9))
            result.Add(result[0].Copy());

        return result.ToArray();
    }

    private static double ComputeSignedArea(Coordinate[] ring)
    {
        var sum = 0.0;
        for (var i = 0; i < ring.Length - 1; i++)
            sum += ring[i].X * ring[i + 1].Y - ring[i + 1].X * ring[i].Y;
        return sum * 0.5;
    }
}
