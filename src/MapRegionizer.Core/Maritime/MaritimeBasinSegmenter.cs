using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;

namespace MapRegionizer.Core.Maritime;

internal sealed record SegmentedZoneSummary(
    int ZoneId,
    MaritimeZoneKind Kind,
    int CellCount,
    double AreaRatio,
    double MaxClearanceCells,
    double MeanEnclosure,
    int LabelCellX,
    int LabelCellY,
    bool WrapsCylindricalSeam);

internal sealed record SegmentedMaritimeGrid(
    int Width,
    int Height,
    int[] ZoneIds,
    byte[] ZoneKinds,
    IReadOnlyList<SegmentedZoneSummary> Zones,
    IReadOnlyList<MaritimeZoneConnection> Connections);

internal static class MaritimeBasinSegmenter
{
    private const int EnclosureRayCount = 16;

    private static readonly (int Dx, int Dy)[] Offsets4 =
    [
        (-1, 0), (1, 0), (0, -1), (0, 1)
    ];

    private static readonly (double Cos, double Sin)[] RayDirections = BuildRayDirections(EnclosureRayCount);

    public static SegmentedMaritimeGrid Segment(
        MaritimeDistanceField field,
        int[] straitIds,
        IReadOnlyList<StraitCandidate> straits,
        MaritimeZoneGenerationOptions options,
        bool isGlobalCoverage)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        if (field.OceanicCellCount == 0)
            return new SegmentedMaritimeGrid(width, height, new int[length], new byte[length], [], []);

        var charScale = Math.Sqrt((double)width * height);
        var maxStraitHalfWidth = Math.Max(1.5, options.MaxStraitWidthRatio * charScale * 0.5);
        var minBasinCells = Math.Max(8, (int)Math.Round(field.OceanicCellCount * options.MinBasinAreaRatio));
        var minCoreBasinCells = Math.Max(6, (int)Math.Round(minBasinCells * 0.35));
        var minBasinPeakClearance = Math.Max(2.0, maxStraitHalfWidth * 0.55);

        // Step 1: Slightly smooth clearance inside open water to avoid plateau micro-peaks.
        var smoothD = SmoothOpenClearance(field, straitIds);

        // Step 2: Persistence-filtered watershed on descending clearance over non-strait oceanic cells.
        var (basinLabels, basinCount) = RunPersistenceWatershed(
            field,
            straitIds,
            smoothD,
            options.BasinMergeConstrictionRatio,
            minCoreBasinCells,
            minBasinPeakClearance);

        // Step 3: Merge basins smaller than minBasinCells into their longest-border non-strait neighbor.
        MergeSmallBasins(field, basinLabels, straitIds, minBasinCells);

        // Step 4: Combine basins and straits into a single unified zone label array.
        var (tempZoneIds, isStraitByTempId, separatesBarriersByTempId, straitThroatByTempId) =
            CombineBasinsAndStraits(field, basinLabels, basinCount, straitIds, straits);

        // Step 5: Ensure every oceanic cell is labeled, remove degenerate straits, and absorb small trapped pockets.
        FillUnlabeledOceanicCells(field, tempZoneIds);
        PruneDegenerateStraits(field, tempZoneIds, isStraitByTempId, separatesBarriersByTempId);
        AbsorbSmallZones(field, tempZoneIds, isStraitByTempId, minBasinCells);

        // Step 6: Compute per-zone stats, enclosure, adjacency graph, and classify.
        var zoneCells = new Dictionary<int, List<int>>();
        var zoneMaxClearance = new Dictionary<int, double>();
        var zoneLabelCell = new Dictionary<int, int>();
        var zoneWrapsSeam = new HashSet<int>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var zid = tempZoneIds[idx];
                if (zid <= 0)
                    continue;

                if (!zoneCells.TryGetValue(zid, out var list))
                {
                    list = [];
                    zoneCells[zid] = list;
                    zoneMaxClearance[zid] = -1.0;
                    zoneLabelCell[zid] = idx;
                }

                list.Add(idx);

                var c = field.Clearance[idx];
                if (c > zoneMaxClearance[zid])
                {
                    zoneMaxClearance[zid] = c;
                    zoneLabelCell[zid] = idx;
                }

                if (field.WrapX && x == 0 && tempZoneIds[row + width - 1] == zid)
                    zoneWrapsSeam.Add(zid);
            }
        }

        if (zoneCells.Count == 0)
            return new SegmentedMaritimeGrid(width, height, new int[length], new byte[length], [], []);

        // Build raw adjacency between temp zone IDs.
        var rawEdges = BuildAdjacencyEdges(field, tempZoneIds, isStraitByTempId, straitThroatByTempId);

        // Compute sphere-traced angular enclosure for each zone.
        var horizonRadius = Math.Max(8.0, options.EnclosureHorizonRatio * charScale);
        var zoneEnclosure = new Dictionary<int, double>(zoneCells.Count);
        foreach (var (zid, cells) in zoneCells)
            zoneEnclosure[zid] = ComputeMeanEnclosure(field, cells, horizonRadius);

        // Compute external basin degree for each non-strait basin (counting connections directly or via straits).
        var directNeighbors = new Dictionary<int, HashSet<int>>();
        foreach (var zid in zoneCells.Keys)
            directNeighbors[zid] = [];
        foreach (var (edgeKey, _) in rawEdges)
        {
            directNeighbors[edgeKey.A].Add(edgeKey.B);
            directNeighbors[edgeKey.B].Add(edgeKey.A);
        }

        var kindByTempId = new Dictionary<int, MaritimeZoneKind>(zoneCells.Count);
        foreach (var (zid, cells) in zoneCells)
        {
            if (isStraitByTempId.GetValueOrDefault(zid))
            {
                kindByTempId[zid] = MaritimeZoneKind.Strait;
                continue;
            }

            var areaRatio = cells.Count / (double)field.OceanicCellCount;
            var maxClearance = zoneMaxClearance[zid];
            var enclosure = zoneEnclosure[zid];

            var externalBasins = new HashSet<int>();
            foreach (var neighbor in directNeighbors[zid])
            {
                if (!isStraitByTempId.GetValueOrDefault(neighbor))
                {
                    externalBasins.Add(neighbor);
                }
                else
                {
                    foreach (var beyond in directNeighbors[neighbor])
                    {
                        if (beyond != zid && !isStraitByTempId.GetValueOrDefault(beyond))
                            externalBasins.Add(beyond);
                    }
                }
            }

            if (areaRatio >= options.OceanMinAreaRatio &&
                maxClearance >= options.OceanMinClearanceRatio * charScale &&
                enclosure <= options.OceanMaxEnclosure)
            {
                kindByTempId[zid] = MaritimeZoneKind.Ocean;
            }
            else if (externalBasins.Count <= 1 &&
                     areaRatio <= options.GulfMaxAreaRatio &&
                     enclosure >= options.GulfMinEnclosure)
            {
                kindByTempId[zid] = MaritimeZoneKind.Gulf;
            }
            else
            {
                kindByTempId[zid] = MaritimeZoneKind.Sea;
            }
        }

        // Global fallback: ensure a global map with open oceanic water has at least one Ocean.
        if (isGlobalCoverage && !kindByTempId.ContainsValue(MaritimeZoneKind.Ocean))
        {
            var bestOceanCandidate = zoneCells
                .Where(pair => !isStraitByTempId.GetValueOrDefault(pair.Key) && zoneEnclosure[pair.Key] <= 0.80)
                .OrderByDescending(pair => pair.Value.Count * zoneMaxClearance[pair.Key])
                .ThenBy(pair => pair.Key)
                .Select(pair => (int?)pair.Key)
                .FirstOrDefault();

            if (bestOceanCandidate.HasValue)
                kindByTempId[bestOceanCandidate.Value] = MaritimeZoneKind.Ocean;
        }

        // Step 7: Deterministic canonical ID assignment (Ocean, Sea, Gulf, Strait; descending size; label Y, X).
        var orderedTempIds = zoneCells.Keys
            .OrderBy(zid => (int)kindByTempId[zid])
            .ThenByDescending(zid => zoneCells[zid].Count)
            .ThenBy(zid => zoneLabelCell[zid] / width)
            .ThenBy(zid => zoneLabelCell[zid] % width)
            .ToList();

        var remap = new Dictionary<int, int>(orderedTempIds.Count);
        var summaries = new List<SegmentedZoneSummary>(orderedTempIds.Count);
        for (var i = 0; i < orderedTempIds.Count; i++)
        {
            var tempId = orderedTempIds[i];
            var finalId = i + 1;
            remap[tempId] = finalId;

            var labelCell = zoneLabelCell[tempId];
            summaries.Add(new SegmentedZoneSummary(
                finalId,
                kindByTempId[tempId],
                zoneCells[tempId].Count,
                zoneCells[tempId].Count / (double)field.OceanicCellCount,
                zoneMaxClearance[tempId],
                zoneEnclosure[tempId],
                labelCell % width,
                labelCell / width,
                zoneWrapsSeam.Contains(tempId)));
        }

        var finalZoneIds = new int[length];
        var finalZoneKinds = new byte[length];
        for (var i = 0; i < length; i++)
        {
            var tid = tempZoneIds[i];
            if (tid <= 0 || !remap.TryGetValue(tid, out var fid))
                continue;

            finalZoneIds[i] = fid;
            finalZoneKinds[i] = (byte)kindByTempId[tid];
        }

        var connections = new List<MaritimeZoneConnection>(rawEdges.Count);
        foreach (var (edgeKey, stats) in rawEdges)
        {
            if (!remap.TryGetValue(edgeKey.A, out var idA) || !remap.TryGetValue(edgeKey.B, out var idB))
                continue;

            var minId = Math.Min(idA, idB);
            var maxId = Math.Max(idA, idB);
            var isStraitEdge = isStraitByTempId.GetValueOrDefault(edgeKey.A) ||
                               isStraitByTempId.GetValueOrDefault(edgeKey.B);
            var boundaryKind = isStraitEdge ? MaritimeBoundaryKind.StraitPassage : MaritimeBoundaryKind.OpenBoundary;

            connections.Add(new MaritimeZoneConnection(
                new MaritimeZoneId(minId),
                new MaritimeZoneId(maxId),
                boundaryKind,
                Math.Round(stats.ThroatWidthCells, 2),
                stats.WrapsSeam));
        }

        connections.Sort((a, b) =>
        {
            var cmp = a.ZoneA.Value.CompareTo(b.ZoneA.Value);
            return cmp != 0 ? cmp : a.ZoneB.Value.CompareTo(b.ZoneB.Value);
        });

        return new SegmentedMaritimeGrid(width, height, finalZoneIds, finalZoneKinds, summaries, connections);
    }

    private static double[] SmoothOpenClearance(MaritimeDistanceField field, int[] straitIds)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var result = new double[length];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!field.IsOceanic[idx] || straitIds[idx] != 0)
                    continue;

                var sum = field.Clearance[idx] * 2.0;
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
                    if (!field.IsOceanic[n] || straitIds[n] != 0)
                        continue;

                    sum += field.Clearance[n];
                    weight += 1.0;
                }

                result[idx] = sum / weight;
            }
        }

        return result;
    }

    private static (int[] BasinLabels, int BasinCount) RunPersistenceWatershed(
        MaritimeDistanceField field,
        int[] straitIds,
        double[] smoothD,
        double mergeConstrictionRatio,
        int minCoreBasinCells,
        double minBasinPeakClearance)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        // Collect all non-strait oceanic cells and bucket-sort descending by quantized clearance.
        var maxD = 0.0;
        var openCount = 0;
        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i] || straitIds[i] != 0)
                continue;

            openCount++;
            if (smoothD[i] > maxD)
                maxD = smoothD[i];
        }

        var basinLabels = new int[length];
        if (openCount == 0)
            return (basinLabels, 0);

        const double bucketScale = 4.0;
        var bucketCount = Math.Max(1, (int)Math.Ceiling(maxD * bucketScale) + 2);
        var bucketCounts = new int[bucketCount];

        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i] || straitIds[i] != 0)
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

        var sortedCells = new int[openCount];
        var cursor = (int[])bucketOffsets.Clone();
        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i] || straitIds[i] != 0)
                continue;

            var b = Math.Clamp((int)Math.Round(smoothD[i] * bucketScale), 0, bucketCount - 1);
            sortedCells[cursor[b]++] = i;
        }

        // Union-Find tables over basin IDs (1-indexed).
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
                var rawLabel = basinLabels[n];
                if (rawLabel <= 0)
                    continue;

                var root = Find(rawLabel);
                var existingIdx = neighborRoots.IndexOf(root);
                if (existingIdx < 0)
                {
                    neighborRoots.Add(root);
                    neighborRootBestD.Add(smoothD[n]);
                }
                else if (smoothD[n] > neighborRootBestD[existingIdx])
                {
                    neighborRootBestD[existingIdx] = smoothD[n];
                }
            }

            if (neighborRoots.Count == 0)
            {
                var newId = ufParent.Count;
                ufParent.Add(newId);
                peakD.Add(h);
                area.Add(1);
                basinLabels[p] = newId;
                continue;
            }

            if (neighborRoots.Count == 1)
            {
                var r0 = neighborRoots[0];
                basinLabels[p] = r0;
                area[r0]++;
                continue;
            }

            // Pick the dominant basin (highest peak clearance, then largest area, then lowest ID).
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

            // Evaluate persistence merge criterion for each secondary basin meeting primary at this saddle.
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

                var shouldMerge = constriction >= mergeConstrictionRatio ||
                                  area[other] < minCoreBasinCells ||
                                  peakD[other] < minBasinPeakClearance;

                if (shouldMerge)
                {
                    ufParent[other] = primary;
                    area[primary] += area[other];
                    if (peakD[other] > peakD[primary])
                        peakD[primary] = peakD[other];
                }
            }

            // Assign cell p to the surviving neighbor root reached from the highest clearance neighbor.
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

            basinLabels[p] = assignedRoot;
            area[assignedRoot]++;
        }

        // Flatten union-find labels.
        for (var i = 0; i < length; i++)
        {
            if (basinLabels[i] > 0)
                basinLabels[i] = Find(basinLabels[i]);
        }

        return (basinLabels, ufParent.Count - 1);
    }

    private static void MergeSmallBasins(
        MaritimeDistanceField field,
        int[] basinLabels,
        int[] straitIds,
        int minBasinCells)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        while (true)
        {
            var counts = new Dictionary<int, int>();
            for (var i = 0; i < length; i++)
            {
                var b = basinLabels[i];
                if (b <= 0)
                    continue;
                counts[b] = counts.GetValueOrDefault(b) + 1;
            }

            var smallBasins = counts
                .Where(pair => pair.Value < minBasinCells)
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .Select(pair => pair.Key)
                .ToList();

            if (smallBasins.Count == 0)
                break;

            var borderContacts = new Dictionary<int, Dictionary<int, int>>();
            foreach (var sb in smallBasins)
                borderContacts[sb] = [];

            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var b = basinLabels[idx];
                    if (b <= 0 || !borderContacts.TryGetValue(b, out var contacts))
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
                        var nb = basinLabels[n];
                        if (nb > 0 && nb != b)
                            contacts[nb] = contacts.GetValueOrDefault(nb) + 1;
                    }
                }
            }

            var mergedAny = false;
            var mergeMap = new Dictionary<int, int>();

            foreach (var sb in smallBasins)
            {
                var contacts = borderContacts[sb];
                if (contacts.Count == 0)
                    continue;

                var bestTarget = contacts
                    .OrderByDescending(pair => pair.Value)
                    .ThenByDescending(pair => counts.GetValueOrDefault(pair.Key))
                    .ThenBy(pair => pair.Key)
                    .First().Key;

                // Resolve chains so we don't merge A->B and B->A in the same pass.
                while (mergeMap.TryGetValue(bestTarget, out var nextTarget) && nextTarget != sb)
                    bestTarget = nextTarget;

                if (bestTarget == sb)
                    continue;

                mergeMap[sb] = bestTarget;
                mergedAny = true;
            }

            if (!mergedAny)
                break;

            for (var i = 0; i < length; i++)
            {
                var b = basinLabels[i];
                if (b > 0 && mergeMap.TryGetValue(b, out var target))
                {
                    while (mergeMap.TryGetValue(target, out var chained))
                        target = chained;
                    basinLabels[i] = target;
                }
            }
        }

        _ = straitIds;
    }

    private static (
        int[] TempZoneIds,
        Dictionary<int, bool> IsStraitByTempId,
        Dictionary<int, bool> SeparatesBarriersByTempId,
        Dictionary<int, double> StraitThroatByTempId) CombineBasinsAndStraits(
        MaritimeDistanceField field,
        int[] basinLabels,
        int maxBasinId,
        int[] straitIds,
        IReadOnlyList<StraitCandidate> straits)
    {
        var length = field.Width * field.Height;
        var tempZoneIds = new int[length];
        var isStrait = new Dictionary<int, bool>();
        var separatesBarriers = new Dictionary<int, bool>();
        var straitThroat = new Dictionary<int, double>();

        var nextId = 1;
        var basinRemap = new Dictionary<int, int>();

        for (var i = 0; i < length; i++)
        {
            var b = basinLabels[i];
            if (b <= 0)
                continue;

            if (!basinRemap.TryGetValue(b, out var mapped))
            {
                mapped = nextId++;
                basinRemap[b] = mapped;
                isStrait[mapped] = false;
            }

            tempZoneIds[i] = mapped;
        }

        var straitRemap = new Dictionary<int, int>(straits.Count);
        foreach (var strait in straits)
        {
            var mapped = nextId++;
            straitRemap[strait.TempId] = mapped;
            isStrait[mapped] = true;
            separatesBarriers[mapped] = strait.SeparatesDifferentBarriers;
            straitThroat[mapped] = strait.MinThroatWidthCells;
        }

        for (var i = 0; i < length; i++)
        {
            var s = straitIds[i];
            if (s > 0 && straitRemap.TryGetValue(s, out var mapped))
                tempZoneIds[i] = mapped;
        }

        _ = maxBasinId;
        return (tempZoneIds, isStrait, separatesBarriers, straitThroat);
    }

    private static void FillUnlabeledOceanicCells(MaritimeDistanceField field, int[] tempZoneIds)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var queue = new Queue<int>();

        for (var i = 0; i < length; i++)
        {
            if (field.IsOceanic[i] && tempZoneIds[i] > 0)
                queue.Enqueue(i);
        }

        if (queue.Count == 0)
        {
            for (var i = 0; i < length; i++)
            {
                if (field.IsOceanic[i])
                    tempZoneIds[i] = 1;
            }

            return;
        }

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            var label = tempZoneIds[curr];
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
                if (field.IsOceanic[next] && tempZoneIds[next] == 0)
                {
                    tempZoneIds[next] = label;
                    queue.Enqueue(next);
                }
            }
        }
    }

    private static void PruneDegenerateStraits(
        MaritimeDistanceField field,
        int[] tempZoneIds,
        Dictionary<int, bool> isStraitByTempId,
        Dictionary<int, bool> separatesBarriersByTempId)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        var straitNeighbors = new Dictionary<int, Dictionary<int, int>>();
        var straitCounts = new Dictionary<int, int>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var z = tempZoneIds[idx];
                if (z <= 0 || !isStraitByTempId.GetValueOrDefault(z))
                    continue;

                straitCounts[z] = straitCounts.GetValueOrDefault(z) + 1;
                if (!straitNeighbors.TryGetValue(z, out var map))
                {
                    map = [];
                    straitNeighbors[z] = map;
                }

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

                    var nz = tempZoneIds[ny * width + nx];
                    if (nz > 0 && nz != z)
                        map[nz] = map.GetValueOrDefault(nz) + 1;
                }
            }
        }

        var absorbMap = new Dictionary<int, int>();
        foreach (var (sid, neighbors) in straitNeighbors)
        {
            var nonStraitNeighbors = neighbors.Keys.Where(n => !isStraitByTempId.GetValueOrDefault(n)).ToList();
            var separatesDifferent = separatesBarriersByTempId.GetValueOrDefault(sid);
            var cellCount = straitCounts.GetValueOrDefault(sid);

            // Keep strait if it connects 2+ distinct zones OR is an island-channel strait with at least 1 open neighbor.
            var keep = cellCount >= 2 && (neighbors.Count >= 2 || (separatesDifferent && nonStraitNeighbors.Count >= 1));
            if (keep)
                continue;

            if (nonStraitNeighbors.Count > 0)
            {
                var target = nonStraitNeighbors
                    .OrderByDescending(n => neighbors[n])
                    .ThenBy(n => n)
                    .First();
                absorbMap[sid] = target;
            }
        }

        if (absorbMap.Count == 0)
            return;

        for (var i = 0; i < length; i++)
        {
            var z = tempZoneIds[i];
            if (z > 0 && absorbMap.TryGetValue(z, out var target))
                tempZoneIds[i] = target;
        }
    }

    private static void AbsorbSmallZones(
        MaritimeDistanceField field,
        int[] tempZoneIds,
        Dictionary<int, bool> isStraitByTempId,
        int minBasinCells)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        while (true)
        {
            var counts = new Dictionary<int, int>();
            for (var i = 0; i < length; i++)
            {
                var z = tempZoneIds[i];
                if (z > 0)
                    counts[z] = counts.GetValueOrDefault(z) + 1;
            }

            var smallZones = counts
                .Where(pair => !isStraitByTempId.GetValueOrDefault(pair.Key) && pair.Value < minBasinCells)
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .Select(pair => pair.Key)
                .ToList();

            if (smallZones.Count == 0)
                break;

            var contacts = new Dictionary<int, Dictionary<int, int>>(smallZones.Count);
            foreach (var sz in smallZones)
                contacts[sz] = [];

            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var z = tempZoneIds[idx];
                    if (z <= 0 || !contacts.TryGetValue(z, out var map))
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

                        var nz = tempZoneIds[ny * width + nx];
                        if (nz > 0 && nz != z)
                            map[nz] = map.GetValueOrDefault(nz) + 1;
                    }
                }
            }

            var mergeMap = new Dictionary<int, int>();
            foreach (var sz in smallZones)
            {
                var map = contacts[sz];
                if (map.Count == 0)
                    continue;

                // Prefer merging into an adjacent non-strait basin; fall back to adjacent strait if enclosed by straits.
                var target = map
                    .OrderBy(pair => isStraitByTempId.GetValueOrDefault(pair.Key) ? 1 : 0)
                    .ThenByDescending(pair => pair.Value)
                    .ThenByDescending(pair => counts.GetValueOrDefault(pair.Key))
                    .ThenBy(pair => pair.Key)
                    .First().Key;

                while (mergeMap.TryGetValue(target, out var nextTarget) && nextTarget != sz)
                    target = nextTarget;

                if (target != sz)
                    mergeMap[sz] = target;
            }

            if (mergeMap.Count == 0)
                break;

            for (var i = 0; i < length; i++)
            {
                var z = tempZoneIds[i];
                if (z > 0 && mergeMap.TryGetValue(z, out var target))
                {
                    while (mergeMap.TryGetValue(target, out var chained))
                        target = chained;
                    tempZoneIds[i] = target;
                }
            }
        }
    }

    private readonly record struct EdgeKey(int A, int B);

    private sealed class EdgeStats
    {
        public double ThroatWidthCells { get; set; }
        public bool WrapsSeam { get; set; }
        public int SharedEdgeCount { get; set; }
    }

    private static Dictionary<EdgeKey, EdgeStats> BuildAdjacencyEdges(
        MaritimeDistanceField field,
        int[] tempZoneIds,
        Dictionary<int, bool> isStraitByTempId,
        Dictionary<int, double> straitThroatByTempId)
    {
        var width = field.Width;
        var height = field.Height;
        var edges = new Dictionary<EdgeKey, EdgeStats>();

        void Record(int z1, int z2, double clearance, bool wrapsSeam)
        {
            if (z1 <= 0 || z2 <= 0 || z1 == z2)
                return;

            var key = z1 < z2 ? new EdgeKey(z1, z2) : new EdgeKey(z2, z1);
            if (!edges.TryGetValue(key, out var stats))
            {
                stats = new EdgeStats { ThroatWidthCells = 0.0 };
                edges[key] = stats;
            }

            stats.SharedEdgeCount++;
            if (wrapsSeam)
                stats.WrapsSeam = true;

            var localWidth = clearance * 2.0;
            if (localWidth > stats.ThroatWidthCells)
                stats.ThroatWidthCells = localWidth;
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var z1 = tempZoneIds[idx];
                if (z1 <= 0)
                    continue;

                // Right neighbor (including cylindrical wrap at x == width - 1).
                if (x + 1 < width)
                {
                    var n = idx + 1;
                    var z2 = tempZoneIds[n];
                    if (z2 > 0 && z2 != z1)
                        Record(z1, z2, Math.Max(field.Clearance[idx], field.Clearance[n]), wrapsSeam: false);
                }
                else if (field.WrapX)
                {
                    var n = row;
                    var z2 = tempZoneIds[n];
                    if (z2 > 0 && z2 != z1)
                        Record(z1, z2, Math.Max(field.Clearance[idx], field.Clearance[n]), wrapsSeam: true);
                }

                // Bottom neighbor.
                if (y + 1 < height)
                {
                    var n = idx + width;
                    var z2 = tempZoneIds[n];
                    if (z2 > 0 && z2 != z1)
                        Record(z1, z2, Math.Max(field.Clearance[idx], field.Clearance[n]), wrapsSeam: false);
                }
            }
        }

        // For strait passages, report the strait's throat width as the passage throat width.
        foreach (var (key, stats) in edges)
        {
            if (isStraitByTempId.GetValueOrDefault(key.A) && straitThroatByTempId.TryGetValue(key.A, out var ta))
                stats.ThroatWidthCells = ta;
            else if (isStraitByTempId.GetValueOrDefault(key.B) && straitThroatByTempId.TryGetValue(key.B, out var tb))
                stats.ThroatWidthCells = tb;
        }

        return edges;
    }

    private static double ComputeMeanEnclosure(MaritimeDistanceField field, List<int> cells, double horizonRadius)
    {
        if (cells.Count == 0)
            return 0.0;

        var width = field.Width;
        var height = field.Height;
        const int maxSamples = 320;
        var step = Math.Max(1, cells.Count / maxSamples);

        var totalEnclosure = 0.0;
        var sampleCount = 0;

        for (var i = 0; i < cells.Count; i += step)
        {
            var cell = cells[i];
            var startX = (cell % width) + 0.5;
            var startY = (cell / width) + 0.5;
            var hits = 0;

            for (var r = 0; r < RayDirections.Length; r++)
            {
                var (dx, dy) = RayDirections[r];
                var px = startX;
                var py = startY;
                var traveled = 0.0;

                while (traveled < horizonRadius)
                {
                    var ix = (int)Math.Floor(px);
                    var iy = (int)Math.Floor(py);

                    if (iy < 0 || iy >= height)
                        break;

                    if (ix < 0 || ix >= width)
                    {
                        if (!field.WrapX)
                            break;
                        ix = (ix % width + width) % width;
                        px = ix + (px - Math.Floor(px));
                    }

                    var idx = iy * width + ix;
                    if (field.BarrierComponentIds[idx] > 0)
                    {
                        hits++;
                        break;
                    }

                    var jump = Math.Max(1.0, field.Clearance[idx] * 0.85);
                    // Account for horizontal row scale when stepping in grid X.
                    var invScaleX = 1.0 / Math.Max(0.2, field.RowScaleX[iy]);
                    px += dx * jump * invScaleX;
                    py += dy * jump;
                    traveled += jump;
                }
            }

            totalEnclosure += hits / (double)RayDirections.Length;
            sampleCount++;
        }

        return sampleCount > 0 ? totalEnclosure / sampleCount : 0.0;
    }

    private static (double Cos, double Sin)[] BuildRayDirections(int count)
    {
        var result = new (double, double)[count];
        for (var i = 0; i < count; i++)
        {
            var angle = (2.0 * Math.PI * i) / count;
            result[i] = (Math.Cos(angle), Math.Sin(angle));
        }

        return result;
    }
}
