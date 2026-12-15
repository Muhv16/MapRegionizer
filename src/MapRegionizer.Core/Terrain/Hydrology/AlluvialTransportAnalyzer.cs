using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Tectonics;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Performs a single deterministic O(N) upstream-to-downstream source-to-sink alluvial transport pass
/// over the final acyclic drainage graph (<see cref="HydrologyCatchmentRasters.EffectiveDownstream"/>).
/// Produces bulk alluvial sediment deposition (<see cref="AlluvialTransportResult.AlluvialDepositionIndex"/>),
/// physical sediment delivery to river mouths (<see cref="AlluvialTransportResult.SedimentFlux"/>), and
/// three geologically grounded heavy-mineral placer provenance indices in <c>[0, 1]</c>:
/// precious/orogenic (Au, Pt/PGE, Cr), granitic (Sn, W, monazite/REE), and durable heavy minerals
/// (diamonds, Ti-Zr ilmenite/rutile/zircon).
/// </summary>
internal static class AlluvialTransportAnalyzer
{
    private const double BulkYieldCoefficient = 0.0024;
    private const double HeavyYieldCoefficient = 0.0020;

    // Transport capacity K_cap * Q_phys^0.65 * slope_m_per_km^0.95 (scaled with planetAreaScale^0.35).
    private const double TransportCapacityCoefficient = 8.5;

    // Physical relaxation lengths (Earth-scale km, multiplied by planetLengthScale).
    private const double CoarseSedimentSettlingKm = 210.0;
    private const double FineWashloadSettlingKm = 960.0;
    private const double MouthMixingZoneKm = 65.0;

    // Heavy-mineral physical transport decay lengths (Earth-scale km):
    // short/medium for dense Au/Pt/Cr, medium for Sn/W/REE, long for durable diamonds/Ti-Zr.
    private const double PreciousDecayKm = 300.0;
    private const double GraniticDecayKm = 450.0;
    private const double DurableDecayKm = 1150.0;

    // Physical floodplain lateral spread radius & e-folding decay (Earth-scale km, strictly same basin).
    private const double FloodplainSpreadRadiusKm = 42.0;
    private const double FloodplainSpreadDecayKm = 28.0;

    // Physical normalization half-saturation scales (Earth-scale mass/km, scaled by planetLengthScale).
    private const double AlluvialHalfSatPerKm = 3.8;
    private const double PreciousHalfSatPerKm = 0.068;
    private const double GraniticHalfSatPerKm = 0.062;
    private const double DurableHalfSatPerKm = 0.090;

    internal static AlluvialTransportResult Analyze(
        HydrologyGenerationContext context,
        double[] initialHydroSurface,
        double[] hydroSurface,
        double[] localRunoff,
        double[] transmissionRetention,
        int[] basinIds,
        int[] lakeIds,
        HydrologyCatchmentRasters catchmentRasters)
    {
        var fastGrid = context.GetFastGrid();
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;
        var metrics = fastGrid.Metrics;
        var rows = metrics.Rows;
        var lengthScale = fastGrid.PlanetLengthScale;
        var areaScale = fastGrid.PlanetAreaScale;

        var downstream = catchmentRasters.EffectiveDownstream;
        var physicalQ = catchmentRasters.PhysicalDischargeM3PerSec;

        var crustFields = context.CrustFields;
        var orogenProvinces = context.OrogenProvinces;
        var sedimentaryBasins = context.SedimentaryBasins;
        var riftProvinces = context.RiftProvinces;
        var tectonicHistory = context.TectonicHistory;
        var elevation = context.Elevation;

        // Pre-stamp rare point-centered kimberlite / alkaline-carbonatite LIP centers from TectonicHistory
        // so durable placer sources are preserved even when overlapped by another magmatic event on CrustFields.
        var kimberliteExtraSource = BuildExtraDurablePipeSource(width, height, tectonicHistory, metrics, isLand);

        // Build deterministic upstream-before-downstream topological order over EffectiveDownstream.
        var indegree = new int[length];
        for (var i = 0; i < length; i++)
        {
            var v = downstream[i];
            if (v >= 0 && v < length && v != i)
                indegree[v]++;
        }

        var topoQueue = new int[length];
        var qHead = 0;
        var qTail = 0;
        for (var i = 0; i < length; i++)
        {
            if (indegree[i] == 0)
                topoQueue[qTail++] = i;
        }

        var bulkFlux = new double[length];
        var mouthSedimentFlux = new double[length];
        var preciousFlux = new double[length];
        var graniticFlux = new double[length];
        var durableFlux = new double[length];

        var rawAlluvialPerKm = new double[length];
        var rawPreciousPerKm = new double[length];
        var rawGraniticPerKm = new double[length];
        var rawDurablePerKm = new double[length];
        var cellSlopeMPerKm = new double[length];

        var coarseSettleKm = CoarseSedimentSettlingKm * lengthScale;
        var fineSettleKm = FineWashloadSettlingKm * lengthScale;
        var mouthZoneKm = MouthMixingZoneKm * lengthScale;
        var capacityScale = TransportCapacityCoefficient * Math.Pow(areaScale, 0.35);

        var preciousDecayKm = PreciousDecayKm * lengthScale;
        var graniticDecayKm = GraniticDecayKm * lengthScale;
        var durableDecayKm = DurableDecayKm * lengthScale;
        var gradeFloorBulk = 35.0 * areaScale;

        while (qHead < qTail)
        {
            var u = topoQueue[qHead++];
            var v = downstream[u];
            var hasValidDownstream = v >= 0 && v < length && v != u;

            if (isLand[u] && lakeIds[u] <= 0)
            {
                var uy = u / width;
                var ux = u - uy * width;
                var cellAreaKm2 = rows[uy].AreaKm2;
                var runoff = Math.Max(0.03, localRunoff[u]);
                var retention = Math.Clamp(transmissionRetention[u], 0.0, 1.0);

                var stepKm = hasValidDownstream
                    ? ComputeStepKm(ux, uy, v, width, leftX, rightX, rows, metrics)
                    : Math.Max(1.0, 0.5 * (rows[uy].StepXKm + rows[uy].StepYKm));

                var dropMeters = hasValidDownstream
                    ? Math.Max(0.0, hydroSurface[u] - (isOcean[v] ? 0.0 : hydroSurface[v]))
                    : 0.0;
                var slopeMPerKm = dropMeters / stepKm;
                cellSlopeMPerKm[u] = slopeMPerKm;

                var downstreamIsOcean = hasValidDownstream && isOcean[v];
                var downstreamIsLake = hasValidDownstream && !downstreamIsOcean && lakeIds[v] > 0;
                var isEndorheicSink = !hasValidDownstream;

                var incisionMeters = Math.Max(0.0, initialHydroSurface[u] - hydroSurface[u]);
                var erosionMask = elevation.GetErosionMask(ux, uy);
                var terrainClass = elevation.GetTerrainClass(ux, uy);
                var sedKind = sedimentaryBasins is not null ? sedimentaryBasins.GetBasinKind(ux, uy) : SedimentaryBasinKind.None;

                // 1. Local bulk clastic sediment production (area-integrated, resolution-invariant).
                var tectonicYield = ComputeBulkTectonicYield(ux, uy, crustFields, orogenProvinces, sedimentaryBasins, riftProvinces, elevation);
                var slopeDenudation = Math.Pow(Math.Min(slopeMPerKm, 80.0), 0.78);
                var runoffDenudation = Math.Pow(runoff, 0.65);
                var incisionFactor = 1.0 + Math.Clamp(incisionMeters / 160.0, 0.0, 1.5) + erosionMask * 0.45;
                var localBulkProd = BulkYieldCoefficient * slopeDenudation * runoffDenudation * tectonicYield * incisionFactor * cellAreaKm2;

                var totalBulk = bulkFlux[u] + localBulkProd;
                mouthSedimentFlux[u] = totalBulk;

                // 2. Stream transport capacity Q_phys^0.65 * slope^0.95 & undercapacity deposition.
                var qCell = Math.Max(0.0, physicalQ[u]);
                var capacity = capacityScale * Math.Pow(qCell, 0.65) * Math.Pow(Math.Max(0.0, slopeMPerKm), 0.95);
                var excessBulk = Math.Max(0.0, totalBulk - capacity);
                var coarseExcess = Math.Max(0.0, totalBulk * 0.72 - capacity);
                var fineExcess = Math.Max(0.0, excessBulk - coarseExcess);

                var coarseFrac = 1.0 - Math.Exp(-stepKm / coarseSettleKm);
                var fineFrac = 1.0 - Math.Exp(-stepKm / fineSettleKm);
                var depositedBulkMass = coarseExcess * coarseFrac + fineExcess * fineFrac;
                var bulkDepositPerKm = depositedBulkMass / stepKm;

                var remainingBulk = Math.Max(0.0, totalBulk - depositedBulkMass);
                if (retention < 0.999 && remainingBulk > 0.0)
                {
                    // Arid river transmission evaporation drops an additional fraction of load onto arid fans.
                    var aridDropMass = remainingBulk * (1.0 - retention) * 0.65;
                    bulkDepositPerKm += aridDropMass / stepKm;
                    remainingBulk = Math.Max(0.0, remainingBulk - aridDropMass);
                }

                if (downstreamIsOcean)
                {
                    var coastalBonus = terrainClass is TerrainClassKind.DeltaCandidate or TerrainClassKind.AlluvialPlain or TerrainClassKind.CoastalPlain
                        ? 0.72
                        : 0.48;
                    bulkDepositPerKm += remainingBulk * (coastalBonus / mouthZoneKm);
                }
                else if (downstreamIsLake)
                {
                    // Lakes trap ~88% of incoming sediment at inflow deltas, releasing clearer water downstream.
                    bulkDepositPerKm += remainingBulk * (0.72 / mouthZoneKm);
                    bulkFlux[v] += remainingBulk * 0.12;
                }
                else if (isEndorheicSink)
                {
                    bulkDepositPerKm += remainingBulk * (0.85 / mouthZoneKm);
                }
                else
                {
                    bulkFlux[v] += remainingBulk;
                }

                rawAlluvialPerKm[u] = bulkDepositPerKm;

                // 3. Heavy-mineral source-to-sink transport & alluvial trapping (3 provenance channels).
                var excessRatio = totalBulk > 1e-6 ? Math.Clamp(excessBulk / totalBulk, 0.0, 1.0) : 0.0;
                var basinTrapBonus = ComputeAlluvialTrapBonus(terrainClass, sedKind, excessRatio, downstreamIsOcean, downstreamIsLake || isEndorheicSink);
                var heavyLiberation = HeavyYieldCoefficient *
                                      (0.28 + 0.72 * Math.Clamp(slopeMPerKm / 7.5, 0.0, 1.9) + Math.Clamp(incisionMeters / 180.0, 0.0, 1.0)) *
                                      Math.Pow(runoff, 0.55) *
                                      cellAreaKm2;

                ComputePlacerSources(
                    ux,
                    uy,
                    u,
                    crustFields,
                    orogenProvinces,
                    kimberliteExtraSource,
                    out var preciousSrc,
                    out var graniticSrc,
                    out var durableSrc);

                // Channel 1: Precious & orogenic heavy minerals (Au, Pt/PGE, Cr) — short/medium transport.
                rawPreciousPerKm[u] = StepPlacerChannel(
                    preciousFlux,
                    u,
                    v,
                    hasValidDownstream,
                    downstreamIsOcean,
                    downstreamIsLake,
                    isEndorheicSink,
                    preciousSrc * heavyLiberation,
                    totalBulk,
                    gradeFloorBulk,
                    referenceGrade: 0.030,
                    baseDecayKm: preciousDecayKm,
                    stepKm,
                    mouthZoneKm,
                    slopeMPerKm,
                    excessRatio,
                    retention,
                    basinTrapBonus,
                    optimalMaxSlopeMPerKm: 6.5,
                    coastalWaveBoost: 1.05,
                    mouthCoeff: 0.35,
                    lakePassFraction: 0.02);

                // Channel 2: Granitic heavy minerals (Sn, W, monazite/REE) — medium transport + coastal/shelf placers.
                rawGraniticPerKm[u] = StepPlacerChannel(
                    graniticFlux,
                    u,
                    v,
                    hasValidDownstream,
                    downstreamIsOcean,
                    downstreamIsLake,
                    isEndorheicSink,
                    graniticSrc * heavyLiberation,
                    totalBulk,
                    gradeFloorBulk,
                    referenceGrade: 0.025,
                    baseDecayKm: graniticDecayKm,
                    stepKm,
                    mouthZoneKm,
                    slopeMPerKm,
                    excessRatio,
                    retention,
                    basinTrapBonus,
                    optimalMaxSlopeMPerKm: 4.5,
                    coastalWaveBoost: 1.32,
                    mouthCoeff: 0.72,
                    lakePassFraction: 0.05);

                // Channel 3: Durable heavy minerals (diamonds, Ti-Zr ilmenite/rutile/zircon) — long transport to deltas/beaches.
                rawDurablePerKm[u] = StepPlacerChannel(
                    durableFlux,
                    u,
                    v,
                    hasValidDownstream,
                    downstreamIsOcean,
                    downstreamIsLake,
                    isEndorheicSink,
                    durableSrc * heavyLiberation,
                    totalBulk,
                    gradeFloorBulk,
                    referenceGrade: 0.032,
                    baseDecayKm: durableDecayKm,
                    stepKm,
                    mouthZoneKm,
                    slopeMPerKm,
                    excessRatio,
                    retention,
                    basinTrapBonus,
                    optimalMaxSlopeMPerKm: 3.2,
                    coastalWaveBoost: 1.65,
                    mouthCoeff: 1.10,
                    lakePassFraction: 0.08);
            }
            else if (hasValidDownstream && lakeIds[u] > 0 && !isOcean[v])
            {
                // Propagate the small fine fraction that survives routing across an open lake.
                bulkFlux[v] += bulkFlux[u];
                preciousFlux[v] += preciousFlux[u];
                graniticFlux[v] += graniticFlux[u];
                durableFlux[v] += durableFlux[u];
            }

            if (hasValidDownstream)
            {
                indegree[v]--;
                if (indegree[v] == 0)
                    topoQueue[qTail++] = v;
            }
        }

        // Physical-km same-basin lowland floodplain spread so broad alluvial valleys and piedmont fans
        // stay resolution-consistent without ever leaking across drainage divides into barren basins.
        var spreadRadiusKm = FloodplainSpreadRadiusKm * lengthScale;
        var spreadDecayKm = FloodplainSpreadDecayKm * lengthScale;
        var spreadAlluvial = SpreadSameBasinFloodplain(rawAlluvialPerKm, width, height, leftX, rightX, isLand, lakeIds, basinIds, hydroSurface, cellSlopeMPerKm, rows, spreadRadiusKm, spreadDecayKm);
        var spreadPrecious = SpreadSameBasinFloodplain(rawPreciousPerKm, width, height, leftX, rightX, isLand, lakeIds, basinIds, hydroSurface, cellSlopeMPerKm, rows, spreadRadiusKm, spreadDecayKm);
        var spreadGranitic = SpreadSameBasinFloodplain(rawGraniticPerKm, width, height, leftX, rightX, isLand, lakeIds, basinIds, hydroSurface, cellSlopeMPerKm, rows, spreadRadiusKm, spreadDecayKm);
        var spreadDurable = SpreadSameBasinFloodplain(rawDurablePerKm, width, height, leftX, rightX, isLand, lakeIds, basinIds, hydroSurface, cellSlopeMPerKm, rows, spreadRadiusKm, spreadDecayKm);

        // Normalize to [0, 1] using physically anchored Michaelis-Menten saturation curves
        // scaled by planetLengthScale (since flux/L_eff scales as areaScale / lengthScale = lengthScale).
        var alluvialIndex = NormalizeToUnit(spreadAlluvial, isLand, lakeIds, AlluvialHalfSatPerKm * lengthScale, power: 0.65);
        var preciousIndex = NormalizeToUnit(spreadPrecious, isLand, lakeIds, PreciousHalfSatPerKm * lengthScale, power: 0.68);
        var graniticIndex = NormalizeToUnit(spreadGranitic, isLand, lakeIds, GraniticHalfSatPerKm * lengthScale, power: 0.68);
        var durableIndex = NormalizeToUnit(spreadDurable, isLand, lakeIds, DurableHalfSatPerKm * lengthScale, power: 0.68);

        return new AlluvialTransportResult(
            alluvialIndex,
            preciousIndex,
            graniticIndex,
            durableIndex,
            mouthSedimentFlux);
    }

    private static double StepPlacerChannel(
        double[] fluxRaster,
        int u,
        int v,
        bool hasValidDownstream,
        bool downstreamIsOcean,
        bool downstreamIsLake,
        bool isEndorheicSink,
        double localProd,
        double totalBulkFlux,
        double gradeFloorBulk,
        double referenceGrade,
        double baseDecayKm,
        double stepKm,
        double mouthZoneKm,
        double slopeMPerKm,
        double excessRatio,
        double retention,
        double basinTrapBonus,
        double optimalMaxSlopeMPerKm,
        double coastalWaveBoost,
        double mouthCoeff,
        double lakePassFraction)
    {
        var inFlux = fluxRaster[u];
        var avail = inFlux + localProd;
        if (avail <= 1e-12)
            return 0.0;

        // Steep erosional slopes keep heavy minerals entrained and moving downstream;
        // gentler piedmont/valley slopes and undercapacity deposition zones trap and sort them into placers.
        var steepness = Math.Clamp((slopeMPerKm - optimalMaxSlopeMPerKm) / Math.Max(2.0, optimalMaxSlopeMPerKm * 1.4), 0.0, 1.0);
        var effectiveDecayKm = baseDecayKm * (0.78 + 0.87 * steepness);
        if (excessRatio > 0.05)
            effectiveDecayKm *= 1.0 - 0.30 * excessRatio;
        effectiveDecayKm = Math.Max(35.0, effectiveDecayKm);

        // Require actual fluvial transport (inFlux) for full alluvial placer enrichment;
        // pure divide/ridge cells with zero upstream inflow retain only minor eluvial trace (10%).
        var transported = inFlux + localProd * 0.10;

        // Hydraulic trap efficiency rises sharply where slope drops or bulk sediment is actively depositing.
        var slopeTrap = 1.0 - 0.82 * steepness;
        var trapEfficiency = Math.Clamp(slopeTrap * (0.62 + 0.58 * excessRatio) * basinTrapBonus, 0.08, 1.95);
        if (downstreamIsOcean)
            trapEfficiency *= coastalWaveBoost;

        // Mild heavy-mineral grade weighting prevents tiny upstream traces from saturating giant barren trunk rivers.
        var grade = avail / (totalBulkFlux + gradeFloorBulk);
        var gradeFactor = Math.Clamp(Math.Pow(Math.Max(1e-6, grade) / referenceGrade, 0.26), 0.35, 1.55);

        var settleRatePerKm = (1.0 - Math.Exp(-stepKm / effectiveDecayKm)) / stepKm;
        var depPerKm = transported * settleRatePerKm * trapEfficiency * gradeFactor;

        if (retention < 0.999)
        {
            // Evaporating arid rivers drop entrained heavy minerals along wadi fans.
            depPerKm += transported * ((1.0 - retention) * 0.45 / stepKm) * trapEfficiency * gradeFactor;
        }

        if (downstreamIsOcean)
        {
            depPerKm += transported * (mouthCoeff / mouthZoneKm) * trapEfficiency * gradeFactor;
        }
        else if (downstreamIsLake || isEndorheicSink)
        {
            depPerKm += transported * (0.72 / mouthZoneKm) * trapEfficiency * gradeFactor;
            if (downstreamIsLake && hasValidDownstream)
                fluxRaster[v] += avail * lakePassFraction;
        }
        else if (hasValidDownstream)
        {
            var passFraction = Math.Exp(-stepKm / effectiveDecayKm) * (0.55 + 0.45 * retention);
            fluxRaster[v] += avail * passFraction;
        }

        return depPerKm;
    }

    private static double ComputeBulkTectonicYield(
        int x,
        int y,
        CrustFieldMap? crustFields,
        OrogenProvinceMap? orogenProvinces,
        SedimentaryBasinMap? sedimentaryBasins,
        RiftProvinceMap? riftProvinces,
        ElevationMap elevation)
    {
        var yield = 1.0;

        if (crustFields is not null)
        {
            var province = crustFields.GetProvinceKind(x, y);
            yield = province switch
            {
                TectonicProvinceKind.ActiveCollisionalOrogen => 1.88,
                TectonicProvinceKind.ActiveSubductionOrogen => 1.72,
                TectonicProvinceKind.ActiveMargin => 1.42,
                TectonicProvinceKind.ContinentalRift => 1.32,
                TectonicProvinceKind.ForelandBasin => 1.24,
                TectonicProvinceKind.IntermontaneBasin => 1.22,
                TectonicProvinceKind.BackArcBasin => 1.18,
                TectonicProvinceKind.AncientFoldBelt => 1.08,
                TectonicProvinceKind.Aulacogen => 1.12,
                TectonicProvinceKind.IntracratonicBasin => 0.96,
                TectonicProvinceKind.PassiveMarginShelf => 0.95,
                TectonicProvinceKind.CratonPlatform => 0.80,
                TectonicProvinceKind.OphioliteSuture => 0.78,
                TectonicProvinceKind.LargeIgneousProvince => 0.68,
                TectonicProvinceKind.CratonShield => 0.56,
                TectonicProvinceKind.GreenstoneBelt => 0.58,
                _ => 1.0
            };
        }
        else
        {
            yield = 0.95 + elevation.GetFoothillInfluence(x, y) * 0.28 + elevation.GetRoughness(x, y) * 0.22;
        }

        if (orogenProvinces is not null)
        {
            var oInf = orogenProvinces.GetInfluence(x, y);
            if (oInf > 0.1)
            {
                var epochBoost = orogenProvinces.GetEpoch(x, y) switch
                {
                    OrogenicEpoch.Alpine => 0.55,
                    OrogenicEpoch.Mesozoic => 0.32,
                    OrogenicEpoch.Hercynian => 0.16,
                    _ => 0.08
                };
                yield *= 1.0 + oInf * (0.25 + 0.75 * orogenProvinces.GetStrength(x, y)) * epochBoost;
            }
        }

        if (sedimentaryBasins is not null)
        {
            var thicknessKm = sedimentaryBasins.GetSedimentThicknessKm(x, y);
            if (thicknessKm > 0.5)
                yield *= 1.0 + Math.Clamp(thicknessKm / 8.0, 0.0, 1.0) * 0.18;
        }

        if (riftProvinces is not null)
        {
            var shoulder = riftProvinces.GetShoulderUpliftMask(x, y);
            if (shoulder > 0.15)
                yield *= 1.0 + shoulder * 0.22;
        }

        return Math.Clamp(yield, 0.45, 3.0);
    }

    private static double ComputeAlluvialTrapBonus(
        TerrainClassKind terrainClass,
        SedimentaryBasinKind sedKind,
        double excessRatio,
        bool downstreamIsOcean,
        bool downstreamIsInlandSink)
    {
        var bonus = terrainClass switch
        {
            TerrainClassKind.AlluvialPlain => 1.32,
            TerrainClassKind.DeltaCandidate => 1.38,
            TerrainClassKind.CoastalPlain or TerrainClassKind.Beach => 1.24,
            TerrainClassKind.SedimentaryBasin or TerrainClassKind.InteriorLowland => 1.15,
            TerrainClassKind.DryBasin => 1.18,
            TerrainClassKind.Mountain => 0.72,
            TerrainClassKind.Highland => 0.88,
            _ => 1.0
        };

        if (sedKind is SedimentaryBasinKind.Foreland or SedimentaryBasinKind.Intermontane or SedimentaryBasinKind.RiftGraben or SedimentaryBasinKind.PassiveMargin or SedimentaryBasinKind.Aulacogen)
            bonus *= 1.18;
        else if (sedKind is SedimentaryBasinKind.IntracratonicSag or SedimentaryBasinKind.BackArc)
            bonus *= 1.08;

        if (downstreamIsOcean || downstreamIsInlandSink)
            bonus *= 1.14;

        bonus *= 1.0 + 0.18 * excessRatio;
        return Math.Clamp(bonus, 0.65, 1.85);
    }

    private static void ComputePlacerSources(
        int x,
        int y,
        int index,
        CrustFieldMap? crustFields,
        OrogenProvinceMap? orogenProvinces,
        double[]? kimberliteExtraSource,
        out double preciousSource,
        out double graniticSource,
        out double durableSource)
    {
        preciousSource = 0.0;
        graniticSource = 0.0;
        durableSource = kimberliteExtraSource is not null ? kimberliteExtraSource[index] : 0.0;

        var ophiolite = 0.0;
        if (crustFields is not null)
        {
            var province = crustFields.GetProvinceKind(x, y);
            ophiolite = crustFields.GetOphioliteIntensity(x, y);
            var magKind = crustFields.GetMagmatismKind(x, y);
            var magInt = Math.Clamp(crustFields.GetMagmatismIntensity(x, y), 0.0, 1.2);

            // 1. Precious & orogenic (Au, Pt/PGE, Cr).
            preciousSource += province switch
            {
                TectonicProvinceKind.GreenstoneBelt => 1.05,
                TectonicProvinceKind.OphioliteSuture => 0.92,
                TectonicProvinceKind.ActiveCollisionalOrogen => 0.42,
                TectonicProvinceKind.ActiveSubductionOrogen => 0.36,
                TectonicProvinceKind.AncientFoldBelt => 0.22,
                TectonicProvinceKind.LargeIgneousProvince => 0.24,
                _ => 0.0
            };

            if (magInt > 0.04)
            {
                preciousSource += magKind switch
                {
                    MagmatismKind.CalcAlkalineArc => magInt * 0.65,
                    MagmatismKind.FloodBasaltLip => magInt * 0.48,
                    MagmatismKind.TholeiiticRift => magInt * 0.22,
                    _ => 0.0
                };
            }

            // 2. Granitic (Sn cassiterite, W, monazite/REE).
            if (province == TectonicProvinceKind.CratonShield)
                graniticSource += 0.32;
            else if (province == TectonicProvinceKind.AncientFoldBelt)
                graniticSource += orogenProvinces is null ? 0.55 : 0.16;

            if (magInt > 0.04)
            {
                graniticSource += magKind switch
                {
                    MagmatismKind.FelsicCollision => magInt * 0.95,
                    MagmatismKind.AlkalineCarbonatite => magInt * 0.42,
                    _ => 0.0
                };
            }

            // 3. Durable heavy minerals (diamonds, Ti-Zr ilmenite/rutile/zircon).
            durableSource += province switch
            {
                TectonicProvinceKind.CratonShield => 0.65,
                TectonicProvinceKind.AncientFoldBelt => 0.36,
                TectonicProvinceKind.GreenstoneBelt => 0.26,
                TectonicProvinceKind.CratonPlatform => 0.07,
                _ => 0.0
            };

            if (magInt > 0.04)
            {
                durableSource += magKind switch
                {
                    MagmatismKind.Kimberlite => 0.72 + magInt * 0.88,
                    MagmatismKind.AlkalineCarbonatite => 0.40 + magInt * 0.62,
                    _ => 0.0
                };
            }
        }

        if (orogenProvinces is not null)
        {
            ophiolite = Math.Max(ophiolite, orogenProvinces.GetOphioliteSuture(x, y));
            var oInf = orogenProvinces.GetInfluence(x, y);
            if (oInf > 0.12)
            {
                var oStr = Math.Clamp(orogenProvinces.GetStrength(x, y), 0.0, 1.5);
                var exhum = Math.Clamp(orogenProvinces.GetExhumationLevel(x, y), 0.0, 1.0);
                var style = orogenProvinces.GetStyle(x, y);
                var epoch = orogenProvinces.GetEpoch(x, y);

                // Orogenic gold (mesothermal veins peak at moderate exhumation ~0.45).
                var precStyleWeight = style switch
                {
                    OrogenStyle.Accretionary => 0.70,
                    OrogenStyle.Collisional => 0.64,
                    OrogenStyle.Transpressional => 0.62,
                    OrogenStyle.SubductionArc => 0.55,
                    OrogenStyle.IntraplateReactivated => 0.45,
                    _ => 0.35
                };
                var mesothermalWindow = 0.55 + 0.45 * Math.Exp(-Math.Pow((exhum - 0.45) / 0.34, 2.0));
                preciousSource += oInf * (0.45 + 0.55 * oStr) * precStyleWeight * mesothermalWindow;

                // Exhumed collisional/granitic batholith cores (Sn-W-monazite: ExhumationLevel >= ~0.40).
                if (exhum >= 0.24)
                {
                    var exhumGain = SmoothStep(0.24, 0.72, exhum);
                    var granStyleWeight = style switch
                    {
                        OrogenStyle.Collisional => 1.00,
                        OrogenStyle.Accretionary => 0.72,
                        OrogenStyle.IntraplateReactivated => 0.65,
                        OrogenStyle.SubductionArc => 0.52,
                        _ => 0.58
                    };
                    var epochWeight = epoch switch
                    {
                        OrogenicEpoch.Hercynian or OrogenicEpoch.Mesozoic or OrogenicEpoch.Caledonian => 1.00,
                        OrogenicEpoch.Baikalian or OrogenicEpoch.Precambrian => 0.80,
                        OrogenicEpoch.Alpine => 0.45,
                        _ => 0.50
                    };
                    graniticSource += oInf * (0.40 + 0.60 * oStr) * exhumGain * granStyleWeight * epochWeight * 1.15;
                }

                // Ancient exhumed metamorphic fold belts feed Ti-Zr heavy minerals (rutile, ilmenite, zircon).
                if (epoch is OrogenicEpoch.Precambrian or OrogenicEpoch.Baikalian or OrogenicEpoch.Caledonian or OrogenicEpoch.Hercynian &&
                    exhum >= 0.30)
                {
                    durableSource += oInf * SmoothStep(0.30, 0.75, exhum) * 0.44;
                }
            }
        }

        if (ophiolite > 0.08)
            preciousSource += Math.Clamp(ophiolite, 0.0, 1.0) * 0.85;

        preciousSource = Math.Clamp(preciousSource, 0.0, 1.6);
        graniticSource = Math.Clamp(graniticSource, 0.0, 1.6);
        durableSource = Math.Clamp(durableSource, 0.0, 1.8);
    }

    private static double[]? BuildExtraDurablePipeSource(
        int width,
        int height,
        TectonicHistory? history,
        TerrainSpatialMetrics metrics,
        bool[] isLand)
    {
        if (history?.LargeIgneousProvinces is not { Count: > 0 } lips)
            return null;

        double[]? extra = null;
        var meanCellKm = Math.Max(1.0, metrics.MeanCellKm);

        foreach (var lip in lips)
        {
            if (lip.Kind is not (LargeIgneousProvinceKind.KimberliteField or LargeIgneousProvinceKind.AlkalineCarbonatiteComplex))
                continue;

            var radiusKm = Math.Max(meanCellKm * 0.8, Math.Min(lip.RadiusKm, 180.0));
            var rY = Math.Max(1, (int)Math.Ceiling(radiusKm / Math.Max(1.0, metrics.Rows[Math.Clamp(lip.Center.Y, 0, height - 1)].StepYKm)));
            var cy = Math.Clamp(lip.Center.Y, 0, height - 1);
            var cx = Math.Clamp(lip.Center.X, 0, width - 1);
            var baseBoost = lip.Kind == LargeIgneousProvinceKind.KimberliteField
                ? 0.65 * Math.Clamp(lip.Intensity, 0.3, 1.5)
                : 0.40 * Math.Clamp(lip.Intensity, 0.3, 1.5);

            extra ??= new double[width * height];
            var minY = Math.Max(0, cy - rY);
            var maxY = Math.Min(height - 1, cy + rY);
            for (var y = minY; y <= maxY; y++)
            {
                var rowStepX = Math.Max(1.0, metrics.Rows[y].StepXKm);
                var rX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling(radiusKm / rowStepX)));
                for (var dx = -rX; dx <= rX; dx++)
                {
                    if (!metrics.Topology.TryResolve(new GridPoint(cx, y), dx, 0, out var pt))
                        continue;

                    var idx = pt.Y * width + pt.X;
                    if (!isLand[idx])
                        continue;

                    var distKm = metrics.DistanceKm(lip.Center, pt);
                    if (distKm > radiusKm)
                        continue;

                    var weight = 1.0 - distKm / radiusKm;
                    var value = baseBoost * weight * weight;
                    if (value > extra[idx])
                        extra[idx] = value;
                }
            }
        }

        return extra;
    }

    private static double[] SpreadSameBasinFloodplain(
        double[] source,
        int width,
        int height,
        int[] leftX,
        int[] rightX,
        bool[] isLand,
        int[] lakeIds,
        int[] basinIds,
        double[] hydroSurface,
        double[] cellSlopeMPerKm,
        CellMetricRow[] rows,
        double maxRadiusKm,
        double decayKm)
    {
        var length = source.Length;
        var result = (double[])source.Clone();
        var meanStepKm = Math.Max(1.0, rows[height / 2].StepYKm);
        var maxRing = Math.Clamp((int)Math.Floor(maxRadiusKm / meanStepKm), 0, 2);
        if (maxRing <= 0)
            return result;

        // Up to 2 relaxation rings along lowland same-basin neighbors; stays O(N) with tiny constant factor.
        var current = result;
        var next = new double[length];

        for (var ring = 0; ring < maxRing; ring++)
        {
            Array.Copy(current, next, length);
            var changed = false;

            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                var stepX = rows[y].StepXKm;
                var stepY = rows[y].StepYKm;

                for (var x = 0; x < width; x++)
                {
                    var u = row + x;
                    var val = current[u];
                    if (val <= 1e-9 || !isLand[u] || lakeIds[u] > 0)
                        continue;

                    var uBasin = basinIds[u];
                    if (uBasin <= 0)
                        continue;

                    var uElev = hydroSurface[u];

                    for (var dir = 0; dir < 8; dir++)
                    {
                        if (!TryStepFast(x, y, dir, width, height, leftX, rightX, out var nx, out var ny))
                            continue;

                        var n = ny * width + nx;
                        if (!isLand[n] || lakeIds[n] > 0 || basinIds[n] != uBasin)
                            continue;

                        // Confine lateral floodplain spread strictly to low-relief valley floor cells
                        // within +45 m of the channel (never climbing valley walls or crossing divides).
                        if (hydroSurface[n] > uElev + 45.0 || cellSlopeMPerKm[n] > 5.5)
                            continue;

                        var dxKm = DirDx[dir] == 0 ? 0.0 : (DirDy[dir] == 0 ? stepX : 0.5 * (stepX + rows[ny].StepXKm));
                        var dyKm = DirDy[dir] == 0 ? 0.0 : (0.5 * (stepY + rows[ny].StepYKm));
                        var distKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                        if (distKm > maxRadiusKm)
                            continue;

                        var candidate = val * Math.Exp(-distKm / decayKm);
                        if (candidate > next[n])
                        {
                            next[n] = candidate;
                            changed = true;
                        }
                    }
                }
            }

            (current, next) = (next, current);
            if (!changed)
                break;
        }

        return current;
    }

    private static double[] NormalizeToUnit(double[] rawPerKm, bool[] isLand, int[] lakeIds, double halfSaturation, double power)
    {
        var length = rawPerKm.Length;
        var output = new double[length];
        var kPow = Math.Pow(Math.Max(1e-6, halfSaturation), power);

        for (var i = 0; i < length; i++)
        {
            if (!isLand[i] || lakeIds[i] > 0)
                continue;

            var value = rawPerKm[i];
            if (value <= 1e-12)
                continue;

            var vPow = Math.Pow(value, power);
            output[i] = Math.Clamp(vPow / (vPow + kPow), 0.0, 1.0);
        }

        return output;
    }

    private static double ComputeStepKm(
        int ux,
        int uy,
        int v,
        int width,
        int[] leftX,
        int[] rightX,
        CellMetricRow[] rows,
        TerrainSpatialMetrics metrics)
    {
        var vy = v / width;
        var vx = v - vy * width;
        var dy = vy - uy;

        int dx;
        if (vx == ux)
            dx = 0;
        else if (vx == rightX[ux])
            dx = 1;
        else if (vx == leftX[ux])
            dx = -1;
        else
            return Math.Max(1.0, metrics.DistanceKm(new GridPoint(ux, uy), new GridPoint(vx, vy)));

        if (Math.Abs(dy) > 1)
            return Math.Max(1.0, metrics.DistanceKm(new GridPoint(ux, uy), new GridPoint(vx, vy)));

        var stepX = dy == 0 ? rows[uy].StepXKm : 0.5 * (rows[uy].StepXKm + rows[vy].StepXKm);
        var stepY = dy == 0 ? rows[uy].StepYKm : 0.5 * (rows[uy].StepYKm + rows[vy].StepYKm);
        return Math.Max(1.0, Math.Sqrt((dx * stepX) * (dx * stepX) + (dy * stepY) * (dy * stepY)));
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? 1.0 : 0.0;
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }
}

internal sealed record AlluvialTransportResult(
    double[] AlluvialDepositionIndex,
    double[] PreciousOrogenicPlacerIndex,
    double[] GraniticPlacerIndex,
    double[] DurableHeavyMineralPlacerIndex,
    double[] SedimentFlux);
