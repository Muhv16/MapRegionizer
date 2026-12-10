using MapRegionizer.Core.Options;
using NetTopologySuite.Algorithm.Locate;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Maritime;

internal static class MaritimePolygonizer
{
    public static Dictionary<int, Geometry> Polygonize(
        int width,
        int height,
        int[] zoneIds,
        double unitsPerCell,
        double simplifyTolerance,
        int internalSmoothingIterations,
        GeometryFactory geometryFactory,
        bool[]? waterBackgroundMask = null)
    {
        var result = PolygonizeInternal(
            width,
            height,
            zoneIds,
            unitsPerCell,
            simplifyTolerance,
            internalSmoothingIterations,
            geometryFactory,
            waterBackgroundMask,
            out var anyInvalid);

        if (anyInvalid && internalSmoothingIterations > 0)
        {
            // Safe fallback without internal smoothing if smoothing ever caused a self-intersection in a narrow pinch.
            result = PolygonizeInternal(
                width,
                height,
                zoneIds,
                unitsPerCell,
                simplifyTolerance,
                internalSmoothingIterations: 0,
                geometryFactory,
                waterBackgroundMask,
                out _);
        }

        return result;
    }

    private sealed class Arc
    {
        public required int RightZone { get; init; }
        public required int LeftZone { get; init; }
        public required List<GridVertex> GridVertices { get; init; }
        public required bool IsClosedLoop { get; init; }
        public Coordinate[] Coordinates { get; set; } = [];
    }

    private readonly record struct GridVertex(int X, int Y);

    private readonly record struct DirectedHalfEdge(int ArcIndex, bool Forward, GridVertex Start, GridVertex End, int InitialDir, int FinalDir);

    private static Dictionary<int, Geometry> PolygonizeInternal(
        int width,
        int height,
        int[] zoneIds,
        double unitsPerCell,
        double simplifyTolerance,
        int internalSmoothingIterations,
        GeometryFactory geometryFactory,
        bool[]? waterBackgroundMask,
        out bool anyRepaired)
    {
        anyRepaired = false;
        var vw = width + 1;
        var vh = height + 1;

        // Label semantics: >0 = polygonized zone, -2 = uncovered open ocean water, 0 = land/inland, -1 = outside map.
        int CellLabel(int x, int y)
        {
            if (x < 0 || x >= width || y < 0 || y >= height)
                return -1;
            var idx = y * width + x;
            var z = zoneIds[idx];
            if (z > 0)
                return z;
            return waterBackgroundMask is not null && waterBackgroundMask[idx] ? -2 : 0;
        }

        // 1. Identify junction vertices (degree >= 3 distinct labels or diagonal pinch).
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

                var pinch = (tl == br && tr == bl && tl != tr);
                if (pinch)
                {
                    isJunction[vy * vw + vx] = true;
                    continue;
                }

                // Count distinct labels among the 4 corners.
                var distinct = 1;
                if (tr != tl) distinct++;
                if (bl != tl && bl != tr) distinct++;
                if (br != tl && br != tr && br != bl) distinct++;

                if (distinct >= 3)
                    isJunction[vy * vw + vx] = true;
            }
        }

        // 2. Build canonical undirected boundary edges (represented once with RightZone > LeftZone).
        // Horizontal edges: between (x, y) and (x+1, y) -> index y * width + x (size (height+1)*width).
        // Vertical edges: between (x, y) and (x, y+1) -> index y * (width+1) + x (size height*(width+1)).
        // For canonical tracing, store adjacency at each vertex: up to 4 incident edges (dir 0=E, 1=S, 2=W, 3=N).
        // Each edge carries (rightZone, leftZone) when traversed in its canonical direction:
        // dir 0 (East): right = (x, y), left = (x, y-1)
        // dir 1 (South): right = (x-1, y), left = (x, y)
        // dir 2 (West): right = (x-1, y-1), left = (x-1, y)
        // dir 3 (North): right = (x, y-1), left = (x-1, y-1)
        var stepDx = new[] { 1, 0, -1, 0 };
        var stepDy = new[] { 0, 1, 0, -1 };

        (int Right, int Left) EdgeSides(int vx, int vy, int dir) => dir switch
        {
            0 => (CellLabel(vx, vy), CellLabel(vx, vy - 1)),
            1 => (CellLabel(vx - 1, vy), CellLabel(vx, vy)),
            2 => (CellLabel(vx - 1, vy - 1), CellLabel(vx - 1, vy)),
            _ => (CellLabel(vx, vy - 1), CellLabel(vx - 1, vy - 1))
        };

        bool IsBoundaryEdge(int vx, int vy, int dir, out int rightZone, out int leftZone)
        {
            var nx = vx + stepDx[dir];
            var ny = vy + stepDy[dir];
            if (nx < 0 || nx >= vw || ny < 0 || ny >= vh)
            {
                rightZone = 0;
                leftZone = 0;
                return false;
            }

            (rightZone, leftZone) = EdgeSides(vx, vy, dir);
            if (rightZone == leftZone)
                return false;
            if (rightZone <= 0 && leftZone <= 0)
                return false;
            return true;
        }

        // Canonical undirected edge ID so each shared edge between two labels is traced exactly once.
        // Horizontal edge (x, y) <-> (x+1, y): id = y * width + x
        // Vertical edge (x, y) <-> (x, y+1): id = (height + 1) * width + y * (width + 1) + x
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

        var arcs = new List<Arc>();

        void TraceArc(int startX, int startY, int startDir, int rightZone, int leftZone, bool startsAtJunction)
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

                // Continue along the unique unvisited edge with the same (rightZone, leftZone).
                var nextDir = -1;
                var turnStart = (dir + 1) & 3;
                for (var t = 0; t < 4; t++)
                {
                    var cand = (turnStart - t) & 3;
                    if (!IsBoundaryEdge(cx, cy, cand, out var r, out var l))
                        continue;
                    if (r != rightZone || l != leftZone)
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
            arcs.Add(new Arc
            {
                RightZone = rightZone,
                LeftZone = leftZone,
                GridVertices = vertices,
                IsClosedLoop = isClosed
            });
        }

        // Pass A: Trace all open arcs starting at junction vertices.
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

                    var eid = UndirectedEdgeId(vx, vy, dir);
                    if (edgeVisited[eid])
                        continue;

                    TraceArc(vx, vy, dir, r, l, startsAtJunction: true);
                }
            }
        }

        // Pass B: Trace all remaining closed-loop arcs (no junction vertices).
        for (var vy = 0; vy < vh; vy++)
        {
            for (var vx = 0; vx < vw; vx++)
            {
                for (var dir = 0; dir < 4; dir++)
                {
                    if (!IsBoundaryEdge(vx, vy, dir, out var r, out var l))
                        continue;

                    var eid = UndirectedEdgeId(vx, vy, dir);
                    if (edgeVisited[eid])
                        continue;

                    TraceArc(vx, vy, dir, r, l, startsAtJunction: false);
                }
            }
        }

        // 3. Convert each arc to canonical GridMapUnits coordinates, smoothing shared internal water arcs
        //    and simplifying coastline arcs while pinning junction endpoints.
        var coastTolerance = Math.Max(0.0, simplifyTolerance);
        var internalTolerance = Math.Max(0.25 * unitsPerCell, Math.Min(coastTolerance, 0.75 * unitsPerCell));

        foreach (var arc in arcs)
        {
            var isWaterWaterBorder = (arc.RightZone > 0 || arc.RightZone == -2) &&
                                     (arc.LeftZone > 0 || arc.LeftZone == -2);
            var raw = CollapseCollinear(arc.GridVertices, unitsPerCell);

            if (isWaterWaterBorder && !arc.IsClosedLoop && internalSmoothingIterations > 0 && raw.Length >= 3)
            {
                var smoothed = ChaikinSmoothPinned(raw, internalSmoothingIterations);
                arc.Coordinates = SimplifyPinnedPolyline(smoothed, internalTolerance);
            }
            else if (arc.IsClosedLoop)
            {
                arc.Coordinates = coastTolerance > 0
                    ? SimplifyClosedRing(raw, coastTolerance)
                    : raw;
            }
            else
            {
                arc.Coordinates = coastTolerance > 0
                    ? SimplifyPinnedPolyline(raw, coastTolerance)
                    : raw;
            }
        }

        // 4. Collect directed half-edges per maritime zone (zone always on the RIGHT side).
        var zoneEdges = new Dictionary<int, List<DirectedHalfEdge>>();

        void AddHalfEdge(int zoneId, int arcIndex, bool forward, List<GridVertex> gv)
        {
            if (zoneId <= 0)
                return;

            if (!zoneEdges.TryGetValue(zoneId, out var list))
            {
                list = [];
                zoneEdges[zoneId] = list;
            }

            if (forward)
            {
                var initDir = DirectionBetween(gv[0], gv[1]);
                var finalDir = DirectionBetween(gv[^2], gv[^1]);
                list.Add(new DirectedHalfEdge(arcIndex, true, gv[0], gv[^1], initDir, finalDir));
            }
            else
            {
                var initDir = DirectionBetween(gv[^1], gv[^2]);
                var finalDir = DirectionBetween(gv[1], gv[0]);
                list.Add(new DirectedHalfEdge(arcIndex, false, gv[^1], gv[0], initDir, finalDir));
            }
        }

        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if (arc.RightZone > 0)
                AddHalfEdge(arc.RightZone, i, forward: true, arc.GridVertices);
            if (arc.LeftZone > 0)
                AddHalfEdge(arc.LeftZone, i, forward: false, arc.GridVertices);
        }

        // 5. Stitch each zone's directed half-edges into simple closed rings and build valid NTS Polygons.
        var geometries = new Dictionary<int, Geometry>(zoneEdges.Count);

        foreach (var (zoneId, edges) in zoneEdges)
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
                        // Check if another unused edge leaves the start vertex along a tighter turn?
                        // Wait: if we returned to edges[i].Start AND edges[i] was the tightest turn, close the ring.
                        // Using right-most turn at EVERY vertex (including start) guarantees minimal simple cycles!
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

            var polygon = AssembleZoneGeometry(shells, holes, geometryFactory, out var repaired);
            if (repaired)
                anyRepaired = true;

            if (polygon is not null && !polygon.IsEmpty)
                geometries[zoneId] = polygon;
        }

        return geometries;
    }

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
            if (used[cand])
                continue;
            if (TurnRankRightMost(incomingDir, edges[cand].InitialDir) < closingRank)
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

    private static int TurnRankRightMost(int incomingDir, int outgoingDir)
    {
        // Order: right (+1), straight (0), left (+3), back (+2).
        var delta = (outgoingDir - incomingDir) & 3;
        return delta switch
        {
            1 => 0,
            0 => 1,
            3 => 2,
            _ => 3
        };
    }

    private static int DirectionBetween(GridVertex a, GridVertex b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (dx > 0) return 0; // East
        if (dy > 0) return 1; // South
        if (dx < 0) return 2; // West
        return 3; // North
    }

    private static Geometry? AssembleZoneGeometry(
        List<(LinearRing Ring, double Area, Envelope Env)> shells,
        List<(LinearRing Ring, double Area, Envelope Env)> holes,
        GeometryFactory factory,
        out bool repaired)
    {
        repaired = false;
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
                if (shells[s].Area <= hole.Area)
                    continue;
                if (!shells[s].Env.Covers(hole.Env))
                    continue;

                var location = SimplePointInAreaLocator.Locate(probe, shellPolygons[s]);
                if (location == Location.Interior)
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
                repaired = true;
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
            repaired = true;
            var fixedMulti = multi.Buffer(0);
            var validPolys = ExtractPolygons(fixedMulti).Where(p => !p.IsEmpty && p.Area > 1e-9).ToArray();
            if (validPolys.Length == 0)
                return null;
            return validPolys.Length == 1 ? validPolys[0] : factory.CreateMultiPolygon(validPolys);
        }

        return multi;
    }

    private static IEnumerable<Polygon> ExtractPolygons(Geometry geometry) => geometry switch
    {
        Polygon polygon => [polygon],
        MultiPolygon multiPolygon => multiPolygon.Geometries.OfType<Polygon>(),
        GeometryCollection collection => collection.Geometries.OfType<Polygon>(),
        _ => []
    };

    private static Coordinate[] CollapseCollinear(List<GridVertex> vertices, double unitsPerCell)
    {
        if (vertices.Count <= 2)
            return vertices.Select(v => new Coordinate(v.X * unitsPerCell, v.Y * unitsPerCell)).ToArray();

        var result = new List<Coordinate>(vertices.Count)
        {
            new(vertices[0].X * unitsPerCell, vertices[0].Y * unitsPerCell)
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

            result.Add(new Coordinate(curr.X * unitsPerCell, curr.Y * unitsPerCell));
        }

        result.Add(new Coordinate(vertices[^1].X * unitsPerCell, vertices[^1].Y * unitsPerCell));
        return result.ToArray();
    }

    private static Coordinate[] ChaikinSmoothPinned(Coordinate[] points, int iterations)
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

    private static Coordinate[] SimplifyPinnedPolyline(Coordinate[] points, double tolerance)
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

        // Split closed ring at farthest vertex from index 0, simplify both halves, and recombine.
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

        if (combined.Count < 4)
            return ring;

        return combined.ToArray();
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
        var projX = a.X + t * dx;
        var projY = a.Y + t * dy;
        var ex = p.X - projX;
        var ey = p.Y - projY;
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
