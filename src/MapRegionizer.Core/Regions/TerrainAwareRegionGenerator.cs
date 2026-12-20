using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;

namespace MapRegionizer.Core.Regions;

/// <summary>
/// Partitions a landmass into organic, terrain- and river-aware regions in physical kilometers using
/// barrier-avoiding blue-noise seeding, multi-source cost-weighted Dijkstra growth, terrain-respecting
/// small-region merging, shared-arc vector polygonization, optional river polyline snapping, and
/// exact coastline clipping.
/// </summary>
internal sealed class TerrainAwareRegionGenerator
{
    private static readonly (int Dx, int Dy)[] Offsets4 = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    private static readonly (int Dx, int Dy)[] Offsets8 =
    [
        (-1, -1), (0, -1), (1, -1),
        (-1, 0),           (1, 0),
        (-1, 1),  (0, 1),  (1, 1)
    ];

    private readonly GeometryFactory _geometryFactory;
    private readonly Random _random;

    public TerrainAwareRegionGenerator(GeometryFactory geometryFactory, Random random)
    {
        _geometryFactory = geometryFactory;
        _random = random;
    }

    public IReadOnlyList<Polygon>? TryGenerate(
        Landmass landmass,
        MapMask mask,
        MapSpatialContext spatialContext,
        PhysicalGridMetrics metrics,
        ElevationMap? elevation,
        HydrologyMap? hydrology,
        RegionGenerationOptions options,
        double simplifyTolerance,
        out bool resolutionTooCoarse)
    {
        resolutionTooCoarse = false;
        var shape = landmass.Shape;
        var guidance = options.TerrainGuidance;
        var unitsPerCell = Math.Max(1e-9, metrics.UnitsPerCell);
        var midBaseY = Math.Clamp(
            (int)Math.Floor(0.5 * (shape.EnvelopeInternal.MinY + shape.EnvelopeInternal.MaxY) / unitsPerCell),
            0,
            metrics.Height - 1);

        var targetAreaKm2 = options.TargetAreaKm2
            ?? (options.TargetArea / (unitsPerCell * unitsPerCell)) * metrics.GetRow(midBaseY).AreaKm2;
        var targetDiameterKm = PhysicalGridMetrics.AreaKm2ToEquivalentDiameterKm(targetAreaKm2);

        var estimatedLandmassKm2 = metrics.EstimatePolygonAreaKm2(shape);
        if (estimatedLandmassKm2 < targetAreaKm2)
            return [shape];

        var preparedLandmass = PreparedGeometryFactory.Prepare(shape);
        var noiseSeed = _random.Next();
        var field = RegionTerrainField.TryBuild(
            shape,
            preparedLandmass,
            mask,
            spatialContext,
            metrics,
            elevation,
            hydrology,
            guidance,
            simplifyTolerance,
            targetDiameterKm,
            noiseSeed,
            _geometryFactory,
            out resolutionTooCoarse);

        if (field is null)
            return resolutionTooCoarse ? null : [shape];

        var targetCount = Math.Max(1, (int)Math.Round(field.TotalAreaKm2 / targetAreaKm2));
        if (targetCount <= 1 || field.LandSubCellCount <= 4)
            return [shape];

        var seeds = PlaceSeeds(field, targetCount, targetDiameterKm, guidance);
        if (seeds.Count <= 1)
            return [shape];

        var labels = GrowRegions(field, seeds, guidance);
        for (var iter = 0; iter < guidance.RelaxationIterations; iter++)
        {
            seeds = RelaxSeeds(field, labels, seeds);
            if (seeds.Count <= 1)
                return [shape];
            labels = GrowRegions(field, seeds, guidance);
        }

        EnsureConnectedComponents(field, labels, guidance);
        MergeSmallRegions(field, labels, targetAreaKm2, options, guidance);
        MergeNarrowSliverRegions(field, labels, targetAreaKm2, guidance);
        PruneNarrowCorridors(field, labels, guidance);
        SmoothSingleCellSpikes(field, labels, guidance);
        EnsureConnectedComponents(field, labels, guidance);

        var dilated = DilateLabelsToCollar(field, labels);
        var polygonized = SharedArcGridPolygonizer.Polygonize(
            field.Width,
            field.Height,
            dilated,
            field.OriginXMapUnits,
            field.OriginYMapUnits,
            field.SubUnitsPerCell,
            guidance.BoundarySmoothingIterations,
            simplifyTolerance: Math.Min(simplifyTolerance, field.SubUnitsPerCell * 0.5),
            _geometryFactory,
            customArcPlanner: guidance.SnapBordersToRivers && field.RiverPolylinesMapUnits.Count > 0
                ? (arcs, originX, originY, subUnits, smoothIter, internalTol) =>
                    BuildRiverAwareArcPlans(field, dilated, arcs, originX, originY, subUnits, smoothIter, internalTol)
                : null);

        if (polygonized.Count == 0)
            return [shape];

        var clipped = ClipAndEnsureSinglePolygonPerRegion(polygonized, shape, preparedLandmass);
        return clipped.Count > 0 ? clipped : [shape];
    }

    private List<int> PlaceSeeds(
        RegionTerrainField field,
        int targetCount,
        double targetDiameterKm,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var landCells = new int[field.LandSubCellCount];
        var cdf = new double[field.LandSubCellCount];
        var count = 0;
        var cumulative = 0.0;

        for (var sy = 0; sy < h; sy++)
        {
            var rowOff = sy * w;
            var area = field.RowAreaKm2[sy];
            for (var sx = 0; sx < w; sx++)
            {
                var idx = rowOff + sx;
                if (!field.InLandmass[idx])
                    continue;

                var suitability = 1.0;
                if (field.NearRiver[idx] && guidance.RiverWeight > 0)
                    suitability *= 0.12;
                if (field.RidgeBarrier[idx] > 0.45f && guidance.RidgeWeight > 0)
                    suitability *= 0.25;

                // Slightly prefer interior of plains or interior of mountains over steep foothills.
                var m = field.Mountainness[idx];
                if (m > 0.2f && m < 0.7f && guidance.MountainTransitionWeight > 0)
                    suitability *= 0.65;

                cumulative += area * suitability;
                landCells[count] = idx;
                cdf[count] = cumulative;
                count++;
            }
        }

        if (count == 0)
            return [];

        var target = Math.Min(targetCount, count);
        var seeds = new List<int>(target);
        var usedCells = new HashSet<int>(target * 2);

        // Coarse spatial hash grid in sub-cells sized to approximate spacing so nearest-seed checks are O(1).
        var meanRow = h / 2;
        var meanStepX = Math.Max(1e-3, field.RowStepXKm[meanRow]);
        var meanStepY = Math.Max(1e-3, field.RowStepYKm[meanRow]);
        var bucketSizeX = Math.Max(1, (int)Math.Ceiling(targetDiameterKm * 0.65 / meanStepX));
        var bucketSizeY = Math.Max(1, (int)Math.Ceiling(targetDiameterKm * 0.65 / meanStepY));
        var buckets = new Dictionary<(int Bx, int By), List<int>>();

        double[] spacingFactors = [0.68, 0.52, 0.36, 0.18, 0.0];
        foreach (var factor in spacingFactors)
        {
            if (seeds.Count >= target)
                break;

            var minDistKm = targetDiameterKm * factor;
            var minDistSqKm = minDistKm * minDistKm;
            var maxAttempts = Math.Min(Math.Max(target * 24, 512), count * 4);

            for (var attempt = 0; attempt < maxAttempts && seeds.Count < target; attempt++)
            {
                var sampleIdx = BinarySearch(cdf, _random.NextDouble() * cumulative);
                var cellIdx = landCells[sampleIdx];
                if (usedCells.Contains(cellIdx))
                    continue;

                var sx = cellIdx % w;
                var sy = cellIdx / w;
                var bx = sx / bucketSizeX;
                var by = sy / bucketSizeY;

                if (minDistSqKm > 0 && IsTooClose(field, buckets, bx, by, sx, sy, minDistSqKm))
                    continue;

                usedCells.Add(cellIdx);
                seeds.Add(cellIdx);
                if (!buckets.TryGetValue((bx, by), out var list))
                {
                    list = [];
                    buckets[(bx, by)] = list;
                }

                list.Add(cellIdx);
            }
        }

        return seeds;
    }

    private static bool IsTooClose(
        RegionTerrainField field,
        Dictionary<(int Bx, int By), List<int>> buckets,
        int bx,
        int by,
        int sx,
        int sy,
        double minDistSqKm)
    {
        var w = field.Width;
        var stepX = field.RowStepXKm[sy];
        var stepY = field.RowStepYKm[sy];

        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (!buckets.TryGetValue((bx + dx, by + dy), out var list))
                    continue;

                foreach (var otherIdx in list)
                {
                    var ox = otherIdx % w;
                    var oy = otherIdx / w;
                    var avgStepX = 0.5 * (stepX + field.RowStepXKm[oy]);
                    var avgStepY = 0.5 * (stepY + field.RowStepYKm[oy]);
                    var dkmX = (sx - ox) * avgStepX;
                    var dkmY = (sy - oy) * avgStepY;
                    if (dkmX * dkmX + dkmY * dkmY < minDistSqKm)
                        return true;
                }
            }
        }

        return false;
    }

    private static int[] GrowRegions(
        RegionTerrainField field,
        List<int> seeds,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var length = field.Length;
        var labels = new int[length];
        var dist = new double[length];
        Array.Fill(dist, double.PositiveInfinity);

        var seedMountainness = new float[seeds.Count + 1];
        var queue = new PriorityQueue<(int CellIdx, int OwnerId), (double Cost, int OwnerId, int CellIdx)>(seeds.Count * 4);

        for (var i = 0; i < seeds.Count; i++)
        {
            var cellIdx = seeds[i];
            var ownerId = i + 1;
            labels[cellIdx] = ownerId;
            dist[cellIdx] = 0.0;
            seedMountainness[ownerId] = field.Mountainness[cellIdx];
            queue.Enqueue((cellIdx, ownerId), (0.0, ownerId, cellIdx));
        }

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var item, out var priority);
            var uIdx = item.CellIdx;
            var ownerId = item.OwnerId;
            if (priority.Cost > dist[uIdx] + 1e-9 || labels[uIdx] != ownerId)
                continue;

            var ux = uIdx % w;
            var uy = uIdx / w;
            var seedM = seedMountainness[ownerId];

            foreach (var (dx, dy) in Offsets8)
            {
                var vx = ux + dx;
                var vy = uy + dy;
                if ((uint)vx >= (uint)w || (uint)vy >= (uint)h)
                    continue;

                var vIdx = vy * w + vx;
                if (!field.InLandmass[vIdx])
                    continue;

                var stepCost = field.ComputeEdgeCostKm(uIdx, ux, uy, vIdx, vx, vy, dx, dy, seedM, guidance);
                var nextCost = priority.Cost + stepCost;
                var prevCost = dist[vIdx];

                if (nextCost > prevCost + 1e-9)
                    continue;
                if (Math.Abs(nextCost - prevCost) <= 1e-9 && labels[vIdx] > 0 && labels[vIdx] <= ownerId)
                    continue;

                dist[vIdx] = nextCost;
                labels[vIdx] = ownerId;
                queue.Enqueue((vIdx, ownerId), (nextCost, ownerId, vIdx));
            }
        }

        // Assign any unreachable isolated land pocket (should not occur on a connected landmass, but defensive).
        for (var i = 0; i < length; i++)
        {
            if (field.InLandmass[i] && labels[i] == 0)
                labels[i] = 1;
        }

        return labels;
    }

    private static List<int> RelaxSeeds(RegionTerrainField field, int[] labels, List<int> previousSeeds)
    {
        var w = field.Width;
        var h = field.Height;
        var k = previousSeeds.Count;

        var sumX = new double[k + 1];
        var sumY = new double[k + 1];
        var sumW = new double[k + 1];
        var sumM = new double[k + 1];

        for (var sy = 0; sy < h; sy++)
        {
            var rowOff = sy * w;
            var area = field.RowAreaKm2[sy];
            for (var sx = 0; sx < w; sx++)
            {
                var idx = rowOff + sx;
                var label = labels[idx];
                if (label <= 0 || label > k)
                    continue;

                sumX[label] += sx * area;
                sumY[label] += sy * area;
                sumW[label] += area;
                sumM[label] += field.Mountainness[idx] * area;
            }
        }

        var bestCell = new int[k + 1];
        var bestScore = new double[k + 1];
        Array.Fill(bestCell, -1);
        Array.Fill(bestScore, double.PositiveInfinity);

        for (var sy = 0; sy < h; sy++)
        {
            var rowOff = sy * w;
            for (var sx = 0; sx < w; sx++)
            {
                var idx = rowOff + sx;
                var label = labels[idx];
                if (label <= 0 || label > k || sumW[label] <= 0)
                    continue;

                var cx = sumX[label] / sumW[label];
                var cy = sumY[label] / sumW[label];
                var meanM = sumM[label] / sumW[label];

                var dxKm = (sx - cx) * field.RowStepXKm[sy];
                var dyKm = (sy - cy) * field.RowStepYKm[sy];
                var score = dxKm * dxKm + dyKm * dyKm;

                // Penalize placing the relaxed seed directly on a river bank, sharp ridge, or opposite terrain regime.
                if (field.NearRiver[idx])
                    score = score * 2.5 + 1.0;
                if (field.RidgeBarrier[idx] > 0.5f)
                    score = score * 1.8 + 0.5;
                var mDiff = field.Mountainness[idx] - meanM;
                score *= 1.0 + 1.5 * mDiff * mDiff;

                if (score < bestScore[label])
                {
                    bestScore[label] = score;
                    bestCell[label] = idx;
                }
            }
        }

        var relaxed = new List<int>(k);
        var used = new HashSet<int>(k);
        for (var id = 1; id <= k; id++)
        {
            var chosen = bestCell[id] >= 0 ? bestCell[id] : previousSeeds[id - 1];
            if (used.Add(chosen))
                relaxed.Add(chosen);
        }

        return relaxed;
    }

    private static void EnsureConnectedComponents(
        RegionTerrainField field,
        int[] labels,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var length = field.Length;
        var visited = new bool[length];
        var componentsByLabel = new Dictionary<int, List<(List<int> Cells, double AreaKm2)>>();
        var bfs = new Queue<int>();

        for (var i = 0; i < length; i++)
        {
            if (visited[i] || !field.InLandmass[i] || labels[i] <= 0)
                continue;

            var label = labels[i];
            visited[i] = true;
            bfs.Enqueue(i);
            var cells = new List<int>();
            var area = 0.0;

            while (bfs.Count > 0)
            {
                var curr = bfs.Dequeue();
                cells.Add(curr);
                var cx = curr % w;
                var cy = curr / w;
                area += field.RowAreaKm2[cy];

                foreach (var (dx, dy) in Offsets4)
                {
                    var nx = cx + dx;
                    var ny = cy + dy;
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                        continue;

                    var next = ny * w + nx;
                    if (visited[next] || !field.InLandmass[next] || labels[next] != label)
                        continue;

                    visited[next] = true;
                    bfs.Enqueue(next);
                }
            }

            if (!componentsByLabel.TryGetValue(label, out var compList))
            {
                compList = [];
                componentsByLabel[label] = compList;
            }

            compList.Add((cells, area));
        }

        foreach (var (label, compList) in componentsByLabel.OrderBy(p => p.Key))
        {
            if (compList.Count <= 1)
                continue;

            var largestIdx = 0;
            for (var c = 1; c < compList.Count; c++)
            {
                if (compList[c].AreaKm2 > compList[largestIdx].AreaKm2)
                    largestIdx = c;
            }

            for (var c = 0; c < compList.Count; c++)
            {
                if (c == largestIdx)
                    continue;

                var pocket = compList[c].Cells;
                var bestNeighbor = FindBestNeighborForPocket(field, labels, label, pocket, guidance);
                if (bestNeighbor <= 0)
                    continue;

                foreach (var idx in pocket)
                    labels[idx] = bestNeighbor;
            }
        }
    }

    private static int FindBestNeighborForPocket(
        RegionTerrainField field,
        int[] labels,
        int selfLabel,
        List<int> pocket,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var scores = new Dictionary<int, double>();

        foreach (var idx in pocket)
        {
            var x = idx % w;
            var y = idx / w;
            foreach (var (dx, dy) in Offsets4)
            {
                var nx = x + dx;
                var ny = y + dy;
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                    continue;

                var nIdx = ny * w + nx;
                var nLabel = labels[nIdx];
                if (nLabel <= 0 || nLabel == selfLabel)
                    continue;

                var borderKm = dy == 0 ? field.RowStepYKm[y] : field.RowStepXKm[y];
                var riverPen = field.GetEdgeRiverPenalty(x, y, dx, dy);
                var weight = borderKm / (1.0 + 8.0 * guidance.RiverWeight * riverPen);
                scores[nLabel] = scores.TryGetValue(nLabel, out var prev) ? prev + weight : weight;
            }
        }

        var best = -1;
        var bestScore = -1.0;
        foreach (var (candidate, score) in scores)
        {
            if (score > bestScore || (Math.Abs(score - bestScore) <= 1e-12 && (best < 0 || candidate < best)))
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    private static void MergeSmallRegions(
        RegionTerrainField field,
        int[] labels,
        double targetAreaKm2,
        RegionGenerationOptions options,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var minAreaKm2 = targetAreaKm2 * options.MinAreaRatio;
        var maxAreaKm2 = targetAreaKm2 * options.MaxAreaRatio;

        var cellsByRegion = new Dictionary<int, List<int>>();
        var areaKm2 = new Dictionary<int, double>();
        var mountainSum = new Dictionary<int, double>();

        for (var sy = 0; sy < h; sy++)
        {
            var rowOff = sy * w;
            var cellArea = field.RowAreaKm2[sy];
            for (var sx = 0; sx < w; sx++)
            {
                var idx = rowOff + sx;
                var label = labels[idx];
                if (label <= 0)
                    continue;

                if (!cellsByRegion.TryGetValue(label, out var list))
                {
                    list = [];
                    cellsByRegion[label] = list;
                    areaKm2[label] = 0.0;
                    mountainSum[label] = 0.0;
                }

                list.Add(idx);
                areaKm2[label] += cellArea;
                mountainSum[label] += field.Mountainness[idx] * cellArea;
            }
        }

        if (cellsByRegion.Count <= 1)
            return;

        // Build adjacency map: region -> neighbor -> (totalBorderKm, riverBorderKm).
        var adjacency = new Dictionary<int, Dictionary<int, (double BorderKm, double RiverBorderKm)>>(cellsByRegion.Count);
        foreach (var id in cellsByRegion.Keys)
            adjacency[id] = [];

        void AddBorder(int a, int b, double lenKm, bool isRiver)
        {
            var mapA = adjacency[a];
            if (mapA.TryGetValue(b, out var curA))
                mapA[b] = (curA.BorderKm + lenKm, curA.RiverBorderKm + (isRiver ? lenKm : 0.0));
            else
                mapA[b] = (lenKm, isRiver ? lenKm : 0.0);

            var mapB = adjacency[b];
            if (mapB.TryGetValue(a, out var curB))
                mapB[a] = (curB.BorderKm + lenKm, curB.RiverBorderKm + (isRiver ? lenKm : 0.0));
            else
                mapB[a] = (lenKm, isRiver ? lenKm : 0.0);
        }

        for (var sy = 0; sy < h; sy++)
        {
            var rowOff = sy * w;
            var stepX = field.RowStepXKm[sy];
            var stepY = field.RowStepYKm[sy];
            for (var sx = 0; sx < w; sx++)
            {
                var idx = rowOff + sx;
                var a = labels[idx];
                if (a <= 0)
                    continue;

                if (sx + 1 < w)
                {
                    var b = labels[idx + 1];
                    if (b > 0 && b != a)
                        AddBorder(a, b, stepY, field.GetEdgeRiverPenalty(sx, sy, 1, 0) > 0f);
                }

                if (sy + 1 < h)
                {
                    var b = labels[idx + w];
                    if (b > 0 && b != a)
                        AddBorder(a, b, stepX, field.GetEdgeRiverPenalty(sx, sy, 0, 1) > 0f);
                }
            }
        }

        var queue = new PriorityQueue<int, (double AreaKm2, int Id)>();
        foreach (var (id, area) in areaKm2)
        {
            if (area < minAreaKm2)
                queue.Enqueue(id, (area, id));
        }

        var activeCount = cellsByRegion.Count;
        while (queue.Count > 0 && activeCount > 1)
        {
            queue.TryDequeue(out var smallId, out var prio);
            if (!areaKm2.TryGetValue(smallId, out var curArea) || curArea >= minAreaKm2)
                continue;
            if (Math.Abs(curArea - prio.AreaKm2) > 1e-6)
                continue;

            var neighbors = adjacency[smallId];
            if (neighbors.Count == 0)
                continue;

            var smallM = mountainSum[smallId] / Math.Max(1e-6, curArea);
            var bestUnderMax = -1;
            var bestUnderMaxScore = double.NegativeInfinity;
            var bestAny = -1;
            var bestAnyScore = double.NegativeInfinity;

            foreach (var (nId, edge) in neighbors)
            {
                if (!areaKm2.TryGetValue(nId, out var nArea))
                    continue;

                var riverShare = edge.RiverBorderKm / Math.Max(1e-6, edge.BorderKm);
                var nM = mountainSum[nId] / Math.Max(1e-6, nArea);
                var mDiff = Math.Abs(smallM - nM);
                var barrierPenalty = 1.0 + 8.0 * guidance.RiverWeight * riverShare + 3.0 * guidance.MountainTransitionWeight * mDiff;
                var score = edge.BorderKm / barrierPenalty;

                if (curArea + nArea <= maxAreaKm2 &&
                    (score > bestUnderMaxScore || (Math.Abs(score - bestUnderMaxScore) <= 1e-12 && (bestUnderMax < 0 || nId < bestUnderMax))))
                {
                    bestUnderMax = nId;
                    bestUnderMaxScore = score;
                }

                if (score > bestAnyScore || (Math.Abs(score - bestAnyScore) <= 1e-12 && (bestAny < 0 || nId < bestAny)))
                {
                    bestAny = nId;
                    bestAnyScore = score;
                }
            }

            var targetId = bestUnderMax > 0 ? bestUnderMax : bestAny;
            if (targetId <= 0)
                continue;

            // Relabel cells of smallId -> targetId.
            var smallCells = cellsByRegion[smallId];
            var targetCells = cellsByRegion[targetId];
            foreach (var cellIdx in smallCells)
                labels[cellIdx] = targetId;
            targetCells.AddRange(smallCells);

            areaKm2[targetId] += curArea;
            mountainSum[targetId] += mountainSum[smallId];
            areaKm2.Remove(smallId);
            mountainSum.Remove(smallId);
            cellsByRegion.Remove(smallId);
            activeCount--;

            // Merge adjacency entries.
            var targetAdj = adjacency[targetId];
            targetAdj.Remove(smallId);
            foreach (var (otherId, edge) in neighbors)
            {
                if (otherId == targetId || !adjacency.TryGetValue(otherId, out var otherAdj))
                    continue;

                otherAdj.Remove(smallId);
                if (targetAdj.TryGetValue(otherId, out var existing))
                {
                    var combined = (existing.BorderKm + edge.BorderKm, existing.RiverBorderKm + edge.RiverBorderKm);
                    targetAdj[otherId] = combined;
                    otherAdj[targetId] = combined;
                }
                else
                {
                    targetAdj[otherId] = edge;
                    otherAdj[targetId] = edge;
                }
            }

            adjacency.Remove(smallId);

            if (areaKm2[targetId] < minAreaKm2)
                queue.Enqueue(targetId, (areaKm2[targetId], targetId));
        }
    }

    private static void MergeNarrowSliverRegions(
        RegionTerrainField field,
        int[] labels,
        double targetAreaKm2,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var length = field.Length;

        var meanRowArea = Math.Max(1e-6, field.RowAreaKm2[h / 2]);
        var expectedRadiusSubCells = Math.Sqrt(targetAreaKm2 / (Math.PI * meanRowArea));
        // Any region whose entire interior lies within <= sliverHalfWidth sub-cells of neighboring regions
        // has effective width <= 2 * sliverHalfWidth sub-cells (< 3 base pixels when subScale == 1, or <= 2 base pixels when subScale == 2).
        var sliverHalfWidth = Math.Min(field.SubScale, Math.Max(1, (int)Math.Floor(expectedRadiusSubCells * 0.45)));

        var distToOther = new int[length];
        var bfs = new Queue<int>();

        for (var round = 0; round < 4; round++)
        {
            Array.Fill(distToOther, 0);
            bfs.Clear();

            var regionCountSet = new HashSet<int>();
            for (var sy = 0; sy < h; sy++)
            {
                var rowOff = sy * w;
                for (var sx = 0; sx < w; sx++)
                {
                    var idx = rowOff + sx;
                    var label = labels[idx];
                    if (label <= 0)
                        continue;

                    regionCountSet.Add(label);
                    var touchesOtherRegion = false;
                    foreach (var (dx, dy) in Offsets4)
                    {
                        var nx = sx + dx;
                        var ny = sy + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                            continue;
                        var nLabel = labels[ny * w + nx];
                        if (nLabel > 0 && nLabel != label)
                        {
                            touchesOtherRegion = true;
                            break;
                        }
                    }

                    if (touchesOtherRegion)
                    {
                        distToOther[idx] = 1;
                        bfs.Enqueue(idx);
                    }
                }
            }

            if (regionCountSet.Count <= 1)
                return;

            while (bfs.Count > 0)
            {
                var curr = bfs.Dequeue();
                var currDist = distToOther[curr];
                if (currDist > sliverHalfWidth)
                    continue;

                var label = labels[curr];
                var cx = curr % w;
                var cy = curr / w;
                foreach (var (dx, dy) in Offsets4)
                {
                    var nx = cx + dx;
                    var ny = cy + dy;
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                        continue;

                    var next = ny * w + nx;
                    if (distToOther[next] != 0 || labels[next] != label)
                        continue;

                    distToOther[next] = currDist + 1;
                    bfs.Enqueue(next);
                }
            }

            var maxDistByRegion = new Dictionary<int, int>(regionCountSet.Count);
            var cellsByRegion = new Dictionary<int, List<int>>(regionCountSet.Count);
            for (var i = 0; i < length; i++)
            {
                var label = labels[i];
                if (label <= 0)
                    continue;

                if (!cellsByRegion.TryGetValue(label, out var list))
                {
                    list = [];
                    cellsByRegion[label] = list;
                    maxDistByRegion[label] = 0;
                }

                list.Add(i);
                var d = distToOther[i];
                // d == 0 means the cell wasn't reached within sliverHalfWidth+1 steps from any other region, i.e. wide core.
                var effectiveD = d == 0 ? sliverHalfWidth + 2 : d;
                if (effectiveD > maxDistByRegion[label])
                    maxDistByRegion[label] = effectiveD;
            }

            var slivers = maxDistByRegion
                .Where(p => p.Value <= sliverHalfWidth)
                .OrderBy(p => cellsByRegion[p.Key].Count)
                .ThenBy(p => p.Key)
                .Select(p => p.Key)
                .ToList();

            if (slivers.Count == 0)
                return;

            var mergedAny = false;
            var activeRegions = regionCountSet.Count;
            foreach (var sliverId in slivers)
            {
                if (activeRegions <= 1)
                    break;

                var sliverCells = cellsByRegion[sliverId];
                if (sliverCells.Count == 0 || labels[sliverCells[0]] != sliverId)
                    continue;

                var bestTarget = FindBestNeighborForSliver(field, labels, sliverId, sliverCells, guidance);
                if (bestTarget <= 0)
                    continue;

                foreach (var idx in sliverCells)
                    labels[idx] = bestTarget;

                mergedAny = true;
                activeRegions--;
            }

            if (!mergedAny)
                return;
        }
    }

    private static int FindBestNeighborForSliver(
        RegionTerrainField field,
        int[] labels,
        int selfLabel,
        List<int> cells,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var borderStats = new Dictionary<int, (double BorderKm, double RiverPenaltyKm, bool HasMajorRiver)>();

        foreach (var idx in cells)
        {
            var x = idx % w;
            var y = idx / w;
            foreach (var (dx, dy) in Offsets4)
            {
                var nx = x + dx;
                var ny = y + dy;
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                    continue;

                var nLabel = labels[ny * w + nx];
                if (nLabel <= 0 || nLabel == selfLabel)
                    continue;

                var edgeKm = dy == 0 ? field.RowStepYKm[y] : field.RowStepXKm[y];
                var riverPen = field.GetEdgeRiverPenalty(x, y, dx, dy);
                var isMajor = field.IsEdgeMajorRiver(x, y, dx, dy);

                if (borderStats.TryGetValue(nLabel, out var prev))
                {
                    borderStats[nLabel] = (
                        prev.BorderKm + edgeKm,
                        prev.RiverPenaltyKm + edgeKm * riverPen,
                        prev.HasMajorRiver || isMajor);
                }
                else
                {
                    borderStats[nLabel] = (edgeKm, edgeKm * riverPen, isMajor);
                }
            }
        }

        var best = -1;
        var bestScore = double.NegativeInfinity;
        foreach (var (candidate, stat) in borderStats)
        {
            // Strongly prefer crossing a land border first, then a minor tributary, keeping major rivers intact.
            var avgRiverPen = stat.RiverPenaltyKm / Math.Max(1e-6, stat.BorderKm);
            var majorMult = stat.HasMajorRiver ? 4.0 : 1.0;
            var penalty = 1.0 + 10.0 * guidance.RiverWeight * avgRiverPen * majorMult;
            var score = stat.BorderKm / penalty;

            if (score > bestScore || (Math.Abs(score - bestScore) <= 1e-12 && (best < 0 || candidate < best)))
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    private static void PruneNarrowCorridors(
        RegionTerrainField field,
        int[] labels,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var length = field.Length;
        var isInner = new bool[length];
        var isCore = new bool[length];
        var visited = new bool[length];
        var bfs = new Queue<int>();

        for (var pass = 0; pass < 2; pass++)
        {
            Array.Fill(isInner, false);
            Array.Fill(isCore, false);
            Array.Fill(visited, false);

            var regionCellCounts = new Dictionary<int, int>();

            // A cell is "inner" if none of its 4-neighbors belongs to a different region.
            for (var sy = 0; sy < h; sy++)
            {
                var rowOff = sy * w;
                for (var sx = 0; sx < w; sx++)
                {
                    var idx = rowOff + sx;
                    var self = labels[idx];
                    if (self <= 0)
                        continue;

                    regionCellCounts[self] = regionCellCounts.TryGetValue(self, out var cnt) ? cnt + 1 : 1;

                    var touchesOtherRegion = false;
                    foreach (var (dx, dy) in Offsets4)
                    {
                        var nx = sx + dx;
                        var ny = sy + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                            continue;

                        var nLabel = labels[ny * w + nx];
                        if (nLabel > 0 && nLabel != self)
                        {
                            touchesOtherRegion = true;
                            break;
                        }
                    }

                    if (!touchesOtherRegion)
                        isInner[idx] = true;
                }
            }

            // A cell belongs to the thick core (>= 3 sub-cells wide) if it is inner or 4-adjacent to an inner cell of the same region.
            for (var sy = 0; sy < h; sy++)
            {
                var rowOff = sy * w;
                for (var sx = 0; sx < w; sx++)
                {
                    var idx = rowOff + sx;
                    var self = labels[idx];
                    if (self <= 0)
                        continue;

                    if (isInner[idx])
                    {
                        isCore[idx] = true;
                        continue;
                    }

                    foreach (var (dx, dy) in Offsets4)
                    {
                        var nx = sx + dx;
                        var ny = sy + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                            continue;

                        var nIdx = ny * w + nx;
                        if (labels[nIdx] == self && isInner[nIdx])
                        {
                            isCore[idx] = true;
                            break;
                        }
                    }
                }
            }

            var prunedAny = false;
            var pocket = new List<int>();
            var neighborEdges = new Dictionary<int, (int Edges, double RiverPenSum, bool HasMajor)>();

            for (var i = 0; i < length; i++)
            {
                var self = labels[i];
                if (self <= 0 || isCore[i] || visited[i])
                    continue;

                pocket.Clear();
                bfs.Clear();
                visited[i] = true;
                bfs.Enqueue(i);

                while (bfs.Count > 0)
                {
                    var curr = bfs.Dequeue();
                    pocket.Add(curr);
                    var cx = curr % w;
                    var cy = curr / w;
                    foreach (var (dx, dy) in Offsets4)
                    {
                        var nx = cx + dx;
                        var ny = cy + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                            continue;

                        var next = ny * w + nx;
                        if (visited[next] || labels[next] != self || isCore[next])
                            continue;

                        visited[next] = true;
                        bfs.Enqueue(next);
                    }
                }

                // Only prune small protruding thin strips (< 20% of region size).
                var regionSize = regionCellCounts[self];
                if (pocket.Count == 0 || pocket.Count * 5 > regionSize)
                    continue;

                var coreEdges = 0;
                var coreRiverPenSum = 0.0;
                neighborEdges.Clear();

                foreach (var idx in pocket)
                {
                    var x = idx % w;
                    var y = idx / w;
                    foreach (var (dx, dy) in Offsets4)
                    {
                        var nx = x + dx;
                        var ny = y + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                            continue;

                        var nIdx = ny * w + nx;
                        var nLabel = labels[nIdx];
                        if (nLabel <= 0)
                            continue;

                        var riverPen = field.GetEdgeRiverPenalty(x, y, dx, dy);
                        if (nLabel == self)
                        {
                            if (isCore[nIdx])
                            {
                                coreEdges++;
                                coreRiverPenSum += riverPen;
                            }

                            continue;
                        }

                        var isMajor = field.IsEdgeMajorRiver(x, y, dx, dy);
                        if (neighborEdges.TryGetValue(nLabel, out var prev))
                            neighborEdges[nLabel] = (prev.Edges + 1, prev.RiverPenSum + riverPen, prev.HasMajor || isMajor);
                        else
                            neighborEdges[nLabel] = (1, riverPen, isMajor);
                    }
                }

                if (neighborEdges.Count == 0)
                    continue;

                var bestCand = -1;
                var bestCandEdges = 0;
                var bestCandScore = double.NegativeInfinity;
                var bestCandAvgRiver = 0.0;
                var bestCandMajor = false;

                foreach (var (cand, stat) in neighborEdges)
                {
                    var avgPen = stat.RiverPenSum / stat.Edges;
                    var majorMult = stat.HasMajor ? 4.5 : 1.0;
                    var score = stat.Edges / (1.0 + 8.0 * guidance.RiverWeight * avgPen * majorMult);
                    if (score > bestCandScore || (Math.Abs(score - bestCandScore) <= 1e-12 && (bestCand < 0 || cand < bestCand)))
                    {
                        bestCand = cand;
                        bestCandEdges = stat.Edges;
                        bestCandScore = score;
                        bestCandAvgRiver = avgPen;
                        bestCandMajor = stat.HasMajor;
                    }
                }

                if (bestCand <= 0)
                    continue;

                var coreAvgRiver = coreEdges > 0 ? coreRiverPenSum / coreEdges : 0.0;
                var crossesOnlyMinorOrLand = !bestCandMajor || coreAvgRiver > bestCandAvgRiver;
                var isNarrowProtrusion = bestCandEdges > coreEdges && (bestCandEdges >= coreEdges * 2 || pocket.Count <= 4);

                if (crossesOnlyMinorOrLand && isNarrowProtrusion)
                {
                    foreach (var idx in pocket)
                        labels[idx] = bestCand;
                    prunedAny = true;
                }
            }

            if (!prunedAny)
                break;
        }
    }

    private static void SmoothSingleCellSpikes(
        RegionTerrainField field,
        int[] labels,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var changes = new List<(int Idx, int NewLabel)>();

        for (var pass = 0; pass < 2; pass++)
        {
            changes.Clear();
            var candStats = new Dictionary<int, (int Count, float RiverPenSum, bool HasMajor)>(4);

            for (var sy = 1; sy < h - 1; sy++)
            {
                var rowOff = sy * w;
                for (var sx = 1; sx < w - 1; sx++)
                {
                    var idx = rowOff + sx;
                    var self = labels[idx];
                    if (self <= 0)
                        continue;

                    var sameCount = 0;
                    var selfRiverPenSum = 0f;
                    candStats.Clear();

                    foreach (var (dx, dy) in Offsets4)
                    {
                        var nLabel = labels[(sy + dy) * w + (sx + dx)];
                        var riverPen = guidance.RiverWeight > 0 ? field.GetEdgeRiverPenalty(sx, sy, dx, dy) : 0f;
                        if (nLabel == self)
                        {
                            sameCount++;
                            selfRiverPenSum += riverPen;
                            continue;
                        }

                        if (nLabel <= 0)
                            continue;

                        var isMajor = guidance.RiverWeight > 0 && field.IsEdgeMajorRiver(sx, sy, dx, dy);
                        if (candStats.TryGetValue(nLabel, out var prev))
                            candStats[nLabel] = (prev.Count + 1, prev.RiverPenSum + riverPen, prev.HasMajor || isMajor);
                        else
                            candStats[nLabel] = (1, riverPen, isMajor);
                    }

                    if (sameCount > 1 || candStats.Count == 0)
                        continue;

                    var bestCand = -1;
                    var bestCount = 0;
                    var bestRiverPenSum = float.PositiveInfinity;
                    var bestHasMajor = true;

                    foreach (var (cand, stat) in candStats)
                    {
                        if (stat.Count > bestCount ||
                            (stat.Count == bestCount && stat.RiverPenSum < bestRiverPenSum - 1e-6f) ||
                            (stat.Count == bestCount && Math.Abs(stat.RiverPenSum - bestRiverPenSum) <= 1e-6f && (bestCand < 0 || cand < bestCand)))
                        {
                            bestCand = cand;
                            bestCount = stat.Count;
                            bestRiverPenSum = stat.RiverPenSum;
                            bestHasMajor = stat.HasMajor;
                        }
                    }

                    if (bestCand <= 0 || bestCount < 3)
                        continue;

                    // Allow removing 1-cell spikes when:
                    // 1) no river lies between the spike and the surrounding neighbor;
                    // 2) the spike is actually separated from its own region by a stronger river barrier (1-pixel river orphan);
                    // 3) only a minor tributary separates the 1-cell spike from a 3-side surrounding neighbor.
                    var selfAvgPen = sameCount > 0 ? selfRiverPenSum / sameCount : 0f;
                    var candAvgPen = bestRiverPenSum / bestCount;
                    if (bestRiverPenSum <= 1e-6f || selfAvgPen > candAvgPen + 1e-6f || !bestHasMajor)
                        changes.Add((idx, bestCand));
                }
            }

            if (changes.Count == 0)
                break;

            foreach (var (idx, newLabel) in changes)
                labels[idx] = newLabel;
        }
    }

    private static int[] DilateLabelsToCollar(RegionTerrainField field, int[] labels)
    {
        var w = field.Width;
        var h = field.Height;
        var length = field.Length;
        var dilated = new int[length];
        var dist = new int[length];
        Array.Fill(dist, -1);

        var queue = new Queue<int>(field.LandSubCellCount / 4 + 16);
        for (var i = 0; i < length; i++)
        {
            var label = labels[i];
            if (label <= 0)
                continue;

            dilated[i] = label;
            dist[i] = 0;

            var cx = i % w;
            var cy = i / w;
            var touchesOutside = false;
            foreach (var (dx, dy) in Offsets4)
            {
                var nx = cx + dx;
                var ny = cy + dy;
                if ((uint)nx < (uint)w && (uint)ny < (uint)h && labels[ny * w + nx] <= 0)
                {
                    touchesOutside = true;
                    break;
                }
            }

            if (touchesOutside)
                queue.Enqueue(i);
        }

        var maxDist = field.CollarSubCells;
        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            var currDist = dist[curr];
            if (currDist >= maxDist)
                continue;

            var label = dilated[curr];
            var cx = curr % w;
            var cy = curr / w;
            var nextDist = currDist + 1;

            foreach (var (dx, dy) in Offsets8)
            {
                var nx = cx + dx;
                var ny = cy + dy;
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                    continue;

                var next = ny * w + nx;
                if (dist[next] >= 0)
                    continue;

                dilated[next] = label;
                dist[next] = nextDist;
                queue.Enqueue(next);
            }
        }

        return dilated;
    }

    private readonly record struct ArcSegmentRun(int StartVertex, int EndVertex, int RiverId);

    private static SharedArcGridPolygonizer.ArcGeometryPlan?[] BuildRiverAwareArcPlans(
        RegionTerrainField field,
        int[] dilatedLabels,
        IReadOnlyList<SharedArcGridPolygonizer.TracedArc> arcs,
        double originXMapUnits,
        double originYMapUnits,
        double unitsPerCell,
        int internalSmoothingIterations,
        double internalTolerance)
    {
        var plans = new SharedArcGridPolygonizer.ArcGeometryPlan?[arcs.Count];
        var edgeRiverIdsByArc = new int[arcs.Count][];

        // 1. Classify every grid edge of every interior open arc as river-following or land,
        //    bridging 1-2-edge diagonal stair steps that trace the same river polyline.
        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if (arc.RightLabel <= 0 || arc.LeftLabel <= 0 || arc.IsClosedLoop || arc.GridVertices.Count < 2)
                continue;

            edgeRiverIdsByArc[i] = ClassifyArcRiverEdges(field, arc.GridVertices, originXMapUnits, originYMapUnits, unitsPerCell);
        }

        // 2. Consistently snap interior triple-junction vertices touching a river onto that river's polyline
        //    so adjacent river-locked arcs meet seamlessly on the channel without kinks back to grid corners.
        var snappedJunctions = ComputeRiverSnappedJunctions(
            field,
            dilatedLabels,
            arcs,
            edgeRiverIdsByArc,
            originXMapUnits,
            originYMapUnits,
            unitsPerCell);

        // 3. Build per-arc plans: river sub-runs are locked directly to RiverSegment.Polyline (never Chaikin-smoothed),
        //    while land sub-runs between pinned junctions and river anchor points receive BoundarySmoothingIterations.
        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if (arc.RightLabel <= 0 || arc.LeftLabel <= 0 || arc.IsClosedLoop || arc.GridVertices.Count < 2)
                continue;

            var gridCoords = SharedArcGridPolygonizer.GridVerticesToCoordinates(arc.GridVertices, originXMapUnits, originYMapUnits, unitsPerCell);
            var startSnapped = snappedJunctions.TryGetValue(arc.GridVertices[0], out var sPos);
            var endSnapped = snappedJunctions.TryGetValue(arc.GridVertices[^1], out var ePos);
            if (startSnapped)
                gridCoords[0] = sPos!.Copy();
            if (endSnapped)
                gridCoords[^1] = ePos!.Copy();

            var edgeRivers = edgeRiverIdsByArc[i];
            var runs = BuildArcRuns(edgeRivers);
            var hasRiverRun = runs.Any(r => r.RiverId > 0);

            if (!hasRiverRun)
            {
                if (!startSnapped && !endSnapped)
                    continue;

                plans[i] = new SharedArcGridPolygonizer.ArcGeometryPlan
                {
                    IsRiverLocked = false,
                    RiverPreservingLevelCount = 0,
                    Levels = SharedArcGridPolygonizer.BuildStandardInteriorLevels(gridCoords, internalSmoothingIterations, internalTolerance)
                };
                continue;
            }

            plans[i] = BuildSegmentedRiverArcPlan(
                field,
                gridCoords,
                runs,
                unitsPerCell,
                internalSmoothingIterations,
                internalTolerance);
        }

        return plans;
    }

    private static int[] ClassifyArcRiverEdges(
        RegionTerrainField field,
        List<SharedArcGridPolygonizer.GridVertex> gv,
        double originXMapUnits,
        double originYMapUnits,
        double unitsPerCell)
    {
        var totalEdges = gv.Count - 1;
        var edgeRivers = new int[totalEdges];
        for (var e = 0; e < totalEdges; e++)
            edgeRivers[e] = GetGridEdgeRiverId(field, gv[e], gv[e + 1]);

        // Bridge 1- or 2-edge diagonal stair steps whose vertices lie right alongside the same river polyline.
        var maxBridgeDist = unitsPerCell * 0.95;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var e = 0; e < totalEdges; e++)
            {
                if (edgeRivers[e] > 0)
                    continue;

                var leftId = e > 0 ? edgeRivers[e - 1] : 0;
                var rightId = e + 1 < totalEdges ? edgeRivers[e + 1] : 0;
                var candId = 0;
                if (leftId > 0 && leftId == rightId)
                {
                    candId = leftId;
                }
                else if (leftId > 0 && rightId == 0 && e + 2 < totalEdges && edgeRivers[e + 2] == leftId)
                {
                    candId = leftId;
                }
                else if (leftId > 0 || rightId > 0)
                {
                    candId = leftId > 0 ? leftId : rightId;
                }

                if (candId <= 0 || !field.RiverPolylinesMapUnits.TryGetValue(candId, out var riverCoords) || riverCoords.Length < 2)
                    continue;

                var midX = originXMapUnits + 0.5 * (gv[e].X + gv[e + 1].X) * unitsPerCell;
                var midY = originYMapUnits + 0.5 * (gv[e].Y + gv[e + 1].Y) * unitsPerCell;
                var proj = ProjectOntoPolyline(riverCoords, new Coordinate(midX, midY));
                if (proj.Distance <= maxBridgeDist)
                    edgeRivers[e] = candId;
            }
        }

        // Remove isolated 1-edge accidental river crossings that do not run along a river.
        for (var e = 0; e < totalEdges; e++)
        {
            if (edgeRivers[e] <= 0)
                continue;
            var prev = e > 0 ? edgeRivers[e - 1] : 0;
            var next = e + 1 < totalEdges ? edgeRivers[e + 1] : 0;
            if (prev == 0 && next == 0)
                edgeRivers[e] = 0;
        }

        return edgeRivers;
    }

    private static int GetGridEdgeRiverId(
        RegionTerrainField field,
        SharedArcGridPolygonizer.GridVertex a,
        SharedArcGridPolygonizer.GridVertex b)
    {
        if (b.X == a.X + 1)
            return field.GetEdgeRiverId(a.X, a.Y - 1, 0, 1);
        if (b.X == a.X - 1)
            return field.GetEdgeRiverId(b.X, a.Y - 1, 0, 1);
        if (b.Y == a.Y + 1)
            return field.GetEdgeRiverId(a.X - 1, a.Y, 1, 0);
        if (b.Y == a.Y - 1)
            return field.GetEdgeRiverId(a.X - 1, b.Y, 1, 0);
        return 0;
    }

    private static Dictionary<SharedArcGridPolygonizer.GridVertex, Coordinate> ComputeRiverSnappedJunctions(
        RegionTerrainField field,
        int[] dilatedLabels,
        IReadOnlyList<SharedArcGridPolygonizer.TracedArc> arcs,
        int[][] edgeRiverIdsByArc,
        double originXMapUnits,
        double originYMapUnits,
        double unitsPerCell)
    {
        var w = field.Width;
        var h = field.Height;
        var candidateRiversByJunction = new Dictionary<SharedArcGridPolygonizer.GridVertex, HashSet<int>>();
        var minIncidentArcLen = new Dictionary<SharedArcGridPolygonizer.GridVertex, int>();

        void RecordEndpoint(SharedArcGridPolygonizer.GridVertex v, int edgeRiverId, int arcEdgeCount)
        {
            if (!minIncidentArcLen.TryGetValue(v, out var prevLen) || arcEdgeCount < prevLen)
                minIncidentArcLen[v] = arcEdgeCount;

            if (edgeRiverId <= 0)
                return;

            if (!candidateRiversByJunction.TryGetValue(v, out var set))
            {
                set = [];
                candidateRiversByJunction[v] = set;
            }

            set.Add(edgeRiverId);
        }

        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            if (arc.IsClosedLoop || arc.GridVertices.Count < 2)
                continue;

            var edgeCount = arc.GridVertices.Count - 1;
            var edgeRivers = edgeRiverIdsByArc[i];
            var startRiver = edgeRivers is not null && edgeRivers.Length > 0 ? edgeRivers[0] : 0;
            var endRiver = edgeRivers is not null && edgeRivers.Length > 0 ? edgeRivers[^1] : 0;

            RecordEndpoint(arc.GridVertices[0], startRiver, edgeCount);
            RecordEndpoint(arc.GridVertices[^1], endRiver, edgeCount);
        }

        var snapped = new Dictionary<SharedArcGridPolygonizer.GridVertex, Coordinate>();
        var maxSnapShift = unitsPerCell * 0.50;

        foreach (var (v, riverSet) in candidateRiversByJunction)
        {
            // Keep collar/outer-border junctions untouched and avoid shifting junctions on 1-2 cell tight bottlenecks.
            if (v.X <= 0 || v.X >= w || v.Y <= 0 || v.Y >= h)
                continue;
            if (minIncidentArcLen.TryGetValue(v, out var minLen) && minLen < 3)
                continue;

            var tl = dilatedLabels[(v.Y - 1) * w + (v.X - 1)];
            var tr = dilatedLabels[(v.Y - 1) * w + v.X];
            var bl = dilatedLabels[v.Y * w + (v.X - 1)];
            var br = dilatedLabels[v.Y * w + v.X];
            if (tl <= 0 || tr <= 0 || bl <= 0 || br <= 0)
                continue;

            // Choose the highest-hierarchy incident river (major first, then highest Strahler order, then lowest id).
            var bestRiverId = -1;
            var bestIsMajor = false;
            var bestOrder = -1;
            foreach (var rid in riverSet)
            {
                var (isMajor, order) = field.RiverMetadata.TryGetValue(rid, out var meta) ? meta : (false, 1);
                if (bestRiverId < 0 ||
                    (isMajor && !bestIsMajor) ||
                    (isMajor == bestIsMajor && order > bestOrder) ||
                    (isMajor == bestIsMajor && order == bestOrder && rid < bestRiverId))
                {
                    bestRiverId = rid;
                    bestIsMajor = isMajor;
                    bestOrder = order;
                }
            }

            if (bestRiverId <= 0 || !field.RiverPolylinesMapUnits.TryGetValue(bestRiverId, out var riverCoords) || riverCoords.Length < 2)
                continue;

            var gridPt = new Coordinate(originXMapUnits + v.X * unitsPerCell, originYMapUnits + v.Y * unitsPerCell);
            var proj = ProjectOntoPolyline(riverCoords, gridPt);
            if (proj.Distance <= maxSnapShift)
                snapped[v] = proj.Point;
        }

        return snapped;
    }

    private static List<ArcSegmentRun> BuildArcRuns(int[] edgeRivers)
    {
        var runs = new List<ArcSegmentRun>();
        if (edgeRivers.Length == 0)
            return runs;

        var start = 0;
        var currentRiver = edgeRivers[0];
        for (var e = 1; e < edgeRivers.Length; e++)
        {
            if (edgeRivers[e] == currentRiver)
                continue;

            runs.Add(new ArcSegmentRun(start, e, currentRiver));
            start = e;
            currentRiver = edgeRivers[e];
        }

        runs.Add(new ArcSegmentRun(start, edgeRivers.Length, currentRiver));
        return runs;
    }

    private static SharedArcGridPolygonizer.ArcGeometryPlan BuildSegmentedRiverArcPlan(
        RegionTerrainField field,
        Coordinate[] gridCoords,
        List<ArcSegmentRun> runs,
        double unitsPerCell,
        int internalSmoothingIterations,
        double internalTolerance)
    {
        // Compute anchor points at internal land <-> river or river <-> river transitions.
        var anchors = new Coordinate[runs.Count + 1];
        anchors[0] = gridCoords[0].Copy();
        anchors[runs.Count] = gridCoords[^1].Copy();

        var maxInternalAnchorSnap = unitsPerCell * 1.25;
        for (var r = 1; r < runs.Count; r++)
        {
            var vIdx = runs[r].StartVertex;
            var basePt = gridCoords[vIdx];
            var prevRiver = runs[r - 1].RiverId;
            var nextRiver = runs[r].RiverId;
            var targetRiver = PickPreferredRiver(field, prevRiver, nextRiver);

            if (targetRiver > 0 && field.RiverPolylinesMapUnits.TryGetValue(targetRiver, out var riverCoords) && riverCoords.Length >= 2)
            {
                var proj = ProjectOntoPolyline(riverCoords, basePt);
                anchors[r] = proj.Distance <= maxInternalAnchorSnap ? proj.Point.Copy() : basePt.Copy();
            }
            else
            {
                anchors[r] = basePt.Copy();
            }
        }

        // Extract exact river-locked coordinates for each river run (never Chaikin-smoothed).
        var riverRunCoords = new Coordinate[runs.Count][];
        var anyRiverLocked = false;
        var hasLandRuns = false;

        for (var r = 0; r < runs.Count; r++)
        {
            var run = runs[r];
            if (run.RiverId <= 0)
            {
                hasLandRuns = true;
                continue;
            }

            var snapped = TryExtractRiverRunCoords(field, run.RiverId, gridCoords, run.StartVertex, run.EndVertex, anchors[r], anchors[r + 1], unitsPerCell);
            if (snapped is { Length: >= 2 })
            {
                riverRunCoords[r] = snapped;
                anyRiverLocked = true;
            }
            else
            {
                hasLandRuns = true;
            }
        }

        var fallbackLevels = SharedArcGridPolygonizer.BuildStandardInteriorLevels(gridCoords, internalSmoothingIterations, internalTolerance);
        if (!anyRiverLocked)
        {
            return new SharedArcGridPolygonizer.ArcGeometryPlan
            {
                IsRiverLocked = false,
                RiverPreservingLevelCount = 0,
                Levels = fallbackLevels
            };
        }

        Coordinate[] ComposeArcWithLandMode(int landMode)
        {
            var combined = new List<Coordinate>(gridCoords.Length * 2);
            for (var r = 0; r < runs.Count; r++)
            {
                Coordinate[] piece;
                if (riverRunCoords[r] is { Length: >= 2 } locked)
                {
                    // River-locked sub-arc: preserve RiverMeanderSimulator curve directly without Chaikin smoothing.
                    piece = locked;
                }
                else
                {
                    var run = runs[r];
                    var subGrid = ExtractSubGridCoords(gridCoords, run.StartVertex, run.EndVertex, anchors[r], anchors[r + 1]);
                    piece = landMode switch
                    {
                        0 when internalSmoothingIterations > 0 && subGrid.Length >= 3 =>
                            SharedArcGridPolygonizer.SimplifyPinnedPolyline(
                                SharedArcGridPolygonizer.ChaikinSmoothPinned(subGrid, internalSmoothingIterations),
                                internalTolerance),
                        1 when subGrid.Length >= 3 =>
                            SharedArcGridPolygonizer.SimplifyPinnedPolyline(
                                SharedArcGridPolygonizer.LaplacianSmoothPinned(subGrid, iterations: 2, alpha: 0.35),
                                internalTolerance * 0.5),
                        2 when subGrid.Length >= 3 =>
                            SharedArcGridPolygonizer.SimplifyPinnedPolyline(
                                SharedArcGridPolygonizer.LaplacianSmoothPinned(subGrid, iterations: 1, alpha: 0.20),
                                internalTolerance * 0.25),
                        _ => SharedArcGridPolygonizer.CollapseCollinearCoordinates(subGrid)
                    };
                }

                var startK = combined.Count == 0 ? 0 : 1;
                for (var k = startK; k < piece.Length; k++)
                {
                    if (combined.Count == 0 || !combined[^1].Equals2D(piece[k], 1e-7))
                        combined.Add(piece[k].Copy());
                }
            }

            if (combined.Count < 2)
                return [gridCoords[0].Copy(), gridCoords[^1].Copy()];
            if (!combined[^1].Equals2D(gridCoords[^1], 1e-7))
                combined.Add(gridCoords[^1].Copy());
            return combined.ToArray();
        }

        var levels = new List<Coordinate[]>(7);
        int riverPreservingCount;
        if (hasLandRuns && internalSmoothingIterations > 0)
        {
            levels.Add(ComposeArcWithLandMode(0));
            levels.Add(ComposeArcWithLandMode(1));
            levels.Add(ComposeArcWithLandMode(2));
            levels.Add(ComposeArcWithLandMode(3));
            riverPreservingCount = 4;
        }
        else
        {
            levels.Add(ComposeArcWithLandMode(3));
            riverPreservingCount = 1;
        }

        // Last-resort fallbacks if the river-locked geometry itself causes a local topological conflict:
        // prefer gentle Laplacian over a 90-degree staircase, falling back to raw grid only if strictly necessary.
        if (gridCoords.Length >= 3)
        {
            levels.Add(SharedArcGridPolygonizer.SimplifyPinnedPolyline(
                SharedArcGridPolygonizer.LaplacianSmoothPinned(gridCoords, iterations: 2, alpha: 0.35),
                internalTolerance * 0.5));
            levels.Add(SharedArcGridPolygonizer.SimplifyPinnedPolyline(
                SharedArcGridPolygonizer.LaplacianSmoothPinned(gridCoords, iterations: 1, alpha: 0.20),
                internalTolerance * 0.25));
        }

        levels.Add(SharedArcGridPolygonizer.CollapseCollinearCoordinates(gridCoords));

        return new SharedArcGridPolygonizer.ArcGeometryPlan
        {
            IsRiverLocked = true,
            RiverPreservingLevelCount = riverPreservingCount,
            Levels = levels.ToArray()
        };
    }

    private static int PickPreferredRiver(RegionTerrainField field, int riverA, int riverB)
    {
        if (riverA <= 0) return riverB;
        if (riverB <= 0) return riverA;

        var metaA = field.RiverMetadata.TryGetValue(riverA, out var a) ? a : (IsMajor: false, Order: 1);
        var metaB = field.RiverMetadata.TryGetValue(riverB, out var b) ? b : (IsMajor: false, Order: 1);
        if (metaA.IsMajor != metaB.IsMajor)
            return metaA.IsMajor ? riverA : riverB;
        if (metaA.Order != metaB.Order)
            return metaA.Order > metaB.Order ? riverA : riverB;
        return Math.Min(riverA, riverB);
    }

    private static Coordinate[] ExtractSubGridCoords(
        Coordinate[] gridCoords,
        int startVertex,
        int endVertex,
        Coordinate startAnchor,
        Coordinate endAnchor)
    {
        var count = endVertex - startVertex + 1;
        var sub = new Coordinate[count];
        for (var i = 0; i < count; i++)
            sub[i] = gridCoords[startVertex + i].Copy();
        sub[0] = startAnchor.Copy();
        sub[^1] = endAnchor.Copy();
        return sub;
    }

    private static Coordinate[]? TryExtractRiverRunCoords(
        RegionTerrainField field,
        int riverId,
        Coordinate[] gridCoords,
        int startVertex,
        int endVertex,
        Coordinate startAnchor,
        Coordinate endAnchor,
        double unitsPerCell)
    {
        if (!field.RiverPolylinesMapUnits.TryGetValue(riverId, out var riverCoords) || riverCoords.Length < 2)
            return null;

        var maxSnapDist = unitsPerCell * 1.65;
        var startProj = ProjectOntoPolyline(riverCoords, startAnchor);
        var endProj = ProjectOntoPolyline(riverCoords, endAnchor);
        if (startProj.Distance > maxSnapDist || endProj.Distance > maxSnapDist)
            return null;

        var extracted = ExtractPolylineSlice(riverCoords, startProj, endProj);
        if (extracted.Count < 2)
            return null;

        var runEnv = new Envelope();
        runEnv.ExpandToInclude(startAnchor);
        runEnv.ExpandToInclude(endAnchor);
        for (var v = startVertex; v <= endVertex; v++)
            runEnv.ExpandToInclude(gridCoords[v]);
        runEnv.ExpandBy(unitsPerCell * 1.75);

        var result = new List<Coordinate>(extracted.Count + 2) { startAnchor.Copy() };
        var endpointSkipDist = unitsPerCell * 0.08;

        for (var i = 0; i < extracted.Count; i++)
        {
            var pt = extracted[i];
            if (!runEnv.Contains(pt))
                return null;
            if (pt.Distance(startAnchor) <= endpointSkipDist || pt.Distance(endAnchor) <= endpointSkipDist)
                continue;
            if (result[^1].Distance(pt) > 1e-6)
                result.Add(pt.Copy());
        }

        if (result[^1].Distance(endAnchor) > 1e-6)
            result.Add(endAnchor.Copy());

        if (result.Count < 2)
            return null;

        var rawLen = 0.0;
        for (var v = startVertex; v < endVertex; v++)
            rawLen += gridCoords[v].Distance(gridCoords[v + 1]);

        var snappedLen = PolylineLength(result);
        if (snappedLen > Math.Max(rawLen * 2.25, rawLen + unitsPerCell * 3.0))
            return null;

        // Preserve RiverMeanderSimulator curves faithfully: only remove near-collinear micro-jitter, never Chaikin-smooth.
        var simplified = SharedArcGridPolygonizer.SimplifyPinnedPolyline(result.ToArray(), unitsPerCell * 0.02);
        if (SharedArcGridPolygonizer.HasSelfIntersection(simplified))
            return null;

        return simplified;
    }

    private readonly record struct PolylineProjection(int SegmentIndex, double T, Coordinate Point, double Distance, double AlongLength);

    private static PolylineProjection ProjectOntoPolyline(Coordinate[] line, Coordinate target)
    {
        var best = new PolylineProjection(0, 0.0, line[0], double.PositiveInfinity, 0.0);
        var accum = 0.0;

        for (var i = 0; i < line.Length - 1; i++)
        {
            var a = line[i];
            var b = line[i + 1];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var segLenSq = dx * dx + dy * dy;
            var segLen = Math.Sqrt(segLenSq);
            if (segLen <= 1e-9)
                continue;

            var t = Math.Clamp(((target.X - a.X) * dx + (target.Y - a.Y) * dy) / segLenSq, 0.0, 1.0);
            var px = a.X + t * dx;
            var py = a.Y + t * dy;
            var dist = Math.Sqrt((target.X - px) * (target.X - px) + (target.Y - py) * (target.Y - py));
            if (dist < best.Distance)
                best = new PolylineProjection(i, t, new Coordinate(px, py), dist, accum + t * segLen);

            accum += segLen;
        }

        return best;
    }

    private static List<Coordinate> ExtractPolylineSlice(
        Coordinate[] line,
        PolylineProjection start,
        PolylineProjection end)
    {
        var forward = end.AlongLength >= start.AlongLength;
        var a = forward ? start : end;
        var b = forward ? end : start;

        var coords = new List<Coordinate> { a.Point.Copy() };
        for (var i = a.SegmentIndex + 1; i <= b.SegmentIndex; i++)
            coords.Add(line[i].Copy());
        coords.Add(b.Point.Copy());

        if (!forward)
            coords.Reverse();

        return coords;
    }

    private static double PolylineLength(IReadOnlyList<Coordinate> coords)
    {
        var len = 0.0;
        for (var i = 0; i < coords.Count - 1; i++)
            len += coords[i].Distance(coords[i + 1]);
        return len;
    }

    private static List<Polygon> ClipAndEnsureSinglePolygonPerRegion(
        Dictionary<int, Geometry> polygonized,
        Polygon landmass,
        IPreparedGeometry preparedLandmass)
    {
        var primaryByLabel = new Dictionary<int, Polygon>(polygonized.Count);
        var detachedFragments = new List<(int SourceLabel, Polygon Fragment)>();

        foreach (var (label, geom) in polygonized.OrderBy(p => p.Key))
        {
            if (geom is Polygon directPoly && directPoly.IsValid && preparedLandmass.Covers(directPoly))
            {
                primaryByLabel[label] = directPoly;
                continue;
            }

            if (!preparedLandmass.Intersects(geom))
                continue;

            Geometry clipped;
            try
            {
                clipped = GeometryOverlayOps.RobustIntersection(geom, landmass);
            }
            catch (TopologyException)
            {
                clipped = GeometryOverlayOps.RobustIntersection(geom.Buffer(0), landmass);
            }

            if (clipped.IsEmpty)
                continue;

            var polys = SharedArcGridPolygonizer.ExtractPolygons(clipped)
                .Where(p => !p.IsEmpty && p.IsValid && p.Area > 1e-9)
                .ToList();
            if (polys.Count == 0)
                continue;

            if (polys.Count == 1)
            {
                primaryByLabel[label] = polys[0];
                continue;
            }

            // Keep the largest component for this region; reassign detached coastal slivers to touching neighbors.
            var largestIdx = 0;
            for (var i = 1; i < polys.Count; i++)
            {
                if (polys[i].Area > polys[largestIdx].Area)
                    largestIdx = i;
            }

            primaryByLabel[label] = polys[largestIdx];
            for (var i = 0; i < polys.Count; i++)
            {
                if (i != largestIdx)
                    detachedFragments.Add((label, polys[i]));
            }
        }

        if (detachedFragments.Count > 0 && primaryByLabel.Count > 0)
        {
            var tree = new STRtree<int>();
            foreach (var (label, poly) in primaryByLabel)
                tree.Insert(poly.EnvelopeInternal, label);
            tree.Build();

            var unmergedFragments = new List<Polygon>();
            foreach (var (sourceLabel, fragment) in detachedFragments)
            {
                var env = new Envelope(fragment.EnvelopeInternal);
                env.ExpandBy(1e-4);
                var bestTarget = -1;
                var bestSharedLen = 0.0;

                foreach (var candidateLabel in tree.Query(env))
                {
                    if (candidateLabel == sourceLabel || !primaryByLabel.TryGetValue(candidateLabel, out var candidatePoly))
                        continue;

                    if (!candidatePoly.EnvelopeInternal.Intersects(env))
                        continue;

                    try
                    {
                        var sharedLen = GeometryOverlayOps.RobustIntersection(fragment.Boundary, candidatePoly.Boundary).Length;
                        if (sharedLen > bestSharedLen || (Math.Abs(sharedLen - bestSharedLen) <= 1e-12 && bestTarget > 0 && candidateLabel < bestTarget))
                        {
                            bestSharedLen = sharedLen;
                            bestTarget = candidateLabel;
                        }
                    }
                    catch (TopologyException)
                    {
                        // Ignore non-noded probe candidates.
                    }
                }

                if (bestTarget > 0 && primaryByLabel.TryGetValue(bestTarget, out var targetPoly))
                {
                    var merged = GeometryOverlayOps.RobustUnion(targetPoly, fragment);
                    if (merged is Polygon mergedPoly && mergedPoly.IsValid)
                    {
                        primaryByLabel[bestTarget] = mergedPoly;
                        continue;
                    }
                }

                unmergedFragments.Add(fragment);
            }

            var result = primaryByLabel.OrderBy(p => p.Key).Select(p => p.Value).ToList();
            result.AddRange(unmergedFragments);
            return result;
        }

        return primaryByLabel.OrderBy(p => p.Key).Select(p => p.Value).ToList();
    }

    private static int BinarySearch(double[] cdf, double target)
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
}
