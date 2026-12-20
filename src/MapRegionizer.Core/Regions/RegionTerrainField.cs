using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;

namespace MapRegionizer.Core.Regions;

/// <summary>
/// Local working raster and physical terrain/river edge-barrier fields built around one landmass
/// for terrain-guided region partitioning.
/// </summary>
internal sealed class RegionTerrainField
{
    // Forward edge slot indices per sub-cell (cover all 8 undirected edges symmetrically):
    // 0: East (+1, 0), 1: South (0, +1), 2: South-East (+1, +1), 3: South-West (-1, +1).
    private const int DirE = 0;
    private const int DirS = 1;
    private const int DirSE = 2;
    private const int DirSW = 3;

    public int Width { get; }
    public int Height { get; }
    public int Length => Width * Height;
    public int OriginBaseX { get; }
    public int OriginBaseY { get; }
    public int SubScale { get; }
    public int CollarSubCells { get; }
    public double OriginXMapUnits { get; }
    public double OriginYMapUnits { get; }
    public double SubUnitsPerCell { get; }
    public bool[] InLandmass { get; }
    public int LandSubCellCount { get; }
    public double TotalAreaKm2 { get; }
    public double[] RowStepXKm { get; }
    public double[] RowStepYKm { get; }
    public double[] RowAreaKm2 { get; }
    public float[] ElevationMeters { get; }
    public float[] Mountainness { get; }
    public float[] RidgeBarrier { get; }
    public float[] OrganicCost { get; }
    public int[]? BasinIds { get; }
    public bool[] NearRiver { get; }
    public Dictionary<int, Coordinate[]> RiverPolylinesMapUnits { get; }
    public Dictionary<int, (bool IsMajor, int Order)> RiverMetadata { get; }

    private readonly float[] _edgeRiverPenalty;
    private readonly int[] _edgeRiverId;
    private readonly byte[] _edgeRiverFlags;
    private readonly bool _hasElevation;

    private RegionTerrainField(
        int width,
        int height,
        int originBaseX,
        int originBaseY,
        int subScale,
        int collarSubCells,
        double originXMapUnits,
        double originYMapUnits,
        double subUnitsPerCell,
        bool[] inLandmass,
        int landSubCellCount,
        double totalAreaKm2,
        double[] rowStepXKm,
        double[] rowStepYKm,
        double[] rowAreaKm2,
        float[] elevationMeters,
        float[] mountainness,
        float[] ridgeBarrier,
        float[] organicCost,
        int[]? basinIds,
        bool[] nearRiver,
        float[] edgeRiverPenalty,
        int[] edgeRiverId,
        byte[] edgeRiverFlags,
        Dictionary<int, Coordinate[]> riverPolylinesMapUnits,
        Dictionary<int, (bool IsMajor, int Order)> riverMetadata,
        bool hasElevation)
    {
        Width = width;
        Height = height;
        OriginBaseX = originBaseX;
        OriginBaseY = originBaseY;
        SubScale = subScale;
        CollarSubCells = collarSubCells;
        OriginXMapUnits = originXMapUnits;
        OriginYMapUnits = originYMapUnits;
        SubUnitsPerCell = subUnitsPerCell;
        InLandmass = inLandmass;
        LandSubCellCount = landSubCellCount;
        TotalAreaKm2 = totalAreaKm2;
        RowStepXKm = rowStepXKm;
        RowStepYKm = rowStepYKm;
        RowAreaKm2 = rowAreaKm2;
        ElevationMeters = elevationMeters;
        Mountainness = mountainness;
        RidgeBarrier = ridgeBarrier;
        OrganicCost = organicCost;
        BasinIds = basinIds;
        NearRiver = nearRiver;
        _edgeRiverPenalty = edgeRiverPenalty;
        _edgeRiverId = edgeRiverId;
        _edgeRiverFlags = edgeRiverFlags;
        RiverPolylinesMapUnits = riverPolylinesMapUnits;
        RiverMetadata = riverMetadata;
        _hasElevation = hasElevation;
    }

    public static RegionTerrainField? TryBuild(
        Polygon landmass,
        IPreparedGeometry preparedLandmass,
        MapMask mask,
        MapSpatialContext spatialContext,
        PhysicalGridMetrics metrics,
        ElevationMap? elevation,
        HydrologyMap? hydrology,
        RegionTerrainGuidanceOptions guidance,
        double simplifyTolerance,
        double targetDiameterKm,
        int noiseSeed,
        GeometryFactory geometryFactory,
        out bool resolutionTooCoarse)
    {
        resolutionTooCoarse = false;
        var unitsPerCell = Math.Max(1e-9, metrics.UnitsPerCell);
        var env = landmass.EnvelopeInternal;

        var midBaseY = Math.Clamp((int)Math.Floor(0.5 * (env.MinY + env.MaxY) / unitsPerCell), 0, metrics.Height - 1);
        var localCellKm = Math.Max(1e-3, Math.Sqrt(metrics.GetRow(midBaseY).AreaKm2));
        var cellsAcross = targetDiameterKm / localCellKm;

        if (cellsAcross < 1.5)
        {
            resolutionTooCoarse = true;
            return null;
        }

        var collarBase = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, simplifyTolerance) / unitsPerCell) + 2, 2, 12);
        var originBaseX = Math.Clamp((int)Math.Floor(env.MinX / unitsPerCell) - collarBase, 0, mask.Width - 1);
        var originBaseY = Math.Clamp((int)Math.Floor(env.MinY / unitsPerCell) - collarBase, 0, mask.Height - 1);
        var endBaseX = Math.Clamp((int)Math.Ceiling(env.MaxX / unitsPerCell) + collarBase, originBaseX + 1, mask.Width);
        var endBaseY = Math.Clamp((int)Math.Ceiling(env.MaxY / unitsPerCell) + collarBase, originBaseY + 1, mask.Height);

        var baseW = endBaseX - originBaseX;
        var baseH = endBaseY - originBaseY;

        // Use 2x sub-grid resolution when regions are narrow in base cells (< 7 cells across) and memory fits comfortably.
        var subScale = cellsAcross < 7.0 && (long)baseW * baseH * 4L <= 16_000_000L ? 2 : 1;
        var w = baseW * subScale;
        var h = baseH * subScale;
        var length = w * h;
        var subUnits = unitsPerCell / subScale;
        var originXMap = originBaseX * unitsPerCell;
        var originYMap = originBaseY * unitsPerCell;

        var rowStepXKm = new double[h];
        var rowStepYKm = new double[h];
        var rowAreaKm2 = new double[h];
        for (var sy = 0; sy < h; sy++)
        {
            var baseRow = metrics.GetRow(originBaseY + sy / subScale);
            rowStepXKm[sy] = baseRow.StepXKm / subScale;
            rowStepYKm[sy] = baseRow.StepYKm / subScale;
            rowAreaKm2[sy] = baseRow.AreaKm2 / (subScale * subScale);
        }

        // 1. Rasterize landmass membership onto the local sub-grid.
        var inLandmass = new bool[length];
        var baseInside = new bool[baseW * baseH];
        var probeTolerance = simplifyTolerance > 0;
        for (var by = 0; by < baseH; by++)
        {
            var gy = originBaseY + by;
            for (var bx = 0; bx < baseW; bx++)
            {
                var gx = originBaseX + bx;
                if (!probeTolerance && !mask.IsLand(new GridPoint(gx, gy)))
                    continue;

                var cx = (gx + 0.5) * unitsPerCell;
                var cy = (gy + 0.5) * unitsPerCell;
                if (cx < env.MinX - unitsPerCell || cx > env.MaxX + unitsPerCell ||
                    cy < env.MinY - unitsPerCell || cy > env.MaxY + unitsPerCell)
                    continue;

                if (preparedLandmass.Covers(geometryFactory.CreatePoint(new Coordinate(cx, cy))))
                    baseInside[by * baseW + bx] = true;
            }
        }

        var landSubCells = 0;
        var totalAreaKm2 = 0.0;
        if (subScale == 1)
        {
            for (var sy = 0; sy < h; sy++)
            {
                var rowOff = sy * w;
                var area = rowAreaKm2[sy];
                for (var sx = 0; sx < w; sx++)
                {
                    if (!baseInside[rowOff + sx])
                        continue;

                    inLandmass[rowOff + sx] = true;
                    landSubCells++;
                    totalAreaKm2 += area;
                }
            }
        }
        else
        {
            for (var by = 0; by < baseH; by++)
            {
                for (var bx = 0; bx < baseW; bx++)
                {
                    var centerIn = baseInside[by * baseW + bx];
                    var allNeighborsIn = centerIn &&
                        bx > 0 && bx + 1 < baseW && by > 0 && by + 1 < baseH &&
                        baseInside[by * baseW + (bx - 1)] &&
                        baseInside[by * baseW + (bx + 1)] &&
                        baseInside[(by - 1) * baseW + bx] &&
                        baseInside[(by + 1) * baseW + bx];

                    if (allNeighborsIn)
                    {
                        for (var dy = 0; dy < subScale; dy++)
                        {
                            var sy = by * subScale + dy;
                            var rowOff = sy * w + bx * subScale;
                            var area = rowAreaKm2[sy];
                            for (var dx = 0; dx < subScale; dx++)
                            {
                                inLandmass[rowOff + dx] = true;
                                landSubCells++;
                                totalAreaKm2 += area;
                            }
                        }

                        continue;
                    }

                    // Check if any neighbor base cell is inside (so coastal sub-cells are tested accurately).
                    var nearBoundary = centerIn;
                    if (!nearBoundary)
                    {
                        for (var ny = Math.Max(0, by - 1); ny <= Math.Min(baseH - 1, by + 1) && !nearBoundary; ny++)
                        {
                            for (var nx = Math.Max(0, bx - 1); nx <= Math.Min(baseW - 1, bx + 1); nx++)
                            {
                                if (baseInside[ny * baseW + nx])
                                {
                                    nearBoundary = true;
                                    break;
                                }
                            }
                        }
                    }

                    if (!nearBoundary)
                        continue;

                    for (var dy = 0; dy < subScale; dy++)
                    {
                        var sy = by * subScale + dy;
                        var cy = originYMap + (sy + 0.5) * subUnits;
                        var area = rowAreaKm2[sy];
                        for (var dx = 0; dx < subScale; dx++)
                        {
                            var sx = bx * subScale + dx;
                            var cx = originXMap + (sx + 0.5) * subUnits;
                            if (!preparedLandmass.Covers(geometryFactory.CreatePoint(new Coordinate(cx, cy))))
                                continue;

                            inLandmass[sy * w + sx] = true;
                            landSubCells++;
                            totalAreaKm2 += area;
                        }
                    }
                }
            }
        }

        if (landSubCells < 4)
            return null;

        // 2. Populate elevation, mountainness, ridge, basin, and organic noise fields.
        var hasElevation = elevation is not null && elevation.Width == mask.Width && elevation.Height == mask.Height;
        var hasHydrology = hydrology is not null && hydrology.Width == mask.Width && hydrology.Height == mask.Height;

        var elevationMeters = new float[length];
        var mountainness = new float[length];
        var ridgeBarrier = new float[length];
        var organicCost = new float[length];
        var basinIds = hasHydrology && guidance.WatershedWeight > 0 ? new int[length] : null;

        var noiseWavelengthKm = Math.Max(localCellKm * 1.5, targetDiameterKm * 0.55);
        var noiseStrength = guidance.OrganicNoiseStrength;
        var isSpherical = metrics.IsSpherical;
        var noiseFreq = isSpherical
            ? metrics.PlanetRadiusKm / noiseWavelengthKm
            : 1.0 / Math.Max(1.0, noiseWavelengthKm / metrics.MeanCellKm);

        for (var sy = 0; sy < h; sy++)
        {
            var rowOff = sy * w;
            var fy = originBaseY + (sy + 0.5) / subScale - 0.5;
            var by = Math.Clamp((int)Math.Floor(originBaseY + (sy + 0.5) / subScale), 0, mask.Height - 1);

            for (var sx = 0; sx < w; sx++)
            {
                var idx = rowOff + sx;
                if (!inLandmass[idx])
                {
                    organicCost[idx] = 1.0f;
                    continue;
                }

                var fx = originBaseX + (sx + 0.5) / subScale - 0.5;
                var bx = Math.Clamp((int)Math.Floor(originBaseX + (sx + 0.5) / subScale), 0, mask.Width - 1);

                if (hasElevation)
                {
                    var elev = SampleBilinearElevation(elevation!, fx, fy);
                    var foothill = elevation!.GetFoothillInfluence(bx, by);
                    var ridge = elevation.GetRidgeContinuity(bx, by);
                    var pass = elevation.GetMountainPassPotential(bx, by);
                    var classBase = elevation.GetTerrainClass(bx, by) switch
                    {
                        TerrainClassKind.Mountain => 1.0,
                        TerrainClassKind.Highland or TerrainClassKind.DesertPlateauCandidate => 0.55,
                        TerrainClassKind.DryBasin => 0.30,
                        _ => 0.0
                    };
                    var elevRamp = Math.Clamp((elev - 350.0) / 1450.0, 0.0, 1.0);
                    elevationMeters[idx] = (float)elev;
                    mountainness[idx] = (float)Math.Clamp(0.45 * classBase + 0.45 * elevRamp + 0.10 * foothill, 0.0, 1.0);
                    ridgeBarrier[idx] = (float)Math.Clamp(ridge * (1.0 - 0.60 * pass), 0.0, 1.0);
                }

                if (basinIds is not null)
                    basinIds[idx] = hydrology!.GetDrainageBasinId(bx, by);

                if (noiseStrength > 0)
                {
                    double n;
                    if (isSpherical)
                    {
                        var geo = spatialContext.GridToGeographic(new GridCoordinate(originBaseX + (sx + 0.5) / subScale, originBaseY + (sy + 0.5) / subScale));
                        var unit = TectonicSpatialMath.GeoToUnitVector(geo.LongitudeDegrees, geo.LatitudeDegrees);
                        n = TectonicNoise.Fbm3D(unit.X * noiseFreq, unit.Y * noiseFreq, unit.Z * noiseFreq, noiseSeed, octaves: 3);
                    }
                    else
                    {
                        n = TectonicNoise.Fbm2D(
                            (int)Math.Round(originBaseX + (sx + 0.5) / subScale),
                            (int)Math.Round(originBaseY + (sy + 0.5) / subScale),
                            mask.Width,
                            spatialContext.GridTopology,
                            Math.Max(1.0, 1.0 / noiseFreq),
                            noiseSeed,
                            octaves: 3);
                    }

                    // Smoothly center around 1.0 so organic perturbation preserves average region size.
                    organicCost[idx] = (float)Math.Clamp(1.0 + (n - 0.5) * 1.15 * noiseStrength, 0.45, 1.85);
                }
                else
                {
                    organicCost[idx] = 1.0f;
                }
            }
        }

        // 3. Build exact edge-crossing river barriers from final simulated HydrologyMap.Rivers polylines.
        var edgeRiverPenalty = new float[length * 4];
        var edgeRiverId = new int[length * 4];
        var edgeRiverFlags = new byte[length * 4];
        var nearRiver = new bool[length];
        var riverPolylines = new Dictionary<int, Coordinate[]>();
        var riverMetadata = new Dictionary<int, (bool IsMajor, int Order)>();

        if (hasHydrology && guidance.RiverWeight > 0 && hydrology!.Rivers.Count > 0)
        {
            StampRiverEdgeBarriers(
                hydrology.Rivers,
                guidance,
                originBaseX,
                originBaseY,
                subScale,
                w,
                h,
                unitsPerCell,
                inLandmass,
                edgeRiverPenalty,
                edgeRiverId,
                edgeRiverFlags,
                nearRiver,
                riverPolylines,
                riverMetadata);
        }

        return new RegionTerrainField(
            w,
            h,
            originBaseX,
            originBaseY,
            subScale,
            collarBase * subScale,
            originXMap,
            originYMap,
            subUnits,
            inLandmass,
            landSubCells,
            totalAreaKm2,
            rowStepXKm,
            rowStepYKm,
            rowAreaKm2,
            elevationMeters,
            mountainness,
            ridgeBarrier,
            organicCost,
            basinIds,
            nearRiver,
            edgeRiverPenalty,
            edgeRiverId,
            edgeRiverFlags,
            riverPolylines,
            riverMetadata,
            hasElevation);
    }

    public double StepDistanceKm(int fromY, int toY, int dx, int dy)
    {
        if (dy == 0)
            return RowStepXKm[fromY];
        var dyKm = 0.5 * (RowStepYKm[fromY] + RowStepYKm[toY]);
        if (dx == 0)
            return dyKm;
        var dxKm = 0.5 * (RowStepXKm[fromY] + RowStepXKm[toY]);
        return Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
    }

    public float GetEdgeRiverPenalty(int x0, int y0, int dx, int dy)
    {
        return TryGetForwardEdgeSlot(x0, y0, dx, dy, out var slot) ? _edgeRiverPenalty[slot] : 0f;
    }

    public int GetEdgeRiverId(int x0, int y0, int dx, int dy)
    {
        return TryGetForwardEdgeSlot(x0, y0, dx, dy, out var slot) ? _edgeRiverId[slot] : 0;
    }

    public bool IsEdgeMajorRiver(int x0, int y0, int dx, int dy)
    {
        return TryGetForwardEdgeSlot(x0, y0, dx, dy, out var slot) && (_edgeRiverFlags[slot] & 0x80) != 0;
    }

    public int GetEdgeRiverOrder(int x0, int y0, int dx, int dy)
    {
        return TryGetForwardEdgeSlot(x0, y0, dx, dy, out var slot) ? (_edgeRiverFlags[slot] & 0x7F) : 0;
    }

    public double ComputeEdgeCostKm(
        int fromIdx,
        int fromX,
        int fromY,
        int toIdx,
        int toX,
        int toY,
        int dx,
        int dy,
        float seedMountainness,
        RegionTerrainGuidanceOptions guidance)
    {
        var distKm = StepDistanceKm(fromY, toY, dx, dy);
        var mult = 0.5 * (OrganicCost[fromIdx] + OrganicCost[toIdx]);

        var riverPen = GetEdgeRiverPenalty(fromX, fromY, dx, dy);
        if (riverPen > 0f && guidance.RiverWeight > 0)
            mult *= 1.0 + 10.0 * guidance.RiverWeight * riverPen;

        if (_hasElevation)
        {
            if (guidance.MountainTransitionWeight > 0)
            {
                var slopeMPerKm = Math.Abs(ElevationMeters[toIdx] - ElevationMeters[fromIdx]) / Math.Max(0.5, distKm);
                var slopeSignal = Math.Clamp(slopeMPerKm / 35.0, 0.0, 2.5);
                var mTo = Mountainness[toIdx];
                var regimeDiff = Math.Abs(seedMountainness - mTo);
                var localDiff = Math.Abs(mTo - Mountainness[fromIdx]);
                mult *= 1.0 + guidance.MountainTransitionWeight * (1.8 * slopeSignal + 3.2 * regimeDiff * regimeDiff + 2.0 * localDiff);
            }

            if (guidance.RidgeWeight > 0)
            {
                var ridge = Math.Max(RidgeBarrier[fromIdx], RidgeBarrier[toIdx]);
                if (ridge > 0.01f)
                    mult *= 1.0 + guidance.RidgeWeight * 3.0 * ridge * ridge;
            }
        }

        if (BasinIds is not null && guidance.WatershedWeight > 0)
        {
            var b0 = BasinIds[fromIdx];
            var b1 = BasinIds[toIdx];
            if (b0 > 0 && b1 > 0 && b0 != b1)
                mult *= 1.0 + guidance.WatershedWeight * 1.5;
        }

        return distKm * mult;
    }

    private bool TryGetForwardEdgeSlot(int x0, int y0, int dx, int dy, out int slot)
    {
        int sx;
        int sy;
        int dir;
        if (dx == 1 && dy == 0) { sx = x0; sy = y0; dir = DirE; }
        else if (dx == -1 && dy == 0) { sx = x0 - 1; sy = y0; dir = DirE; }
        else if (dx == 0 && dy == 1) { sx = x0; sy = y0; dir = DirS; }
        else if (dx == 0 && dy == -1) { sx = x0; sy = y0 - 1; dir = DirS; }
        else if (dx == 1 && dy == 1) { sx = x0; sy = y0; dir = DirSE; }
        else if (dx == -1 && dy == -1) { sx = x0 - 1; sy = y0 - 1; dir = DirSE; }
        else if (dx == -1 && dy == 1) { sx = x0; sy = y0; dir = DirSW; }
        else if (dx == 1 && dy == -1) { sx = x0 + 1; sy = y0 - 1; dir = DirSW; }
        else
        {
            slot = -1;
            return false;
        }

        if ((uint)sx >= (uint)Width || (uint)sy >= (uint)Height)
        {
            slot = -1;
            return false;
        }

        slot = (sy * Width + sx) * 4 + dir;
        return true;
    }

    private static void StampRiverEdgeBarriers(
        IReadOnlyList<RiverSegment> rivers,
        RegionTerrainGuidanceOptions guidance,
        int originBaseX,
        int originBaseY,
        int subScale,
        int w,
        int h,
        double unitsPerCell,
        bool[] inLandmass,
        float[] edgeRiverPenalty,
        int[] edgeRiverId,
        byte[] edgeRiverFlags,
        bool[] nearRiver,
        Dictionary<int, Coordinate[]> riverPolylines,
        Dictionary<int, (bool IsMajor, int Order)> riverMetadata)
    {
        // Tiny deterministic offset avoids exact collinearity between river vertices and sub-cell centers
        // so every river segment cleanly partitions opposite banks across both cardinal and diagonal edges.
        const double epsX = 1.13e-4;
        const double epsY = 1.79e-4;

        foreach (var river in rivers)
        {
            if (river.Order < guidance.MinRiverOrder)
                continue;
            if (guidance.MajorRiversOnly && !river.IsMajor)
                continue;

            var prominence = (float)(
                (river.IsMajor ? 1.65 : 0.80) +
                0.28 * Math.Min(4, river.Order - 1) +
                0.45 * Math.Clamp(river.VisibleRank, 0.0, 1.0));
            var flags = (byte)((river.IsMajor ? 0x80 : 0) | Math.Clamp(river.Order, 1, 127));

            IReadOnlyList<MapPoint> rawLine = river.Polyline.Count >= 2
                ? river.Polyline
                : river.Cells.Select(c => new MapPoint(c.X + 0.5, c.Y + 0.5)).ToArray();
            if (rawLine.Count < 2)
                continue;

            var touchedThisLandmass = false;
            for (var k = 0; k < rawLine.Count - 1; k++)
            {
                var p0 = rawLine[k];
                var p1 = rawLine[k + 1];

                // Skip cylindrical wrap jumps across opposite edges of the world map.
                if (Math.Abs(p1.X - p0.X) > Math.Max(8.0, w / (double)subScale * 0.5))
                    continue;

                var ax = (p0.X - originBaseX) * subScale + epsX;
                var ay = (p0.Y - originBaseY) * subScale + epsY;
                var bx = (p1.X - originBaseX) * subScale + epsX;
                var by = (p1.Y - originBaseY) * subScale + epsY;

                var minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, bx)) - 1);
                var maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, bx)) + 1);
                var minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, by)) - 1);
                var maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, by)) + 1);
                if (minX > maxX || minY > maxY)
                    continue;

                for (var sy = minY; sy <= maxY; sy++)
                {
                    var cy0 = sy + 0.5;
                    var rowOff = sy * w;
                    for (var sx = minX; sx <= maxX; sx++)
                    {
                        var cx0 = sx + 0.5;
                        var uIdx = rowOff + sx;

                        // DirE: (sx, sy) <-> (sx + 1, sy)
                        if (sx + 1 < w && SegmentsIntersect(cx0, cy0, cx0 + 1.0, cy0, ax, ay, bx, by))
                        {
                            if (inLandmass[uIdx] || inLandmass[uIdx + 1])
                            {
                                StampEdge(uIdx, uIdx + 1, uIdx * 4 + DirE, prominence, river.Id, flags, edgeRiverPenalty, edgeRiverId, edgeRiverFlags, nearRiver);
                                touchedThisLandmass = true;
                            }
                        }

                        // DirS: (sx, sy) <-> (sx, sy + 1)
                        if (sy + 1 < h && SegmentsIntersect(cx0, cy0, cx0, cy0 + 1.0, ax, ay, bx, by))
                        {
                            var vIdx = uIdx + w;
                            if (inLandmass[uIdx] || inLandmass[vIdx])
                            {
                                StampEdge(uIdx, vIdx, uIdx * 4 + DirS, prominence, river.Id, flags, edgeRiverPenalty, edgeRiverId, edgeRiverFlags, nearRiver);
                                touchedThisLandmass = true;
                            }
                        }

                        // DirSE: (sx, sy) <-> (sx + 1, sy + 1)
                        if (sx + 1 < w && sy + 1 < h && SegmentsIntersect(cx0, cy0, cx0 + 1.0, cy0 + 1.0, ax, ay, bx, by))
                        {
                            var vIdx = uIdx + w + 1;
                            if (inLandmass[uIdx] || inLandmass[vIdx])
                            {
                                StampEdge(uIdx, vIdx, uIdx * 4 + DirSE, prominence, river.Id, flags, edgeRiverPenalty, edgeRiverId, edgeRiverFlags, nearRiver);
                                touchedThisLandmass = true;
                            }
                        }

                        // DirSW: (sx, sy) <-> (sx - 1, sy + 1)
                        if (sx > 0 && sy + 1 < h && SegmentsIntersect(cx0, cy0, cx0 - 1.0, cy0 + 1.0, ax, ay, bx, by))
                        {
                            var vIdx = uIdx + w - 1;
                            if (inLandmass[uIdx] || inLandmass[vIdx])
                            {
                                StampEdge(uIdx, vIdx, uIdx * 4 + DirSW, prominence, river.Id, flags, edgeRiverPenalty, edgeRiverId, edgeRiverFlags, nearRiver);
                                touchedThisLandmass = true;
                            }
                        }
                    }
                }
            }

            if (touchedThisLandmass)
            {
                riverMetadata[river.Id] = (river.IsMajor, river.Order);
                if (guidance.SnapBordersToRivers)
                {
                    var coords = new Coordinate[rawLine.Count];
                    for (var i = 0; i < rawLine.Count; i++)
                        coords[i] = new Coordinate(rawLine[i].X * unitsPerCell, rawLine[i].Y * unitsPerCell);
                    riverPolylines[river.Id] = coords;
                }
            }
        }
    }

    private static void StampEdge(
        int uIdx,
        int vIdx,
        int slot,
        float prominence,
        int riverId,
        byte flags,
        float[] edgeRiverPenalty,
        int[] edgeRiverId,
        byte[] edgeRiverFlags,
        bool[] nearRiver)
    {
        if (prominence > edgeRiverPenalty[slot])
        {
            edgeRiverPenalty[slot] = prominence;
            edgeRiverId[slot] = riverId;
            edgeRiverFlags[slot] = flags;
        }

        nearRiver[uIdx] = true;
        nearRiver[vIdx] = true;
    }

    private static bool SegmentsIntersect(
        double ax, double ay, double bx, double by,
        double cx, double cy, double dx, double dy)
    {
        if (Math.Max(ax, bx) < Math.Min(cx, dx) || Math.Max(cx, dx) < Math.Min(ax, bx) ||
            Math.Max(ay, by) < Math.Min(cy, dy) || Math.Max(cy, dy) < Math.Min(ay, by))
            return false;

        var d1 = Cross(cx, cy, dx, dy, ax, ay);
        var d2 = Cross(cx, cy, dx, dy, bx, by);
        if (!((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)))
            return false;

        var d3 = Cross(ax, ay, bx, by, cx, cy);
        var d4 = Cross(ax, ay, bx, by, dx, dy);
        // Allow a polyline joint (c or d) to lie exactly on the cell-center edge (a-b)
        // so resampled RiverMeanderSimulator vertices cannot slip between edges unflagged.
        return (d3 >= 0 && d4 <= 0) || (d3 <= 0 && d4 >= 0);
    }

    private static double Cross(double ax, double ay, double bx, double by, double px, double py) =>
        (bx - ax) * (py - ay) - (by - ay) * (px - ax);

    private static double SampleBilinearElevation(ElevationMap elevation, double fx, double fy)
    {
        var x0 = Math.Clamp((int)Math.Floor(fx), 0, elevation.Width - 1);
        var y0 = Math.Clamp((int)Math.Floor(fy), 0, elevation.Height - 1);
        var x1 = Math.Clamp(x0 + 1, 0, elevation.Width - 1);
        var y1 = Math.Clamp(y0 + 1, 0, elevation.Height - 1);
        var tx = Math.Clamp(fx - x0, 0.0, 1.0);
        var ty = Math.Clamp(fy - y0, 0.0, 1.0);

        var e00 = elevation.GetElevation(x0, y0);
        var e10 = elevation.GetElevation(x1, y0);
        var e01 = elevation.GetElevation(x0, y1);
        var e11 = elevation.GetElevation(x1, y1);

        var top = e00 + (e10 - e00) * tx;
        var bottom = e01 + (e11 - e01) * tx;
        return top + (bottom - top) * ty;
    }
}
