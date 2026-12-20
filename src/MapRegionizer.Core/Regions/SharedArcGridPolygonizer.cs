using NetTopologySuite.Algorithm.Locate;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Valid;

namespace MapRegionizer.Core.Regions;

/// <summary>
/// Converts a 2D integer region-label raster into topologically consistent vector polygons in canonical
/// <c>GridMapUnits</c> by extracting maximal shared boundary arcs between junction vertices, smoothing or snapping
/// each arc exactly once, and assembling polygons from matching forward/reverse arc coordinates with per-arc
/// graduated validation fallback that preserves river-locked arcs.
/// </summary>
internal static class SharedArcGridPolygonizer
{
    internal sealed class TracedArc
    {
        public required int RightLabel { get; init; }
        public required int LeftLabel { get; init; }
        public required List<GridVertex> GridVertices { get; init; }
        public required bool IsClosedLoop { get; init; }
        public bool IsRiverLocked { get; set; }
        public Coordinate[] Coordinates { get; set; } = [];
    }

    internal sealed class ArcGeometryPlan
    {
        public required bool IsRiverLocked { get; init; }
        /// <summary>
        /// Number of leading entries in <see cref="Levels"/> that keep the river-locked portions intact.
        /// </summary>
        public int RiverPreservingLevelCount { get; init; }
        /// <summary>
        /// Ordered degradation levels from preferred (index 0) to safest topological fallback.
        /// </summary>
        public required Coordinate[][] Levels { get; init; }
    }

    internal readonly record struct GridVertex(int X, int Y);

    private readonly record struct DirectedHalfEdge(
        int ArcIndex,
        bool Forward,
        GridVertex Start,
        GridVertex End,
        int InitialDir,
        int FinalDir);

    public delegate ArcGeometryPlan?[] ArcPlanBuilderDelegate(
        IReadOnlyList<TracedArc> arcs,
        double originXMapUnits,
        double originYMapUnits,
        double unitsPerCell,
        int internalSmoothingIterations,
        double internalTolerance);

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
        ArcPlanBuilderDelegate? customArcPlanner = null)
    {
        var arcs = TraceArcs(width, height, labels);
        if (arcs.Count == 0)
            return [];

        var internalTolerance = Math.Max(0.18 * unitsPerCell, Math.Min(Math.Max(0.0, simplifyTolerance), 0.5 * unitsPerCell));
        var outerTolerance = Math.Max(0.0, simplifyTolerance);

        var rawCoordsByArc = new Coordinate[arcs.Count][];
        var arcLevels = new Coordinate[arcs.Count][][];
        var riverPreservingLevels = new int[arcs.Count];
        var arcLevelIndex = new int[arcs.Count];

        var customPlans = customArcPlanner?.Invoke(
            arcs,
            originXMapUnits,
            originYMapUnits,
            unitsPerCell,
            internalSmoothingIterations,
            internalTolerance);

        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            var gridCoords = GridVerticesToCoordinates(arc.GridVertices, originXMapUnits, originYMapUnits, unitsPerCell);
            var rawCollapsed = CollapseCollinearCoordinates(gridCoords);
            rawCoordsByArc[i] = rawCollapsed;

            var isInterior = arc.RightLabel > 0 && arc.LeftLabel > 0;
            var customPlan = customPlans is not null && i < customPlans.Length ? customPlans[i] : null;
            if (isInterior && !arc.IsClosedLoop && customPlan is { Levels.Length: > 0 })
            {
                arc.IsRiverLocked = customPlan.IsRiverLocked;
                riverPreservingLevels[i] = customPlan.RiverPreservingLevelCount;
                arcLevels[i] = customPlan.Levels;
            }
            else if (isInterior && !arc.IsClosedLoop && internalSmoothingIterations > 0 && gridCoords.Length >= 3)
            {
                arc.IsRiverLocked = false;
                riverPreservingLevels[i] = 0;
                arcLevels[i] = BuildStandardInteriorLevels(gridCoords, internalSmoothingIterations, internalTolerance);
            }
            else if (arc.IsClosedLoop)
            {
                arc.IsRiverLocked = false;
                riverPreservingLevels[i] = 0;
                var simplified = outerTolerance > 0 ? SimplifyClosedRing(rawCollapsed, outerTolerance) : rawCollapsed;
                arcLevels[i] = ReferenceEquals(simplified, rawCollapsed) ? [rawCollapsed] : [simplified, rawCollapsed];
            }
            else
            {
                arc.IsRiverLocked = false;
                riverPreservingLevels[i] = 0;
                var simplified = outerTolerance > 0 ? SimplifyPinnedPolyline(rawCollapsed, outerTolerance) : rawCollapsed;
                arcLevels[i] = ReferenceEquals(simplified, rawCollapsed) ? [rawCollapsed] : [simplified, rawCollapsed];
            }

            arc.Coordinates = arcLevels[i][0];
        }

        var labelEdges = BuildLabelHalfEdges(arcs);
        var geometries = new Dictionary<int, Geometry>(labelEdges.Count);
        var invalidLabels = new Dictionary<int, Coordinate?>();

        foreach (var (label, edges) in labelEdges)
        {
            var geom = AssembleLabelGeometry(arcs, edges, geometryFactory, out var hadInvalid, out var errorCoord);
            if (geom is not null && !geom.IsEmpty)
                geometries[label] = geom;
            if (hadInvalid)
                invalidLabels[label] = errorCoord;
        }

        if (invalidLabels.Count == 0)
            return geometries;

        // Per-arc graduated repair: downgrade only the specific conflicting arc(s) around each invalid label,
        // preserving non-conflicting smoothed arcs and river-locked arcs whenever possible.
        var incidentArcsByLabel = new Dictionary<int, int[]>(labelEdges.Count);
        foreach (var (label, edges) in labelEdges)
        {
            var set = new HashSet<int>();
            foreach (var edge in edges)
                set.Add(edge.ArcIndex);
            var ordered = set.ToArray();
            Array.Sort(ordered);
            incidentArcsByLabel[label] = ordered;
        }

        var maxSteps = 0;
        for (var i = 0; i < arcs.Count; i++)
            maxSteps += Math.Max(0, arcLevels[i].Length - 1);

        var step = 0;
        while (invalidLabels.Count > 0 && step < maxSteps)
        {
            var snapshot = invalidLabels.Keys.OrderBy(id => id).ToArray();
            var progressed = false;

            foreach (var label in snapshot)
            {
                if (!invalidLabels.TryGetValue(label, out var errorCoord))
                    continue;

                // Re-check label because fixing a neighboring label on this pass may have resolved it.
                var refreshed = AssembleLabelGeometry(arcs, labelEdges[label], geometryFactory, out var stillInvalid, out var freshErrorCoord);
                if (refreshed is not null && !refreshed.IsEmpty)
                    geometries[label] = refreshed;
                else
                    geometries.Remove(label);

                if (!stillInvalid)
                {
                    invalidLabels.Remove(label);
                    continue;
                }

                errorCoord = freshErrorCoord ?? errorCoord;
                var chosenArc = ChooseConflictingArcToDegrade(
                    incidentArcsByLabel[label],
                    arcs,
                    arcLevels,
                    arcLevelIndex,
                    riverPreservingLevels,
                    errorCoord,
                    unitsPerCell);

                if (chosenArc < 0)
                {
                    invalidLabels.Remove(label);
                    continue;
                }

                arcLevelIndex[chosenArc]++;
                arcs[chosenArc].Coordinates = arcLevels[chosenArc][arcLevelIndex[chosenArc]];
                step++;
                progressed = true;

                // Re-assemble both labels sharing the modified arc to stay strictly consistent.
                ReassembleLabelAfterArcChange(arcs[chosenArc].RightLabel, arcs, labelEdges, geometryFactory, geometries, invalidLabels);
                ReassembleLabelAfterArcChange(arcs[chosenArc].LeftLabel, arcs, labelEdges, geometryFactory, geometries, invalidLabels);
            }

            if (!progressed)
                break;
        }

        // Last-resort safety net: if any label remained invalid (e.g. due to a snapped river junction in a tight
        // pocket), revert all arcs touching the remaining invalid labels and their shared junctions to exact grid coordinates.
        if (invalidLabels.Count > 0)
        {
            var affectedJunctions = new HashSet<GridVertex>();
            var touchedLabels = new HashSet<int>();
            for (var i = 0; i < arcs.Count; i++)
            {
                var arc = arcs[i];
                if (!invalidLabels.ContainsKey(arc.RightLabel) && !invalidLabels.ContainsKey(arc.LeftLabel))
                    continue;

                affectedJunctions.Add(arc.GridVertices[0]);
                affectedJunctions.Add(arc.GridVertices[^1]);
            }

            for (var i = 0; i < arcs.Count; i++)
            {
                var arc = arcs[i];
                var touchesInvalid = invalidLabels.ContainsKey(arc.RightLabel) || invalidLabels.ContainsKey(arc.LeftLabel);
                var touchesJunction = affectedJunctions.Contains(arc.GridVertices[0]) || affectedJunctions.Contains(arc.GridVertices[^1]);
                if (!touchesInvalid && !touchesJunction)
                    continue;

                arc.Coordinates = rawCoordsByArc[i];
                arc.IsRiverLocked = false;
                if (arc.RightLabel > 0)
                    touchedLabels.Add(arc.RightLabel);
                if (arc.LeftLabel > 0)
                    touchedLabels.Add(arc.LeftLabel);
            }

            foreach (var label in touchedLabels.OrderBy(id => id))
            {
                var geom = AssembleLabelGeometry(arcs, labelEdges[label], geometryFactory, out _, out _);
                if (geom is not null && !geom.IsEmpty)
                    geometries[label] = geom;
                else
                    geometries.Remove(label);
            }
        }

        return geometries;
    }

    internal static Coordinate[] GridVerticesToCoordinates(
        List<GridVertex> vertices,
        double originXMapUnits,
        double originYMapUnits,
        double unitsPerCell)
    {
        var coords = new Coordinate[vertices.Count];
        for (var i = 0; i < vertices.Count; i++)
            coords[i] = new Coordinate(originXMapUnits + vertices[i].X * unitsPerCell, originYMapUnits + vertices[i].Y * unitsPerCell);
        return coords;
    }

    internal static Coordinate[][] BuildStandardInteriorLevels(
        Coordinate[] gridCoords,
        int internalSmoothingIterations,
        double internalTolerance)
    {
        var rawCollapsed = CollapseCollinearCoordinates(gridCoords);
        if (gridCoords.Length < 3 || internalSmoothingIterations <= 0)
            return [rawCollapsed];

        var levels = new List<Coordinate[]>(4);
        var chaikin = SimplifyPinnedPolyline(ChaikinSmoothPinned(gridCoords, internalSmoothingIterations), internalTolerance);
        levels.Add(chaikin);

        var lapGentle = SimplifyPinnedPolyline(LaplacianSmoothPinned(gridCoords, iterations: 2, alpha: 0.35), internalTolerance * 0.5);
        levels.Add(lapGentle);

        var lapMicro = SimplifyPinnedPolyline(LaplacianSmoothPinned(gridCoords, iterations: 1, alpha: 0.20), internalTolerance * 0.25);
        levels.Add(lapMicro);

        levels.Add(rawCollapsed);
        return levels.ToArray();
    }

    internal static Coordinate[] LaplacianSmoothPinned(Coordinate[] points, int iterations, double alpha)
    {
        if (points.Length < 3 || iterations <= 0 || alpha <= 0)
            return points;

        var current = new Coordinate[points.Length];
        for (var i = 0; i < points.Length; i++)
            current[i] = points[i].Copy();

        var next = new Coordinate[points.Length];
        for (var iter = 0; iter < iterations; iter++)
        {
            next[0] = current[0].Copy();
            next[^1] = current[^1].Copy();
            for (var i = 1; i < current.Length - 1; i++)
            {
                var avgX = 0.5 * (current[i - 1].X + current[i + 1].X);
                var avgY = 0.5 * (current[i - 1].Y + current[i + 1].Y);
                next[i] = new Coordinate(
                    current[i].X + alpha * (avgX - current[i].X),
                    current[i].Y + alpha * (avgY - current[i].Y));
            }

            (current, next) = (next, current);
        }

        return current;
    }

    internal static bool HasSelfIntersection(IReadOnlyList<Coordinate> coords)
    {
        var segCount = coords.Count - 1;
        if (segCount < 3)
            return false;

        for (var i = 0; i < segCount; i++)
        {
            var a = coords[i];
            var b = coords[i + 1];
            for (var j = i + 2; j < segCount; j++)
            {
                var c = coords[j];
                var d = coords[j + 1];
                if (i == 0 && j == segCount - 1 && a.Equals2D(d, 1e-9))
                    continue;
                if (ProperOrInteriorSegmentsIntersect(a, b, c, d, allowSharedEndpoints: false))
                    return true;
            }
        }

        return false;
    }

    private static void ReassembleLabelAfterArcChange(
        int label,
        List<TracedArc> arcs,
        Dictionary<int, List<DirectedHalfEdge>> labelEdges,
        GeometryFactory geometryFactory,
        Dictionary<int, Geometry> geometries,
        Dictionary<int, Coordinate?> invalidLabels)
    {
        if (label <= 0 || !labelEdges.TryGetValue(label, out var edges))
            return;

        var geom = AssembleLabelGeometry(arcs, edges, geometryFactory, out var hadInvalid, out var errorCoord);
        if (geom is not null && !geom.IsEmpty)
            geometries[label] = geom;
        else
            geometries.Remove(label);

        if (hadInvalid)
            invalidLabels[label] = errorCoord;
        else
            invalidLabels.Remove(label);
    }

    private static int ChooseConflictingArcToDegrade(
        int[] incidentArcs,
        List<TracedArc> arcs,
        Coordinate[][][] arcLevels,
        int[] arcLevelIndex,
        int[] riverPreservingLevels,
        Coordinate? errorCoord,
        double unitsPerCell)
    {
        var upgradable = new List<int>(incidentArcs.Length);
        foreach (var arcIdx in incidentArcs)
        {
            if (arcLevelIndex[arcIdx] + 1 < arcLevels[arcIdx].Length)
                upgradable.Add(arcIdx);
        }

        if (upgradable.Count == 0)
            return -1;

        int PriorityOf(int arcIdx)
        {
            if (!arcs[arcIdx].IsRiverLocked)
                return 0;
            // Degrading only the land tail of a river-locked arc is preferred over weakening the river portion.
            return arcLevelIndex[arcIdx] + 1 < riverPreservingLevels[arcIdx] ? 1 : 2;
        }

        // 1. Self-intersecting arc is always directly responsible.
        var bestSelf = -1;
        var bestSelfPrio = int.MaxValue;
        foreach (var arcIdx in upgradable)
        {
            if (!HasSelfIntersection(arcs[arcIdx].Coordinates))
                continue;

            var prio = PriorityOf(arcIdx);
            if (prio < bestSelfPrio || (prio == bestSelfPrio && (bestSelf < 0 || arcIdx < bestSelf)))
            {
                bestSelfPrio = prio;
                bestSelf = arcIdx;
            }
        }

        if (bestSelf >= 0)
            return bestSelf;

        // 2. Use exact validation error coordinate from IsValidOp to localize the offending arc(s).
        if (errorCoord is not null)
        {
            var distances = new double[upgradable.Count];
            var minDist = double.PositiveInfinity;
            for (var i = 0; i < upgradable.Count; i++)
            {
                var d = Math.Sqrt(PointToPolylineDistSq(errorCoord, arcs[upgradable[i]].Coordinates));
                distances[i] = d;
                if (d < minDist)
                    minDist = d;
            }

            var radius = Math.Max(minDist * 1.5 + 1e-6, unitsPerCell * 0.85);
            var bestArc = -1;
            var bestPrio = int.MaxValue;
            var bestDist = double.PositiveInfinity;
            for (var i = 0; i < upgradable.Count; i++)
            {
                if (distances[i] > radius)
                    continue;

                var arcIdx = upgradable[i];
                var prio = PriorityOf(arcIdx);
                if (prio < bestPrio ||
                    (prio == bestPrio && (distances[i] < bestDist - 1e-9 ||
                    (Math.Abs(distances[i] - bestDist) <= 1e-9 && (bestArc < 0 || arcIdx < bestArc)))))
                {
                    bestPrio = prio;
                    bestDist = distances[i];
                    bestArc = arcIdx;
                }
            }

            if (bestArc >= 0)
                return bestArc;
        }

        // 3. Pairwise crossing check among incident arcs.
        var envelopes = new Envelope[incidentArcs.Length];
        for (var i = 0; i < incidentArcs.Length; i++)
        {
            var env = new Envelope();
            foreach (var c in arcs[incidentArcs[i]].Coordinates)
                env.ExpandToInclude(c);
            envelopes[i] = env;
        }

        var crossingCandidates = new HashSet<int>();
        for (var i = 0; i < incidentArcs.Length; i++)
        {
            for (var j = i + 1; j < incidentArcs.Length; j++)
            {
                if (!envelopes[i].Intersects(envelopes[j]))
                    continue;
                if (PolylinesCrossIgnoringSharedEndpoints(arcs[incidentArcs[i]].Coordinates, arcs[incidentArcs[j]].Coordinates))
                {
                    crossingCandidates.Add(incidentArcs[i]);
                    crossingCandidates.Add(incidentArcs[j]);
                }
            }
        }

        if (crossingCandidates.Count > 0)
        {
            var bestCross = -1;
            var bestCrossPrio = int.MaxValue;
            foreach (var arcIdx in upgradable)
            {
                if (!crossingCandidates.Contains(arcIdx))
                    continue;

                var prio = PriorityOf(arcIdx);
                if (prio < bestCrossPrio || (prio == bestCrossPrio && (bestCross < 0 || arcIdx < bestCross)))
                {
                    bestCrossPrio = prio;
                    bestCross = arcIdx;
                }
            }

            if (bestCross >= 0)
                return bestCross;
        }

        // 4. Deterministic fallback: degrade lowest-priority (non-river first) upgradable arc.
        var fallbackArc = upgradable[0];
        var fallbackPrio = PriorityOf(fallbackArc);
        for (var i = 1; i < upgradable.Count; i++)
        {
            var arcIdx = upgradable[i];
            var prio = PriorityOf(arcIdx);
            if (prio < fallbackPrio || (prio == fallbackPrio && arcIdx < fallbackArc))
            {
                fallbackPrio = prio;
                fallbackArc = arcIdx;
            }
        }

        return fallbackArc;
    }

    private static bool PolylinesCrossIgnoringSharedEndpoints(Coordinate[] a, Coordinate[] b)
    {
        for (var i = 0; i < a.Length - 1; i++)
        {
            var a0 = a[i];
            var a1 = a[i + 1];
            for (var j = 0; j < b.Length - 1; j++)
            {
                var b0 = b[j];
                var b1 = b[j + 1];
                if (ProperOrInteriorSegmentsIntersect(a0, a1, b0, b1, allowSharedEndpoints: true))
                    return true;
            }
        }

        return false;
    }

    private static bool ProperOrInteriorSegmentsIntersect(
        Coordinate a, Coordinate b,
        Coordinate c, Coordinate d,
        bool allowSharedEndpoints)
    {
        if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) - 1e-9 ||
            Math.Max(c.X, d.X) < Math.Min(a.X, b.X) - 1e-9 ||
            Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) - 1e-9 ||
            Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y) - 1e-9)
            return false;

        if (allowSharedEndpoints &&
            (a.Equals2D(c, 1e-9) || a.Equals2D(d, 1e-9) || b.Equals2D(c, 1e-9) || b.Equals2D(d, 1e-9)))
            return false;

        var d1 = Orient2D(c, d, a);
        var d2 = Orient2D(c, d, b);
        var d3 = Orient2D(a, b, c);
        var d4 = Orient2D(a, b, d);

        if (((d1 > 1e-12 && d2 < -1e-12) || (d1 < -1e-12 && d2 > 1e-12)) &&
            ((d3 > 1e-12 && d4 < -1e-12) || (d3 < -1e-12 && d4 > 1e-12)))
            return true;

        // Touching interior of another segment (T-junction) also invalidates polygon rings.
        if (Math.Abs(d1) <= 1e-12 && OnSegmentStrict(c, d, a)) return true;
        if (Math.Abs(d2) <= 1e-12 && OnSegmentStrict(c, d, b)) return true;
        if (Math.Abs(d3) <= 1e-12 && OnSegmentStrict(a, b, c)) return true;
        if (Math.Abs(d4) <= 1e-12 && OnSegmentStrict(a, b, d)) return true;

        return false;
    }

    private static double Orient2D(Coordinate a, Coordinate b, Coordinate p) =>
        (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    private static bool OnSegmentStrict(Coordinate a, Coordinate b, Coordinate p)
    {
        if (p.Equals2D(a, 1e-9) || p.Equals2D(b, 1e-9))
            return false;
        return p.X >= Math.Min(a.X, b.X) - 1e-9 && p.X <= Math.Max(a.X, b.X) + 1e-9 &&
               p.Y >= Math.Min(a.Y, b.Y) - 1e-9 && p.Y <= Math.Max(a.Y, b.Y) + 1e-9;
    }

    private static double PointToPolylineDistSq(Coordinate p, Coordinate[] line)
    {
        var best = double.PositiveInfinity;
        for (var i = 0; i < line.Length - 1; i++)
        {
            var d = PointToSegmentDistSq(p, line[i], line[i + 1]);
            if (d < best)
                best = d;
        }

        return best;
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

    private static Dictionary<int, List<DirectedHalfEdge>> BuildLabelHalfEdges(List<TracedArc> arcs)
    {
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

        return labelEdges;
    }

    private static Geometry? AssembleLabelGeometry(
        List<TracedArc> arcs,
        List<DirectedHalfEdge> edges,
        GeometryFactory geometryFactory,
        out bool hadInvalid,
        out Coordinate? errorCoordinate)
    {
        hadInvalid = false;
        errorCoordinate = null;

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
            return null;

        return AssembleGeometry(shells, holes, geometryFactory, out hadInvalid, out errorCoordinate);
    }

    private static Geometry? AssembleGeometry(
        List<(LinearRing Ring, double Area, Envelope Env)> shells,
        List<(LinearRing Ring, double Area, Envelope Env)> holes,
        GeometryFactory factory,
        out bool hadInvalid,
        out Coordinate? errorCoordinate)
    {
        hadInvalid = false;
        errorCoordinate = null;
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
            var validator = new IsValidOp(poly);
            if (!validator.IsValid)
            {
                hadInvalid = true;
                errorCoordinate ??= validator.ValidationError?.Coordinate?.Copy();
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
        var multiValidator = new IsValidOp(multi);
        if (!multiValidator.IsValid)
        {
            hadInvalid = true;
            errorCoordinate ??= multiValidator.ValidationError?.Coordinate?.Copy();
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

    internal static Coordinate[] CollapseCollinearCoordinates(Coordinate[] coords)
    {
        if (coords.Length <= 2)
            return coords;

        var result = new List<Coordinate>(coords.Length) { coords[0].Copy() };
        for (var i = 1; i < coords.Length - 1; i++)
        {
            var prev = result[^1];
            var curr = coords[i];
            var next = coords[i + 1];
            if (curr.Equals2D(prev, 1e-9))
                continue;

            var dx1 = curr.X - prev.X;
            var dy1 = curr.Y - prev.Y;
            var dx2 = next.X - curr.X;
            var dy2 = next.Y - curr.Y;
            if (Math.Abs(dx1 * dy2 - dy1 * dx2) <= 1e-9 * Math.Max(1.0, (dx1 * dx1 + dy1 * dy1) + (dx2 * dx2 + dy2 * dy2)))
                continue;

            result.Add(curr.Copy());
        }

        if (!result[^1].Equals2D(coords[^1], 1e-9))
            result.Add(coords[^1].Copy());
        if (result.Count < 2)
            return [coords[0].Copy(), coords[^1].Copy()];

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
