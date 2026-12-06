using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Solves globally acyclic drainage routing using Barnes/Lindsay Priority-Flood
/// with deterministic sub-cell jittered center distances to break D8 axis lock.
/// Produces both the downstream direction raster and an exact downstream-before-upstream
/// topological ordering for O(N) flow accumulation and implicit fluvial erosion.
/// </summary>
internal sealed class PriorityFloodFlowSolver
{
    private const double FlatGradientEpsilon = 1e-4;

    private readonly int _seed;

    public PriorityFloodFlowSolver(int seed)
    {
        _seed = seed;
    }

    internal PriorityFloodResult Solve(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        GeneratedLakeMap generatedLakes,
        double[] hydroSurface,
        int[] lakeIds,
        int[] lakeNext,
        IReadOnlyList<LakeOutlet> outlets,
        Dictionary<int, List<GridPoint>> lakeCells,
        HydrologyGenerationOptions options,
        IGridTopology gridTopology,
        double[] jitterX,
        double[] jitterY,
        IHydrologyBoundaryContext? boundaryContext = null,
        int worldOriginX = 0,
        int worldOriginY = 0,
        IReadOnlySet<int>? endorheicSinks = null)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;

        var flowDirections = new int[length];
        Array.Fill(flowDirections, -1);

        var parent = new int[length];
        Array.Fill(parent, -1);

        var effectiveHeight = new double[length];
        var state = new byte[length]; // 0 = unvisited, 1 = queued, 2 = processed
        var isSeed = new bool[length];
        var popOrder = new int[length];
        var popCount = 0;

        var openLakeIds = new HashSet<int>();
        var lakesByOutletCell = new Dictionary<int, List<int>>();
        foreach (var outlet in outlets)
        {
            if (!outlet.HasOutlet || !outlet.OutletCell.HasValue)
                continue;

            var lakeId = outlet.LakeId.Value;
            openLakeIds.Add(lakeId);
            var outletIndex = outlet.OutletCell.Value.Y * width + outlet.OutletCell.Value.X;
            if (!lakesByOutletCell.TryGetValue(outletIndex, out var list))
            {
                list = [];
                lakesByOutletCell[outletIndex] = list;
            }

            list.Add(lakeId);
        }

        // Priority key uses (effectiveHeight, index) tie-breaking via deterministic priority
        // so identical heights expand in a stable order.
        var open = new PriorityQueue<int, (double Height, int Index)>();

        // 1. Seed all drainage sinks: ocean, closed lakes, selected dry endorheic sinks,
        //    and explicit external outflow boundaries.
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                var point = new GridPoint(x, y);
                var lakeId = lakeIds[index];
                var isOcean = !mask.IsLand(point) && topology.IsOceanicWater(point);
                var isClosedLake = lakeId > 0 && !openLakeIds.Contains(lakeId);
                var isEndorheicSink = endorheicSinks is not null && endorheicSinks.Contains(index);
                var isExternalOutflow = lakeId <= 0 && !isOcean &&
                    IsExternalOutflowBoundary(point, elevation, gridTopology, boundaryContext, worldOriginX, worldOriginY);

                if (!isOcean && !isClosedLake && !isEndorheicSink && !isExternalOutflow)
                    continue;

                state[index] = 1;
                isSeed[index] = true;
                effectiveHeight[index] = hydroSurface[index];
                open.Enqueue(index, (hydroSurface[index], index));
            }
        }

        // 2. Main Priority-Flood expansion.
        DrainQueue(
            open,
            mask,
            elevation,
            topology,
            hydroSurface,
            lakeIds,
            lakeNext,
            openLakeIds,
            lakesByOutletCell,
            lakeCells,
            gridTopology,
            jitterX,
            jitterY,
            flowDirections,
            parent,
            effectiveHeight,
            state,
            isSeed,
            popOrder,
            ref popCount);

        // 3. Fallback for isolated components with no ocean/closed-lake/external-boundary seed
        //    (e.g., an isolated 100%-land regional mask). Seed the lowest unvisited cell repeatedly.
        while (true)
        {
            var lowestIndex = -1;
            var lowestHeight = double.PositiveInfinity;
            var lowestIsBoundary = false;

            for (var index = 0; index < length; index++)
            {
                if (state[index] != 0)
                    continue;
                if (lakeIds[index] > 0 && openLakeIds.Contains(lakeIds[index]))
                    continue;

                var point = new GridPoint(index % width, index / width);
                var onBoundary = GridTopologyMath.IsOpenBoundary(gridTopology, point);
                var h = hydroSurface[index];

                // Prefer open boundary cells over interior cells if no other sink exists.
                if (lowestIndex < 0 ||
                    (onBoundary && !lowestIsBoundary) ||
                    (onBoundary == lowestIsBoundary && h < lowestHeight))
                {
                    lowestIndex = index;
                    lowestHeight = h;
                    lowestIsBoundary = onBoundary;
                }
            }

            if (lowestIndex < 0)
                break;

            state[lowestIndex] = 1;
            isSeed[lowestIndex] = true;
            effectiveHeight[lowestIndex] = hydroSurface[lowestIndex];
            open.Enqueue(lowestIndex, (hydroSurface[lowestIndex], lowestIndex));

            DrainQueue(
                open,
                mask,
                elevation,
                topology,
                hydroSurface,
                lakeIds,
                lakeNext,
                openLakeIds,
                lakesByOutletCell,
                lakeCells,
                gridTopology,
                jitterX,
                jitterY,
                flowDirections,
                parent,
                effectiveHeight,
                state,
                isSeed,
                popOrder,
                ref popCount);
        }

        // 4. Any remaining unactivated open-lake cells (disconnected cells) keep lakeNext or become sinks.
        for (var index = 0; index < length; index++)
        {
            if (state[index] != 0)
                continue;

            state[index] = 2;
            effectiveHeight[index] = hydroSurface[index];
            flowDirections[index] = lakeIds[index] > 0 ? lakeNext[index] : -1;
            popOrder[popCount++] = index;
        }

        return new PriorityFloodResult(flowDirections, effectiveHeight, popOrder, popCount);
    }

    internal HashSet<int> FindEndorheicDrySinks(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        GeneratedLakeMap generatedLakes,
        double[] hydroSurface,
        int[] lakeIds,
        HydrologyGenerationOptions options,
        IGridTopology gridTopology,
        ClimateRunoffEstimate? climate = null)
    {
        var sinks = new HashSet<int>();
        if (options.EndorheicBasinChance <= 0.001 || options.MaxEndorheicBasins <= 0)
            return sinks;

        var width = mask.Width;
        var height = mask.Height;
        var candidates = new List<(int Index, double Score)>();
        var minSeparation = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 14.0), 10, 48);

        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var point = new GridPoint(x, y);
                var index = y * width + x;
                if (!IsRiverSourceLand(mask, generatedLakes, point) || lakeIds[index] > 0)
                    continue;
                if (GridTopologyMath.IsOpenBoundary(gridTopology, point))
                    continue;

                var terrain = elevation.GetTerrainClass(point);
                var basin = elevation.GetBasinInfluence(point);
                var aridity = climate?.GetAridity(index) ?? 0.0;
                var rainShadow = climate?.RainShadow[index] ?? 0.0;
                var wetness = climate?.GetPhysicalWetness(index) ?? 0.55;

                bool plausible;
                if (climate is not null)
                {
                    // Endorheic dry terminals emerge physically in arid / rain-shadow interior basins
                    // and are suppressed in humid climates where rainfall would overflow the rim.
                    if (aridity < 0.18 && wetness > 0.50)
                        continue;

                    plausible =
                        (aridity >= 0.45 && basin >= 0.22) ||
                        (terrain == TerrainClassKind.DryBasin && basin >= 0.30 && aridity >= 0.20) ||
                        (rainShadow >= 0.35 && basin >= 0.35 && aridity >= 0.25);
                }
                else
                {
                    plausible =
                        terrain == TerrainClassKind.DryBasin && basin >= 0.36 ||
                        terrain == TerrainClassKind.SedimentaryBasin && basin >= 0.56 && options.EndorheicBasinChance >= 0.14;
                }

                if (!plausible)
                    continue;

                var h = hydroSurface[index];
                var isLocalMinimum = true;
                var minNeighbor = double.PositiveInfinity;
                foreach (var neighbor in gridTopology.GetNeighbors8(point))
                {
                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (!mask.IsLand(neighbor) || lakeIds[nIdx] > 0)
                    {
                        isLocalMinimum = false;
                        break;
                    }

                    var nh = hydroSurface[nIdx];
                    if (nh < h - 1e-6)
                    {
                        isLocalMinimum = false;
                        break;
                    }

                    if (nh < minNeighbor)
                        minNeighbor = nh;
                }

                if (!isLocalMinimum)
                    continue;

                var roll = HashUnit(x, y, _seed + 8317);
                var climateFactor = climate is not null ? 0.55 + aridity * 1.15 : 1.0;
                var chance = terrain == TerrainClassKind.DryBasin
                    ? Math.Clamp(options.EndorheicBasinChance * 1.45 * climateFactor, 0.0, 0.95)
                    : Math.Clamp(options.EndorheicBasinChance * 0.85 * climateFactor, 0.0, 0.80);
                if (roll > chance)
                    continue;

                var rimDepth = Math.Max(0.0, minNeighbor - h);
                var score = basin * 100.0 + aridity * 95.0 + rainShadow * 35.0 + rimDepth * 2.5 + (terrain == TerrainClassKind.DryBasin ? 30.0 : 0.0) - h * 0.04;
                candidates.Add((index, score));
            }
        }

        if (candidates.Count == 0)
            return sinks;

        candidates.Sort((a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        var chosenPoints = new List<GridPoint>();
        foreach (var (index, _) in candidates)
        {
            if (sinks.Count >= options.MaxEndorheicBasins)
                break;

            var pt = new GridPoint(index % width, index / width);
            var tooClose = false;
            foreach (var other in chosenPoints)
            {
                if (Distance(pt, other, gridTopology) < minSeparation)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
                continue;

            // Require minimum distance from ocean/lakes so coastal dimples do not become endorheic sinks.
            if (IsNearWater(pt, mask, topology, lakeIds, gridTopology, radius: 5))
                continue;

            sinks.Add(index);
            chosenPoints.Add(pt);
        }

        return sinks;
    }

    private void DrainQueue(
        PriorityQueue<int, (double Height, int Index)> open,
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        double[] hydroSurface,
        int[] lakeIds,
        int[] lakeNext,
        HashSet<int> openLakeIds,
        Dictionary<int, List<int>> lakesByOutletCell,
        Dictionary<int, List<GridPoint>> lakeCells,
        IGridTopology gridTopology,
        double[] jitterX,
        double[] jitterY,
        int[] flowDirections,
        int[] parent,
        double[] effectiveHeight,
        byte[] state,
        bool[] isSeed,
        int[] popOrder,
        ref int popCount)
    {
        var width = mask.Width;
        var height = mask.Height;

        while (open.Count > 0)
        {
            var current = open.Dequeue();
            if (state[current] == 2)
                continue;

            state[current] = 2;
            popOrder[popCount++] = current;

            var currentPoint = new GridPoint(current % width, current / width);
            var currentEff = effectiveHeight[current];

            // Assign downstream direction for non-seed land cells strictly to an already-processed neighbor
            // so the graph is mathematically guaranteed acyclic and respects popOrder.
            if (!isSeed[current] && lakeIds[current] <= 0)
            {
                flowDirections[current] = ChooseProcessedDownstream(
                    current,
                    currentPoint,
                    hydroSurface,
                    effectiveHeight,
                    parent[current],
                    state,
                    lakeIds,
                    lakesByOutletCell,
                    elevation,
                    gridTopology,
                    jitterX,
                    jitterY,
                    width);
            }

            // If this cell is the outlet shoreline cell of one or more open lakes, activate those lakes now
            // in BFS order away from the outlet so popOrder remains strictly valid through each lake.
            if (lakesByOutletCell.TryGetValue(current, out var outletLakes))
            {
                foreach (var lakeId in outletLakes)
                {
                    ActivateOpenLake(
                        lakeId,
                        current,
                        currentEff,
                        open,
                        mask,
                        hydroSurface,
                        lakeIds,
                        lakeNext,
                        openLakeIds,
                        lakeCells,
                        gridTopology,
                        jitterX,
                        jitterY,
                        flowDirections,
                        parent,
                        effectiveHeight,
                        state,
                        popOrder,
                        ref popCount);
                }
            }

            // Expand to unvisited neighbors (skipping unactivated open-lake cells).
            for (var dir = 0; dir < Directions.Length; dir++)
            {
                var moved = Move(currentPoint, dir, gridTopology);
                if (!moved.HasValue)
                    continue;

                var nextPoint = moved.Value;
                var next = nextPoint.Y * width + nextPoint.X;
                if (state[next] != 0)
                    continue;
                if (lakeIds[next] > 0 && openLakeIds.Contains(lakeIds[next]))
                    continue;

                var dist = JitteredDistance(currentPoint, nextPoint, current, next, jitterX, jitterY, gridTopology);
                var minNextEff = currentEff + FlatGradientEpsilon * dist;
                var nextEff = Math.Max(hydroSurface[next], minNextEff);

                state[next] = 1;
                parent[next] = current;
                effectiveHeight[next] = nextEff;
                open.Enqueue(next, (nextEff, next));
            }
        }
    }

    private static void ActivateOpenLake(
        int lakeId,
        int outletIndex,
        double outletEffHeight,
        PriorityQueue<int, (double Height, int Index)> open,
        MapMask mask,
        double[] hydroSurface,
        int[] lakeIds,
        int[] lakeNext,
        HashSet<int> openLakeIds,
        Dictionary<int, List<GridPoint>> lakeCells,
        IGridTopology gridTopology,
        double[] jitterX,
        double[] jitterY,
        int[] flowDirections,
        int[] parent,
        double[] effectiveHeight,
        byte[] state,
        int[] popOrder,
        ref int popCount)
    {
        if (!lakeCells.TryGetValue(lakeId, out var cells) || cells.Count == 0)
            return;

        var width = mask.Width;
        var outletPoint = new GridPoint(outletIndex % width, outletIndex / width);

        // Process lake cells in BFS distance order from outletIndex so downstream lake cells
        // always precede upstream lake cells in popOrder.
        var bfs = new Queue<int>();
        var lakeSet = new HashSet<int>(cells.Count);
        foreach (var cell in cells)
        {
            var idx = cell.Y * width + cell.X;
            if (state[idx] == 0)
                lakeSet.Add(idx);
        }

        if (lakeSet.Count == 0)
            return;

        var enqueued = new HashSet<int>();
        foreach (var neighbor in gridTopology.GetNeighbors8(outletPoint))
        {
            var nIdx = neighbor.Y * width + neighbor.X;
            if (lakeSet.Contains(nIdx) && enqueued.Add(nIdx))
                bfs.Enqueue(nIdx);
        }

        while (bfs.Count > 0)
        {
            var lc = bfs.Dequeue();
            if (state[lc] == 2)
                continue;

            var lcPoint = new GridPoint(lc % width, lc / width);
            state[lc] = 2;
            flowDirections[lc] = lakeNext[lc];
            effectiveHeight[lc] = Math.Max(hydroSurface[lc], outletEffHeight + FlatGradientEpsilon);
            popOrder[popCount++] = lc;

            foreach (var neighbor in gridTopology.GetNeighbors8(lcPoint))
            {
                var nIdx = neighbor.Y * width + neighbor.X;
                if (lakeSet.Contains(nIdx))
                {
                    if (enqueued.Add(nIdx))
                        bfs.Enqueue(nIdx);
                    continue;
                }

                if (state[nIdx] != 0)
                    continue;
                if (lakeIds[nIdx] > 0 && openLakeIds.Contains(lakeIds[nIdx]))
                    continue;

                var dist = JitteredDistance(lcPoint, neighbor, lc, nIdx, jitterX, jitterY, gridTopology);
                var nextEff = Math.Max(hydroSurface[nIdx], effectiveHeight[lc] + FlatGradientEpsilon * dist);
                state[nIdx] = 1;
                parent[nIdx] = lc;
                effectiveHeight[nIdx] = nextEff;
                open.Enqueue(nIdx, (nextEff, nIdx));
            }
        }
    }

    private static int ChooseProcessedDownstream(
        int current,
        GridPoint currentPoint,
        double[] hydroSurface,
        double[] effectiveHeight,
        int parentIndex,
        byte[] state,
        int[] lakeIds,
        Dictionary<int, List<int>> lakesByOutletCell,
        ElevationMap elevation,
        IGridTopology gridTopology,
        double[] jitterX,
        double[] jitterY,
        int width)
    {
        var currentEff = effectiveHeight[current];
        var isFilledPit = currentEff > hydroSurface[current] + 1e-6;
        lakesByOutletCell.TryGetValue(current, out var forbiddenLakes);

        var bestDirection = -1;
        var bestSlope = double.NegativeInfinity;

        for (var dir = 0; dir < Directions.Length; dir++)
        {
            var moved = Move(currentPoint, dir, gridTopology);
            if (!moved.HasValue)
                continue;

            var nextPoint = moved.Value;
            var next = nextPoint.Y * width + nextPoint.X;
            if (state[next] != 2)
                continue;

            // An open lake's outlet cell must drain away from its own lake, never back into it.
            if (forbiddenLakes is not null && lakeIds[next] > 0 && forbiddenLakes.Contains(lakeIds[next]))
                continue;

            var drop = currentEff - effectiveHeight[next];
            if (drop <= 0.0)
                continue;

            var dist = JitteredDistance(currentPoint, nextPoint, current, next, jitterX, jitterY, gridTopology);
            double score;
            if (isFilledPit)
            {
                // Inside a filled depression, follow the steepest epsilon-gradient toward the spill point,
                // mildly favoring mountain passes and valleys over steep ridges.
                var passBias = elevation.GetMountainPassPotential(nextPoint) * 0.15 + elevation.GetBasinInfluence(nextPoint) * 0.10;
                var ridgeDamp = Math.Max(0.0, elevation.GetRidgeContinuity(nextPoint) - elevation.GetMountainPassPotential(nextPoint) * 0.5) * 0.25;
                score = (drop / dist) * Math.Clamp(1.0 + passBias - ridgeDamp, 0.55, 1.35);
            }
            else
            {
                // Normal downhill slope: true steepest descent over jittered sub-cell Euclidean distance.
                score = drop / dist;
            }

            if (score > bestSlope)
            {
                bestSlope = score;
                bestDirection = dir;
            }
        }

        if (bestDirection >= 0)
            return bestDirection;

        if (parentIndex >= 0)
        {
            var parentPoint = new GridPoint(parentIndex % width, parentIndex / width);
            return DirectionIndex(currentPoint, parentPoint, gridTopology);
        }

        return -1;
    }

    internal static double JitteredDistance(
        GridPoint a,
        GridPoint b,
        int indexA,
        int indexB,
        double[] jitterX,
        double[] jitterY,
        IGridTopology topology)
    {
        var dx = GridTopologyMath.WrappedDeltaX(topology, b.X - a.X) + (jitterX[indexB] - jitterX[indexA]);
        var dy = (b.Y - a.Y) + (jitterY[indexB] - jitterY[indexA]);
        return Math.Max(0.25, Math.Sqrt(dx * dx + dy * dy));
    }

    private static bool IsExternalOutflowBoundary(
        GridPoint point,
        ElevationMap elevation,
        IGridTopology gridTopology,
        IHydrologyBoundaryContext? boundary,
        int worldOriginX,
        int worldOriginY)
    {
        if (boundary is null || boundary is IsolatedHydrologyBoundaryContext)
            return false;
        if (!GridTopologyMath.IsOpenBoundary(gridTopology, point))
            return false;

        var wx = worldOriginX + point.X;
        var wy = worldOriginY + point.Y;
        if (boundary.GetExternalDownstreamTarget(wx, wy) is not null || boundary.GetExternalWaterInfluence(wx, wy))
            return true;

        var externalElevation = boundary.GetExternalElevation(wx, wy);
        return boundary.TreatUnspecifiedBoundaryAsExternal &&
               double.IsFinite(externalElevation) &&
               elevation.GetElevation(point.X, point.Y) > externalElevation;
    }

    private static bool IsNearWater(
        GridPoint center,
        MapMask mask,
        WaterBodyTopology topology,
        int[] lakeIds,
        IGridTopology gridTopology,
        int radius)
    {
        var width = mask.Width;
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy > radius * radius)
                    continue;
                if (!gridTopology.TryResolve(center, dx, dy, out var p))
                    continue;

                var idx = p.Y * width + p.X;
                if (lakeIds[idx] > 0 || !mask.IsLand(p) && topology.IsOceanicWater(p))
                    return true;
            }
        }

        return false;
    }
}

internal sealed record PriorityFloodResult(
    int[] FlowDirections,
    double[] EffectiveHeight,
    int[] PopOrder,
    int PopCount);
