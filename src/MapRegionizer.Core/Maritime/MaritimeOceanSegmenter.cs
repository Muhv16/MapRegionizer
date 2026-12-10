using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;

namespace MapRegionizer.Core.Maritime;

internal sealed record SegmentedOceanSummary(
    int OceanId,
    int CellCount,
    double AreaRatio,
    double MaxClearanceCells,
    double MeanEnclosure,
    int LabelCellX,
    int LabelCellY,
    bool WrapsCylindricalSeam);

internal sealed record SegmentedOceanGrid(
    int Width,
    int Height,
    int[] OceanIds,
    IReadOnlyList<SegmentedOceanSummary> Oceans,
    IReadOnlyList<MaritimeZoneConnection> OceanConnections);

/// <summary>
/// Layer 1 segmentation: partitions 100% of oceanic water into macro-scale ocean basins
/// driven strictly by continental-scale barriers (ignoring smaller islands and archipelagos).
/// </summary>
internal static class MaritimeOceanSegmenter
{
    private static readonly (int Dx, int Dy)[] Offsets4 =
    [
        (-1, 0), (1, 0), (0, -1), (0, 1)
    ];

    public static SegmentedOceanGrid Segment(
        MaritimeDistanceField macroField,
        MaritimeDistanceField fullField,
        MaritimeZoneGenerationOptions options)
    {
        var width = macroField.Width;
        var height = macroField.Height;
        var length = width * height;

        if (macroField.OceanicCellCount == 0)
            return new SegmentedOceanGrid(width, height, new int[length], [], []);

        var charScale = Math.Sqrt((double)width * height);
        var minOceanCells = Math.Max(16, (int)Math.Round(macroField.OceanicCellCount * options.OceanMinAreaRatio));
        var minCoreCells = Math.Max(8, (int)Math.Round(minOceanCells * 0.35));
        var minPeakClearance = Math.Max(3.0, charScale * 0.045);

        // Smooth macro clearance inside oceanic water so flat plateaus do not create micro-peaks.
        var smoothD = SmoothClearance(macroField);

        // Run persistence-filtered watershed over ALL oceanic water using macro continent clearance.
        var basinLabels = RunMacroPersistenceWatershed(
            macroField,
            smoothD,
            options.OceanMergeConstrictionRatio,
            minCoreCells,
            minPeakClearance);

        // Merge any macro basin smaller than minOceanCells into its widest-contact neighbor ocean.
        MergeSmallOceans(macroField, basinLabels, minOceanCells);

        // Guarantee every oceanic water cell has an ocean ID.
        FillUnlabeledOceanicCells(macroField, basinLabels);

        // Gather stats, compute enclosure & label points (pole of inaccessibility on full coastline).
        var cellsByTempId = new Dictionary<int, List<int>>();
        var maxClearanceByTempId = new Dictionary<int, double>();
        var labelCellByTempId = new Dictionary<int, int>();
        var wrapsSeam = new HashSet<int>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var tid = basinLabels[idx];
                if (tid <= 0)
                    continue;

                if (!cellsByTempId.TryGetValue(tid, out var list))
                {
                    list = [];
                    cellsByTempId[tid] = list;
                    maxClearanceByTempId[tid] = -1.0;
                    labelCellByTempId[tid] = idx;
                }

                list.Add(idx);
                var c = fullField.Clearance[idx];
                if (c > maxClearanceByTempId[tid])
                {
                    maxClearanceByTempId[tid] = c;
                    labelCellByTempId[tid] = idx;
                }

                if (macroField.WrapX && x == 0 && basinLabels[row + width - 1] == tid)
                    wrapsSeam.Add(tid);
            }
        }

        if (cellsByTempId.Count == 0)
            return new SegmentedOceanGrid(width, height, new int[length], [], []);

        var horizonRadius = Math.Max(8.0, options.EnclosureHorizonRatio * charScale);
        var enclosureByTempId = new Dictionary<int, double>(cellsByTempId.Count);
        foreach (var (tid, cells) in cellsByTempId)
            enclosureByTempId[tid] = MaritimeBasinSegmenter.ComputeMeanEnclosure(fullField, cells, horizonRadius);

        // Deterministic canonical ID assignment for oceans: descending size, then label (Y, X).
        var orderedTempIds = cellsByTempId.Keys
            .OrderByDescending(tid => cellsByTempId[tid].Count)
            .ThenBy(tid => labelCellByTempId[tid] / width)
            .ThenBy(tid => labelCellByTempId[tid] % width)
            .ToList();

        var remap = new Dictionary<int, int>(orderedTempIds.Count);
        var summaries = new List<SegmentedOceanSummary>(orderedTempIds.Count);
        for (var i = 0; i < orderedTempIds.Count; i++)
        {
            var tid = orderedTempIds[i];
            var oceanId = i + 1;
            remap[tid] = oceanId;
            var labelCell = labelCellByTempId[tid];
            summaries.Add(new SegmentedOceanSummary(
                oceanId,
                cellsByTempId[tid].Count,
                cellsByTempId[tid].Count / (double)macroField.OceanicCellCount,
                maxClearanceByTempId[tid],
                enclosureByTempId[tid],
                labelCell % width,
                labelCell / width,
                wrapsSeam.Contains(tid)));
        }

        var finalOceanIds = new int[length];
        for (var i = 0; i < length; i++)
        {
            var tid = basinLabels[i];
            if (tid > 0 && remap.TryGetValue(tid, out var oid))
                finalOceanIds[i] = oid;
        }

        var oceanConnections = BuildOceanConnections(macroField, fullField, finalOceanIds);
        return new SegmentedOceanGrid(width, height, finalOceanIds, summaries, oceanConnections);
    }

    private static double[] SmoothClearance(MaritimeDistanceField field)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var current = (double[])field.Clearance.Clone();
        var next = new double[length];

        for (var pass = 0; pass < 2; pass++)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    if (!field.IsOceanic[idx])
                        continue;

                    var sum = current[idx] * 2.0;
                    var weight = 2.0;

                    foreach (var (dx, dy) in Offsets4)
                    {
                        var ny = y + dy;
                        if (ny < 0 || ny >= height)
                            continue;

                        var nx = x + dx;
                        if (nx < 0 || nx >= width)
                        {
                            if (!field.WrapX)
                                continue;
                            nx = (nx % width + width) % width;
                        }

                        var n = ny * width + nx;
                        if (!field.IsOceanic[n])
                            continue;

                        sum += current[n];
                        weight += 1.0;
                    }

                    next[idx] = sum / weight;
                }
            }

            (current, next) = (next, current);
        }

        return current;
    }

    private static int[] RunMacroPersistenceWatershed(
        MaritimeDistanceField field,
        double[] smoothD,
        double mergeConstrictionRatio,
        int minCoreCells,
        double minPeakClearance)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        var maxD = 0.0;
        var count = 0;
        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i])
                continue;
            count++;
            if (smoothD[i] > maxD)
                maxD = smoothD[i];
        }

        var labels = new int[length];
        if (count == 0)
            return labels;

        const double bucketScale = 4.0;
        var bucketCount = Math.Max(1, (int)Math.Ceiling(maxD * bucketScale) + 2);
        var bucketCounts = new int[bucketCount];

        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i])
                continue;
            var b = Math.Clamp((int)Math.Round(smoothD[i] * bucketScale), 0, bucketCount - 1);
            bucketCounts[b]++;
        }

        var bucketOffsets = new int[bucketCount];
        var running = 0;
        for (var b = bucketCount - 1; b >= 0; b--)
        {
            bucketOffsets[b] = running;
            running += bucketCounts[b];
        }

        var sortedCells = new int[count];
        var cursor = (int[])bucketOffsets.Clone();
        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i])
                continue;
            var b = Math.Clamp((int)Math.Round(smoothD[i] * bucketScale), 0, bucketCount - 1);
            sortedCells[cursor[b]++] = i;
        }

        var ufParent = new List<int> { 0 };
        var peakD = new List<double> { 0.0 };
        var area = new List<int> { 0 };

        int Find(int id)
        {
            var root = id;
            while (ufParent[root] != root)
                root = ufParent[root];

            while (ufParent[id] != root)
            {
                var next = ufParent[id];
                ufParent[id] = root;
                id = next;
            }

            return root;
        }

        var neighborRoots = new List<int>(4);
        var neighborRootBestD = new List<double>(4);

        foreach (var p in sortedCells)
        {
            var px = p % width;
            var py = p / width;
            var h = smoothD[p];

            neighborRoots.Clear();
            neighborRootBestD.Clear();

            foreach (var (dx, dy) in Offsets4)
            {
                var ny = py + dy;
                if (ny < 0 || ny >= height)
                    continue;

                var nx = px + dx;
                if (nx < 0 || nx >= width)
                {
                    if (!field.WrapX)
                        continue;
                    nx = (nx % width + width) % width;
                }

                var n = ny * width + nx;
                var rawLabel = labels[n];
                if (rawLabel <= 0)
                    continue;

                var root = Find(rawLabel);
                var existing = neighborRoots.IndexOf(root);
                if (existing < 0)
                {
                    neighborRoots.Add(root);
                    neighborRootBestD.Add(smoothD[n]);
                }
                else if (smoothD[n] > neighborRootBestD[existing])
                {
                    neighborRootBestD[existing] = smoothD[n];
                }
            }

            if (neighborRoots.Count == 0)
            {
                var newId = ufParent.Count;
                ufParent.Add(newId);
                peakD.Add(h);
                area.Add(1);
                labels[p] = newId;
                continue;
            }

            if (neighborRoots.Count == 1)
            {
                var r0 = neighborRoots[0];
                labels[p] = r0;
                area[r0]++;
                continue;
            }

            var primaryIdx = 0;
            for (var i = 1; i < neighborRoots.Count; i++)
            {
                var cand = neighborRoots[i];
                var best = neighborRoots[primaryIdx];
                if (peakD[cand] > peakD[best] ||
                    (Math.Abs(peakD[cand] - peakD[best]) <= 1e-9 &&
                     (area[cand] > area[best] || (area[cand] == area[best] && cand < best))))
                {
                    primaryIdx = i;
                }
            }

            var primary = neighborRoots[primaryIdx];
            for (var i = 0; i < neighborRoots.Count; i++)
            {
                if (i == primaryIdx)
                    continue;

                var other = Find(neighborRoots[i]);
                primary = Find(primary);
                if (other == primary)
                    continue;

                var smallerPeak = Math.Min(peakD[primary], peakD[other]);
                var constriction = smallerPeak > 1e-6 ? h / smallerPeak : 1.0;

                if (constriction >= mergeConstrictionRatio ||
                    area[other] < minCoreCells ||
                    peakD[other] < minPeakClearance)
                {
                    ufParent[other] = primary;
                    area[primary] += area[other];
                    if (peakD[other] > peakD[primary])
                        peakD[primary] = peakD[other];
                }
            }

            var assignedRoot = Find(primary);
            var bestNeighborD = double.NegativeInfinity;
            for (var i = 0; i < neighborRoots.Count; i++)
            {
                var root = Find(neighborRoots[i]);
                var nd = neighborRootBestD[i];
                if (nd > bestNeighborD || (Math.Abs(nd - bestNeighborD) <= 1e-9 && root < assignedRoot))
                {
                    bestNeighborD = nd;
                    assignedRoot = root;
                }
            }

            labels[p] = assignedRoot;
            area[assignedRoot]++;
        }

        for (var i = 0; i < length; i++)
        {
            if (labels[i] > 0)
                labels[i] = Find(labels[i]);
        }

        return labels;
    }

    private static void MergeSmallOceans(MaritimeDistanceField field, int[] labels, int minOceanCells)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        while (true)
        {
            var counts = new Dictionary<int, int>();
            for (var i = 0; i < length; i++)
            {
                var id = labels[i];
                if (id > 0)
                    counts[id] = counts.GetValueOrDefault(id) + 1;
            }

            if (counts.Count <= 1)
                break;

            var small = counts
                .Where(pair => pair.Value < minOceanCells)
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .Select(pair => pair.Key)
                .ToList();

            if (small.Count == 0)
                break;

            var contacts = new Dictionary<int, Dictionary<int, double>>(small.Count);
            foreach (var id in small)
                contacts[id] = [];

            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var id = labels[idx];
                    if (id <= 0 || !contacts.TryGetValue(id, out var map))
                        continue;

                    foreach (var (dx, dy) in Offsets4)
                    {
                        var ny = y + dy;
                        if (ny < 0 || ny >= height)
                            continue;

                        var nx = x + dx;
                        if (nx < 0 || nx >= width)
                        {
                            if (!field.WrapX)
                                continue;
                            nx = (nx % width + width) % width;
                        }

                        var n = ny * width + nx;
                        var nid = labels[n];
                        if (nid > 0 && nid != id)
                            map[nid] = map.GetValueOrDefault(nid) + Math.Max(1.0, field.Clearance[idx]);
                    }
                }
            }

            var mergeMap = new Dictionary<int, int>();
            foreach (var id in small)
            {
                var map = contacts[id];
                if (map.Count == 0)
                    continue;

                var target = map
                    .OrderByDescending(p => p.Value)
                    .ThenByDescending(p => counts.GetValueOrDefault(p.Key))
                    .ThenBy(p => p.Key)
                    .First().Key;

                while (mergeMap.TryGetValue(target, out var nextTarget) && nextTarget != id)
                    target = nextTarget;

                if (target != id)
                    mergeMap[id] = target;
            }

            if (mergeMap.Count == 0)
                break;

            for (var i = 0; i < length; i++)
            {
                var id = labels[i];
                if (id > 0 && mergeMap.TryGetValue(id, out var target))
                {
                    while (mergeMap.TryGetValue(target, out var chained))
                        target = chained;
                    labels[i] = target;
                }
            }
        }
    }

    private static void FillUnlabeledOceanicCells(MaritimeDistanceField field, int[] labels)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var queue = new Queue<int>();

        for (var i = 0; i < length; i++)
        {
            if (field.IsOceanic[i] && labels[i] > 0)
                queue.Enqueue(i);
        }

        if (queue.Count == 0)
        {
            for (var i = 0; i < length; i++)
            {
                if (field.IsOceanic[i])
                    labels[i] = 1;
            }

            return;
        }

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            var label = labels[curr];
            var cx = curr % width;
            var cy = curr / width;

            foreach (var (dx, dy) in Offsets4)
            {
                var ny = cy + dy;
                if (ny < 0 || ny >= height)
                    continue;

                var nx = cx + dx;
                if (nx < 0 || nx >= width)
                {
                    if (!field.WrapX)
                        continue;
                    nx = (nx % width + width) % width;
                }

                var next = ny * width + nx;
                if (field.IsOceanic[next] && labels[next] == 0)
                {
                    labels[next] = label;
                    queue.Enqueue(next);
                }
            }
        }
    }

    private static IReadOnlyList<MaritimeZoneConnection> BuildOceanConnections(
        MaritimeDistanceField macroField,
        MaritimeDistanceField fullField,
        int[] oceanIds)
    {
        var width = macroField.Width;
        var height = macroField.Height;
        var edges = new Dictionary<(int A, int B), (double MaxWidth, bool WrapsSeam)>();

        void Record(int o1, int o2, double widthCells, bool wrapsSeam)
        {
            if (o1 <= 0 || o2 <= 0 || o1 == o2)
                return;

            var key = o1 < o2 ? (o1, o2) : (o2, o1);
            if (!edges.TryGetValue(key, out var cur))
                edges[key] = (widthCells, wrapsSeam);
            else
                edges[key] = (Math.Max(cur.MaxWidth, widthCells), cur.WrapsSeam || wrapsSeam);
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var o1 = oceanIds[idx];
                if (o1 <= 0)
                    continue;

                if (x + 1 < width)
                {
                    var n = idx + 1;
                    var o2 = oceanIds[n];
                    if (o2 > 0 && o2 != o1)
                        Record(o1, o2, Math.Max(fullField.Clearance[idx], fullField.Clearance[n]) * 2.0, wrapsSeam: false);
                }
                else if (macroField.WrapX)
                {
                    var n = row;
                    var o2 = oceanIds[n];
                    if (o2 > 0 && o2 != o1)
                        Record(o1, o2, Math.Max(fullField.Clearance[idx], fullField.Clearance[n]) * 2.0, wrapsSeam: true);
                }

                if (y + 1 < height)
                {
                    var n = idx + width;
                    var o2 = oceanIds[n];
                    if (o2 > 0 && o2 != o1)
                        Record(o1, o2, Math.Max(fullField.Clearance[idx], fullField.Clearance[n]) * 2.0, wrapsSeam: false);
                }
            }
        }

        return edges
            .OrderBy(pair => pair.Key.A)
            .ThenBy(pair => pair.Key.B)
            .Select(pair => new MaritimeZoneConnection(
                new MaritimeZoneId(pair.Key.A),
                new MaritimeZoneId(pair.Key.B),
                MaritimeBoundaryKind.OpenBoundary,
                Math.Round(pair.Value.MaxWidth, 2),
                pair.Value.WrapsSeam))
            .ToArray();
    }
}
