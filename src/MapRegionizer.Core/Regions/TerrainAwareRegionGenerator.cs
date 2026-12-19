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
        SmoothSingleCellSpikes(field, labels, guidance);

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
            customInteriorArcTransform: guidance.SnapBordersToRivers && field.RiverPolylinesMapUnits.Count > 0
                ? (arc, raw) => TrySnapArcToRiver(field, arc, raw)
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

    private static void SmoothSingleCellSpikes(
        RegionTerrainField field,
        int[] labels,
        RegionTerrainGuidanceOptions guidance)
    {
        var w = field.Width;
        var h = field.Height;
        var changes = new List<(int Idx, int NewLabel)>();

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
                var candidate = -1;
                var candidateCount = 0;
                var crossesRiver = false;

                foreach (var (dx, dy) in Offsets4)
                {
                    var nLabel = labels[(sy + dy) * w + (sx + dx)];
                    if (nLabel == self)
                    {
                        sameCount++;
                        continue;
                    }

                    if (nLabel <= 0)
                        continue;

                    if (guidance.RiverWeight > 0 && field.GetEdgeRiverPenalty(sx, sy, dx, dy) > 0f)
                    {
                        crossesRiver = true;
                        continue;
                    }

                    if (candidate < 0)
                    {
                        candidate = nLabel;
                        candidateCount = 1;
                    }
                    else if (candidate == nLabel)
                    {
                        candidateCount++;
                    }
                }

                if (!crossesRiver && sameCount <= 1 && candidate > 0 && candidateCount >= 3)
                    changes.Add((idx, candidate));
            }
        }

        foreach (var (idx, newLabel) in changes)
            labels[idx] = newLabel;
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

    private static Coordinate[]? TrySnapArcToRiver(
        RegionTerrainField field,
        SharedArcGridPolygonizer.TracedArc arc,
        Coordinate[] rawCoords)
    {
        var gv = arc.GridVertices;
        if (gv.Count < 4 || rawCoords.Length < 3)
            return null;

        var totalEdges = gv.Count - 1;
        var riverCounts = new Dictionary<int, int>();

        for (var i = 0; i < totalEdges; i++)
        {
            var a = gv[i];
            var b = gv[i + 1];
            int riverId;
            if (b.X == a.X + 1)
                riverId = field.GetEdgeRiverId(a.X, a.Y - 1, 0, 1);
            else if (b.X == a.X - 1)
                riverId = field.GetEdgeRiverId(b.X, a.Y - 1, 0, 1);
            else if (b.Y == a.Y + 1)
                riverId = field.GetEdgeRiverId(a.X - 1, a.Y, 1, 0);
            else if (b.Y == a.Y - 1)
                riverId = field.GetEdgeRiverId(a.X - 1, b.Y, 1, 0);
            else
                continue;

            if (riverId > 0)
                riverCounts[riverId] = riverCounts.TryGetValue(riverId, out var c) ? c + 1 : 1;
        }

        if (riverCounts.Count == 0)
            return null;

        var dominantRiverId = -1;
        var dominantCount = 0;
        foreach (var (rid, c) in riverCounts)
        {
            if (c > dominantCount || (c == dominantCount && (dominantRiverId < 0 || rid < dominantRiverId)))
            {
                dominantRiverId = rid;
                dominantCount = c;
            }
        }

        if (dominantCount < totalEdges * 0.55 || !field.RiverPolylinesMapUnits.TryGetValue(dominantRiverId, out var riverCoords))
            return null;
        if (riverCoords.Length < 2)
            return null;

        var startPt = rawCoords[0];
        var endPt = rawCoords[^1];
        var maxSnapDist = field.SubUnitsPerCell * 1.75;

        var startProj = ProjectOntoPolyline(riverCoords, startPt);
        var endProj = ProjectOntoPolyline(riverCoords, endPt);
        if (startProj.Distance > maxSnapDist || endProj.Distance > maxSnapDist)
            return null;

        var extracted = ExtractPolylineSlice(riverCoords, startProj, endProj);
        if (extracted.Count < 2)
            return null;

        var result = new List<Coordinate>(extracted.Count + 2) { startPt.Copy() };
        var arcEnv = new Envelope();
        foreach (var c in rawCoords)
            arcEnv.ExpandToInclude(c);
        arcEnv.ExpandBy(field.SubUnitsPerCell * 1.75);

        for (var i = 0; i < extracted.Count; i++)
        {
            var pt = extracted[i];
            if (!arcEnv.Contains(pt))
                return null;
            if (pt.Distance(startPt) <= field.SubUnitsPerCell * 0.15 || pt.Distance(endPt) <= field.SubUnitsPerCell * 0.15)
                continue;
            if (result[^1].Distance(pt) > 1e-6)
                result.Add(pt.Copy());
        }

        if (result[^1].Distance(endPt) > 1e-6)
            result.Add(endPt.Copy());

        if (result.Count < 2)
            return null;

        var rawLen = PolylineLength(rawCoords);
        var snappedLen = PolylineLength(result);
        if (snappedLen > Math.Max(rawLen * 2.1, rawLen + field.SubUnitsPerCell * 3.0))
            return null;

        return SharedArcGridPolygonizer.SimplifyPinnedPolyline(result.ToArray(), field.SubUnitsPerCell * 0.12);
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
                clipped = geom.Intersection(landmass);
            }
            catch (TopologyException)
            {
                clipped = geom.Buffer(0).Intersection(landmass);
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
                        var sharedLen = fragment.Boundary.Intersection(candidatePoly.Boundary).Length;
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
                    var merged = targetPoly.Union(fragment);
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
