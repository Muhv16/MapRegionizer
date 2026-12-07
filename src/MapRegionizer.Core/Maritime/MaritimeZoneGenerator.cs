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
        WaterBodyTopology waterBodyTopology,
        MapGenerationOptions options,
        MapSpatialContext spatialContext,
        GeometryFactory geometryFactory)
    {
        ArgumentNullException.ThrowIfNull(mask);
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
            return new MaritimeZoneMap(width, height, new int[length], new byte[length], [], []);

        var effectiveTopology = spatialContext.SpatialReference.LegacyCompatibility is (LegacyCompatibilityProfile.Flat or LegacyCompatibilityProfile.Regional)
            ? new OpenRectangularTopology(width, height)
            : spatialContext.GridTopology;
        var wrapX = effectiveTopology is CylindricalXTopology;
        var isGlobalCoverage = spatialContext.SpatialReference.Coverage.Kind == MapCoverageKind.Global;

        // Determine working analysis resolution for speed on very large maps.
        var maxDim = Math.Max(width, height);
        var scale = maritimeOptions.MaxAnalysisDimension > 0 && maxDim > maritimeOptions.MaxAnalysisDimension
            ? (int)Math.Ceiling(maxDim / (double)maritimeOptions.MaxAnalysisDimension)
            : 1;

        SegmentedMaritimeGrid segmented;
        int[] fullZoneIds;
        byte[] fullZoneKinds;

        if (scale <= 1)
        {
            var rowScaleX = MaritimeDistanceFieldBuilder.BuildRowScaleX(spatialContext, width, height);
            var field = MaritimeDistanceFieldBuilder.Build(width, height, fullOceanic, wrapX, rowScaleX, maritimeOptions);
            var (straitIds, straits) = MaritimeStraitDetector.Detect(field, maritimeOptions);
            segmented = MaritimeBasinSegmenter.Segment(field, straitIds, straits, maritimeOptions, isGlobalCoverage);
            fullZoneIds = segmented.ZoneIds;
            fullZoneKinds = segmented.ZoneKinds;
        }
        else
        {
            var coarseW = Math.Max(1, (width + scale - 1) / scale);
            var coarseH = Math.Max(1, (height + scale - 1) / scale);
            var coarseOceanic = DownsampleOceanicMask(fullOceanic, width, height, coarseW, coarseH, scale);
            var coarseRowScaleX = MaritimeDistanceFieldBuilder.BuildRowScaleX(spatialContext, coarseW, coarseH);

            var field = MaritimeDistanceFieldBuilder.Build(coarseW, coarseH, coarseOceanic, wrapX, coarseRowScaleX, maritimeOptions);
            var (straitIds, straits) = MaritimeStraitDetector.Detect(field, maritimeOptions);
            segmented = MaritimeBasinSegmenter.Segment(field, straitIds, straits, maritimeOptions, isGlobalCoverage);

            (fullZoneIds, fullZoneKinds) = UpsampleLabelsToFullMask(
                segmented,
                fullOceanic,
                width,
                height,
                coarseW,
                coarseH,
                scale,
                wrapX);
        }

        if (segmented.Zones.Count == 0)
            return new MaritimeZoneMap(width, height, fullZoneIds, fullZoneKinds, [], []);

        // Vectorize full-resolution zone labels into valid NTS Polygons / MultiPolygons in GridMapUnits.
        var unitsPerCell = options.EffectiveSpatial.UnitsPerCell;
        var geometries = MaritimePolygonizer.Polygonize(
            width,
            height,
            fullZoneIds,
            unitsPerCell,
            options.ShapeExtraction.SimplifyTolerance,
            maritimeOptions.InternalBoundarySmoothingIterations,
            geometryFactory);

        // Compute exact full-resolution counts, dominant WaterBodyId, seam-wrapping, and neighbor lists.
        var fullCounts = new Dictionary<int, int>(segmented.Zones.Count);
        var wrapsSeamFull = new HashSet<int>();
        var waterBodyVotes = new Dictionary<int, Dictionary<int, int>>(segmented.Zones.Count);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var zid = fullZoneIds[idx];
                if (zid <= 0)
                    continue;

                fullCounts[zid] = fullCounts.GetValueOrDefault(zid) + 1;
                if (wrapX && x == 0 && fullZoneIds[row + width - 1] == zid)
                    wrapsSeamFull.Add(zid);

                var wbId = waterBodyTopology.GetWaterBodyId(x, y);
                if (wbId.HasValue)
                {
                    if (!waterBodyVotes.TryGetValue(zid, out var votes))
                    {
                        votes = [];
                        waterBodyVotes[zid] = votes;
                    }

                    votes[wbId.Value.Value] = votes.GetValueOrDefault(wbId.Value.Value) + 1;
                }
            }
        }

        // Build neighbor lookup from connections.
        var neighborMap = new Dictionary<int, List<MaritimeZoneId>>();
        foreach (var summary in segmented.Zones)
            neighborMap[summary.ZoneId] = [];

        var validConnections = new List<MaritimeZoneConnection>(segmented.Connections.Count);
        foreach (var conn in segmented.Connections)
        {
            if (!geometries.ContainsKey(conn.ZoneA.Value) || !geometries.ContainsKey(conn.ZoneB.Value))
                continue;

            var scaledConn = scale > 1
                ? conn with { ThroatWidthCells = Math.Round(conn.ThroatWidthCells * scale, 2) }
                : conn;
            validConnections.Add(scaledConn);
            neighborMap[conn.ZoneA.Value].Add(conn.ZoneB);
            neighborMap[conn.ZoneB.Value].Add(conn.ZoneA);
        }

        foreach (var list in neighborMap.Values)
            list.Sort((a, b) => a.Value.CompareTo(b.Value));

        var zones = new List<MaritimeZone>(segmented.Zones.Count);
        foreach (var summary in segmented.Zones)
        {
            if (!geometries.TryGetValue(summary.ZoneId, out var shape))
                continue;

            var cellCount = fullCounts.GetValueOrDefault(summary.ZoneId);
            if (cellCount <= 0)
                continue;

            WaterBodyId? dominantWaterBodyId = null;
            if (waterBodyVotes.TryGetValue(summary.ZoneId, out var votes) && votes.Count > 0)
            {
                var bestWb = votes
                    .OrderByDescending(v => v.Value)
                    .ThenBy(v => v.Key)
                    .First().Key;
                dominantWaterBodyId = new WaterBodyId(bestWb);
            }

            var labelX = Math.Clamp((summary.LabelCellX + 0.5) * scale, 0.5, width - 0.5) * unitsPerCell;
            var labelY = Math.Clamp((summary.LabelCellY + 0.5) * scale, 0.5, height - 0.5) * unitsPerCell;

            zones.Add(new MaritimeZone(
                new MaritimeZoneId(summary.ZoneId),
                summary.Kind,
                dominantWaterBodyId,
                shape,
                cellCount,
                cellCount / (double)fullOceanicCount,
                Math.Round(summary.MaxClearanceCells * scale, 2),
                Math.Round(summary.MeanEnclosure, 4),
                new MapPoint(labelX, labelY),
                wrapsSeamFull.Contains(summary.ZoneId) || summary.WrapsCylindricalSeam,
                neighborMap[summary.ZoneId]));
        }

        return new MaritimeZoneMap(width, height, fullZoneIds, fullZoneKinds, zones, validConnections);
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

                // Preserve narrow channels by treating blocks with >= 50% oceanic cells as oceanic.
                coarse[cy * coarseW + cx] = oceanCells * 2 >= totalCells;
            }
        }

        return coarse;
    }

    private static (int[] FullZoneIds, byte[] FullZoneKinds) UpsampleLabelsToFullMask(
        SegmentedMaritimeGrid coarse,
        bool[] fullOceanic,
        int width,
        int height,
        int coarseW,
        int coarseH,
        int scale,
        bool wrapX)
    {
        var length = width * height;
        var fullZoneIds = new int[length];
        var fullZoneKinds = new byte[length];
        var kindById = coarse.Zones.ToDictionary(z => z.ZoneId, z => (byte)z.Kind);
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
                var zid = coarse.ZoneIds[coarseRow + cx];
                if (zid > 0)
                {
                    fullZoneIds[idx] = zid;
                    fullZoneKinds[idx] = kindById[zid];
                    queue.Enqueue(idx);
                }
            }
        }

        // Propagate labels to any fine-resolution coastal oceanic cells whose coarse block was majority-land.
        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            var zid = fullZoneIds[curr];
            var zkind = fullZoneKinds[curr];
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
                if (!fullOceanic[next] || fullZoneIds[next] != 0)
                    continue;

                fullZoneIds[next] = zid;
                fullZoneKinds[next] = zkind;
                queue.Enqueue(next);
            }
        }

        // Fallback in case an isolated tiny oceanic pixel wasn't 4-connected to any coarse oceanic block.
        if (coarse.Zones.Count > 0)
        {
            var fallbackId = coarse.Zones[0].ZoneId;
            var fallbackKind = (byte)coarse.Zones[0].Kind;
            for (var i = 0; i < length; i++)
            {
                if (fullOceanic[i] && fullZoneIds[i] == 0)
                {
                    fullZoneIds[i] = fallbackId;
                    fullZoneKinds[i] = fallbackKind;
                }
            }
        }

        return (fullZoneIds, fullZoneKinds);
    }
}
