using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;

namespace MapRegionizer.Core.Maritime;

internal sealed record SegmentedSubZoneSummary(
    int ZoneId,
    MaritimeZoneKind Kind,
    int CellCount,
    double AreaRatio,
    double MaxClearanceCells,
    double MeanEnclosure,
    int LabelCellX,
    int LabelCellY,
    bool WrapsCylindricalSeam,
    int ParentOceanId,
    int? ParentSeaId,
    IReadOnlyList<int> ConnectedOceanIds);

internal sealed record SegmentedSubZoneGrid(
    int Width,
    int Height,
    int[] SubZoneIds,
    byte[] SubZoneKinds,
    IReadOnlyList<SegmentedSubZoneSummary> SubZones,
    IReadOnlyList<MaritimeZoneConnection> Connections);

/// <summary>
/// Layer 2 segmentation: extracts nested Seas, Gulfs, and Straits inside Layer 1 Ocean basins
/// on the full coastline, leaving wide, low-enclosure pelagic waters uncovered as Open Ocean.
/// </summary>
internal static class MaritimeBasinSegmenter
{
    private const int EnclosureRayCount = 16;
    private const int ShelteredRayCount = 24;

    private static readonly (int Dx, int Dy)[] Offsets4 =
    [
        (-1, 0), (1, 0), (0, -1), (0, 1)
    ];

    private static readonly (double Cos, double Sin)[] RayDirections = BuildRayDirections(EnclosureRayCount);
    private static readonly (double Cos, double Sin)[] ShelteredRayDirections = BuildRayDirections(ShelteredRayCount);

    public static SegmentedSubZoneGrid SegmentSubZones(
        MaritimeDistanceField field,
        SegmentedOceanGrid oceans,
        int[] straitIds,
        IReadOnlyList<StraitCandidate> straits,
        MaritimeZoneGenerationOptions options)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var oceanCount = oceans.Oceans.Count;

        if (field.OceanicCellCount == 0 || oceanCount == 0)
            return new SegmentedSubZoneGrid(width, height, new int[length], new byte[length], [], oceans.OceanConnections);

        var charScale = Math.Sqrt((double)width * height);
        var maxStraitHalfWidth = Math.Max(2.0, options.MaxStraitWidthRatio * charScale * 0.5);
        var minBasinCells = Math.Max(8, (int)Math.Round(field.OceanicCellCount * options.MinBasinAreaRatio));
        var minInnerSeaCells = Math.Max(16, (int)Math.Round(minBasinCells * 0.25));
        var minCoreBasinCells = Math.Max(6, (int)Math.Round(minBasinCells * 0.35));
        var minBasinPeakClearance = Math.Max(2.0, maxStraitHalfWidth * 0.55);

        // Step 1: Slightly smooth clearance inside non-strait oceanic water.
        var smoothD = SmoothOpenClearance(field, straitIds);

        // Step 2: Persistence-filtered watershed on descending clearance over non-strait oceanic water.
        var basinLabels = RunPersistenceWatershed(
            field,
            straitIds,
            smoothD,
            options.BasinMergeConstrictionRatio,
            minCoreBasinCells,
            minBasinPeakClearance);

        // Step 3: Merge basins smaller than minBasinCells into their longest-border non-strait neighbor.
        MergeSmallBasins(field, basinLabels, minBasinCells);

        // Step 4: Combine candidate basins and straits into a single temporary label array.
        var (tempZoneIds, isStraitByTempId, separatesBarriersByTempId, straitThroatByTempId) =
            CombineBasinsAndStraits(field, basinLabels, straitIds, straits);

        // Step 5: Fill unlabeled oceanic cells, prune degenerate straits, and absorb tiny pockets
        // while preserving genuine strait-bounded inner seas.
        FillUnlabeledOceanicCells(field, tempZoneIds);
        PruneDegenerateStraits(field, tempZoneIds, isStraitByTempId, separatesBarriersByTempId);
        AbsorbSmallZones(field, tempZoneIds, isStraitByTempId, minBasinCells, minInnerSeaCells);

        // Step 6: Gather stats and compute angular enclosure for every candidate zone.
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
            return new SegmentedSubZoneGrid(width, height, new int[length], new byte[length], [], oceans.OceanConnections);

        var rawEdges = BuildAdjacencyEdges(field, tempZoneIds, isStraitByTempId, straitThroatByTempId);
        var baseHorizon = Math.Max(8.0, options.EnclosureHorizonRatio * charScale);
        var maxHorizon = Math.Max(baseHorizon, charScale * 0.34);
        var zoneEnclosure = new Dictionary<int, double>(zoneCells.Count);
        foreach (var (zid, cells) in zoneCells)
        {
            var adaptiveHorizon = Math.Clamp(Math.Max(baseHorizon, zoneMaxClearance[zid] * 2.4), baseHorizon, maxHorizon);
            zoneEnclosure[zid] = ComputeMeanEnclosure(field, cells, adaptiveHorizon);
        }

        // Build directed contact table (neighbor -> shared edge count) for meaningful exit checks.
        var directContacts = new Dictionary<int, Dictionary<int, int>>(zoneCells.Count);
        foreach (var zid in zoneCells.Keys)
            directContacts[zid] = [];
        foreach (var (edgeKey, stats) in rawEdges)
        {
            directContacts[edgeKey.A][edgeKey.B] = stats.SharedEdgeCount;
            directContacts[edgeKey.B][edgeKey.A] = stats.SharedEdgeCount;
        }

        // Step 7: Distinguish Open Ocean (uncovered in Layer 2) from nested Seas, Gulfs, and Straits.
        var maxPlanetaryClearance = zoneMaxClearance.Values.DefaultIfEmpty(1.0).Max();
        var isOpenOceanTempId = new HashSet<int>();
        var kindByTempId = new Dictionary<int, MaritimeZoneKind>();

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

            var isPlanetaryOceanWidth = maxClearance >= maxPlanetaryClearance * 0.85;
            var isStronglyEnclosed = enclosure >= options.SeaHighEnclosureOverride;
            var hardMaxSeaArea = Math.Min(0.25, options.SeaMaxAreaRatio * 2.5);
            var isTooLargeForSea = areaRatio > hardMaxSeaArea ||
                                   (areaRatio > options.SeaMaxAreaRatio && !isStronglyEnclosed);
            var isTooWideAndOpen = maxClearance > options.SeaMaxClearanceRatio * charScale &&
                                   !isStronglyEnclosed;
            var isTooLowEnclosure = enclosure < options.SeaMinEnclosure;

            if (isPlanetaryOceanWidth || isTooLargeForSea || isTooWideAndOpen || isTooLowEnclosure)
            {
                isOpenOceanTempId.Add(zid);
                continue;
            }

            kindByTempId[zid] = MaritimeZoneKind.Sea;
        }

        // Step 7b: Carve concave bays and island-sheltered marginal seas out of Open Ocean basins
        // using local angular land enclosure (straight/convex coasts stay <= 0.50 and remain open ocean).
        if (isOpenOceanTempId.Count > 0 && options.ShelteredBayMinEnclosure < 1.0)
        {
            var carvedAny = ExtractShelteredBaysAndMarginalSeas(
                field,
                tempZoneIds,
                isOpenOceanTempId,
                isStraitByTempId,
                kindByTempId,
                charScale,
                maxStraitHalfWidth,
                maxPlanetaryClearance,
                minBasinCells,
                minCoreBasinCells,
                baseHorizon,
                maxHorizon,
                options);

            if (carvedAny)
            {
                RebuildZoneStats(
                    field,
                    tempZoneIds,
                    isStraitByTempId,
                    straitThroatByTempId,
                    baseHorizon,
                    maxHorizon,
                    out zoneCells,
                    out zoneMaxClearance,
                    out zoneLabelCell,
                    out zoneWrapsSeam,
                    out zoneEnclosure,
                    out directContacts);
            }
        }

        // Step 7c: Promote strait-hub interior pockets into small inner Seas.
        // A strait candidate whose neighbors are exclusively >= 2 other straits (or connects >= 3 distinct
        // straits) is topologically an archipelagic inner sea/sound bounded by narrow exit straits.
        foreach (var (zid, kind) in kindByTempId.ToList())
        {
            if (kind != MaritimeZoneKind.Strait)
                continue;

            if (!zoneCells.TryGetValue(zid, out var cells) ||
                cells.Count < minInnerSeaCells ||
                zoneMaxClearance[zid] < 4.0)
                continue;

            var contacts = directContacts[zid];
            var straitNeighborCount = 0;
            var nonStraitNeighborCount = 0;
            foreach (var neighbor in contacts.Keys)
            {
                if (isStraitByTempId.GetValueOrDefault(neighbor))
                    straitNeighborCount++;
                else
                    nonStraitNeighborCount++;
            }

            if ((nonStraitNeighborCount == 0 && straitNeighborCount >= 2) || straitNeighborCount >= 3)
            {
                isStraitByTempId[zid] = false;
                kindByTempId[zid] = MaritimeZoneKind.Sea;
            }
        }

        // Step 8: Refine single-exit, single-landmass enclosed basins into Gulfs and resolve optional ParentSeaId.
        var parentSeaByTempId = new Dictionary<int, int?>();
        foreach (var (zid, kind) in kindByTempId.ToList())
        {
            if (kind != MaritimeZoneKind.Sea)
                continue;

            if (!zoneCells.TryGetValue(zid, out var cells) || cells.Count == 0)
            {
                kindByTempId.Remove(zid);
                continue;
            }

            var areaRatio = cells.Count / (double)field.OceanicCellCount;
            var enclosure = zoneEnclosure[zid];
            if (areaRatio > options.GulfMaxAreaRatio || enclosure < options.GulfMinEnclosure)
                continue;

            // A Gulf is indented primarily into a single landmass; a basin framed by multiple landmasses
            // (e.g., continent + offshore islands / island arc) remains a marginal Sea.
            var adaptiveHorizon = Math.Clamp(Math.Max(baseHorizon, zoneMaxClearance[zid] * 2.4), baseHorizon, maxHorizon);
            var dominantBarrierShare = ComputeDominantBarrierShare(field, cells, adaptiveHorizon);
            if (dominantBarrierShare < 0.85)
                continue;

            // Count distinct meaningful direct exits (each strait or open neighbor is an exit)
            // and distinct external non-strait basins (ignoring tiny corner touches < 12% of water border).
            var contacts = directContacts[zid];
            var totalWaterBorder = contacts.Values.Sum();
            var minMeaningfulBorder = Math.Max(2, (int)Math.Floor(totalWaterBorder * 0.12));

            var meaningfulExitCount = 0;
            var externalBasinWeights = new Dictionary<int, int>();
            foreach (var (neighbor, shared) in contacts)
            {
                if (shared < minMeaningfulBorder && contacts.Count > 1)
                    continue;

                meaningfulExitCount++;

                if (!isStraitByTempId.GetValueOrDefault(neighbor))
                {
                    externalBasinWeights[neighbor] = externalBasinWeights.GetValueOrDefault(neighbor) + shared;
                }
                else
                {
                    foreach (var (beyond, beyondShared) in directContacts[neighbor])
                    {
                        if (beyond == zid || isStraitByTempId.GetValueOrDefault(beyond))
                            continue;
                        externalBasinWeights[beyond] = externalBasinWeights.GetValueOrDefault(beyond) + Math.Min(shared, beyondShared);
                    }
                }
            }

            // A Gulf has a single meaningful exit; an inner sea with >= 2 distinct exits (e.g. multiple straits) stays a Sea.
            if (meaningfulExitCount <= 1 && externalBasinWeights.Count <= 1)
            {
                kindByTempId[zid] = MaritimeZoneKind.Gulf;
                if (externalBasinWeights.Count == 1)
                {
                    var exitBasin = externalBasinWeights.Keys.First();
                    if (kindByTempId.TryGetValue(exitBasin, out var exitKind) && exitKind == MaritimeZoneKind.Sea)
                        parentSeaByTempId[zid] = exitBasin;
                }
            }
        }

        // Step 9: Compute ParentOceanId & ConnectedOceanIds for every surviving Layer 2 SubZone.
        var parentOceanByTempId = new Dictionary<int, int>(kindByTempId.Count);
        var connectedOceansByTempId = new Dictionary<int, List<int>>(kindByTempId.Count);

        foreach (var (zid, _) in kindByTempId)
        {
            var oceanVotes = new Dictionary<int, int>();
            var touchedOceans = new HashSet<int>();

            foreach (var cell in zoneCells[zid])
            {
                var oid = oceans.OceanIds[cell];
                if (oid > 0)
                {
                    oceanVotes[oid] = oceanVotes.GetValueOrDefault(oid) + 1;
                    touchedOceans.Add(oid);
                }

                // For straits, also include oceans immediately adjacent at the strait mouths.
                if (isStraitByTempId.GetValueOrDefault(zid))
                {
                    var cx = cell % width;
                    var cy = cell / width;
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

                        var noid = oceans.OceanIds[ny * width + nx];
                        if (noid > 0)
                            touchedOceans.Add(noid);
                    }
                }
            }

            var dominantOcean = oceanVotes.Count > 0
                ? oceanVotes.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key
                : oceans.Oceans[0].OceanId;
            parentOceanByTempId[zid] = dominantOcean;
            touchedOceans.Add(dominantOcean);
            connectedOceansByTempId[zid] = touchedOceans.Order().ToList();
        }

        // Step 10: Canonical ID assignment for SubZones: starts right after Ocean IDs (oceanCount + 1..).
        var orderedSubTempIds = kindByTempId.Keys
            .OrderBy(zid => (int)kindByTempId[zid])
            .ThenByDescending(zid => zoneCells[zid].Count)
            .ThenBy(zid => zoneLabelCell[zid] / width)
            .ThenBy(zid => zoneLabelCell[zid] % width)
            .ToList();

        var remap = new Dictionary<int, int>(orderedSubTempIds.Count);
        for (var i = 0; i < orderedSubTempIds.Count; i++)
            remap[orderedSubTempIds[i]] = oceanCount + i + 1;

        var summaries = new List<SegmentedSubZoneSummary>(orderedSubTempIds.Count);
        foreach (var tid in orderedSubTempIds)
        {
            var finalId = remap[tid];
            var labelCell = zoneLabelCell[tid];
            int? mappedParentSea = null;
            if (parentSeaByTempId.TryGetValue(tid, out var rawParentSea) &&
                rawParentSea.HasValue &&
                remap.TryGetValue(rawParentSea.Value, out var finalParentSea))
            {
                mappedParentSea = finalParentSea;
            }

            summaries.Add(new SegmentedSubZoneSummary(
                finalId,
                kindByTempId[tid],
                zoneCells[tid].Count,
                zoneCells[tid].Count / (double)field.OceanicCellCount,
                zoneMaxClearance[tid],
                zoneEnclosure[tid],
                labelCell % width,
                labelCell / width,
                zoneWrapsSeam.Contains(tid),
                parentOceanByTempId[tid],
                mappedParentSea,
                connectedOceansByTempId[tid]));
        }

        var subZoneIds = new int[length];
        var subZoneKinds = new byte[length];
        var effectiveIds = new int[length];
        var finalIsStrait = new Dictionary<int, bool>(orderedSubTempIds.Count);
        var finalStraitThroat = new Dictionary<int, double>();

        foreach (var tid in orderedSubTempIds)
        {
            var fid = remap[tid];
            var isStrait = isStraitByTempId.GetValueOrDefault(tid);
            finalIsStrait[fid] = isStrait;
            if (isStrait && straitThroatByTempId.TryGetValue(tid, out var throat))
                finalStraitThroat[fid] = throat;
        }

        for (var i = 0; i < length; i++)
        {
            var tid = tempZoneIds[i];
            if (tid > 0 && remap.TryGetValue(tid, out var fid))
            {
                subZoneIds[i] = fid;
                subZoneKinds[i] = (byte)kindByTempId[tid];
                effectiveIds[i] = fid;
            }
            else if (oceans.OceanIds[i] > 0)
            {
                effectiveIds[i] = oceans.OceanIds[i];
            }
        }

        // Step 11: Build navigation adjacency graph across the effective layer (SubZones + Open Oceans).
        var finalEdges = BuildAdjacencyEdges(field, effectiveIds, finalIsStrait, finalStraitThroat);
        var connections = new List<MaritimeZoneConnection>(finalEdges.Count);
        foreach (var (edgeKey, stats) in finalEdges)
        {
            var minId = Math.Min(edgeKey.A, edgeKey.B);
            var maxId = Math.Max(edgeKey.A, edgeKey.B);
            var isStraitEdge = finalIsStrait.GetValueOrDefault(minId) || finalIsStrait.GetValueOrDefault(maxId);
            connections.Add(new MaritimeZoneConnection(
                new MaritimeZoneId(minId),
                new MaritimeZoneId(maxId),
                isStraitEdge ? MaritimeBoundaryKind.StraitPassage : MaritimeBoundaryKind.OpenBoundary,
                Math.Round(stats.ThroatWidthCells, 2),
                stats.WrapsSeam));
        }

        connections.Sort((a, b) =>
        {
            var cmp = a.ZoneA.Value.CompareTo(b.ZoneA.Value);
            return cmp != 0 ? cmp : a.ZoneB.Value.CompareTo(b.ZoneB.Value);
        });

        return new SegmentedSubZoneGrid(width, height, subZoneIds, subZoneKinds, summaries, connections);
    }

    private static bool ExtractShelteredBaysAndMarginalSeas(
        MaritimeDistanceField field,
        int[] tempZoneIds,
        HashSet<int> isOpenOceanTempId,
        Dictionary<int, bool> isStraitByTempId,
        Dictionary<int, MaritimeZoneKind> kindByTempId,
        double charScale,
        double maxStraitHalfWidth,
        double maxPlanetaryClearance,
        int minBasinCells,
        int minCoreBasinCells,
        double baseHorizon,
        double maxHorizon,
        MaritimeZoneGenerationOptions options)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        // Evaluate local angular land enclosure on a coarse grid (24 rays, localized horizon),
        // apply 3 passes of valid-water smoothing, and bilinearly interpolate without land bleed.
        var stride = Math.Clamp(Math.Min(width, height) / 140, 1, 4);
        var cw = (width + stride - 1) / stride + 1;
        var ch = (height + stride - 1) / stride + 1;
        var coarseEnc = new double[cw * ch];
        var coarseValid = new bool[cw * ch];
        var shelteredHorizon = Math.Max(10.0, options.EnclosureHorizonRatio * charScale * 0.72);

        for (var gy = 0; gy < ch; gy++)
        {
            var sy = Math.Min(height - 1, gy * stride);
            var gRow = gy * cw;
            for (var gx = 0; gx < cw; gx++)
            {
                var sx = Math.Min(width - 1, gx * stride);
                var p = sy * width + sx;
                if (!field.IsOceanic[p])
                    continue;

                coarseValid[gRow + gx] = true;
                coarseEnc[gRow + gx] = ComputeShelteredPointEnclosure(field, sx, sy, shelteredHorizon);
            }
        }

        // Smooth the coarse enclosure field over valid water nodes to produce clean bay mouths
        // without discrete ray-stepping artifacts.
        var coarseTmp = new double[cw * ch];
        for (var pass = 0; pass < 3; pass++)
        {
            for (var gy = 0; gy < ch; gy++)
            {
                var gRow = gy * cw;
                for (var gx = 0; gx < cw; gx++)
                {
                    var idx = gRow + gx;
                    if (!coarseValid[idx])
                        continue;

                    var sum = coarseEnc[idx] * 4.0;
                    var weight = 4.0;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        var ny = gy + dy;
                        if (ny < 0 || ny >= ch)
                            continue;
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0)
                                continue;
                            var nx = gx + dx;
                            if (nx < 0 || nx >= cw)
                            {
                                if (!field.WrapX)
                                    continue;
                                nx = (nx % cw + cw) % cw;
                            }

                            var nIdx = ny * cw + nx;
                            if (!coarseValid[nIdx])
                                continue;

                            var w = (dx == 0 || dy == 0) ? 2.0 : 1.0;
                            sum += coarseEnc[nIdx] * w;
                            weight += w;
                        }
                    }

                    coarseTmp[idx] = sum / weight;
                }
            }

            (coarseEnc, coarseTmp) = (coarseTmp, coarseEnc);
        }

        // Mark Open Ocean pixels that are genuinely coastal/regional and strongly sheltered by land/islands.
        var shelteredBlocked = new int[length];
        Array.Fill(shelteredBlocked, 1); // 1 = outside sheltered mask
        var maxShelteredClearance = Math.Min(
            maxPlanetaryClearance * 0.68,
            options.SeaMaxClearanceRatio * charScale);
        var shelteredCount = 0;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var gy0 = y / stride;
            var gy1 = Math.Min(ch - 1, gy0 + 1);
            var fy = stride > 1 ? (y - gy0 * stride) / (double)stride : 0.0;

            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var zid = tempZoneIds[idx];
                if (zid <= 0 || !isOpenOceanTempId.Contains(zid))
                    continue;

                if (field.Clearance[idx] > maxShelteredClearance)
                    continue;

                double enc;
                if (stride == 1)
                {
                    enc = coarseEnc[y * cw + x];
                }
                else
                {
                    var gx0 = x / stride;
                    var gx1 = Math.Min(cw - 1, gx0 + 1);
                    var fx = (x - gx0 * stride) / (double)stride;

                    var w00 = (1.0 - fx) * (1.0 - fy);
                    var w10 = fx * (1.0 - fy);
                    var w01 = (1.0 - fx) * fy;
                    var w11 = fx * fy;

                    var sum = 0.0;
                    var wSum = 0.0;
                    var i00 = gy0 * cw + gx0;
                    var i10 = gy0 * cw + gx1;
                    var i01 = gy1 * cw + gx0;
                    var i11 = gy1 * cw + gx1;

                    if (coarseValid[i00])
                    {
                        sum += coarseEnc[i00] * w00;
                        wSum += w00;
                    }

                    if (coarseValid[i10])
                    {
                        sum += coarseEnc[i10] * w10;
                        wSum += w10;
                    }

                    if (coarseValid[i01])
                    {
                        sum += coarseEnc[i01] * w01;
                        wSum += w01;
                    }

                    if (coarseValid[i11])
                    {
                        sum += coarseEnc[i11] * w11;
                        wSum += w11;
                    }

                    enc = wSum > 1e-6
                        ? sum / wSum
                        : ComputeShelteredPointEnclosure(field, x, y, shelteredHorizon);
                }

                if (enc >= options.ShelteredBayMinEnclosure)
                {
                    shelteredBlocked[idx] = 0;
                    shelteredCount++;
                }
            }
        }

        if (shelteredCount < minBasinCells)
            return false;

        // Split sheltered pockets with persistence watershed so distinct bays cannot bridge via thin coastal strips.
        var smoothShelteredD = SmoothOpenClearance(field, shelteredBlocked);
        var shelteredLabels = RunPersistenceWatershed(
            field,
            shelteredBlocked,
            smoothShelteredD,
            options.BasinMergeConstrictionRatio,
            minCoreBasinCells,
            Math.Max(2.5, maxStraitHalfWidth * 0.5));
        MergeSmallBasins(field, shelteredLabels, minBasinCells);

        var candidates = new Dictionary<int, List<int>>();
        var candidateMaxD = new Dictionary<int, double>();
        for (var i = 0; i < length; i++)
        {
            var lbl = shelteredLabels[i];
            if (lbl <= 0)
                continue;

            if (!candidates.TryGetValue(lbl, out var list))
            {
                list = [];
                candidates[lbl] = list;
                candidateMaxD[lbl] = 0.0;
            }

            list.Add(i);
            if (field.Clearance[i] > candidateMaxD[lbl])
                candidateMaxD[lbl] = field.Clearance[i];
        }

        if (candidates.Count == 0)
            return false;

        var nextTempId = tempZoneIds.Max() + 1;
        var minShelteredPeak = Math.Max(3.0, maxStraitHalfWidth * 0.70);
        var maxShelteredAreaRatio = options.SeaMaxAreaRatio * 0.75;
        var carvedIds = new List<int>();

        foreach (var (lbl, cells) in candidates.OrderBy(p => p.Key))
        {
            if (cells.Count < minBasinCells)
                continue;

            var maxD = candidateMaxD[lbl];
            if (maxD < minShelteredPeak || maxD > maxShelteredClearance)
                continue;

            var areaRatio = cells.Count / (double)field.OceanicCellCount;
            if (areaRatio > maxShelteredAreaRatio)
                continue;

            // Reject thin elongated coastal ribbons and wide-open coastal shelves whose perimeter is
            // mostly open ocean rather than enclosing land/strait boundaries.
            if (cells.Count > maxD * maxD * 24.0)
                continue;

            if (!HasSufficientLandPerimeter(field, shelteredLabels, lbl, cells, tempZoneIds, isOpenOceanTempId))
                continue;

            var adaptiveHorizon = Math.Clamp(Math.Max(baseHorizon, maxD * 2.4), baseHorizon, maxHorizon);
            var enc = ComputeMeanEnclosure(field, cells, adaptiveHorizon);
            if (enc < options.SeaMinEnclosure)
                continue;

            var newId = nextTempId++;
            foreach (var c in cells)
                tempZoneIds[c] = newId;

            isStraitByTempId[newId] = false;
            kindByTempId[newId] = MaritimeZoneKind.Sea;
            carvedIds.Add(newId);
        }

        if (carvedIds.Count == 0)
            return false;

        // Fill small Open Ocean pockets completely enclosed inside a carved sheltered bay/sea.
        FillSmallEnclosedOpenOceanHoles(field, tempZoneIds, isOpenOceanTempId, carvedIds, minBasinCells);
        return true;
    }

    private static void FillSmallEnclosedOpenOceanHoles(
        MaritimeDistanceField field,
        int[] tempZoneIds,
        HashSet<int> isOpenOceanTempId,
        List<int> carvedIds,
        int maxHoleCells)
    {
        var carvedSet = carvedIds.ToHashSet();
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var visited = new bool[length];
        var queue = new Queue<int>();
        var pocket = new List<int>();

        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i] || visited[i] || !isOpenOceanTempId.Contains(tempZoneIds[i]))
                continue;

            pocket.Clear();
            var adjacentCarved = new Dictionary<int, int>();
            var touchesExternalOpen = false;

            visited[i] = true;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                var curr = queue.Dequeue();
                pocket.Add(curr);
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

                    var n = ny * width + nx;
                    if (!field.IsOceanic[n])
                        continue;

                    var nz = tempZoneIds[n];
                    if (isOpenOceanTempId.Contains(nz))
                    {
                        if (!visited[n])
                        {
                            visited[n] = true;
                            queue.Enqueue(n);
                        }
                    }
                    else if (carvedSet.Contains(nz))
                    {
                        adjacentCarved[nz] = adjacentCarved.GetValueOrDefault(nz) + 1;
                    }
                    else
                    {
                        touchesExternalOpen = true;
                    }
                }
            }

            if (!touchesExternalOpen && pocket.Count < maxHoleCells && adjacentCarved.Count > 0)
            {
                var target = adjacentCarved
                    .OrderByDescending(p => p.Value)
                    .ThenBy(p => p.Key)
                    .First().Key;

                foreach (var cell in pocket)
                    tempZoneIds[cell] = target;
            }
        }
    }

    private static double ComputeShelteredPointEnclosure(MaritimeDistanceField field, int cellX, int cellY, double horizonRadius)
    {
        var width = field.Width;
        var height = field.Height;
        var startX = cellX + 0.5;
        var startY = cellY + 0.5;
        var hits = 0;

        for (var r = 0; r < ShelteredRayDirections.Length; r++)
        {
            var (dx, dy) = ShelteredRayDirections[r];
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
                // Clamp high-latitude horizontal stretch so polar open oceans do not wrap rays across continents.
                var invScaleX = Math.Min(2.0, 1.0 / Math.Max(0.25, field.RowScaleX[iy]));
                px += dx * jump * invScaleX;
                py += dy * jump;
                traveled += jump;
            }
        }

        return hits / (double)ShelteredRayDirections.Length;
    }

    private static void RebuildZoneStats(
        MaritimeDistanceField field,
        int[] tempZoneIds,
        Dictionary<int, bool> isStraitByTempId,
        Dictionary<int, double> straitThroatByTempId,
        double baseHorizon,
        double maxHorizon,
        out Dictionary<int, List<int>> zoneCells,
        out Dictionary<int, double> zoneMaxClearance,
        out Dictionary<int, int> zoneLabelCell,
        out HashSet<int> zoneWrapsSeam,
        out Dictionary<int, double> zoneEnclosure,
        out Dictionary<int, Dictionary<int, int>> directContacts)
    {
        var width = field.Width;
        var height = field.Height;

        zoneCells = new Dictionary<int, List<int>>();
        zoneMaxClearance = new Dictionary<int, double>();
        zoneLabelCell = new Dictionary<int, int>();
        zoneWrapsSeam = [];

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

        var rawEdges = BuildAdjacencyEdges(field, tempZoneIds, isStraitByTempId, straitThroatByTempId);
        zoneEnclosure = new Dictionary<int, double>(zoneCells.Count);
        foreach (var (zid, cells) in zoneCells)
        {
            var adaptiveHorizon = Math.Clamp(Math.Max(baseHorizon, zoneMaxClearance[zid] * 2.4), baseHorizon, maxHorizon);
            zoneEnclosure[zid] = ComputeMeanEnclosure(field, cells, adaptiveHorizon);
        }

        directContacts = new Dictionary<int, Dictionary<int, int>>(zoneCells.Count);
        foreach (var zid in zoneCells.Keys)
            directContacts[zid] = [];
        foreach (var (edgeKey, stats) in rawEdges)
        {
            directContacts[edgeKey.A][edgeKey.B] = stats.SharedEdgeCount;
            directContacts[edgeKey.B][edgeKey.A] = stats.SharedEdgeCount;
        }
    }

    private static bool HasSufficientLandPerimeter(
        MaritimeDistanceField field,
        int[] shelteredLabels,
        int label,
        List<int> cells,
        int[] tempZoneIds,
        HashSet<int> isOpenOceanTempId)
    {
        var width = field.Width;
        var height = field.Height;
        var totalBorder = 0;
        var openOceanBorder = 0;

        foreach (var cell in cells)
        {
            var cx = cell % width;
            var cy = cell / width;
            foreach (var (dx, dy) in Offsets4)
            {
                var ny = cy + dy;
                if (ny < 0 || ny >= height)
                {
                    totalBorder++;
                    openOceanBorder++;
                    continue;
                }

                var nx = cx + dx;
                if (nx < 0 || nx >= width)
                {
                    if (!field.WrapX)
                    {
                        totalBorder++;
                        openOceanBorder++;
                        continue;
                    }

                    nx = (nx % width + width) % width;
                }

                var n = ny * width + nx;
                if (shelteredLabels[n] == label)
                    continue;

                totalBorder++;
                if (field.IsOceanic[n] && isOpenOceanTempId.Contains(tempZoneIds[n]))
                    openOceanBorder++;
            }
        }

        return totalBorder > 0 && openOceanBorder / (double)totalBorder <= 0.44;
    }

    private static double ComputeDominantBarrierShare(MaritimeDistanceField field, List<int> cells, double horizonRadius)
    {
        if (cells.Count == 0)
            return 1.0;

        var width = field.Width;
        var height = field.Height;
        const int maxSamples = 200;
        var step = Math.Max(1, cells.Count / maxSamples);
        var barrierHits = new Dictionary<int, int>();
        var totalHits = 0;

        for (var i = 0; i < cells.Count; i += step)
        {
            var cell = cells[i];
            var startX = (cell % width) + 0.5;
            var startY = (cell / width) + 0.5;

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
                    var bid = field.BarrierComponentIds[idx];
                    if (bid > 0)
                    {
                        barrierHits[bid] = barrierHits.GetValueOrDefault(bid) + 1;
                        totalHits++;
                        break;
                    }

                    var jump = Math.Max(1.0, field.Clearance[idx] * 0.85);
                    var invScaleX = 1.0 / Math.Max(0.2, field.RowScaleX[iy]);
                    px += dx * jump * invScaleX;
                    py += dy * jump;
                    traveled += jump;
                }
            }
        }

        if (totalHits == 0)
            return 1.0;

        var maxHits = barrierHits.Values.Max();
        return maxHits / (double)totalHits;
    }

    internal static double ComputeMeanEnclosure(MaritimeDistanceField field, List<int> cells, double horizonRadius)
    {
        if (cells.Count == 0)
            return 0.0;

        var width = field.Width;
        const int maxSamples = 320;
        var step = Math.Max(1, cells.Count / maxSamples);

        var totalEnclosure = 0.0;
        var sampleCount = 0;

        for (var i = 0; i < cells.Count; i += step)
        {
            var cell = cells[i];
            totalEnclosure += ComputePointEnclosure(field, cell % width, cell / width, horizonRadius);
            sampleCount++;
        }

        return sampleCount > 0 ? totalEnclosure / sampleCount : 0.0;
    }

    private static double ComputePointEnclosure(MaritimeDistanceField field, int cellX, int cellY, double horizonRadius)
    {
        var width = field.Width;
        var height = field.Height;
        var startX = cellX + 0.5;
        var startY = cellY + 0.5;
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
                var invScaleX = 1.0 / Math.Max(0.2, field.RowScaleX[iy]);
                px += dx * jump * invScaleX;
                py += dy * jump;
                traveled += jump;
            }
        }

        return hits / (double)RayDirections.Length;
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

    private static int[] RunPersistenceWatershed(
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
            return basinLabels;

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
                    area[other] < minCoreBasinCells ||
                    peakD[other] < minBasinPeakClearance)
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

            basinLabels[p] = assignedRoot;
            area[assignedRoot]++;
        }

        for (var i = 0; i < length; i++)
        {
            if (basinLabels[i] > 0)
                basinLabels[i] = Find(basinLabels[i]);
        }

        return basinLabels;
    }

    private static void MergeSmallBasins(MaritimeDistanceField field, int[] basinLabels, int minBasinCells)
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
                if (b > 0)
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

            var borderContacts = new Dictionary<int, Dictionary<int, int>>(smallBasins.Count);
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

                        var nb = basinLabels[ny * width + nx];
                        if (nb > 0 && nb != b)
                            contacts[nb] = contacts.GetValueOrDefault(nb) + 1;
                    }
                }
            }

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

                while (mergeMap.TryGetValue(bestTarget, out var nextTarget) && nextTarget != sb)
                    bestTarget = nextTarget;

                if (bestTarget != sb)
                    mergeMap[sb] = bestTarget;
            }

            if (mergeMap.Count == 0)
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
    }

    private static (
        int[] TempZoneIds,
        Dictionary<int, bool> IsStraitByTempId,
        Dictionary<int, bool> SeparatesBarriersByTempId,
        Dictionary<int, double> StraitThroatByTempId) CombineBasinsAndStraits(
        MaritimeDistanceField field,
        int[] basinLabels,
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
        int minBasinCells,
        int minInnerSeaCells)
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

                // Preserve genuine strait-bounded inner seas (connecting >= 2 distinct straits)
                // even when their area is smaller than the general open-basin minimum.
                if (counts[sz] >= minInnerSeaCells)
                {
                    var totalBorder = 0;
                    var straitBorder = 0;
                    var distinctStraits = 0;
                    foreach (var (neighbor, shared) in map)
                    {
                        totalBorder += shared;
                        if (isStraitByTempId.GetValueOrDefault(neighbor))
                        {
                            straitBorder += shared;
                            distinctStraits++;
                        }
                    }

                    if (distinctStraits >= 2 && straitBorder >= totalBorder * 0.5)
                        continue;
                }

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
        int[] zoneIds,
        Dictionary<int, bool> isStraitById,
        Dictionary<int, double> straitThroatById)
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
                var z1 = zoneIds[idx];
                if (z1 <= 0)
                    continue;

                if (x + 1 < width)
                {
                    var n = idx + 1;
                    var z2 = zoneIds[n];
                    if (z2 > 0 && z2 != z1)
                        Record(z1, z2, Math.Max(field.Clearance[idx], field.Clearance[n]), wrapsSeam: false);
                }
                else if (field.WrapX)
                {
                    var n = row;
                    var z2 = zoneIds[n];
                    if (z2 > 0 && z2 != z1)
                        Record(z1, z2, Math.Max(field.Clearance[idx], field.Clearance[n]), wrapsSeam: true);
                }

                if (y + 1 < height)
                {
                    var n = idx + width;
                    var z2 = zoneIds[n];
                    if (z2 > 0 && z2 != z1)
                        Record(z1, z2, Math.Max(field.Clearance[idx], field.Clearance[n]), wrapsSeam: false);
                }
            }
        }

        foreach (var (key, stats) in edges)
        {
            if (isStraitById.GetValueOrDefault(key.A) && straitThroatById.TryGetValue(key.A, out var ta))
                stats.ThroatWidthCells = ta;
            else if (isStraitById.GetValueOrDefault(key.B) && straitThroatById.TryGetValue(key.B, out var tb))
                stats.ThroatWidthCells = tb;
        }

        return edges;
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
