using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Maritime;

internal static class MaritimeZoneGenerator
{
    private static readonly (int Dx, int Dy)[] Offsets4 =
    [
        (-1, 0), (1, 0), (0, -1), (0, 1)
    ];

    public static MaritimeZoneMap Generate(
        MapMask mask,
        IReadOnlyList<Landmass> landmasses,
        WaterBodyTopology waterBodyTopology,
        MapGenerationOptions options,
        MapSpatialContext spatialContext,
        GeometryFactory geometryFactory)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(landmasses);
        ArgumentNullException.ThrowIfNull(waterBodyTopology);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(spatialContext);
        ArgumentNullException.ThrowIfNull(geometryFactory);

        var maritimeOptions = options.MaritimeZones;
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;

        var fullOceanic = new bool[length];
        var fullOceanicCount = 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (!waterBodyTopology.IsOceanicWater(x, y))
                    continue;
                fullOceanic[row + x] = true;
                fullOceanicCount++;
            }
        }

        if (fullOceanicCount == 0)
            return new MaritimeZoneMap(width, height, new int[length], new int[length], new byte[length], [], [], [], []);

        var effectiveTopology = spatialContext.SpatialReference.LegacyCompatibility is (LegacyCompatibilityProfile.Flat or LegacyCompatibilityProfile.Regional)
            ? new OpenRectangularTopology(width, height)
            : spatialContext.GridTopology;
        var wrapX = effectiveTopology is CylindricalXTopology;

        var maxDim = Math.Max(width, height);
        var scale = maritimeOptions.MaxAnalysisDimension > 0 && maxDim > maritimeOptions.MaxAnalysisDimension
            ? (int)Math.Ceiling(maxDim / (double)maritimeOptions.MaxAnalysisDimension)
            : 1;

        SegmentedOceanGrid segmentedOceans;
        SegmentedSubZoneGrid segmentedSubZones;
        int[] fullOceanIds;
        int[] fullSubZoneIds;
        byte[] fullSubZoneKinds;

        if (scale <= 1)
        {
            var rowScaleX = MaritimeDistanceFieldBuilder.BuildRowScaleX(spatialContext, width, height);
            var fullField = MaritimeDistanceFieldBuilder.Build(width, height, fullOceanic, wrapX, rowScaleX, maritimeOptions);
            var macroField = MaritimeDistanceFieldBuilder.BuildForMacroContinents(width, height, fullOceanic, wrapX, rowScaleX, maritimeOptions);

            segmentedOceans = MaritimeOceanSegmenter.Segment(macroField, fullField, maritimeOptions);
            var (straitIds, straits) = MaritimeStraitDetector.Detect(fullField, maritimeOptions);
            segmentedSubZones = MaritimeBasinSegmenter.SegmentSubZones(fullField, segmentedOceans, straitIds, straits, maritimeOptions);

            fullOceanIds = segmentedOceans.OceanIds;
            fullSubZoneIds = segmentedSubZones.SubZoneIds;
            fullSubZoneKinds = segmentedSubZones.SubZoneKinds;
        }
        else
        {
            var coarseW = Math.Max(1, (width + scale - 1) / scale);
            var coarseH = Math.Max(1, (height + scale - 1) / scale);
            var coarseOceanic = DownsampleOceanicMask(fullOceanic, width, height, coarseW, coarseH, scale);
            var coarseRowScaleX = MaritimeDistanceFieldBuilder.BuildRowScaleX(spatialContext, coarseW, coarseH);

            var fullField = MaritimeDistanceFieldBuilder.Build(coarseW, coarseH, coarseOceanic, wrapX, coarseRowScaleX, maritimeOptions);
            var macroField = MaritimeDistanceFieldBuilder.BuildForMacroContinents(coarseW, coarseH, coarseOceanic, wrapX, coarseRowScaleX, maritimeOptions);

            segmentedOceans = MaritimeOceanSegmenter.Segment(macroField, fullField, maritimeOptions);
            var (straitIds, straits) = MaritimeStraitDetector.Detect(fullField, maritimeOptions);
            segmentedSubZones = MaritimeBasinSegmenter.SegmentSubZones(fullField, segmentedOceans, straitIds, straits, maritimeOptions);

            fullOceanIds = UpsampleOceanLabels(segmentedOceans, fullOceanic, width, height, coarseW, coarseH, scale, wrapX);
            (fullSubZoneIds, fullSubZoneKinds) = UpsampleSubZoneLabels(segmentedSubZones, fullOceanic, width, height, coarseW, coarseH, scale);
        }

        if (segmentedOceans.Oceans.Count == 0)
            return new MaritimeZoneMap(width, height, fullOceanIds, fullSubZoneIds, fullSubZoneKinds, [], [], [], []);

        // Vectorize Layer 1 (Oceans) and Layer 2 (SubZones) synchronized to canonical simplified Landmasses:
        // dilate labels into a small land collar, polygonize with smooth water-water borders, then clip
        // against simplified Landmasses + inland water so every coastline matches Landmasses with zero overlap/gap.
        var unitsPerCell = options.EffectiveSpatial.UnitsPerCell;
        var simplifyTolerance = options.ShapeExtraction.SimplifyTolerance;
        var blockers = MaritimeCoastlineClipper.BuildCoastlineBlockers(
            landmasses,
            fullOceanic,
            width,
            height,
            unitsPerCell,
            geometryFactory);

        Dictionary<int, Geometry> oceanGeometries;
        Dictionary<int, Geometry> subZoneGeometries;

        if (blockers.Count > 0)
        {
            var collarRadius = MaritimeCoastlineClipper.ComputeCollarRadius(simplifyTolerance, unitsPerCell);
            var dilatedOceanIds = MaritimeCoastlineClipper.DilateLabelsIntoLand(
                fullOceanIds,
                fullOceanic,
                mask,
                width,
                height,
                wrapX,
                collarRadius);

            var rawOceanGeometries = MaritimePolygonizer.Polygonize(
                width,
                height,
                dilatedOceanIds,
                unitsPerCell,
                simplifyTolerance: 0.0,
                maritimeOptions.InternalBoundarySmoothingIterations,
                geometryFactory);

            oceanGeometries = MaritimeCoastlineClipper.ClipZonesToCoastline(
                rawOceanGeometries,
                blockers,
                fullOceanIds,
                width,
                height,
                unitsPerCell,
                reassignOrphanSliversToNeighbor: true,
                geometryFactory);

            if (segmentedSubZones.SubZones.Count > 0)
            {
                var layer2Seeds = new int[length];
                for (var i = 0; i < length; i++)
                {
                    if (!fullOceanic[i])
                        continue;
                    layer2Seeds[i] = fullSubZoneIds[i] > 0 ? fullSubZoneIds[i] : -2;
                }

                var dilatedLayer2 = MaritimeCoastlineClipper.DilateLabelsIntoLand(
                    layer2Seeds,
                    fullOceanic,
                    mask,
                    width,
                    height,
                    wrapX,
                    collarRadius);

                var dilatedSubZoneIds = new int[length];
                var dilatedWaterBackground = new bool[length];
                for (var i = 0; i < length; i++)
                {
                    var v = dilatedLayer2[i];
                    if (v > 0)
                    {
                        dilatedSubZoneIds[i] = v;
                        dilatedWaterBackground[i] = true;
                    }
                    else if (v == -2)
                    {
                        dilatedWaterBackground[i] = true;
                    }
                }

                var rawSubZoneGeometries = MaritimePolygonizer.Polygonize(
                    width,
                    height,
                    dilatedSubZoneIds,
                    unitsPerCell,
                    simplifyTolerance: 0.0,
                    maritimeOptions.InternalBoundarySmoothingIterations,
                    geometryFactory,
                    waterBackgroundMask: dilatedWaterBackground);

                subZoneGeometries = MaritimeCoastlineClipper.ClipZonesToCoastline(
                    rawSubZoneGeometries,
                    blockers,
                    fullSubZoneIds,
                    width,
                    height,
                    unitsPerCell,
                    reassignOrphanSliversToNeighbor: false,
                    geometryFactory);
            }
            else
            {
                subZoneGeometries = [];
            }
        }
        else
        {
            oceanGeometries = MaritimePolygonizer.Polygonize(
                width,
                height,
                fullOceanIds,
                unitsPerCell,
                simplifyTolerance,
                maritimeOptions.InternalBoundarySmoothingIterations,
                geometryFactory);

            subZoneGeometries = segmentedSubZones.SubZones.Count > 0
                ? MaritimePolygonizer.Polygonize(
                    width,
                    height,
                    fullSubZoneIds,
                    unitsPerCell,
                    simplifyTolerance,
                    maritimeOptions.InternalBoundarySmoothingIterations,
                    geometryFactory,
                    waterBackgroundMask: fullOceanic)
                : [];
        }

        // Gather full-resolution metrics for both layers.
        var oceanCounts = new Dictionary<int, int>(segmentedOceans.Oceans.Count);
        var oceanWrapsSeam = new HashSet<int>();
        var oceanWaterBodyVotes = new Dictionary<int, Dictionary<int, int>>(segmentedOceans.Oceans.Count);

        var subCounts = new Dictionary<int, int>(segmentedSubZones.SubZones.Count);
        var subWrapsSeam = new HashSet<int>();
        var subWaterBodyVotes = new Dictionary<int, Dictionary<int, int>>(segmentedSubZones.SubZones.Count);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var oid = fullOceanIds[idx];
                if (oid <= 0)
                    continue;

                oceanCounts[oid] = oceanCounts.GetValueOrDefault(oid) + 1;
                if (wrapX && x == 0 && fullOceanIds[row + width - 1] == oid)
                    oceanWrapsSeam.Add(oid);

                var wbId = waterBodyTopology.GetWaterBodyId(x, y);
                if (wbId.HasValue)
                    AddVote(oceanWaterBodyVotes, oid, wbId.Value.Value);

                var sid = fullSubZoneIds[idx];
                if (sid > 0)
                {
                    subCounts[sid] = subCounts.GetValueOrDefault(sid) + 1;
                    if (wrapX && x == 0 && fullSubZoneIds[row + width - 1] == sid)
                        subWrapsSeam.Add(sid);
                    if (wbId.HasValue)
                        AddVote(subWaterBodyVotes, sid, wbId.Value.Value);
                }
            }
        }

        // Assemble surviving OceanConnections and effective navigation Connections.
        var oceanNeighbors = new Dictionary<int, List<MaritimeZoneId>>();
        foreach (var o in segmentedOceans.Oceans)
            oceanNeighbors[o.OceanId] = [];

        var validOceanConnections = new List<MaritimeZoneConnection>(segmentedOceans.OceanConnections.Count);
        foreach (var conn in segmentedOceans.OceanConnections)
        {
            if (!oceanGeometries.ContainsKey(conn.ZoneA.Value) || !oceanGeometries.ContainsKey(conn.ZoneB.Value))
                continue;

            var scaled = scale > 1 ? conn with { ThroatWidthCells = Math.Round(conn.ThroatWidthCells * scale, 2) } : conn;
            validOceanConnections.Add(scaled);
            oceanNeighbors[conn.ZoneA.Value].Add(conn.ZoneB);
            oceanNeighbors[conn.ZoneB.Value].Add(conn.ZoneA);
        }

        var effectiveNeighbors = new Dictionary<int, List<MaritimeZoneId>>();
        foreach (var o in segmentedOceans.Oceans)
            effectiveNeighbors[o.OceanId] = [];
        foreach (var s in segmentedSubZones.SubZones)
            effectiveNeighbors[s.ZoneId] = [];

        bool HasValidGeometry(int id) => oceanGeometries.ContainsKey(id) || subZoneGeometries.ContainsKey(id);

        var validConnections = new List<MaritimeZoneConnection>(segmentedSubZones.Connections.Count);
        foreach (var conn in segmentedSubZones.Connections)
        {
            if (!HasValidGeometry(conn.ZoneA.Value) || !HasValidGeometry(conn.ZoneB.Value))
                continue;

            var scaled = scale > 1 ? conn with { ThroatWidthCells = Math.Round(conn.ThroatWidthCells * scale, 2) } : conn;
            validConnections.Add(scaled);
            effectiveNeighbors[conn.ZoneA.Value].Add(conn.ZoneB);
            effectiveNeighbors[conn.ZoneB.Value].Add(conn.ZoneA);
        }

        foreach (var list in oceanNeighbors.Values)
            list.Sort((a, b) => a.Value.CompareTo(b.Value));
        foreach (var list in effectiveNeighbors.Values)
            list.Sort((a, b) => a.Value.CompareTo(b.Value));

        var oceans = new List<MaritimeZone>(segmentedOceans.Oceans.Count);
        foreach (var summary in segmentedOceans.Oceans)
        {
            if (!oceanGeometries.TryGetValue(summary.OceanId, out var shape))
                continue;
            var count = oceanCounts.GetValueOrDefault(summary.OceanId);
            if (count <= 0)
                continue;

            var labelX = Math.Clamp((summary.LabelCellX + 0.5) * scale, 0.5, width - 0.5) * unitsPerCell;
            var labelY = Math.Clamp((summary.LabelCellY + 0.5) * scale, 0.5, height - 0.5) * unitsPerCell;
            var neighbors = effectiveNeighbors[summary.OceanId].Count > 0
                ? effectiveNeighbors[summary.OceanId]
                : oceanNeighbors[summary.OceanId];

            oceans.Add(new MaritimeZone(
                new MaritimeZoneId(summary.OceanId),
                MaritimeZoneKind.Ocean,
                DominantWaterBody(oceanWaterBodyVotes, summary.OceanId),
                shape,
                count,
                count / (double)fullOceanicCount,
                Math.Round(summary.MaxClearanceCells * scale, 2),
                Math.Round(summary.MeanEnclosure, 4),
                new MapPoint(labelX, labelY),
                oceanWrapsSeam.Contains(summary.OceanId) || summary.WrapsCylindricalSeam,
                neighbors));
        }

        var subZones = new List<MaritimeZone>(segmentedSubZones.SubZones.Count);
        foreach (var summary in segmentedSubZones.SubZones)
        {
            if (!subZoneGeometries.TryGetValue(summary.ZoneId, out var shape))
                continue;
            var count = subCounts.GetValueOrDefault(summary.ZoneId);
            if (count <= 0)
                continue;

            var labelX = Math.Clamp((summary.LabelCellX + 0.5) * scale, 0.5, width - 0.5) * unitsPerCell;
            var labelY = Math.Clamp((summary.LabelCellY + 0.5) * scale, 0.5, height - 0.5) * unitsPerCell;
            var connectedOceans = summary.ConnectedOceanIds
                .Where(oceanGeometries.ContainsKey)
                .Select(id => new MaritimeZoneId(id))
                .ToArray();

            var parentSeaId = summary.ParentSeaId.HasValue && subZoneGeometries.ContainsKey(summary.ParentSeaId.Value)
                ? new MaritimeZoneId(summary.ParentSeaId.Value)
                : (MaritimeZoneId?)null;

            subZones.Add(new MaritimeZone(
                new MaritimeZoneId(summary.ZoneId),
                summary.Kind,
                DominantWaterBody(subWaterBodyVotes, summary.ZoneId),
                shape,
                count,
                count / (double)fullOceanicCount,
                Math.Round(summary.MaxClearanceCells * scale, 2),
                Math.Round(summary.MeanEnclosure, 4),
                new MapPoint(labelX, labelY),
                subWrapsSeam.Contains(summary.ZoneId) || summary.WrapsCylindricalSeam,
                effectiveNeighbors[summary.ZoneId],
                ParentOceanId: new MaritimeZoneId(summary.ParentOceanId),
                ParentSeaId: parentSeaId,
                ConnectedOceanIds: connectedOceans));
        }

        return new MaritimeZoneMap(
            width,
            height,
            fullOceanIds,
            fullSubZoneIds,
            fullSubZoneKinds,
            oceans,
            subZones,
            validOceanConnections,
            validConnections);
    }

    private static void AddVote(Dictionary<int, Dictionary<int, int>> table, int zoneId, int waterBodyId)
    {
        if (!table.TryGetValue(zoneId, out var votes))
        {
            votes = [];
            table[zoneId] = votes;
        }

        votes[waterBodyId] = votes.GetValueOrDefault(waterBodyId) + 1;
    }

    private static WaterBodyId? DominantWaterBody(Dictionary<int, Dictionary<int, int>> table, int zoneId)
    {
        if (!table.TryGetValue(zoneId, out var votes) || votes.Count == 0)
            return null;

        var best = votes.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key;
        return new WaterBodyId(best);
    }

    private static bool[] DownsampleOceanicMask(
        bool[] fullOceanic,
        int width,
        int height,
        int coarseW,
        int coarseH,
        int scale)
    {
        var coarse = new bool[coarseW * coarseH];
        for (var cy = 0; cy < coarseH; cy++)
        {
            var y0 = cy * scale;
            var y1 = Math.Min(height, y0 + scale);
            for (var cx = 0; cx < coarseW; cx++)
            {
                var x0 = cx * scale;
                var x1 = Math.Min(width, x0 + scale);
                var oceanCells = 0;
                var totalCells = (y1 - y0) * (x1 - x0);

                for (var y = y0; y < y1; y++)
                {
                    var row = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        if (fullOceanic[row + x])
                            oceanCells++;
                    }
                }

                coarse[cy * coarseW + cx] = oceanCells * 2 >= totalCells;
            }
        }

        return coarse;
    }

    private static int[] UpsampleOceanLabels(
        SegmentedOceanGrid coarse,
        bool[] fullOceanic,
        int width,
        int height,
        int coarseW,
        int coarseH,
        int scale,
        bool wrapX)
    {
        var length = width * height;
        var fullIds = new int[length];
        var queue = new Queue<int>();

        for (var y = 0; y < height; y++)
        {
            var cy = Math.Min(coarseH - 1, y / scale);
            var row = y * width;
            var coarseRow = cy * coarseW;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!fullOceanic[idx])
                    continue;

                var cx = Math.Min(coarseW - 1, x / scale);
                var oid = coarse.OceanIds[coarseRow + cx];
                if (oid > 0)
                {
                    fullIds[idx] = oid;
                    queue.Enqueue(idx);
                }
            }
        }

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            var oid = fullIds[curr];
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
                    if (!wrapX)
                        continue;
                    nx = (nx % width + width) % width;
                }

                var next = ny * width + nx;
                if (!fullOceanic[next] || fullIds[next] != 0)
                    continue;

                fullIds[next] = oid;
                queue.Enqueue(next);
            }
        }

        if (coarse.Oceans.Count > 0)
        {
            var fallbackId = coarse.Oceans[0].OceanId;
            for (var i = 0; i < length; i++)
            {
                if (fullOceanic[i] && fullIds[i] == 0)
                    fullIds[i] = fallbackId;
            }
        }

        return fullIds;
    }

    private static (int[] FullSubZoneIds, byte[] FullSubZoneKinds) UpsampleSubZoneLabels(
        SegmentedSubZoneGrid coarse,
        bool[] fullOceanic,
        int width,
        int height,
        int coarseW,
        int coarseH,
        int scale)
    {
        var length = width * height;
        var fullIds = new int[length];
        var fullKinds = new byte[length];
        var kindById = coarse.SubZones.ToDictionary(z => z.ZoneId, z => (byte)z.Kind);

        // Copy direct coarse sub-zone labels strictly onto fine oceanic cells;
        // uncovered cells (coarse == 0) intentionally remain Open Ocean (0).
        for (var y = 0; y < height; y++)
        {
            var cy = Math.Min(coarseH - 1, y / scale);
            var row = y * width;
            var coarseRow = cy * coarseW;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!fullOceanic[idx])
                    continue;

                var cx = Math.Min(coarseW - 1, x / scale);
                var sid = coarse.SubZoneIds[coarseRow + cx];
                if (sid > 0 && kindById.TryGetValue(sid, out var kind))
                {
                    fullIds[idx] = sid;
                    fullKinds[idx] = kind;
                }
            }
        }

        return (fullIds, fullKinds);
    }
}
