using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Extracts ordered plate boundary polylines via dual-edge crack tracing (wrap-aware across cylindrical X seams),
/// computes physically smoothed local tangents and normals, evaluates rigid-body Euler-pole or planar relative
/// velocities, classifies boundary regimes, estimates ridge-distance oceanic crust ages, and projects coherent
/// volcanic arc axes strictly onto overriding subduction plates.
/// </summary>
internal sealed class TectonicBoundaryGenerator
{
    private const double PassiveThreshold = 0.08;
    private const double TransformNormalCap = 0.22;
    private const double TransformShearRatio = 1.65;
    private const double PureShearDominanceRatio = 2.50;
    private const double ObliqueShearRatio = 0.65;
    private const double ObliqueMinShear = 0.15;
    private const double MaxOceanicAgeMa = 220.0;
    private const double MagmaGenerationDepthKm = 115.0;

    public TectonicBoundaryMap Generate(
        PlateDomainMap plateDomains,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(plateDomains);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(options);

        var width = plateDomains.Width;
        var height = plateDomains.Height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var domains = plateDomains.Domains.ToDictionary(d => d.Id);
        var minSegmentLength = Math.Max(1, options.MinBoundarySegmentLength);

        // 1. Extract directed dual boundary edges per unordered pair (PlateA < PlateB).
        //    Every edge is oriented so PlateA lies on the left and nAB = (-ty, +tx) points from PlateA toward PlateB.
        var edgesByPair = ExtractDirectedDualEdges(plateDomains, topology);
        if (edgesByPair.Count == 0)
            return new TectonicBoundaryMap(width, height, []);

        // 2. Trace ordered connected polylines, compute physically smoothed tangents/normals and kinematics,
        //    classify each edge, smooth isolated blips, split by mode, and merge short runs cleanly.
        var provisionalSegments = new List<ProvisionalSegment>();
        foreach (var pair in edgesByPair.Keys.OrderBy(p => p.A.Value).ThenBy(p => p.B.Value))
        {
            if (!domains.TryGetValue(pair.A, out var domainA) || !domains.TryGetValue(pair.B, out var domainB))
                continue;

            var chains = TraceOrderedChains(edgesByPair[pair]);
            var pairSegments = new List<ProvisionalSegment>();

            foreach (var chain in chains)
            {
                var evaluated = EvaluateChainEdges(
                    chain,
                    plateDomains,
                    architecture,
                    spatialContext,
                    topology,
                    rows,
                    domainA,
                    domainB,
                    options);

                SmoothChainModes(evaluated, chain.IsClosed);
                var runs = BuildContiguousRuns(evaluated, chain.IsClosed, minSegmentLength);
                foreach (var run in runs)
                    pairSegments.Add(BuildProvisionalSegment(pair, run));
            }

            if (pairSegments.Count > 1)
                pairSegments = MergeShortPairSegments(pairSegments, minSegmentLength, spatialContext, topology, rows, width, height);

            provisionalSegments.AddRange(pairSegments);
        }

        // 3. Compute oceanic crust age from actual Mid-Ocean Ridge segments (with medial-axis fallback).
        var oceanicAgeMa = ComputeOceanicAgeFromRidges(
            width,
            height,
            topology,
            rows,
            architecture,
            plateDomains,
            provisionalSegments);

        // 4. Finalize segments: compute oceanic ages, subduction polarity, slab dip, spreading rate,
        //    and overriding-plate volcanic arc axes.
        var finalized = new List<PlateBoundarySegment>(provisionalSegments.Count);
        var nextId = 1;
        foreach (var prov in provisionalSegments)
        {
            finalized.Add(FinalizeSegment(
                nextId++,
                prov,
                plateDomains,
                domains,
                topology,
                rows,
                oceanicAgeMa));
        }

        return new TectonicBoundaryMap(width, height, finalized);
    }

    private static Dictionary<PlatePair, List<DualEdge>> ExtractDirectedDualEdges(
        PlateDomainMap plateDomains,
        IGridTopology topology)
    {
        var width = plateDomains.Width;
        var height = plateDomains.Height;
        var wrapsX = topology is CylindricalXTopology;
        var result = new Dictionary<PlatePair, List<DualEdge>>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = new GridPoint(x, y);
                var plateP = plateDomains.GetPlate(p);

                // Horizontal neighbor (East): shared vertical dual crack at vx = NormVx(x + 1), rows [y, y + 1].
                if (topology.TryResolve(p, 1, 0, out var right))
                {
                    var plateRight = plateDomains.GetPlate(right);
                    if (plateP != plateRight)
                    {
                        var vx = NormalizeVertexX(x + 1, width, wrapsX);
                        if (plateP.Value < plateRight.Value)
                        {
                            // PlateA West, PlateB East => nAB = (+1, 0) => tangent = (0, -1) North: (vx, y + 1) -> (vx, y).
                            AddEdge(
                                new PlatePair(plateP, plateRight),
                                new DualEdge(new GridPoint(vx, y + 1), new GridPoint(vx, y), 0, -1, p, right));
                        }
                        else
                        {
                            // PlateA East, PlateB West => nAB = (-1, 0) => tangent = (0, +1) South: (vx, y) -> (vx, y + 1).
                            AddEdge(
                                new PlatePair(plateRight, plateP),
                                new DualEdge(new GridPoint(vx, y), new GridPoint(vx, y + 1), 0, 1, right, p));
                        }
                    }
                }

                // Vertical neighbor (South): shared horizontal dual crack at vy = y + 1, columns [x, NormVx(x + 1)].
                if (topology.TryResolve(p, 0, 1, out var down))
                {
                    var plateDown = plateDomains.GetPlate(down);
                    if (plateP != plateDown)
                    {
                        var vxLeft = x;
                        var vxRight = NormalizeVertexX(x + 1, width, wrapsX);
                        var vy = y + 1;
                        if (plateP.Value < plateDown.Value)
                        {
                            // PlateA North, PlateB South => nAB = (0, +1) => tangent = (+1, 0) East: (vxLeft, vy) -> (vxRight, vy).
                            AddEdge(
                                new PlatePair(plateP, plateDown),
                                new DualEdge(new GridPoint(vxLeft, vy), new GridPoint(vxRight, vy), 1, 0, p, down));
                        }
                        else
                        {
                            // PlateA South, PlateB North => nAB = (0, -1) => tangent = (-1, 0) West: (vxRight, vy) -> (vxLeft, vy).
                            AddEdge(
                                new PlatePair(plateDown, plateP),
                                new DualEdge(new GridPoint(vxRight, vy), new GridPoint(vxLeft, vy), -1, 0, down, p));
                        }
                    }
                }
            }
        }

        return result;

        void AddEdge(PlatePair pair, DualEdge edge)
        {
            if (!result.TryGetValue(pair, out var list))
            {
                list = [];
                result[pair] = list;
            }

            list.Add(edge);
        }
    }

    private static List<TracedChain> TraceOrderedChains(List<DualEdge> edges)
    {
        // Deterministic ordering of edges by start vertex then direction so tracing is 100% reproducible.
        edges.Sort((a, b) =>
        {
            var cmp = a.FromVertex.Y.CompareTo(b.FromVertex.Y);
            if (cmp != 0) return cmp;
            cmp = a.FromVertex.X.CompareTo(b.FromVertex.X);
            if (cmp != 0) return cmp;
            cmp = a.StepDy.CompareTo(b.StepDy);
            return cmp != 0 ? cmp : a.StepDx.CompareTo(b.StepDx);
        });

        var outgoing = new Dictionary<GridPoint, List<int>>(edges.Count);
        var inDegree = new Dictionary<GridPoint, int>(edges.Count);
        for (var i = 0; i < edges.Count; i++)
        {
            var edge = edges[i];
            if (!outgoing.TryGetValue(edge.FromVertex, out var list))
            {
                list = [];
                outgoing[edge.FromVertex] = list;
            }

            list.Add(i);
            inDegree[edge.ToVertex] = inDegree.GetValueOrDefault(edge.ToVertex) + 1;
        }

        var used = new bool[edges.Count];
        var chains = new List<TracedChain>();

        // Pass 1: start open chains from vertices with outDegree > inDegree (true open endpoints).
        var orderedVertices = outgoing.Keys
            .OrderBy(v => v.Y)
            .ThenBy(v => v.X)
            .ToArray();

        foreach (var startVertex in orderedVertices)
        {
            var outList = outgoing[startVertex];
            if (outList.Count <= inDegree.GetValueOrDefault(startVertex))
                continue;

            foreach (var startEdgeIndex in outList)
            {
                if (used[startEdgeIndex])
                    continue;

                chains.Add(TraceSingleChain(startEdgeIndex, edges, outgoing, used));
            }
        }

        // Pass 2: remaining unused edges form closed loops (or residual saddle cycles).
        for (var i = 0; i < edges.Count; i++)
        {
            if (used[i])
                continue;

            chains.Add(TraceSingleChain(i, edges, outgoing, used));
        }

        return chains;
    }

    private static TracedChain TraceSingleChain(
        int startEdgeIndex,
        List<DualEdge> edges,
        Dictionary<GridPoint, List<int>> outgoing,
        bool[] used)
    {
        var chainEdges = new List<DualEdge>();
        var currentEdgeIndex = startEdgeIndex;
        var startVertex = edges[startEdgeIndex].FromVertex;

        while (currentEdgeIndex >= 0 && !used[currentEdgeIndex])
        {
            used[currentEdgeIndex] = true;
            var edge = edges[currentEdgeIndex];
            chainEdges.Add(edge);

            var nextVertex = edge.ToVertex;
            if (!outgoing.TryGetValue(nextVertex, out var candidates))
                break;

            currentEdgeIndex = ChooseNextEdge(edge, candidates, edges, used);
        }

        var isClosed = chainEdges.Count >= 4 && chainEdges[^1].ToVertex == startVertex;
        return new TracedChain(chainEdges, isClosed);
    }

    private static int ChooseNextEdge(DualEdge incoming, List<int> candidates, List<DualEdge> edges, bool[] used)
    {
        // At a 2x2 checkerboard saddle (2 incoming, 2 outgoing), turning left (into PlateA) keeps
        // PlateA contiguous without crossing; otherwise take the sole unused outgoing edge.
        var bestIndex = -1;
        var bestTurnPriority = int.MaxValue;

        foreach (var idx in candidates)
        {
            if (used[idx])
                continue;

            var next = edges[idx];
            // Cross product of incoming (tx, ty) with outgoing (nx, ny) in screen coords (+X East, +Y South):
            // tx*ny - ty*nx < 0 means left turn (toward PlateA); == 0 straight; > 0 right turn.
            var cross = incoming.StepDx * next.StepDy - incoming.StepDy * next.StepDx;
            var priority = cross < 0 ? 0 : cross == 0 ? 1 : 2;
            if (priority < bestTurnPriority)
            {
                bestTurnPriority = priority;
                bestIndex = idx;
            }
        }

        return bestIndex;
    }

    private static EvaluatedEdge[] EvaluateChainEdges(
        TracedChain chain,
        PlateDomainMap plateDomains,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        PlateDomain domainA,
        PlateDomain domainB,
        TectonicPlateGenerationOptions options)
    {
        var width = plateDomains.Width;
        var height = plateDomains.Height;
        var count = chain.Edges.Count;
        var evaluated = new EvaluatedEdge[count];

        var stepDxKm = new double[count];
        var stepDyKm = new double[count];
        for (var i = 0; i < count; i++)
        {
            var e = chain.Edges[i];
            if (e.StepDy == 0)
            {
                var avgStepX = 0.5 * (rows[e.CellA.Y].StepXKm + rows[e.CellB.Y].StepXKm);
                stepDxKm[i] = e.StepDx * avgStepX;
                stepDyKm[i] = 0.0;
            }
            else
            {
                stepDxKm[i] = 0.0;
                stepDyKm[i] = e.StepDy * rows[e.CellA.Y].StepYKm;
            }
        }

        // Odd triangular half-window annihilates 100% of alternating N/E staircase bias on 45° boundaries:
        // sum of weights on even offsets strictly equals sum of weights on odd offsets.
        var halfWindow = count >= 11 ? 5 : count >= 7 ? 3 : count >= 3 ? 1 : 0;
        var windowLen = Math.Min(count, 2 * halfWindow + 1);

        for (var i = 0; i < count; i++)
        {
            var txKm = 0.0;
            var tyKm = 0.0;

            if (halfWindow == 0)
            {
                txKm = stepDxKm[i];
                tyKm = stepDyKm[i];
            }
            else if (chain.IsClosed)
            {
                for (var r = -halfWindow; r <= halfWindow; r++)
                {
                    var w = halfWindow + 1 - Math.Abs(r);
                    var idx = ((i + r) % count + count) % count;
                    txKm += stepDxKm[idx] * w;
                    tyKm += stepDyKm[idx] * w;
                }
            }
            else
            {
                // Shift window inside [0, count - 1] instead of duplicating endpoints so open-chain endpoints
                // keep the exact same odd-window symmetry on diagonal boundaries.
                var center = Math.Clamp(i, halfWindow, Math.Max(halfWindow, count - 1 - halfWindow));
                var start = Math.Max(0, center - halfWindow);
                var end = Math.Min(count - 1, start + windowLen - 1);
                var mid = 0.5 * (start + end);
                var maxOffset = Math.Max(1.0, 0.5 * (end - start) + 1.0);
                for (var idx = start; idx <= end; idx++)
                {
                    var w = maxOffset - Math.Abs(idx - mid);
                    txKm += stepDxKm[idx] * w;
                    tyKm += stepDyKm[idx] * w;
                }
            }

            var tLen = Math.Sqrt(txKm * txKm + tyKm * tyKm);
            var tx = tLen <= 1e-9 ? chain.Edges[i].StepDx : txKm / tLen;
            var ty = tLen <= 1e-9 ? chain.Edges[i].StepDy : tyKm / tLen;

            // Physical outward normal pointing from PlateA toward PlateB in (+X East, +Y South) coordinates.
            var nx = -ty;
            var ny = tx;

            var edge = chain.Edges[i];
            var mx = edge.CellA.X + 0.5 * GridTopologyMath.WrappedDeltaX(topology, edge.CellB.X - edge.CellA.X);
            var my = 0.5 * (edge.CellA.Y + edge.CellB.Y);

            var vA = TectonicSpatialMath.EvaluatePlateVelocity(domainA, spatialContext, width, height, mx, my, options.UseSphericalKinematics);
            var vB = TectonicSpatialMath.EvaluatePlateVelocity(domainB, spatialContext, width, height, mx, my, options.UseSphericalKinematics);
            var relX = vB.X - vA.X;
            var relY = vB.Y - vA.Y;

            var normalMotion = relX * nx + relY * ny;
            var tangentMotion = relX * tx + relY * ty;
            var convergence = normalMotion < 0.0 ? -normalMotion : 0.0;
            var divergence = normalMotion > 0.0 ? normalMotion : 0.0;
            var shear = Math.Abs(tangentMotion);
            var activity = Math.Max(Math.Max(convergence, divergence), shear * 0.85);

            var sideAOceanic = IsSideOceanic(edge.CellA, domainA.Id, -nx, -ny, plateDomains, architecture, topology, rows);
            var sideBOceanic = IsSideOceanic(edge.CellB, domainB.Id, nx, ny, plateDomains, architecture, topology, rows);
            var shelfAdjacent = architecture.GetBaseDomain(edge.CellA) is BaseCrustalDomainKind.ContinentalShelf or BaseCrustalDomainKind.ContinentalSlope
                || architecture.GetBaseDomain(edge.CellB) is BaseCrustalDomainKind.ContinentalShelf or BaseCrustalDomainKind.ContinentalSlope;

            var mode = ClassifyBoundaryMode(sideAOceanic, sideBOceanic, shelfAdjacent, convergence, divergence, shear);

            evaluated[i] = new EvaluatedEdge(
                edge,
                tx,
                ty,
                nx,
                ny,
                convergence,
                divergence,
                shear,
                activity,
                sideAOceanic,
                sideBOceanic,
                mode);
        }

        return evaluated;
    }

    private static bool IsSideOceanic(
        GridPoint cell,
        TectonicPlateId plateId,
        double inwardNx,
        double inwardNy,
        PlateDomainMap plateDomains,
        CrustalArchitectureMap architecture,
        IGridTopology topology,
        CellMetricRow[] rows)
    {
        var domain = architecture.GetBaseDomain(cell);
        if (domain is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin or BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.ContinentalShelf)
            return false;

        // Trenches sit along the outer edge of ContinentalSlope or nearby DeepOcean. Probe physically inward
        // along the overriding/margin plate up to ~820 km: if this plate hosts the adjacent continental shelf
        // or landmass without crossing a plate boundary, this side is continental rather than oceanic.
        var startDistToLandKm = architecture.GetDistanceToLandKm(cell);
        if (domain == BaseCrustalDomainKind.DeepOcean && (!double.IsFinite(startDistToLandKm) || startDistToLandKm > 820.0))
            return true;

        var localStepKm = Math.Max(1.0, Math.Min(rows[cell.Y].StepXKm, rows[cell.Y].StepYKm));
        var maxSteps = Math.Clamp((int)Math.Ceiling(820.0 / localStepKm), 4, 16);
        var prevDistToLandKm = startDistToLandKm;

        for (var step = 1; step <= maxSteps; step++)
        {
            var dx = (int)Math.Round(inwardNx * step);
            var dy = (int)Math.Round(inwardNy * step);
            if (dx == 0 && dy == 0)
                continue;
            if (!topology.TryResolve(cell, dx, dy, out var probe))
                break;
            if (plateDomains.GetPlate(probe) != plateId)
                break;

            var probeDomain = architecture.GetBaseDomain(probe);
            if (probeDomain is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin or BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.ContinentalShelf)
                return false;

            var probeDistToLandKm = architecture.GetDistanceToLandKm(probe);
            if (probeDomain == BaseCrustalDomainKind.DeepOcean &&
                double.IsFinite(probeDistToLandKm) &&
                probeDistToLandKm > 820.0 &&
                probeDistToLandKm > prevDistToLandKm + localStepKm * 0.25)
            {
                return true;
            }

            if (double.IsFinite(probeDistToLandKm))
                prevDistToLandKm = probeDistToLandKm;
        }

        return true;
    }

    private static BoundaryMode ClassifyBoundaryMode(
        bool oceanicA,
        bool oceanicB,
        bool shelfAdjacent,
        double convergence,
        double divergence,
        double shear)
    {
        var strongestNormal = Math.Max(convergence, divergence);

        if (strongestNormal < PassiveThreshold && shear < PassiveThreshold)
            return oceanicA != oceanicB || shelfAdjacent
                ? BoundaryMode.PassiveMargin
                : BoundaryMode.DiffuseIntraplateBoundary;

        if ((shear > strongestNormal * TransformShearRatio && strongestNormal < TransformNormalCap) ||
            shear > strongestNormal * PureShearDominanceRatio)
        {
            return BoundaryMode.PureTransform;
        }

        if (convergence >= divergence)
        {
            var hasObliqueShear = shear >= convergence * ObliqueShearRatio && shear >= ObliqueMinShear;
            if (oceanicA && oceanicB)
                return hasObliqueShear ? BoundaryMode.ObliqueSubduction : BoundaryMode.OceanOceanSubduction;
            if (oceanicA || oceanicB)
                return hasObliqueShear ? BoundaryMode.ObliqueSubduction : BoundaryMode.OceanContinentSubduction;

            return hasObliqueShear ? BoundaryMode.Transpression : BoundaryMode.ContinentContinentCollision;
        }

        // Divergent regime: every divergent oceanic-oceanic plate boundary is a Mid-Ocean Ridge.
        if (oceanicA && oceanicB)
            return BoundaryMode.MidOceanRidge;

        var hasObliqueExtension = shear >= divergence * ObliqueShearRatio && shear >= ObliqueMinShear;
        return hasObliqueExtension ? BoundaryMode.Transtension : BoundaryMode.ContinentalRift;
    }

    private static void SmoothChainModes(EvaluatedEdge[] edges, bool isClosed)
    {
        var count = edges.Length;
        if (count < 3)
            return;

        var smoothed = new BoundaryMode[count];
        for (var i = 0; i < count; i++)
            smoothed[i] = edges[i].Mode;

        // Remove 1-edge isolated blips flanked by identical modes.
        for (var i = 0; i < count; i++)
        {
            var prevIdx = isClosed ? (i - 1 + count) % count : Math.Max(0, i - 1);
            var nextIdx = isClosed ? (i + 1) % count : Math.Min(count - 1, i + 1);
            if (prevIdx == i || nextIdx == i)
                continue;

            if (edges[prevIdx].Mode == edges[nextIdx].Mode && edges[i].Mode != edges[prevIdx].Mode)
                smoothed[i] = edges[prevIdx].Mode;
        }

        for (var i = 0; i < count; i++)
            edges[i] = edges[i] with { Mode = smoothed[i] };
    }

    private static List<List<EvaluatedEdge>> BuildContiguousRuns(
        EvaluatedEdge[] edges,
        bool isClosed,
        int minSegmentLength)
    {
        var runs = new List<List<EvaluatedEdge>>();
        var current = new List<EvaluatedEdge> { edges[0] };
        for (var i = 1; i < edges.Length; i++)
        {
            if (edges[i].Mode == current[0].Mode)
            {
                current.Add(edges[i]);
            }
            else
            {
                runs.Add(current);
                current = [edges[i]];
            }
        }

        runs.Add(current);

        // Wrap closed loop if first and last runs share the same mode.
        if (isClosed && runs.Count > 1 && runs[0][0].Mode == runs[^1][0].Mode)
        {
            runs[^1].AddRange(runs[0]);
            runs.RemoveAt(0);
        }

        // Merge short runs strictly into adjacent runs along the ordered polyline so point ordering stays intact.
        while (runs.Count > 1)
        {
            var shortestIdx = -1;
            var shortestLen = int.MaxValue;
            for (var i = 0; i < runs.Count; i++)
            {
                if (runs[i].Count < minSegmentLength && runs[i].Count < shortestLen)
                {
                    shortestLen = runs[i].Count;
                    shortestIdx = i;
                }
            }

            if (shortestIdx < 0)
                break;

            var prevIdx = shortestIdx > 0 ? shortestIdx - 1 : isClosed ? runs.Count - 1 : -1;
            var nextIdx = shortestIdx < runs.Count - 1 ? shortestIdx + 1 : isClosed ? 0 : -1;
            if (prevIdx == nextIdx)
                nextIdx = -1;

            var shortKind = ToSegmentKind(runs[shortestIdx][0].Mode);
            int targetIdx;
            if (prevIdx < 0)
            {
                targetIdx = nextIdx;
            }
            else if (nextIdx < 0)
            {
                targetIdx = prevIdx;
            }
            else
            {
                var prevSameKind = ToSegmentKind(runs[prevIdx][0].Mode) == shortKind;
                var nextSameKind = ToSegmentKind(runs[nextIdx][0].Mode) == shortKind;
                if (prevSameKind != nextSameKind)
                    targetIdx = prevSameKind ? prevIdx : nextIdx;
                else
                    targetIdx = runs[prevIdx].Count >= runs[nextIdx].Count ? prevIdx : nextIdx;
            }

            if (targetIdx == prevIdx)
            {
                runs[prevIdx].AddRange(runs[shortestIdx]);
            }
            else
            {
                runs[targetIdx].InsertRange(0, runs[shortestIdx]);
            }

            runs.RemoveAt(shortestIdx);
        }

        return runs;
    }

    private static ProvisionalSegment BuildProvisionalSegment(PlatePair pair, List<EvaluatedEdge> edges)
    {
        var count = edges.Count;
        var modeCounts = new Dictionary<BoundaryMode, int>();
        var convSum = 0.0;
        var divSum = 0.0;
        var shearSum = 0.0;
        var actSum = 0.0;
        var oceanicACount = 0;
        var oceanicBCount = 0;

        foreach (var e in edges)
        {
            modeCounts[e.Mode] = modeCounts.GetValueOrDefault(e.Mode) + 1;
            convSum += e.Convergence;
            divSum += e.Divergence;
            shearSum += e.Shear;
            actSum += e.Activity;
            if (e.SideAOceanic) oceanicACount++;
            if (e.SideBOceanic) oceanicBCount++;
        }

        var dominantMode = modeCounts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => (int)kv.Key)
            .First()
            .Key;

        return new ProvisionalSegment(
            pair,
            edges,
            dominantMode,
            convSum / count,
            divSum / count,
            shearSum / count,
            actSum / count,
            oceanicACount / (double)count,
            oceanicBCount / (double)count);
    }

    private static List<ProvisionalSegment> MergeShortPairSegments(
        List<ProvisionalSegment> pairSegments,
        int minSegmentLength,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height)
    {
        var longSegments = pairSegments.Where(s => s.Edges.Count >= minSegmentLength).ToList();
        var shortSegments = pairSegments.Where(s => s.Edges.Count < minSegmentLength).ToList();

        if (shortSegments.Count == 0)
            return pairSegments;

        if (longSegments.Count == 0)
        {
            var combinedEdges = pairSegments.SelectMany(s => s.Edges).ToList();
            return [BuildProvisionalSegment(pairSegments[0].Pair, combinedEdges)];
        }

        var mutableLong = longSegments
            .Select(s => new List<EvaluatedEdge>(s.Edges))
            .ToList();
        var longKinds = longSegments.Select(s => ToSegmentKind(s.Mode)).ToList();

        foreach (var shortSeg in shortSegments)
        {
            var shortKind = ToSegmentKind(shortSeg.Mode);
            var shortMid = shortSeg.Edges[shortSeg.Edges.Count / 2].Edge.CellA;
            var bestIdx = 0;
            var bestSameKind = false;
            var bestDist = double.PositiveInfinity;

            for (var i = 0; i < mutableLong.Count; i++)
            {
                var target = mutableLong[i];
                var dStart = TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, shortMid, target[0].Edge.CellA);
                var dEnd = TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, shortMid, target[^1].Edge.CellA);
                var dist = Math.Min(dStart, dEnd);
                var sameKind = longKinds[i] == shortKind;

                if (i == 0 ||
                    (sameKind && !bestSameKind) ||
                    (sameKind == bestSameKind && dist < bestDist))
                {
                    bestIdx = i;
                    bestSameKind = sameKind;
                    bestDist = dist;
                }
            }

            var targetList = mutableLong[bestIdx];
            var distToStart = TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, shortSeg.Edges[^1].Edge.CellA, targetList[0].Edge.CellA);
            var distToEnd = TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, shortSeg.Edges[0].Edge.CellA, targetList[^1].Edge.CellA);
            if (distToStart < distToEnd)
                targetList.InsertRange(0, shortSeg.Edges);
            else
                targetList.AddRange(shortSeg.Edges);
        }

        return mutableLong
            .Select(edges => BuildProvisionalSegment(pairSegments[0].Pair, edges))
            .ToList();
    }

    private static double[] ComputeOceanicAgeFromRidges(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        List<ProvisionalSegment> segments)
    {
        var length = width * height;
        var baseDomains = architecture.BaseDomainSpan;
        var ridgeMask = new bool[length];
        var trenchEdgeMask = new bool[length];
        var ridgeCount = 0;
        var spreadingRateSum = 0.0;
        var hasLongMor = segments.Any(s => s.Mode is BoundaryMode.MidOceanRidge or BoundaryMode.BackArcSpreading && s.Edges.Count >= 4);

        foreach (var seg in segments)
        {
            if (IsSubductionMode(seg.Mode))
            {
                foreach (var e in seg.Edges)
                {
                    trenchEdgeMask[e.Edge.CellA.Y * width + e.Edge.CellA.X] = true;
                    trenchEdgeMask[e.Edge.CellB.Y * width + e.Edge.CellB.X] = true;
                }

                continue;
            }

            if (seg.Mode is not (BoundaryMode.MidOceanRidge or BoundaryMode.BackArcSpreading))
                continue;
            if (hasLongMor && seg.Edges.Count < 4)
                continue;

            foreach (var e in seg.Edges)
            {
                var idxA = e.Edge.CellA.Y * width + e.Edge.CellA.X;
                var idxB = e.Edge.CellB.Y * width + e.Edge.CellB.X;
                if (!ridgeMask[idxA])
                {
                    ridgeMask[idxA] = true;
                    ridgeCount++;
                    spreadingRateSum += Math.Max(0.25, e.Divergence);
                }

                if (!ridgeMask[idxB])
                {
                    ridgeMask[idxB] = true;
                    ridgeCount++;
                    spreadingRateSum += Math.Max(0.25, e.Divergence);
                }
            }
        }

        // Fallback when a tiny or purely convergent map has no MOR segments: seed from ocean medial axis peaks.
        if (ridgeCount == 0)
        {
            var medial = architecture.OceanMedialAxisScoreSpan;
            for (var i = 0; i < length; i++)
            {
                var dom = (BaseCrustalDomainKind)baseDomains[i];
                if (dom is BaseCrustalDomainKind.DeepOcean or BaseCrustalDomainKind.ContinentalSlope && medial[i] >= 0.48)
                {
                    ridgeMask[i] = true;
                    ridgeCount++;
                    spreadingRateSum += 0.9;
                }
            }
        }

        var ages = new double[length];
        Array.Fill(ages, double.NaN);
        if (ridgeCount == 0)
            return ages;

        var meanSpreading = Math.Clamp(spreadingRateSum / ridgeCount, 0.35, 2.2);
        var halfRateKmPerMa = TectonicSpatialMath.CharacteristicHalfSpreadingKmPerMa * meanSpreading;
        var distFromRidgeKm = ComputeTrenchAwareOceanDistanceKm(width, height, topology, rows, plateDomains, ridgeMask, trenchEdgeMask);

        for (var i = 0; i < length; i++)
        {
            var dom = (BaseCrustalDomainKind)baseDomains[i];
            if (dom is not (BaseCrustalDomainKind.DeepOcean or BaseCrustalDomainKind.ContinentalSlope))
                continue;

            if (!double.IsFinite(distFromRidgeKm[i]))
            {
                // Subduction-isolated oceanic plate without a local MOR: mature oceanic lithosphere.
                ages[i] = 95.0;
                continue;
            }

            ages[i] = Math.Clamp(distFromRidgeKm[i] / halfRateKmPerMa, 0.0, MaxOceanicAgeMa);
        }

        return ages;
    }

    private static double[] ComputeTrenchAwareOceanDistanceKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        PlateDomainMap plateDomains,
        bool[] ridgeMask,
        bool[] trenchEdgeMask)
    {
        var length = width * height;
        var dist = new double[length];
        Array.Fill(dist, double.PositiveInfinity);
        var queue = new PriorityQueue<int, (double Dist, int Index)>();

        for (var i = 0; i < length; i++)
        {
            if (!ridgeMask[i])
                continue;

            dist[i] = 0.0;
            queue.Enqueue(i, (0.0, i));
        }

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currentIdx, out var prio);
            if (prio.Dist > dist[currentIdx] + 1e-9)
                continue;

            var cx = currentIdx % width;
            var cy = currentIdx / width;
            var current = new GridPoint(cx, cy);
            var currentPlate = plateDomains.GetPlate(cx, cy);

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                var nPlate = plateDomains.GetPlate(neighbor);
                // Do not propagate MOR spreading age backwards across convergent subduction trenches.
                if (nPlate != currentPlate && (trenchEdgeMask[currentIdx] || trenchEdgeMask[nIdx]))
                    continue;

                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist >= dist[nIdx] - 1e-9)
                    continue;

                dist[nIdx] = nextDist;
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        return dist;
    }

    private static PlateBoundarySegment FinalizeSegment(
        int id,
        ProvisionalSegment prov,
        PlateDomainMap plateDomains,
        IReadOnlyDictionary<TectonicPlateId, PlateDomain> domains,
        IGridTopology topology,
        CellMetricRow[] rows,
        double[] oceanicAgeMa)
    {
        var width = plateDomains.Width;
        var height = plateDomains.Height;
        var mode = prov.Mode;
        var kind = ToSegmentKind(mode);
        var domainA = domains[prov.Pair.A];
        var domainB = domains[prov.Pair.B];

        // Compute ordered, consecutive-deduplicated boundary cells along the traced polyline.
        var orderedPoints = ExtractOrderedSegmentPoints(prov.Edges);

        // Compute side-specific oceanic ages along the segment.
        var (meanAgeA, meanAgeB, meanCombinedAge) = ComputeSegmentOceanicAges(prov.Edges, width, oceanicAgeMa);

        TectonicPlateId? subductingPlate = null;
        TectonicPlateId? overridingPlate = null;
        double? subductingOceanicAge = null;
        double? slabDipDegrees = null;
        IReadOnlyList<GridPoint>? volcanicArcPoints = null;

        if (IsSubductionMode(mode))
        {
            subductingPlate = ChooseSubductingPlate(prov, domainA, domainB, meanAgeA, meanAgeB);
            overridingPlate = subductingPlate.Value == prov.Pair.A ? prov.Pair.B : prov.Pair.A;
            subductingOceanicAge = subductingPlate.Value == prov.Pair.A
                ? meanAgeA ?? domainA.MeanOceanicAge
                : meanAgeB ?? domainB.MeanOceanicAge;

            var effectiveSlabAge = subductingOceanicAge ?? 75.0;
            var ageNorm = Math.Clamp((effectiveSlabAge - 10.0) / 150.0, 0.0, 1.0);
            var isOceanOcean = mode == BoundaryMode.OceanOceanSubduction ||
                               (prov.OceanicFractionA >= 0.6 && prov.OceanicFractionB >= 0.6);
            var fastFlatten = Math.Clamp((prov.Convergence - 1.0) * 6.0, 0.0, 8.0);
            slabDipDegrees = Math.Round(Math.Clamp(22.0 + ageNorm * 34.0 + (isOceanOcean ? 8.0 : 0.0) - fastFlatten, 15.0, 75.0), 2);

            volcanicArcPoints = BuildVolcanicArcPoints(
                prov.Edges,
                prov.Pair,
                overridingPlate.Value,
                slabDipDegrees.Value,
                plateDomains,
                topology,
                rows,
                width,
                height);
        }

        double? spreadingRate = mode is BoundaryMode.MidOceanRidge
            or BoundaryMode.ContinentalRift
            or BoundaryMode.Transtension
            or BoundaryMode.BackArcSpreading
            ? Math.Round(prov.Divergence, 4)
            : null;

        return new PlateBoundarySegment(
            id,
            prov.Pair.A,
            prov.Pair.B,
            orderedPoints,
            kind,
            mode,
            prov.Convergence,
            prov.Divergence,
            prov.Shear,
            prov.Activity,
            meanCombinedAge,
            subductingOceanicAge,
            subductingPlate,
            overridingPlate,
            slabDipDegrees,
            spreadingRate,
            volcanicArcPoints);
    }

    private static GridPoint[] ExtractOrderedSegmentPoints(List<EvaluatedEdge> edges)
    {
        var points = new List<GridPoint>(edges.Count);
        for (var i = 0; i < edges.Count; i++)
        {
            var pt = edges[i].Edge.CellA;
            if (points.Count == 0 || points[^1] != pt)
                points.Add(pt);
        }

        return points.ToArray();
    }

    private static (double? AgeA, double? AgeB, double? Combined) ComputeSegmentOceanicAges(
        List<EvaluatedEdge> edges,
        int width,
        double[] oceanicAgeMa)
    {
        var sumA = 0.0;
        var countA = 0;
        var sumB = 0.0;
        var countB = 0;

        foreach (var e in edges)
        {
            var ageA = oceanicAgeMa[e.Edge.CellA.Y * width + e.Edge.CellA.X];
            if (!double.IsNaN(ageA))
            {
                sumA += ageA;
                countA++;
            }

            var ageB = oceanicAgeMa[e.Edge.CellB.Y * width + e.Edge.CellB.X];
            if (!double.IsNaN(ageB))
            {
                sumB += ageB;
                countB++;
            }
        }

        var meanA = countA > 0 ? sumA / countA : (double?)null;
        var meanB = countB > 0 ? sumB / countB : (double?)null;
        var totalCount = countA + countB;
        var combined = totalCount > 0 ? (sumA + sumB) / totalCount : (double?)null;
        return (meanA, meanB, combined);
    }

    private static TectonicPlateId ChooseSubductingPlate(
        ProvisionalSegment prov,
        PlateDomain domainA,
        PlateDomain domainB,
        double? meanAgeA,
        double? meanAgeB)
    {
        // Oceanic lithosphere always subducts beneath buoyant continental lithosphere.
        if (prov.OceanicFractionA > prov.OceanicFractionB + 0.15)
            return prov.Pair.A;
        if (prov.OceanicFractionB > prov.OceanicFractionA + 0.15)
            return prov.Pair.B;

        // Even when an active trench sits slightly offshore over transitional slope water, a pure Oceanic plate
        // always subducts beneath a Continental or Mixed continental-margin plate rather than vice versa.
        var kindRankA = domainA.Kind switch { TectonicPlateKind.Oceanic => 2, TectonicPlateKind.Mixed => 1, _ => 0 };
        var kindRankB = domainB.Kind switch { TectonicPlateKind.Oceanic => 2, TectonicPlateKind.Mixed => 1, _ => 0 };
        if (kindRankA != kindRankB)
            return kindRankA > kindRankB ? prov.Pair.A : prov.Pair.B;

        // Ocean-ocean subduction: older (colder, denser) slab subducts beneath younger slab.
        if (meanAgeA.HasValue && meanAgeB.HasValue && Math.Abs(meanAgeA.Value - meanAgeB.Value) > 3.0)
            return meanAgeA.Value >= meanAgeB.Value ? prov.Pair.A : prov.Pair.B;

        if (Math.Abs(domainA.Density - domainB.Density) > 1e-6)
            return domainA.Density >= domainB.Density ? prov.Pair.A : prov.Pair.B;

        return prov.Pair.A;
    }

    private static GridPoint[] BuildVolcanicArcPoints(
        List<EvaluatedEdge> edges,
        PlatePair pair,
        TectonicPlateId overridingPlate,
        double slabDipDegrees,
        PlateDomainMap plateDomains,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height)
    {
        var dipRad = Math.Clamp(slabDipDegrees, 15.0, 75.0) * (Math.PI / 180.0);
        var arcOffsetKm = Math.Clamp(MagmaGenerationDepthKm / Math.Tan(dipRad), 120.0, 360.0);
        var maxOffsetCells = Math.Max(3.0, Math.Min(width, height) * 0.12);
        var overridingIsB = overridingPlate == pair.B;
        var sign = overridingIsB ? 1.0 : -1.0;

        var count = edges.Count;
        var rawDx = new double[count];
        var rawDy = new double[count];
        var trenchCells = new GridPoint[count];

        for (var i = 0; i < count; i++)
        {
            var e = edges[i];
            var trenchCell = overridingIsB ? e.Edge.CellB : e.Edge.CellA;
            trenchCells[i] = trenchCell;
            var nOverrideX = e.NormalX * sign;
            var nOverrideY = e.NormalY * sign;

            var rowMetric = rows[trenchCell.Y];
            var dx = (nOverrideX * arcOffsetKm) / rowMetric.StepXKm;
            var dy = (nOverrideY * arcOffsetKm) / rowMetric.StepYKm;
            var rawDist = Math.Sqrt(dx * dx + dy * dy);

            if (rawDist <= 1e-6)
            {
                rawDx[i] = nOverrideX;
                rawDy[i] = nOverrideY;
            }
            else
            {
                var clampedDist = Math.Clamp(rawDist, 1.2, maxOffsetCells);
                var scale = clampedDist / rawDist;
                rawDx[i] = dx * scale;
                rawDy[i] = dy * scale;
            }
        }

        // Smooth projected offset vectors along the trench polyline so curved corners and microplates
        // produce coherent arcuate chains instead of jagged jumps or V-shaped prongs.
        var smoothDx = new double[count];
        var smoothDy = new double[count];
        for (var i = 0; i < count; i++)
        {
            var sx = 0.0;
            var sy = 0.0;
            var wSum = 0.0;
            for (var r = -2; r <= 2; r++)
            {
                var j = Math.Clamp(i + r, 0, count - 1);
                var w = 3 - Math.Abs(r);
                sx += rawDx[j] * w;
                sy += rawDy[j] * w;
                wSum += w;
            }

            smoothDx[i] = sx / wSum;
            smoothDy[i] = sy / wSum;
        }

        var arcPoints = new List<GridPoint>(count);
        ReadOnlySpan<double> backtrackFractions = [1.0, 0.85, 0.70, 0.55, 0.40, 0.25];

        for (var i = 0; i < count; i++)
        {
            var trenchCell = trenchCells[i];
            GridPoint? resolvedArcCell = null;
            foreach (var frac in backtrackFractions)
            {
                var stepX = (int)Math.Round(smoothDx[i] * frac);
                var stepY = (int)Math.Round(smoothDy[i] * frac);
                if (stepX == 0 && stepY == 0)
                    continue;
                if (!topology.TryResolve(trenchCell, stepX, stepY, out var candidate))
                    continue;

                if (plateDomains.GetPlate(candidate) == overridingPlate)
                {
                    resolvedArcCell = candidate;
                    break;
                }
            }

            if (resolvedArcCell is { } pt && (arcPoints.Count == 0 || arcPoints[^1] != pt))
                arcPoints.Add(pt);
        }

        // Fallback only for ultra-thin 1-cell plates so every subduction segment still publishes a valid overriding-plate arc.
        if (arcPoints.Count == 0 && count > 0)
        {
            for (var i = 0; i < count; i++)
            {
                var pt = trenchCells[i];
                if (plateDomains.GetPlate(pt) == overridingPlate && (arcPoints.Count == 0 || arcPoints[^1] != pt))
                    arcPoints.Add(pt);
            }
        }

        return arcPoints.ToArray();
    }

    private static int NormalizeVertexX(int vx, int width, bool wrapsX)
    {
        if (!wrapsX)
            return vx;

        var mod = vx % width;
        return mod < 0 ? mod + width : mod;
    }

    private static BoundarySegmentKind ToSegmentKind(BoundaryMode mode) => mode switch
    {
        BoundaryMode.OceanOceanSubduction or
        BoundaryMode.OceanContinentSubduction or
        BoundaryMode.ObliqueSubduction or
        BoundaryMode.AccretionaryBoundary => BoundarySegmentKind.Subduction,
        BoundaryMode.ContinentContinentCollision or
        BoundaryMode.Transpression => BoundarySegmentKind.Collision,
        BoundaryMode.MidOceanRidge => BoundarySegmentKind.MidOceanRidge,
        BoundaryMode.ContinentalRift or
        BoundaryMode.Transtension => BoundarySegmentKind.ContinentalRift,
        BoundaryMode.BackArcSpreading => BoundarySegmentKind.BackArcBasin,
        BoundaryMode.PureTransform => BoundarySegmentKind.Transform,
        _ => BoundarySegmentKind.PassiveMargin
    };

    private static bool IsSubductionMode(BoundaryMode mode) => mode is
        BoundaryMode.OceanOceanSubduction or
        BoundaryMode.OceanContinentSubduction or
        BoundaryMode.ObliqueSubduction or
        BoundaryMode.AccretionaryBoundary;

    private readonly record struct PlatePair(TectonicPlateId A, TectonicPlateId B);

    private readonly record struct DualEdge(
        GridPoint FromVertex,
        GridPoint ToVertex,
        int StepDx,
        int StepDy,
        GridPoint CellA,
        GridPoint CellB);

    private sealed record TracedChain(List<DualEdge> Edges, bool IsClosed);

    private readonly record struct EvaluatedEdge(
        DualEdge Edge,
        double TangentX,
        double TangentY,
        double NormalX,
        double NormalY,
        double Convergence,
        double Divergence,
        double Shear,
        double Activity,
        bool SideAOceanic,
        bool SideBOceanic,
        BoundaryMode Mode);

    private sealed record ProvisionalSegment(
        PlatePair Pair,
        List<EvaluatedEdge> Edges,
        BoundaryMode Mode,
        double Convergence,
        double Divergence,
        double Shear,
        double Activity,
        double OceanicFractionA,
        double OceanicFractionB);
}
