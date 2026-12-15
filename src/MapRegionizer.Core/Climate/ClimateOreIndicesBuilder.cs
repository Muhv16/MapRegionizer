using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Terrain;

namespace MapRegionizer.Core.Climate;

/// <summary>
/// Computes the three physical ore-forming climate indices in <c>[0, 1]</c> ready for downstream mineral-deposit
/// generation, together with physical land slope (<c>m/km</c>) and endorheic-basin membership used to activate
/// arid <see cref="BiomeKind.SaltFlat"/> pans:
/// <list type="bullet">
///   <item><see cref="ClimateOreIndicesResult.ChemicalWeathering"/> — bauxite (Al), lateritic Ni–Co, kaolin.</item>
///   <item><see cref="ClimateOreIndicesResult.EvaporitePotential"/> — continental &amp; coastal sabkha evaporites (Li, B, K, Na, gypsum).</item>
///   <item><see cref="ClimateOreIndicesResult.CoastalUpwelling"/> — subtropical western-margin Ekman upwelling (marine shelf phosphorites).</item>
/// </list>
/// </summary>
internal static class ClimateOreIndicesBuilder
{
    private const double SabkhaCoastDistanceKm = 115.0;
    private const double ClosedLakeShoreDistanceKm = 95.0;
    private const double UpwellingEastLandInnerKm = 150.0;
    private const double UpwellingEastLandOuterKm = 460.0;
    private const double UpwellingWestFetchInnerKm = 55.0;
    private const double UpwellingWestFetchOuterKm = 260.0;
    private const double UpwellingDeepWaterInnerKm = 260.0;
    private const double UpwellingDeepWaterOuterKm = 860.0;
    private const double DeepOceanThresholdMeters = -800.0;

    internal static ClimateOreIndicesResult Build(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        HydrologyMap hydrology,
        bool[] water,
        double[] meanAnnualTemperature,
        double[] summerTemperature,
        double[] winterTemperature,
        double[] precipitation,
        double[] moisture,
        double[] rainShadow,
        double[] monsoonInfluence,
        double[] riverInfluence,
        double[] wetlandInfluence,
        double[] iceScore,
        double[] distanceToCoastKm,
        double[] signedLatitudes,
        TerrainSpatialMetrics metrics,
        int[] leftX,
        int[] rightX,
        double planetLengthScale,
        CrustFieldMap? crustFields,
        SedimentaryBasinMap? sedimentaryBasins)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var length = width * height;
        var rows = metrics.Rows;

        var landSlopeMPerKm = ComputeLandSlopeMPerKm(elevation, water, leftX, rightX, metrics);

        // Identify endorheic drainage basins (dry sinks and closed lakes/inland seas without outlets).
        var openLakeIds = new HashSet<int>();
        foreach (var outlet in hydrology.LakeOutlets)
        {
            if (outlet.HasOutlet)
                openLakeIds.Add(outlet.LakeId.Value);
        }

        var endorheicBasinTerminalElev = new Dictionary<int, double>();
        var closedLakeIds = new HashSet<int>();
        foreach (var basin in hydrology.Basins)
        {
            var isEndorheic = basin.TargetKind == DrainageTargetKind.EndorheicDryBasin ||
                              (basin.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea &&
                               (!basin.TargetId.HasValue || !openLakeIds.Contains(basin.TargetId.Value)));
            if (!isEndorheic)
                continue;

            var tx = Math.Clamp(basin.TerminalCell.X, 0, width - 1);
            var ty = Math.Clamp(basin.TerminalCell.Y, 0, height - 1);
            endorheicBasinTerminalElev[basin.Id] = hydrology.GetHydroSurface(tx, ty);
            if (basin.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea && basin.TargetId.HasValue)
                closedLakeIds.Add(basin.TargetId.Value);
        }

        var closedLakeShoreFactor = BuildClosedLakeShoreFactor(
            width,
            height,
            water,
            waterBodyTopology,
            closedLakeIds,
            metrics,
            leftX,
            rightX,
            ClosedLakeShoreDistanceKm * planetLengthScale);

        var isEndorheicLand = new bool[length];
        var chemicalWeathering = new double[length];
        var evaporitePotential = new double[length];

        var sabkhaMaxKm = SabkhaCoastDistanceKm * planetLengthScale;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (water[idx])
                    continue;

                var meanTemp = meanAnnualTemperature[idx];
                var summerTemp = summerTemperature[idx];
                var winterTemp = winterTemperature[idx];
                var precip = precipitation[idx];
                var physMoist = moisture[idx];
                var shadow = rainShadow[idx];
                var monsoon = monsoonInfluence[idx];
                var river = riverInfluence[idx];
                var wetland = wetlandInfluence[idx];
                var ice = iceScore[idx];
                var slope = landSlopeMPerKm[idx];
                var elevMeters = Math.Max(0.0, elevation.GetBedElevation(x, y));
                var terrain = elevation.GetTerrainClass(x, y);
                var province = crustFields?.GetProvinceKind(x, y) ?? TectonicProvinceKind.OceanicAbyssal;
                var sedKind = sedimentaryBasins?.GetBasinKind(x, y) ?? SedimentaryBasinKind.None;

                // ------------------------------------------------------------------
                // 1. ChemicalWeatheringIndex (bauxite Al, lateritic Ni-Co, kaolin)
                //    Warm humid/monsoonal climate + low physical slope + ice-free + drained.
                // ------------------------------------------------------------------
                var tempFactor = SmoothStep(11.0, 24.5, meanTemp) * SmoothStep(-4.0, 10.0, winterTemp);
                var iceFreeWeathering = 1.0 - SmoothStep(0.02, 0.25, ice);
                if (tempFactor > 1e-4 && iceFreeWeathering > 1e-4)
                {
                    var rainFactor = SmoothStep(0.14, 0.58, precip);
                    var moistFactor = SmoothStep(0.16, 0.56, physMoist);
                    var monsoonBoost = monsoon * 0.22 * SmoothStep(0.12, 0.35, precip);
                    var wetFactor = Math.Clamp(rainFactor * 0.58 + moistFactor * 0.42 + monsoonBoost, 0.0, 1.0);

                    var slopeStability = 1.0 - SmoothStep(2.0, 12.5, slope) * 0.90;
                    if (terrain == TerrainClassKind.Mountain)
                        slopeStability *= 0.55;

                    // Waterlogged anoxic swamps form peat/coal rather than oxidized laterite/bauxite crusts.
                    var drainageFactor = 1.0 - SmoothStep(0.62, 0.96, wetland) * 0.45;

                    var substrateFactor = crustFields is null
                        ? 1.0
                        : province switch
                        {
                            TectonicProvinceKind.CratonShield or TectonicProvinceKind.GreenstoneBelt => 1.12,
                            TectonicProvinceKind.LargeIgneousProvince or TectonicProvinceKind.OphioliteSuture => 1.14,
                            TectonicProvinceKind.CratonPlatform or TectonicProvinceKind.AncientFoldBelt => 1.06,
                            TectonicProvinceKind.ActiveCollisionalOrogen => 0.82,
                            TectonicProvinceKind.ActiveSubductionOrogen => 0.88,
                            _ => 1.0
                        };

                    chemicalWeathering[idx] = Math.Clamp(
                        tempFactor * wetFactor * slopeStability * iceFreeWeathering * drainageFactor * substrateFactor,
                        0.0,
                        1.0);
                }

                // ------------------------------------------------------------------
                // 2. EvaporitePotentialIndex (Li-brines, B, K potash, Na halite, gypsum)
                //    Physical aridity x endorheic/structural basin closure + hyper-arid sabkhas.
                // ------------------------------------------------------------------
                var evapWarmth = SmoothStep(2.0, 22.0, summerTemp);
                var iceFreeEvap = 1.0 - SmoothStep(0.05, 0.30, ice);
                var physicalWetness = Math.Clamp(precip * 1.35 + physMoist * 0.85, 0.0, 1.5);
                var dryness = SmoothStep(0.54, 0.07, physicalWetness);
                var climateAridity = dryness * (0.78 + 0.22 * shadow) * evapWarmth * iceFreeEvap;

                var basinId = hydrology.GetDrainageBasinId(x, y);
                var terminalElev = 0.0;
                var isEndorheic = basinId > 0 && endorheicBasinTerminalElev.TryGetValue(basinId, out terminalElev);
                if (isEndorheic)
                    isEndorheicLand[idx] = true;

                if (climateAridity > 1e-4)
                {
                    var flatness = 1.0 - SmoothStep(0.8, 6.5, slope);

                    var endorheicTrap = 0.0;
                    if (isEndorheic)
                    {
                        var heightAboveSink = Math.Max(0.0, elevMeters - terminalElev);
                        var floorProximity = Math.Exp(-heightAboveSink / 240.0);
                        var shoreSignal = closedLakeShoreFactor is not null ? closedLakeShoreFactor[idx] : 0.0;
                        var basinFloorSignal = Math.Max(floorProximity, shoreSignal);
                        endorheicTrap = (0.34 + 0.66 * basinFloorSignal) * (0.45 + 0.55 * flatness);
                    }

                    var structuralScore = sedKind switch
                    {
                        SedimentaryBasinKind.Intermontane => 0.80,
                        SedimentaryBasinKind.RiftGraben => 0.76,
                        SedimentaryBasinKind.IntracratonicSag => 0.42,
                        SedimentaryBasinKind.Foreland or SedimentaryBasinKind.BackArc or SedimentaryBasinKind.Aulacogen => 0.34,
                        _ => 0.0
                    };
                    var terrainBasinScore = terrain switch
                    {
                        TerrainClassKind.DryBasin => 0.78,
                        TerrainClassKind.DesertPlateauCandidate => 0.52,
                        TerrainClassKind.SedimentaryBasin or TerrainClassKind.InteriorLowland => 0.30,
                        _ => 0.0
                    };
                    var basinInfluenceScore = elevation.GetBasinInfluence(x, y) * 0.48;
                    var tectonicTrap = Math.Max(structuralScore, Math.Max(terrainBasinScore, basinInfluenceScore)) * (0.35 + 0.65 * flatness);

                    var sabkhaTrap = 0.0;
                    var distCoast = distanceToCoastKm[idx];
                    if (distCoast <= sabkhaMaxKm && elevMeters <= 150.0)
                    {
                        var coastNear = 1.0 - Math.Clamp(distCoast / Math.Max(1.0, sabkhaMaxKm), 0.0, 1.0);
                        sabkhaTrap = coastNear *
                                     SmoothStep(0.50, 0.84, climateAridity) *
                                     SmoothStep(16.0, 24.0, meanTemp) *
                                     SmoothStep(150.0, 15.0, elevMeters) *
                                     flatness *
                                     0.66;
                    }

                    var totalTrap = Math.Max(endorheicTrap, Math.Max(tectonicTrap * 0.82, Math.Max(sabkhaTrap, 0.14 * flatness)));

                    // Exorheic perennial river corridors flush dissolved salts to the sea;
                    // endorheic inflows concentrate dissolved salts onto the basin floor.
                    var flushFactor = isEndorheic
                        ? 1.0 + Math.Min(0.18, river * 0.20)
                        : 1.0 - SmoothStep(0.35, 0.85, river) * 0.55;

                    evaporitePotential[idx] = Math.Clamp(climateAridity * totalTrap * flushFactor, 0.0, 1.0);
                }
            }
        }

        // ------------------------------------------------------------------
        // 3. CoastalUpwellingIndex (marine shelf phosphorites)
        //    Oceanic shelf/upper slope (-10..-650 m) in subtropical/tropical belt (|lat| ~ 8..38 deg)
        //    along western continental margins (land within ~150..460 km east, open ocean west).
        // ------------------------------------------------------------------
        var coastalUpwelling = BuildCoastalUpwelling(
            mask,
            elevation,
            waterBodyTopology,
            water,
            signedLatitudes,
            rows,
            leftX,
            rightX,
            planetLengthScale,
            crustFields);

        return new ClimateOreIndicesResult(
            chemicalWeathering,
            evaporitePotential,
            coastalUpwelling,
            landSlopeMPerKm,
            isEndorheicLand);
    }

    private static double[] ComputeLandSlopeMPerKm(
        ElevationMap elevation,
        bool[] water,
        int[] leftX,
        int[] rightX,
        TerrainSpatialMetrics metrics)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var rows = metrics.Rows;
        var slope = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var stepXKm = Math.Max(1.0, rows[y].StepXKm);
            var stepYKm = Math.Max(1.0, rows[y].StepYKm);
            var yUp = Math.Max(0, y - 1);
            var yDown = Math.Min(height - 1, y + 1);
            var dySpanKm = Math.Max(1.0, (yDown - yUp) * stepYKm);

            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (water[idx])
                    continue;

                var zCenter = Math.Max(0.0, elevation.GetBedElevation(x, y));

                var lx = leftX[x];
                var rx = rightX[x];
                double dzDx;
                if (lx >= 0 && rx >= 0)
                {
                    var zL = SampleSurfaceHeight(elevation, water, lx, y, width);
                    var zR = SampleSurfaceHeight(elevation, water, rx, y, width);
                    dzDx = (zR - zL) / (2.0 * stepXKm);
                }
                else if (rx >= 0)
                {
                    var zR = SampleSurfaceHeight(elevation, water, rx, y, width);
                    dzDx = (zR - zCenter) / stepXKm;
                }
                else if (lx >= 0)
                {
                    var zL = SampleSurfaceHeight(elevation, water, lx, y, width);
                    dzDx = (zCenter - zL) / stepXKm;
                }
                else
                {
                    dzDx = 0.0;
                }

                var zU = SampleSurfaceHeight(elevation, water, x, yUp, width);
                var zD = SampleSurfaceHeight(elevation, water, x, yDown, width);
                var dzDy = yDown > yUp ? (zD - zU) / dySpanKm : 0.0;

                slope[idx] = Math.Sqrt(dzDx * dzDx + dzDy * dzDy);
            }
        }

        return slope;
    }

    private static double SampleSurfaceHeight(ElevationMap elevation, bool[] water, int x, int y, int width)
    {
        var idx = y * width + x;
        if (!water[idx])
            return Math.Max(0.0, elevation.GetBedElevation(x, y));

        return elevation.HasWaterSurface(x, y) ? Math.Max(0.0, elevation.GetWaterSurface(x, y)) : 0.0;
    }

    private static double[]? BuildClosedLakeShoreFactor(
        int width,
        int height,
        bool[] water,
        WaterBodyTopology waterBodyTopology,
        HashSet<int> closedLakeIds,
        TerrainSpatialMetrics metrics,
        int[] leftX,
        int[] rightX,
        double maxDistKm)
    {
        if (closedLakeIds.Count == 0 || maxDistKm <= 0.0)
            return null;

        var length = width * height;
        var dist = new double[length];
        Array.Fill(dist, double.PositiveInfinity);
        var queue = new PriorityQueue<int, double>();
        var seeded = false;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!water[idx])
                    continue;

                var bodyId = waterBodyTopology.GetWaterBodyId(x, y);
                if (!bodyId.HasValue || !closedLakeIds.Contains(bodyId.Value.Value))
                    continue;

                // Seed only shoreline closed-lake cells touching at least one land cell.
                var touchesLand = false;
                for (var dir = 0; dir < 8; dir++)
                {
                    if (!HydrologyGridMath.TryStepFast(x, y, dir, width, height, leftX, rightX, out var nx, out var ny))
                        continue;
                    if (!water[ny * width + nx])
                    {
                        touchesLand = true;
                        break;
                    }
                }

                if (!touchesLand)
                    continue;

                dist[idx] = 0.0;
                queue.Enqueue(idx, 0.0);
                seeded = true;
            }
        }

        if (!seeded)
            return null;

        var rows = metrics.Rows;
        while (queue.TryDequeue(out var u, out var d))
        {
            if (d > dist[u] || d >= maxDistKm)
                continue;

            var uy = u / width;
            var ux = u - uy * width;
            for (var dir = 0; dir < 8; dir++)
            {
                if (!HydrologyGridMath.TryStepFast(ux, uy, dir, width, height, leftX, rightX, out var nx, out var ny))
                    continue;

                var v = ny * width + nx;
                if (water[v])
                    continue;

                var dx = HydrologyGridMath.DirDx[dir];
                var dy = HydrologyGridMath.DirDy[dir];
                var sx = dy == 0 ? rows[uy].StepXKm : 0.5 * (rows[uy].StepXKm + rows[ny].StepXKm);
                var sy = dy == 0 ? rows[uy].StepYKm : 0.5 * (rows[uy].StepYKm + rows[ny].StepYKm);
                var stepKm = Math.Sqrt((dx * sx) * (dx * sx) + (dy * sy) * (dy * sy));
                var nd = d + stepKm;
                if (nd < dist[v] && nd <= maxDistKm)
                {
                    dist[v] = nd;
                    queue.Enqueue(v, nd);
                }
            }
        }

        var factor = new double[length];
        for (var i = 0; i < length; i++)
        {
            if (!water[i] && dist[i] <= maxDistKm)
                factor[i] = Math.Clamp(1.0 - dist[i] / maxDistKm, 0.0, 1.0);
        }

        return factor;
    }

    private static double[] BuildCoastalUpwelling(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        bool[] water,
        double[] signedLatitudes,
        Tectonics.CellMetricRow[] rows,
        int[] leftX,
        int[] rightX,
        double planetLengthScale,
        CrustFieldMap? crustFields)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var length = width * height;
        var isOceanic = new bool[length];
        var isLandCell = new bool[length];
        var isDeepOcean = new bool[length];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (!water[idx])
                {
                    isLandCell[idx] = true;
                }
                else if (!mask.IsLand(pt) && waterBodyTopology.IsOceanicWater(pt))
                {
                    isOceanic[idx] = true;
                    if (elevation.GetBedElevation(x, y) <= DeepOceanThresholdMeters)
                        isDeepOcean[idx] = true;
                }
            }
        }

        var isPeriodicX = width > 1 && leftX[0] == width - 1 && rightX[width - 1] == 0;
        var passes = isPeriodicX ? 2 : 1;

        var distToLandEastKm = new double[length];
        var distToLandWestKm = new double[length];
        var distToDeepWestKm = new double[length];
        Array.Fill(distToLandEastKm, double.PositiveInfinity);
        Array.Fill(distToLandWestKm, double.PositiveInfinity);
        Array.Fill(distToDeepWestKm, double.PositiveInfinity);

        // O(N) horizontal sweeps in physical kilometers (2 passes on periodic X, 1 pass on open windows).
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var stepXKm = Math.Max(0.5, rows[y].StepXKm);

            // Sweep westward (x = width - 1 down to 0) to record distance to nearest land to the EAST (+X).
            for (var pass = 0; pass < passes; pass++)
            {
                for (var x = width - 1; x >= 0; x--)
                {
                    var idx = row + x;
                    if (isLandCell[idx])
                    {
                        distToLandEastKm[idx] = 0.0;
                        continue;
                    }

                    var rx = rightX[x];
                    if (rx >= 0)
                    {
                        var candidate = distToLandEastKm[row + rx] + stepXKm;
                        if (candidate < distToLandEastKm[idx])
                            distToLandEastKm[idx] = candidate;
                    }
                }
            }

            // Sweep eastward (x = 0 to width - 1) to record distances to nearest land and deep ocean to the WEST (-X).
            for (var pass = 0; pass < passes; pass++)
            {
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    if (isLandCell[idx])
                    {
                        distToLandWestKm[idx] = 0.0;
                    }
                    else
                    {
                        var lx = leftX[x];
                        if (lx >= 0)
                        {
                            var candLand = distToLandWestKm[row + lx] + stepXKm;
                            if (candLand < distToLandWestKm[idx])
                                distToLandWestKm[idx] = candLand;
                        }
                    }

                    if (isDeepOcean[idx])
                    {
                        distToDeepWestKm[idx] = 0.0;
                    }
                    else if (!isLandCell[idx])
                    {
                        var lx = leftX[x];
                        if (lx >= 0)
                        {
                            var candDeep = distToDeepWestKm[row + lx] + stepXKm;
                            if (candDeep < distToDeepWestKm[idx])
                                distToDeepWestKm[idx] = candDeep;
                        }
                    }
                }
            }
        }

        var eastInnerKm = UpwellingEastLandInnerKm * planetLengthScale;
        var eastOuterKm = UpwellingEastLandOuterKm * planetLengthScale;
        var westInnerKm = UpwellingWestFetchInnerKm * planetLengthScale;
        var westOuterKm = UpwellingWestFetchOuterKm * planetLengthScale;
        var deepInnerKm = UpwellingDeepWaterInnerKm * planetLengthScale;
        var deepOuterKm = UpwellingDeepWaterOuterKm * planetLengthScale;

        var rawUpwelling = new double[length];

        for (var y = 0; y < height; y++)
        {
            var absLatDeg = Math.Abs(signedLatitudes[y]) * 90.0;
            // Subtropical/tropical Ekman belt: weak right at the equator (Coriolis f -> 0),
            // strongest at ~12..33 deg, zero in poleward westerlies (>= 44 deg).
            var latFactor = SmoothStep(4.0, 12.0, absLatDeg) * (1.0 - SmoothStep(33.0, 44.0, absLatDeg));
            if (latFactor <= 1e-4)
                continue;

            var row = y * width;
            var yUp = Math.Max(0, y - 1);
            var yDown = Math.Min(height - 1, y + 1);
            var rowUp = yUp * width;
            var rowDown = yDown * width;

            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isOceanic[idx])
                    continue;

                var depth = -elevation.GetBedElevation(x, y);
                if (depth <= 2.0 || depth >= 860.0)
                    continue;

                // Optimal shelf & upper-slope phosphorite zone (10..650 m depth, tapering cleanly to 0 by 850 m).
                var depthFactor = SmoothStep(4.0, 45.0, depth) * (1.0 - SmoothStep(420.0, 850.0, depth));
                var shelfFactor = depthFactor;
                if (crustFields is not null)
                {
                    var coastalZone = crustFields.GetCoastalZone(x, y);
                    if (coastalZone is CoastalZoneKind.Shelf or CoastalZoneKind.ActiveMargin or CoastalZoneKind.PassiveMargin or CoastalZoneKind.ShallowSea &&
                        depth <= 850.0)
                    {
                        var zoneBoost = coastalZone == CoastalZoneKind.ActiveMargin ? 0.78 : 0.65;
                        shelfFactor = Math.Max(shelfFactor, zoneBoost * (1.0 - SmoothStep(380.0, 850.0, depth)) * SmoothStep(2.0, 18.0, depth));
                    }
                }

                if (shelfFactor <= 1e-4)
                    continue;

                // Blend eastward distance slightly with +/-1 row to smooth diagonal coastline staircases,
                // measuring from the shoreline edge (cell center minus half a cell step).
                var eastDist = distToLandEastKm[idx];
                var eastNeighborMin = Math.Min(distToLandEastKm[rowUp + x], distToLandEastKm[rowDown + x]);
                if (eastNeighborMin < eastDist)
                    eastDist = double.IsFinite(eastDist) ? eastDist * 0.65 + eastNeighborMin * 0.35 : eastNeighborMin + rows[y].StepYKm;

                eastDist = Math.Max(0.0, eastDist - 0.5 * rows[y].StepXKm);
                if (!double.IsFinite(eastDist) || eastDist >= eastOuterKm)
                    continue;

                var eastLandScore = 1.0 - SmoothStep(eastInnerKm, eastOuterKm, eastDist);
                var westLandDist = distToLandWestKm[idx];
                var openWestScore = double.IsFinite(westLandDist)
                    ? SmoothStep(westInnerKm, westOuterKm, westLandDist)
                    : 1.0;

                if (eastLandScore * openWestScore <= 1e-4)
                    continue;

                var deepWestDist = distToDeepWestKm[idx];
                var deepAccess = double.IsFinite(deepWestDist)
                    ? 0.58 + 0.42 * (1.0 - SmoothStep(deepInnerKm, deepOuterKm, deepWestDist))
                    : 0.58;

                rawUpwelling[idx] = Math.Clamp(shelfFactor * latFactor * eastLandScore * openWestScore * deepAccess, 0.0, 1.0);
            }
        }

        // Gentle masked 3x3 smoothing strictly over oceanic cells to keep shelf upwelling bands cohesive
        // without bleeding onto land or into deep abyssal ocean.
        var smoothed = new double[length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isOceanic[idx] || rawUpwelling[idx] <= 1e-4)
                    continue;

                var sum = rawUpwelling[idx] * 2.0;
                var wSum = 2.0;
                for (var dir = 0; dir < 8; dir++)
                {
                    if (!HydrologyGridMath.TryStepFast(x, y, dir, width, height, leftX, rightX, out var nx, out var ny))
                        continue;

                    var nIdx = ny * width + nx;
                    if (!isOceanic[nIdx])
                        continue;

                    var w = (dir & 1) != 0 ? 0.5 : 1.0;
                    sum += rawUpwelling[nIdx] * w;
                    wSum += w;
                }

                smoothed[idx] = Math.Clamp(sum / wSum, 0.0, 1.0);
            }
        }

        return smoothed;
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (Math.Abs(edge1 - edge0) <= 1e-12)
            return x >= edge1 ? 1.0 : 0.0;

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }
}

internal sealed record ClimateOreIndicesResult(
    double[] ChemicalWeathering,
    double[] EvaporitePotential,
    double[] CoastalUpwelling,
    double[] LandSlopeMPerKm,
    bool[] IsEndorheicLand);
