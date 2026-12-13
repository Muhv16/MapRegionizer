using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Synthesizes all seven genetic sedimentary basin types (<see cref="SedimentaryBasinKind"/>):
/// passive-margin shelf/coastal prisms, asymmetric flexural foreland troughs flanking both active and ancient
/// fold belts, intracratonic platform sag basins outside exposed crystalline shields, active rift grabens,
/// buried failed-rift aulacogens, high-heat-flow back-arc basins, and localized intermontane depressions,
/// together with sediment column thickness and Lopatin-style thermal maturity (<c>[0, 1]</c>).
/// </summary>
internal sealed class SedimentaryBasinGenerator
{
    private const double SurfaceTemperatureC = 15.0;
    private const double MaxExposedShieldCoverKm = 0.42;

    public SedimentaryBasinMap Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        TectonicHistory history,
        OrogenProvinceMap orogenProvinces,
        RiftProvinceMap riftProvinces,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(plateDomains);
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(orogenProvinces);
        ArgumentNullException.ThrowIfNull(riftProvinces);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var depthFactor = options.SedimentaryBasinDepthFactor;

        if (depthFactor <= 1e-6)
        {
            var emptyAges = new double[length];
            Array.Fill(emptyAges, double.NaN);
            return new SedimentaryBasinMap(
                width,
                height,
                [],
                new int[length],
                new byte[length],
                new double[length],
                emptyAges,
                new double[length]);
        }

        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));

        var activeAlpineCrestMask = BuildActiveAlpineCrestMask(orogenProvinces, length);
        var activeMountainMask = BuildActiveMountainMask(orogenProvinces, activeAlpineCrestMask, length);
        var distToActiveMarginKm = BuildDistanceToActiveMarginsKm(width, height, topology, rows, boundaries, meanCellKm);
        var thermalBoostCPerKm = BuildThermalAnomalyGradientBoost(width, height, topology, rows, history, riftProvinces, meanCellKm);

        var cratonById = architecture.Cratons.ToDictionary(c => c.Id);
        var orogenById = orogenProvinces.Provinces.ToDictionary(p => p.Id);
        var candidates = new BasinCellCandidate[length];

        // 1. Passive continental margins (shelves, slopes, coastal plains away from active margins).
        AccumulatePassiveMargins(
            mask,
            architecture,
            orogenProvinces,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            distToActiveMarginKm,
            activeAlpineCrestMask,
            options,
            spatialNoiseSeed,
            candidates);

        // 2. Foreland flexural troughs flanking both young Alpine and ancient fold belts.
        AccumulateForelandBasins(
            mask,
            architecture,
            orogenProvinces,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            activeAlpineCrestMask,
            spatialNoiseSeed,
            candidates);

        // 3. Intracratonic platform sag basins (strictly on craton platforms outside shields & active ridges).
        AccumulateIntracratonicSags(
            mask,
            architecture,
            cratonById,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            activeMountainMask,
            options,
            spatialNoiseSeed,
            candidates);

        // 4 & 5. Active rift grabens and buried ancient failed-rift aulacogens.
        AccumulateRiftAndAulacogenBasins(
            mask,
            architecture,
            riftProvinces,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            activeAlpineCrestMask,
            spatialNoiseSeed,
            candidates);

        // 6. High-heat-flow back-arc basins behind active subduction arcs.
        AccumulateBackArcBasins(
            mask,
            architecture,
            plateDomains,
            boundaries,
            riftProvinces,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            activeAlpineCrestMask,
            spatialNoiseSeed,
            candidates);

        // 7. Localized intermontane depressions inside wide fold belts.
        AccumulateIntermontaneBasins(
            mask,
            architecture,
            orogenProvinces,
            orogenById,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            activeAlpineCrestMask,
            spatialNoiseSeed,
            candidates);

        // Materialize final rasters, enforcing exposed shield cover (< 0.5 km) and Alpine crest exclusion.
        var basinKind = new byte[length];
        var sedimentThicknessKm = new double[length];
        var basinAgeMa = new double[length];
        Array.Fill(basinAgeMa, double.NaN);
        var thermalMaturity = new double[length];
        var relatedOrogen = new int?[length];
        var relatedRift = new int?[length];

        var shieldNoiseSeed = unchecked(spatialNoiseSeed ^ 0x67E3);
        var shieldWavelengthKm = Math.Max(meanCellKm * 4.0, 280.0);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (architecture.IsCratonShield(x, y))
                {
                    // Exposed crystalline shields preserve only a thin veneer (< 0.5 km) and host no basin.
                    var shieldExposure = Math.Clamp(architecture.GetCratonShieldExposure(x, y), 0.5, 1.0);
                    var exposureT = Math.Clamp((shieldExposure - 0.5) / 0.5, 0.0, 1.0);
                    var shieldNoise = TectonicNoise.SamplePhysicalField(
                        spatialContext,
                        topology,
                        rows,
                        width,
                        height,
                        x,
                        y,
                        shieldWavelengthKm,
                        shieldNoiseSeed,
                        octaves: 2);
                    var veneerKm = (0.04 + (1.0 - exposureT) * 0.22 + shieldNoise * 0.10) * Math.Min(1.2, depthFactor);
                    sedimentThicknessKm[idx] = Math.Clamp(veneerKm, 0.0, MaxExposedShieldCoverKm);
                    continue;
                }

                if (activeAlpineCrestMask[idx])
                    continue;

                var cand = candidates[idx];
                if (cand.Kind == SedimentaryBasinKind.None || cand.ThicknessKm <= 0.0)
                    continue;

                var maxAllowedBaseKm = MaxBaseThicknessKm(cand.Kind);
                var combinedBaseKm = Math.Min(maxAllowedBaseKm, cand.ThicknessKm + cand.SecondaryThicknessKm * 0.12);
                var finalThicknessKm = combinedBaseKm * depthFactor;
                if (finalThicknessKm < 0.25)
                    continue;

                var effectiveGradient = Math.Clamp(cand.GradientCPerKm + thermalBoostCPerKm[idx], 16.0, 68.0);
                basinKind[idx] = (byte)cand.Kind;
                sedimentThicknessKm[idx] = finalThicknessKm;
                basinAgeMa[idx] = cand.AgeMa;
                thermalMaturity[idx] = ComputeLopatinThermalMaturity(finalThicknessKm, effectiveGradient, cand.AgeMa);
                relatedOrogen[idx] = cand.RelatedOrogenId;
                relatedRift[idx] = cand.RelatedRiftId;
            }
        }

        // Segment connected sedimentary basins and assign deterministic 1-based IDs.
        var (basinId, basins) = AssembleBasinProvinces(
            width,
            height,
            topology,
            basinKind,
            sedimentThicknessKm,
            basinAgeMa,
            thermalMaturity,
            relatedOrogen,
            relatedRift);

        return new SedimentaryBasinMap(
            width,
            height,
            basins,
            basinId,
            basinKind,
            sedimentThicknessKm,
            basinAgeMa,
            thermalMaturity);
    }

    private static void AccumulatePassiveMargins(
        MapMask mask,
        CrustalArchitectureMap architecture,
        OrogenProvinceMap orogenProvinces,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        double[] distToActiveMarginKm,
        bool[] activeAlpineCrestMask,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed,
        BasinCellCandidate[] candidates)
    {
        var width = mask.Width;
        var height = mask.Height;
        var shelfScale = Math.Clamp(options.ShelfWidthFactor, 0.35, 2.5);
        var shelfRefKm = EstimateShelfReferenceKm(architecture, width, height, meanCellKm, shelfScale);
        var slopeSpanKm = Math.Max(meanCellKm * 1.4, shelfRefKm * 0.90);
        var riseSpanKm = Math.Max(meanCellKm * 1.2, 130.0 * Math.Min(1.5, shelfScale));
        var coastalPlainMaxKm = ClampPhysicalKm(
            230.0 * Math.Clamp(shelfScale, 0.55, 1.8),
            meanCellKm * 1.6,
            Math.Min(360.0, characteristicExtentKm * 0.13));
        var activeExcludeKm = Math.Max(meanCellKm * 2.2, 220.0);

        var depocenterWavelengthKm = ClampPhysicalKm(680.0, meanCellKm * 4.0, Math.Min(1100.0, characteristicExtentKm * 0.30));
        var ageWavelengthKm = ClampPhysicalKm(1600.0, meanCellKm * 6.0, Math.Min(2600.0, characteristicExtentKm * 0.55));
        var depocenterSeed = unchecked(spatialNoiseSeed ^ 0x6113);
        var ageSeed = unchecked(spatialNoiseSeed ^ 0x6151);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (activeAlpineCrestMask[idx] || architecture.IsCratonShield(x, y))
                    continue;

                var activeDist = distToActiveMarginKm[idx];
                if (activeDist < activeExcludeKm)
                    continue;

                var activeBlend = double.IsFinite(activeDist)
                    ? TectonicNoise.SmoothStep((activeDist - activeExcludeKm) / Math.Max(meanCellKm * 2.0, 220.0))
                    : 1.0;

                var dom = architecture.GetBaseDomain(x, y);
                var depNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    x,
                    y,
                    depocenterWavelengthKm,
                    depocenterSeed,
                    octaves: 3);
                var depMod = TectonicNoise.Lerp(0.58, 1.24, depNoise);

                double rawThicknessKm = 0.0;
                if (dom == BaseCrustalDomainKind.ContinentalShelf)
                {
                    var dLand = architecture.GetDistanceToLandKm(x, y);
                    var u = Math.Clamp(dLand / Math.Max(meanCellKm * 0.5, shelfRefKm), 0.0, 1.0);
                    // Prism thickens seaward from ~3.8 km near shore to ~9..12 km at the shelf break.
                    rawThicknessKm = (3.8 + 5.8 * Math.Pow(u, 0.72)) * depMod;
                }
                else if (dom == BaseCrustalDomainKind.ContinentalSlope)
                {
                    var dLand = architecture.GetDistanceToLandKm(x, y);
                    var slopeU = Math.Clamp((dLand - shelfRefKm) / Math.Max(meanCellKm, slopeSpanKm), 0.0, 1.0);
                    var profile = SmoothFalloff(slopeU * 0.78);
                    rawThicknessKm = (2.4 + 7.6 * profile) * depMod;
                }
                else if (dom == BaseCrustalDomainKind.DeepOcean)
                {
                    var dLand = architecture.GetDistanceToLandKm(x, y);
                    var riseStart = shelfRefKm + slopeSpanKm * 0.65;
                    if (dLand <= riseStart + riseSpanKm)
                    {
                        var riseU = Math.Clamp((dLand - riseStart) / Math.Max(meanCellKm, riseSpanKm), 0.0, 1.0);
                        rawThicknessKm = 4.6 * SmoothFalloff(riseU) * depMod;
                    }
                }
                else if (mask.IsLand(new GridPoint(x, y)) || dom == BaseCrustalDomainKind.InlandWater)
                {
                    var dWater = architecture.GetDistanceToWaterKm(x, y);
                    if (dWater <= coastalPlainMaxKm &&
                        !(orogenProvinces.GetEpoch(x, y) == OrogenicEpoch.Alpine && orogenProvinces.GetInfluence(x, y) >= 0.32))
                    {
                        var coastProfile = SmoothFalloff(dWater / Math.Max(meanCellKm, coastalPlainMaxKm));
                        rawThicknessKm = (1.6 + 4.4 * coastProfile) * TectonicNoise.Lerp(0.72, 1.16, depNoise);
                    }
                }

                rawThicknessKm *= activeBlend;
                if (rawThicknessKm < 1.2)
                    continue;

                var clampedKm = Math.Clamp(rawThicknessKm, 1.2, 12.0);
                var ageNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    x,
                    y,
                    ageWavelengthKm,
                    ageSeed,
                    octaves: 2);
                var ageMa = Math.Clamp(60.0 + (70.0 + 90.0 * options.HistoryDepth) * ageNoise, 55.0, 225.0);
                var gradient = TectonicNoise.Lerp(30.0, 24.0, Math.Clamp((ageMa - 55.0) / 170.0, 0.0, 1.0));

                ConsiderCandidate(
                    candidates,
                    idx,
                    SedimentaryBasinKind.PassiveMargin,
                    clampedKm,
                    ageMa,
                    gradient,
                    relatedOrogenId: null,
                    relatedRiftId: null);
            }
        }
    }

    private static void AccumulateForelandBasins(
        MapMask mask,
        CrustalArchitectureMap architecture,
        OrogenProvinceMap orogenProvinces,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        bool[] activeAlpineCrestMask,
        int spatialNoiseSeed,
        BasinCellCandidate[] candidates)
    {
        var width = mask.Width;
        var height = mask.Height;
        var thicknessWavelengthKm = ClampPhysicalKm(420.0, meanCellKm * 3.5, Math.Min(750.0, characteristicExtentKm * 0.22));

        foreach (var province in orogenProvinces.Provinces)
        {
            var points = province.AxisPoints;
            if (points.Count < 2)
                continue;

            var beltHalfWidthKm = Math.Max(meanCellKm * 1.15, province.BaseWidth * meanCellKm);
            var baseDir = province.ForelandDirection ?? ComputePerpendicularFallback(points, topology, rows);
            var fDir = OrientForelandTowardContinentalSide(mask, architecture, points, baseDir, beltHalfWidthKm, topology, rows);

            var peakThicknessKm = province.Epoch switch
            {
                OrogenicEpoch.Alpine => province.Style switch
                {
                    OrogenStyle.Collisional => Math.Clamp(5.6 + province.Activity * 2.1, 5.2, 8.0),
                    OrogenStyle.SubductionArc => Math.Clamp(4.6 + province.Activity * 1.9, 4.2, 7.0),
                    _ => Math.Clamp(3.8 + province.Activity * 1.6, 3.4, 6.0)
                },
                OrogenicEpoch.Mesozoic => province.IsReactivated
                    ? Math.Clamp(4.8 + province.Activity * 2.0, 4.4, 7.2)
                    : Math.Clamp(3.8 + province.Activity * 2.2, 3.2, 6.6),
                OrogenicEpoch.Hercynian => province.IsReactivated
                    ? Math.Clamp(4.4 + province.Activity * 2.0, 4.0, 6.8)
                    : Math.Clamp(3.4 + province.Activity * 2.2, 2.8, 6.4),
                OrogenicEpoch.Caledonian => Math.Clamp(2.5 + province.Activity * 1.8, 2.2, 4.8),
                OrogenicEpoch.Baikalian => Math.Clamp(2.0 + province.Activity * 1.5, 1.8, 3.8),
                _ => Math.Clamp(1.6 + province.Activity * 1.2, 1.5, 3.0)
            };

            var isYoung = province.Epoch == OrogenicEpoch.Alpine;
            var innerEdgeKm = beltHalfWidthKm * (isYoung ? 0.30 : 0.16);
            var peakOffsetKm = beltHalfWidthKm * (isYoung ? 0.88 : 0.70);
            var forelandReachKm = ClampPhysicalKm(
                beltHalfWidthKm * 1.85 + 150.0,
                meanCellKm * 2.4,
                Math.Min(620.0, characteristicExtentKm * 0.22));
            var outerEdgeKm = peakOffsetKm + forelandReachKm;
            var perpSpanKm = Math.Max(meanCellKm * 2.0, beltHalfWidthKm * 1.15);
            var maxReachKm = Math.Sqrt(outerEdgeKm * outerEdgeKm + perpSpanKm * perpSpanKm);

            var ageMa = Math.Clamp(province.Age * 0.85, 5.0, 1350.0);
            var gradient = province.Style == OrogenStyle.SubductionArc ? 31.0 : 27.5;
            var noiseSeed = unchecked(spatialNoiseSeed ^ (province.Id * 6553) ^ 0x6229);
            var taperLength = Math.Clamp(points.Count * 0.16, 1.5, 5.0);

            for (var i = 0; i < points.Count; i++)
            {
                var center = points[i];
                var endDist = Math.Min(i, points.Count - 1 - i);
                var taper = points.Count <= 3
                    ? 1.0
                    : 0.40 + 0.60 * TectonicNoise.SmoothStep(Math.Clamp((endDist + 0.5) / taperLength, 0.0, 1.0));

                var centerRow = rows[center.Y];
                var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 3));
                var radiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(meanCellKm * 0.25, centerRow.StepXKm)), 1, Math.Max(2, width / 3));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(center, dx, dy, out var point))
                            continue;

                        var idx = point.Y * width + point.X;
                        if (activeAlpineCrestMask[idx] || architecture.IsCratonShield(point))
                            continue;

                        var dom = architecture.GetBaseDomain(point);
                        if (!mask.IsLand(point) && dom is not (BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.ContinentalShelf))
                            continue;

                        var rowMetric = rows[point.Y];
                        var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                        var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);

                        var projForelandKm = dxKm * fDir.X + dyKm * fDir.Y;
                        if (projForelandKm < innerEdgeKm || projForelandKm > outerEdgeKm)
                            continue;

                        var perpKm = Math.Abs(-dxKm * fDir.Y + dyKm * fDir.X);
                        if (perpKm > perpSpanKm)
                            continue;

                        // Asymmetric flexural trough: sharp ramp next to the thrust front, long gentle cratonward taper.
                        double wedge;
                        if (projForelandKm <= peakOffsetKm)
                        {
                            var riseDenom = Math.Max(meanCellKm * 0.5, peakOffsetKm - innerEdgeKm);
                            wedge = 0.25 + 0.75 * TectonicNoise.SmoothStep((projForelandKm - innerEdgeKm) / riseDenom);
                        }
                        else
                        {
                            var u = (projForelandKm - peakOffsetKm) / Math.Max(meanCellKm, forelandReachKm);
                            wedge = Math.Pow(Math.Clamp(1.0 - u, 0.0, 1.0), 1.65);
                        }

                        var perpFalloff = SmoothFalloff(perpKm / perpSpanKm);
                        var noise = TectonicNoise.SamplePhysicalField(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            point.X,
                            point.Y,
                            thicknessWavelengthKm,
                            noiseSeed,
                            octaves: 2);

                        var thicknessKm = peakThicknessKm * wedge * perpFalloff * taper * TectonicNoise.Lerp(0.76, 1.18, noise);
                        if (thicknessKm < 1.1)
                            continue;

                        ConsiderCandidate(
                            candidates,
                            idx,
                            SedimentaryBasinKind.Foreland,
                            Math.Clamp(thicknessKm, 1.1, 8.2),
                            ageMa,
                            gradient,
                            relatedOrogenId: province.Id,
                            relatedRiftId: null);
                    }
                }
            }
        }
    }

    private static void AccumulateIntracratonicSags(
        MapMask mask,
        CrustalArchitectureMap architecture,
        Dictionary<int, CratonCore> cratonById,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        bool[] activeMountainMask,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed,
        BasinCellCandidate[] candidates)
    {
        var width = mask.Width;
        var height = mask.Height;
        var sagWavelengthKm = ClampPhysicalKm(950.0, meanCellKm * 4.5, Math.Min(1600.0, characteristicExtentKm * 0.36));
        var sagSeed = unchecked(spatialNoiseSeed ^ 0x6337);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (activeMountainMask[idx])
                    continue;
                if (!architecture.IsCratonPlatform(x, y))
                    continue;
                if (!mask.IsLand(new GridPoint(x, y)) && architecture.GetBaseDomain(x, y) != BaseCrustalDomainKind.InlandWater)
                    continue;

                var exposure = architecture.GetCratonShieldExposure(x, y);
                var platformDepth = TectonicNoise.SmoothStep((0.50 - exposure) / 0.44);
                var sagNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    x,
                    y,
                    sagWavelengthKm,
                    sagSeed,
                    octaves: 3);

                var sagFactor = platformDepth * (0.48 + 0.52 * sagNoise);
                if (sagFactor < 0.16)
                    continue;

                var thicknessKm = Math.Clamp(1.0 + 4.0 * Math.Pow(platformDepth, 0.85) * (0.42 + 0.68 * sagNoise), 1.0, 5.0);
                var cratonId = architecture.GetCratonId(x, y);
                var cratonAgeMa = cratonById.TryGetValue(cratonId, out var craton) ? craton.FormationAgeMa : 2400.0;
                var lithosphereKm = craton is not null ? craton.LithosphereThicknessKm : 195.0;

                var ageMa = Math.Clamp(
                    260.0 + (cratonAgeMa - 1600.0) * 0.38 * (0.45 + 0.55 * options.HistoryDepth) + (sagNoise - 0.5) * 140.0,
                    250.0,
                    1200.0);
                var gradient = Math.Clamp(23.5 - (lithosphereKm - 160.0) * 0.045, 18.0, 24.5);

                ConsiderCandidate(
                    candidates,
                    idx,
                    SedimentaryBasinKind.IntracratonicSag,
                    thicknessKm,
                    ageMa,
                    gradient,
                    relatedOrogenId: null,
                    relatedRiftId: null);
            }
        }
    }

    private static void AccumulateRiftAndAulacogenBasins(
        MapMask mask,
        CrustalArchitectureMap architecture,
        RiftProvinceMap riftProvinces,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        bool[] activeAlpineCrestMask,
        int spatialNoiseSeed,
        BasinCellCandidate[] candidates)
    {
        var width = mask.Width;
        var height = mask.Height;
        var patchWavelengthKm = ClampPhysicalKm(280.0, meanCellKm * 3.0, Math.Min(520.0, characteristicExtentKm * 0.16));

        foreach (var province in riftProvinces.Provinces)
        {
            if (province.Kind is not (RiftProvinceKind.ContinentalRift or RiftProvinceKind.DiffuseExtension or RiftProvinceKind.Aulacogen))
                continue;

            var isAulacogen = province.Kind == RiftProvinceKind.Aulacogen;
            var basinKind = isAulacogen ? SedimentaryBasinKind.Aulacogen : SedimentaryBasinKind.RiftGraben;
            var ageMa = isAulacogen
                ? Math.Clamp(province.Age, 150.0, 1200.0)
                : Math.Clamp(province.Age + 14.0, 6.0, 65.0);
            var noiseSeed = unchecked(spatialNoiseSeed ^ (province.Id * 7103) ^ 0x644B);

            foreach (var seg in province.Segments)
            {
                var centerRow = rows[seg.Center.Y];
                var localStepKm = Math.Max(1e-3, Math.Sqrt(centerRow.AreaKm2));
                var halfLengthKm = Math.Max(meanCellKm, seg.Length * localStepKm * 0.52);
                var baseHalfWidthKm = Math.Max(meanCellKm, seg.Width * localStepKm);
                var grabenHalfWidthKm = baseHalfWidthKm * (isAulacogen ? 0.85 : province.Kind == RiftProvinceKind.DiffuseExtension ? 0.92 : 0.74);

                var peakKm = province.Kind switch
                {
                    RiftProvinceKind.Aulacogen => Math.Clamp(4.6 + seg.Strength * 5.2, 3.6, 10.0),
                    RiftProvinceKind.DiffuseExtension => Math.Clamp(3.0 + seg.Strength * 3.8, 3.0, 7.2),
                    _ => Math.Clamp(4.4 + seg.Strength * 5.4, 3.5, 10.0)
                };
                if (seg.IsFailedArm)
                    peakKm *= 0.65;

                var maxReachKm = Math.Max(halfLengthKm, grabenHalfWidthKm) * 1.15;
                var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 3));
                var radiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(meanCellKm * 0.25, centerRow.StepXKm)), 1, Math.Max(2, width / 3));
                var normal = new GridVector(-seg.Direction.Y, seg.Direction.X);

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(seg.Center, dx, dy, out var point))
                            continue;

                        var idx = point.Y * width + point.X;
                        if (activeAlpineCrestMask[idx] || architecture.IsCratonShield(point))
                            continue;

                        var dom = architecture.GetBaseDomain(point);
                        if (!mask.IsLand(point) && dom is not (BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.ContinentalShelf))
                            continue;

                        var rowMetric = rows[point.Y];
                        var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                        var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                        var alongKm = dxKm * seg.Direction.X + dyKm * seg.Direction.Y;
                        var acrossKm = dxKm * normal.X + dyKm * normal.Y;

                        var axial = SmoothFalloff(Math.Abs(alongKm) / halfLengthKm);
                        var cross = SmoothFalloff(Math.Abs(acrossKm) / grabenHalfWidthKm);
                        if (axial <= 0.0 || cross <= 0.0)
                            continue;

                        var noise = TectonicNoise.SamplePhysicalField(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            point.X,
                            point.Y,
                            patchWavelengthKm,
                            noiseSeed,
                            octaves: 2);
                        var thicknessKm = peakKm * axial * cross * TectonicNoise.Lerp(0.80, 1.16, noise);
                        if (thicknessKm < 1.2)
                            continue;

                        var heat = riftProvinces.GetHeatFlowMask(point.X, point.Y);
                        var gradient = isAulacogen
                            ? 30.0 + 10.0 / (1.0 + ageMa / 450.0) + heat * 4.0
                            : 38.0 + Math.Clamp(heat, 0.0, 1.2) * 14.0;

                        ConsiderCandidate(
                            candidates,
                            idx,
                            basinKind,
                            Math.Clamp(thicknessKm, 1.2, 10.0),
                            ageMa,
                            gradient,
                            relatedOrogenId: null,
                            relatedRiftId: province.Id);
                    }
                }
            }
        }
    }

    private static void AccumulateBackArcBasins(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        RiftProvinceMap riftProvinces,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        bool[] activeAlpineCrestMask,
        int spatialNoiseSeed,
        BasinCellCandidate[] candidates)
    {
        var width = mask.Width;
        var height = mask.Height;
        var patchWavelengthKm = ClampPhysicalKm(360.0, meanCellKm * 3.5, Math.Min(650.0, characteristicExtentKm * 0.20));

        var boundaryById = new Dictionary<int, PlateBoundarySegment>(boundaries.Segments.Count);
        foreach (var seg in boundaries.Segments)
            boundaryById[seg.Id] = seg;

        // 6a. From explicit BackArcExtension rift provinces.
        foreach (var province in riftProvinces.Provinces)
        {
            if (province.Kind != RiftProvinceKind.BackArcExtension)
                continue;

            TectonicPlateId? overridingPlate = null;
            if (province.SourceBoundarySegmentId is { } srcSegId &&
                boundaryById.TryGetValue(srcSegId, out var srcBoundary))
            {
                overridingPlate = srcBoundary.OverridingPlate;
            }

            var ageMa = Math.Clamp(province.Age + 12.0, 10.0, 65.0);
            var noiseSeed = unchecked(spatialNoiseSeed ^ (province.Id * 7517) ^ 0x655D);

            foreach (var seg in province.Segments)
            {
                // Deep open-ocean intraoceanic back-arc troughs far from continental sediment sources stay thin pelagic crust.
                if (!mask.IsLand(seg.Center))
                {
                    var centerDistLandKm = architecture.GetDistanceToLandKm(seg.Center);
                    if (!double.IsFinite(centerDistLandKm) || centerDistLandKm > 680.0)
                        continue;
                }

                var centerRow = rows[seg.Center.Y];
                var localStepKm = Math.Max(1e-3, Math.Sqrt(centerRow.AreaKm2));
                var halfLengthKm = Math.Max(meanCellKm, seg.Length * localStepKm * 0.54);
                var halfWidthKm = Math.Max(meanCellKm * 1.2, seg.Width * localStepKm * 1.12);
                var peakKm = Math.Clamp(3.0 + seg.Strength * 4.0, 2.4, 7.0);
                if (seg.IsFailedArm)
                    peakKm *= 0.65;

                var maxReachKm = Math.Max(halfLengthKm, halfWidthKm) * 1.15;
                var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 3));
                var radiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(meanCellKm * 0.25, centerRow.StepXKm)), 1, Math.Max(2, width / 3));
                var normal = new GridVector(-seg.Direction.Y, seg.Direction.X);

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(seg.Center, dx, dy, out var point))
                            continue;
                        if (overridingPlate is { } ovPlate && plateDomains.GetPlate(point) != ovPlate)
                            continue;

                        var idx = point.Y * width + point.X;
                        if (activeAlpineCrestMask[idx] || architecture.IsCratonShield(point))
                            continue;

                        var rowMetric = rows[point.Y];
                        var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                        var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                        var alongKm = dxKm * seg.Direction.X + dyKm * seg.Direction.Y;
                        var acrossKm = dxKm * normal.X + dyKm * normal.Y;

                        var axial = SmoothFalloff(Math.Abs(alongKm) / halfLengthKm);
                        var cross = SmoothFalloff(Math.Abs(acrossKm) / halfWidthKm);
                        if (axial <= 0.0 || cross <= 0.0)
                            continue;

                        var noise = TectonicNoise.SamplePhysicalField(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            point.X,
                            point.Y,
                            patchWavelengthKm,
                            noiseSeed,
                            octaves: 2);

                        var terrigenousSupply = 1.0;
                        if (!mask.IsLand(point))
                        {
                            var distLandKm = architecture.GetDistanceToLandKm(point);
                            terrigenousSupply = double.IsFinite(distLandKm)
                                ? TectonicNoise.Lerp(1.0, 0.24, TectonicNoise.SmoothStep((distLandKm - 480.0) / 880.0))
                                : 0.24;
                        }

                        var thicknessKm = peakKm * axial * cross * terrigenousSupply * TectonicNoise.Lerp(0.78, 1.16, noise);
                        if (thicknessKm < 1.2)
                            continue;

                        var heat = riftProvinces.GetHeatFlowMask(point.X, point.Y);
                        var gradient = 37.0 + Math.Clamp(heat, 0.0, 1.2) * 12.0;

                        ConsiderCandidate(
                            candidates,
                            idx,
                            SedimentaryBasinKind.BackArc,
                            Math.Clamp(thicknessKm, 1.2, 7.0),
                            ageMa,
                            gradient,
                            relatedOrogenId: null,
                            relatedRiftId: province.Id);
                    }
                }
            }
        }

        // 6b. Submerged/marginal back-arc basins behind moderate-dip subduction volcanic arcs on OverridingPlate.
        foreach (var segment in boundaries.Segments)
        {
            if (segment.BoundaryMode is not (BoundaryMode.OceanOceanSubduction or BoundaryMode.OceanContinentSubduction or BoundaryMode.ObliqueSubduction))
                continue;
            if (segment.OverridingPlate is not { } overridingPlate)
                continue;
            if (segment.VolcanicArcPoints is not { Count: >= 2 } arcPoints || segment.Points.Count < 2)
                continue;

            var slabDip = segment.SlabDipDegrees ?? 38.0;
            if (slabDip < 30.0)
                continue;

            var basinHalfWidthKm = ClampPhysicalKm(130.0 + segment.Activity * 65.0, meanCellKm * 1.4, Math.Min(240.0, characteristicExtentKm * 0.11));
            var offsetKm = ClampPhysicalKm(150.0 + (slabDip - 30.0) * 3.0, meanCellKm * 1.6, Math.Min(260.0, characteristicExtentKm * 0.12));
            var peakKm = Math.Clamp(2.2 + segment.Activity * 3.0, 2.0, 5.4);
            var ageMa = Math.Clamp(16.0 + TectonicNoise.Hash01(segment.Id, arcPoints.Count, spatialNoiseSeed ^ 0x6599) * 38.0, 12.0, 60.0);
            var noiseSeed = unchecked(spatialNoiseSeed ^ (segment.Id * 7901) ^ 0x65B1);

            for (var i = 0; i < arcPoints.Count; i++)
            {
                var arcPt = arcPoints[i];
                var approxIdx = (int)Math.Round(i * (segment.Points.Count - 1.0) / Math.Max(1.0, arcPoints.Count - 1.0));
                var trenchPt = segment.Points[Math.Clamp(approxIdx, 0, segment.Points.Count - 1)];
                var awayXKm = GridTopologyMath.WrappedDeltaX(topology, arcPt.X - trenchPt.X) * rows[arcPt.Y].StepXKm;
                var awayYKm = (arcPt.Y - trenchPt.Y) * rows[arcPt.Y].StepYKm;
                var awayLen = Math.Sqrt(awayXKm * awayXKm + awayYKm * awayYKm);
                if (awayLen <= 1e-6)
                    continue;

                var dirX = awayXKm / awayLen;
                var dirY = awayYKm / awayLen;
                var row = rows[arcPt.Y];
                var stepX = (int)Math.Round((dirX * offsetKm) / Math.Max(1e-3, row.StepXKm));
                var stepY = (int)Math.Round((dirY * offsetKm) / Math.Max(1e-3, row.StepYKm));
                if (!topology.TryResolve(arcPt, stepX, stepY, out var basinCenter))
                    continue;
                if (plateDomains.GetPlate(basinCenter) != overridingPlate)
                    continue;

                // Only form thick back-arc sedimentary basins over continental-margin/marginal seas within reach of
                // terrigenous sediment supply (deep open-ocean Mariana troughs remain thin pelagic crust).
                var centerDom = architecture.GetBaseDomain(basinCenter);
                if (mask.IsLand(basinCenter) && centerDom != BaseCrustalDomainKind.InlandWater)
                    continue;
                var centerDistLandKm = architecture.GetDistanceToLandKm(basinCenter);
                if (!double.IsFinite(centerDistLandKm) || centerDistLandKm > 680.0)
                    continue;

                var centerRow = rows[basinCenter.Y];
                var radiusY = Math.Clamp((int)Math.Ceiling(basinHalfWidthKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 4));
                var radiusX = Math.Clamp((int)Math.Ceiling(basinHalfWidthKm / Math.Max(meanCellKm * 0.25, centerRow.StepXKm)), 1, Math.Max(2, width / 4));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(basinCenter, dx, dy, out var point))
                            continue;

                        if (plateDomains.GetPlate(point) != overridingPlate)
                            continue;
                        if (mask.IsLand(point))
                            continue;

                        var idx = point.Y * width + point.X;
                        if (activeAlpineCrestMask[idx] || architecture.IsCratonShield(point))
                            continue;

                        var rowMetric = rows[point.Y];
                        var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                        var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                        var distKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                        if (distKm > basinHalfWidthKm)
                            continue;

                        var falloff = SmoothFalloff(distKm / basinHalfWidthKm);
                        var noise = TectonicNoise.SamplePhysicalField(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            point.X,
                            point.Y,
                            patchWavelengthKm,
                            noiseSeed,
                            octaves: 2);
                        // Remote deep-ocean back-arc troughs far from continental sediment sources accumulate much thinner
                        // pelagic/volcaniclastic fill than continental-margin back-arc seas (e.g., Sea of Japan / South China Sea).
                        var distLandKm = architecture.GetDistanceToLandKm(point);
                        var terrigenousSupply = double.IsFinite(distLandKm)
                            ? TectonicNoise.Lerp(1.0, 0.26, TectonicNoise.SmoothStep((distLandKm - 480.0) / 920.0))
                            : 0.26;
                        var thicknessKm = peakKm * falloff * terrigenousSupply * TectonicNoise.Lerp(0.75, 1.15, noise);
                        if (thicknessKm < 1.2)
                            continue;

                        ConsiderCandidate(
                            candidates,
                            idx,
                            SedimentaryBasinKind.BackArc,
                            Math.Clamp(thicknessKm, 1.2, 6.2),
                            ageMa,
                            38.5,
                            relatedOrogenId: null,
                            relatedRiftId: null);
                    }
                }
            }
        }
    }

    private static void AccumulateIntermontaneBasins(
        MapMask mask,
        CrustalArchitectureMap architecture,
        OrogenProvinceMap orogenProvinces,
        Dictionary<int, OrogenProvince> orogenById,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        bool[] activeAlpineCrestMask,
        int spatialNoiseSeed,
        BasinCellCandidate[] candidates)
    {
        var width = mask.Width;
        var height = mask.Height;
        var pocketWavelengthKm = ClampPhysicalKm(260.0, meanCellKm * 3.0, Math.Min(440.0, characteristicExtentKm * 0.16));
        var pocketSeed = unchecked(spatialNoiseSeed ^ 0x667F);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (activeAlpineCrestMask[idx] || architecture.IsCratonShield(x, y))
                    continue;
                if (!mask.IsLand(new GridPoint(x, y)) && architecture.GetBaseDomain(x, y) != BaseCrustalDomainKind.InlandWater)
                    continue;

                var orogenId = orogenProvinces.GetProvinceId(x, y);
                if (orogenId <= 0 || !orogenById.TryGetValue(orogenId, out var orogen))
                    continue;

                // Must sit in a broad fold-belt interior saddle away from the sharp spine crest.
                if (orogenProvinces.GetAxis(x, y) >= 0.30)
                    continue;
                var beltInfluence = orogenProvinces.GetInfluence(x, y);
                if (beltInfluence < 0.16)
                    continue;

                var pocketNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    x,
                    y,
                    pocketWavelengthKm,
                    pocketSeed,
                    octaves: 3);
                if (pocketNoise < 0.56)
                    continue;

                var pocketT = TectonicNoise.SmoothStep((pocketNoise - 0.56) / 0.36);
                var thicknessKm = Math.Clamp(1.0 + 3.0 * pocketT * Math.Clamp(orogen.MeanScore + 0.28, 0.45, 1.0), 1.0, 4.0);
                var ageMa = Math.Clamp(orogen.Age * 0.65, 5.0, 900.0);
                var gradient = orogen.Epoch == OrogenicEpoch.Alpine ? 34.0 : 28.0;

                ConsiderCandidate(
                    candidates,
                    idx,
                    SedimentaryBasinKind.Intermontane,
                    thicknessKm,
                    ageMa,
                    gradient,
                    relatedOrogenId: orogenId,
                    relatedRiftId: null);
            }
        }
    }

    private static void ConsiderCandidate(
        BasinCellCandidate[] candidates,
        int index,
        SedimentaryBasinKind kind,
        double thicknessKm,
        double ageMa,
        double gradientCPerKm,
        int? relatedOrogenId,
        int? relatedRiftId)
    {
        var score = thicknessKm * KindPriorityWeight(kind);
        ref var existing = ref candidates[index];

        if (score > existing.PriorityScore)
        {
            var prevThickness = existing.ThicknessKm;
            existing.Kind = kind;
            existing.ThicknessKm = thicknessKm;
            existing.PriorityScore = score;
            existing.AgeMa = ageMa;
            existing.GradientCPerKm = gradientCPerKm;
            existing.RelatedOrogenId = relatedOrogenId;
            existing.RelatedRiftId = relatedRiftId;
            if (prevThickness > existing.SecondaryThicknessKm)
                existing.SecondaryThicknessKm = prevThickness;
        }
        else if (thicknessKm > existing.SecondaryThicknessKm)
        {
            existing.SecondaryThicknessKm = thicknessKm;
        }
    }

    /// <summary>
    /// Computes normalized thermal maturity in <c>[0, 1]</c> via a simplified Lopatin Time-Temperature Index (TTI):
    /// <c>0..0.3</c> immature/lignite, <c>0.3..0.65</c> oil window (<c>TTI ≈ 15..160</c>),
    /// <c>0.65..0.88</c> gas window (<c>TTI ≈ 160..1500</c>), <c>&gt;0.88</c> overmature/anthracite.
    /// </summary>
    internal static double ComputeLopatinThermalMaturity(double sedimentThicknessKm, double gradientCPerKm, double basinAgeMa)
    {
        if (!double.IsFinite(sedimentThicknessKm) || sedimentThicknessKm <= 0.05)
            return 0.0;

        // Mid-column effective source-rock depth (~65% of total column) and progressive burial duration (~32% of basin age)
        // calibrate hydrocarbon windows realistically: thin margins/sags stay immature, 4..6.5 km basins hit the oil window,
        // 6.5..9.5 km depocenters and hot rifts reach the gas window, and only the deepest/hottest/oldest cores become overmature.
        var sourceDepthKm = sedimentThicknessKm * 0.65;
        var peakTempC = SurfaceTemperatureC + Math.Max(10.0, gradientCPerKm) * sourceDepthKm;
        var effectiveTimeMa = Math.Max(5.0, (double.IsFinite(basinAgeMa) ? basinAgeMa : 50.0) * 0.32);

        // Exponent clamped to prevent IEEE overflow on extreme depth multipliers.
        var exponent = Math.Clamp((peakTempC - 105.0) / 10.0, -20.0, 25.0);
        var tti = effectiveTimeMa * Math.Pow(2.0, exponent);
        var logTti = Math.Log10(Math.Max(1e-6, tti));

        if (logTti <= -0.50)
            return 0.0;
        if (logTti <= 1.18)
            return TectonicNoise.Lerp(0.0, 0.30, (logTti + 0.50) / 1.68);
        if (logTti <= 2.20)
            return TectonicNoise.Lerp(0.30, 0.65, (logTti - 1.18) / 1.02);
        if (logTti <= 3.18)
            return TectonicNoise.Lerp(0.65, 0.88, (logTti - 2.20) / 0.98);
        if (logTti <= 4.20)
            return TectonicNoise.Lerp(0.88, 1.00, (logTti - 3.18) / 1.02);
        return 1.0;
    }

    private static (int[] BasinId, IReadOnlyList<SedimentaryBasin> Basins) AssembleBasinProvinces(
        int width,
        int height,
        IGridTopology topology,
        byte[] basinKind,
        double[] sedimentThicknessKm,
        double[] basinAgeMa,
        double[] thermalMaturity,
        int?[] relatedOrogen,
        int?[] relatedRift)
    {
        var length = width * height;
        var visited = new bool[length];
        var minBasinCells = length >= 40_000 ? 6 : length >= 16_384 ? 4 : length >= 4_096 ? 2 : 1;
        var components = new List<RawBasinComponent>();
        var queue = new Queue<int>();

        for (var startIdx = 0; startIdx < length; startIdx++)
        {
            if (visited[startIdx] || basinKind[startIdx] == (byte)SedimentaryBasinKind.None)
                continue;

            var kind = (SedimentaryBasinKind)basinKind[startIdx];
            var cells = new List<int>();
            var orogenVotes = new Dictionary<int, int>();
            var riftVotes = new Dictionary<int, int>();

            visited[startIdx] = true;
            queue.Enqueue(startIdx);

            while (queue.Count > 0)
            {
                var idx = queue.Dequeue();
                cells.Add(idx);
                if (relatedOrogen[idx] is { } oid)
                    orogenVotes[oid] = orogenVotes.GetValueOrDefault(oid) + 1;
                if (relatedRift[idx] is { } rid)
                    riftVotes[rid] = riftVotes.GetValueOrDefault(rid) + 1;

                var pt = new GridPoint(idx % width, idx / width);

                foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                {
                    if (!topology.TryResolve(pt, dx, dy, out var neighbor))
                        continue;

                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (visited[nIdx])
                        continue;
                    if ((SedimentaryBasinKind)basinKind[nIdx] != kind)
                        continue;

                    visited[nIdx] = true;
                    queue.Enqueue(nIdx);
                }
            }

            if (cells.Count < minBasinCells)
            {
                foreach (var idx in cells)
                {
                    basinKind[idx] = (byte)SedimentaryBasinKind.None;
                    sedimentThicknessKm[idx] = 0.0;
                    basinAgeMa[idx] = double.NaN;
                    thermalMaturity[idx] = 0.0;
                }

                continue;
            }

            int? dominantOrogen = orogenVotes.Count > 0
                ? orogenVotes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key
                : null;
            int? dominantRift = riftVotes.Count > 0
                ? riftVotes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key
                : null;

            components.Add(new RawBasinComponent(kind, dominantOrogen, dominantRift, startIdx, cells));
        }

        components.Sort((a, b) =>
        {
            var cmp = a.Kind.CompareTo(b.Kind);
            if (cmp != 0)
                return cmp;
            cmp = (a.RelatedOrogenId ?? 0).CompareTo(b.RelatedOrogenId ?? 0);
            if (cmp != 0)
                return cmp;
            cmp = (a.RelatedRiftId ?? 0).CompareTo(b.RelatedRiftId ?? 0);
            return cmp != 0 ? cmp : a.MinCellIndex.CompareTo(b.MinCellIndex);
        });

        var basinId = new int[length];
        var basins = new List<SedimentaryBasin>(components.Count);
        var wrapsX = topology is CylindricalXTopology;

        for (var i = 0; i < components.Count; i++)
        {
            var comp = components[i];
            var id = i + 1;
            var maxThickness = 0.0;
            var maturitySum = 0.0;
            var ageWeightSum = 0.0;
            var ageWeightedTotal = 0.0;
            var sumY = 0.0;
            var sumX = 0.0;
            var sumCos = 0.0;
            var sumSin = 0.0;

            foreach (var idx in comp.Cells)
            {
                basinId[idx] = id;
                var thickness = sedimentThicknessKm[idx];
                if (thickness > maxThickness)
                    maxThickness = thickness;
                maturitySum += thermalMaturity[idx];

                var age = basinAgeMa[idx];
                if (double.IsFinite(age))
                {
                    var w = Math.Max(0.1, thickness);
                    ageWeightedTotal += age * w;
                    ageWeightSum += w;
                }

                var x = idx % width;
                var y = idx / width;
                sumY += y;
                if (wrapsX)
                {
                    var theta = (x + 0.5) / width * (2.0 * Math.PI);
                    sumCos += Math.Cos(theta);
                    sumSin += Math.Sin(theta);
                }
                else
                {
                    sumX += x;
                }
            }

            var meanY = sumY / comp.Cells.Count;
            double meanX;
            if (wrapsX)
            {
                var meanAngle = Math.Atan2(sumSin, sumCos);
                if (meanAngle < 0.0)
                    meanAngle += 2.0 * Math.PI;
                meanX = (meanAngle / (2.0 * Math.PI)) * width - 0.5;
            }
            else
            {
                meanX = sumX / comp.Cells.Count;
            }

            // Pick the member cell nearest to the geometric mean so Centroid always lies inside the basin.
            var bestCell = comp.Cells[0];
            var bestDistSq = double.PositiveInfinity;
            foreach (var idx in comp.Cells)
            {
                var x = idx % width;
                var y = idx / width;
                var dx = wrapsX ? WrapDeltaDouble(x - meanX, width) : x - meanX;
                var dy = y - meanY;
                var d2 = dx * dx + dy * dy;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestCell = idx;
                }
            }

            var centroid = new GridPoint(bestCell % width, bestCell / width);
            var meanAgeMa = ageWeightSum > 0.0 ? ageWeightedTotal / ageWeightSum : 50.0;
            var meanMaturity = Math.Clamp(maturitySum / comp.Cells.Count, 0.0, 1.0);

            basins.Add(new SedimentaryBasin(
                id,
                comp.Kind,
                meanAgeMa,
                maxThickness,
                meanMaturity,
                comp.Cells.Count,
                centroid,
                comp.RelatedOrogenId,
                comp.RelatedRiftId));
        }

        return (basinId, basins);
    }

    private static bool[] BuildActiveAlpineCrestMask(OrogenProvinceMap orogenProvinces, int length)
    {
        var mask = new bool[length];
        var epochs = orogenProvinces.EpochSpan;
        var strengths = orogenProvinces.StrengthSpan;
        var axes = orogenProvinces.AxisSpan;

        for (var i = 0; i < length; i++)
        {
            if ((OrogenicEpoch)epochs[i] == OrogenicEpoch.Alpine &&
                (strengths[i] >= 0.42 || axes[i] >= 0.42))
            {
                mask[i] = true;
            }
        }

        return mask;
    }

    private static bool[] BuildActiveMountainMask(OrogenProvinceMap orogenProvinces, bool[] alpineCrestMask, int length)
    {
        var mask = new bool[length];
        var epochs = orogenProvinces.EpochSpan;
        var styles = orogenProvinces.StyleSpan;
        var influences = orogenProvinces.InfluenceSpan;
        var strengths = orogenProvinces.StrengthSpan;

        for (var i = 0; i < length; i++)
        {
            if (alpineCrestMask[i] ||
                ((OrogenicEpoch)epochs[i] == OrogenicEpoch.Alpine && influences[i] >= 0.25) ||
                ((OrogenStyle)styles[i] == OrogenStyle.IntraplateReactivated && strengths[i] >= 0.40))
            {
                mask[i] = true;
            }
        }

        return mask;
    }

    private static double[] BuildDistanceToActiveMarginsKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicBoundaryMap boundaries,
        double meanCellKm)
    {
        var length = width * height;
        var activeMask = new bool[length];
        var any = false;

        foreach (var seg in boundaries.Segments)
        {
            if (seg.BoundaryMode is BoundaryMode.OceanContinentSubduction or BoundaryMode.OceanOceanSubduction or
                BoundaryMode.ObliqueSubduction or BoundaryMode.ContinentContinentCollision or
                BoundaryMode.Transpression or BoundaryMode.PureTransform)
            {
                foreach (var pt in seg.Points)
                {
                    activeMask[pt.Y * width + pt.X] = true;
                    any = true;
                }
            }
        }

        if (!any)
        {
            var inf = new double[length];
            Array.Fill(inf, double.PositiveInfinity);
            return inf;
        }

        return TectonicSpatialMath.ComputeWeightedDistanceKm(
            width,
            height,
            topology,
            rows,
            idx => activeMask[idx],
            maxDistanceKm: Math.Max(meanCellKm * 6.0, 520.0));
    }

    private static double[] BuildThermalAnomalyGradientBoost(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicHistory history,
        RiftProvinceMap riftProvinces,
        double meanCellKm)
    {
        var length = width * height;
        var boost = new double[length];
        var heatSpan = riftProvinces.HeatFlowMaskSpan;

        for (var i = 0; i < length; i++)
        {
            if (heatSpan[i] > 0.0)
                boost[i] = Math.Min(10.0, heatSpan[i] * 8.0);
        }

        // Large igneous provinces and active mantle plumes elevate local burial geothermal gradients.
        if (history.LargeIgneousProvinces is { Count: > 0 } lips)
        {
            foreach (var lip in lips)
            {
                if (lip.Kind is not (LargeIgneousProvinceKind.ContinentalFloodBasalt or LargeIgneousProvinceKind.AlkalineCarbonatiteComplex))
                    continue;

                var radiusKm = Math.Max(meanCellKm * 1.5, lip.RadiusKm * 1.15);
                var centerRow = rows[lip.Center.Y];
                var ry = Math.Clamp((int)Math.Ceiling(radiusKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 4));
                var rx = Math.Clamp((int)Math.Ceiling(radiusKm / Math.Max(meanCellKm * 0.25, centerRow.StepXKm)), 1, Math.Max(2, width / 4));
                var peakBoost = (lip.Kind == LargeIgneousProvinceKind.ContinentalFloodBasalt ? 9.0 : 5.0) * Math.Clamp(lip.Intensity, 0.3, 1.2);

                for (var dy = -ry; dy <= ry; dy++)
                {
                    for (var dx = -rx; dx <= rx; dx++)
                    {
                        if (!topology.TryResolve(lip.Center, dx, dy, out var pt))
                            continue;

                        var rowMetric = rows[pt.Y];
                        var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                        var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                        var distKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                        if (distKm > radiusKm)
                            continue;

                        var localBoost = peakBoost * SmoothFalloff(distKm / radiusKm);
                        var idx = pt.Y * width + pt.X;
                        if (localBoost > boost[idx])
                            boost[idx] = localBoost;
                    }
                }
            }
        }

        return boost;
    }

    private static double EstimateShelfReferenceKm(
        CrustalArchitectureMap architecture,
        int width,
        int height,
        double meanCellKm,
        double shelfScale)
    {
        var maxShelfKm = 0.0;
        var domains = architecture.BaseDomainSpan;
        var distLand = architecture.DistanceToLandKmSpan;
        var length = width * height;

        for (var i = 0; i < length; i++)
        {
            if ((BaseCrustalDomainKind)domains[i] == BaseCrustalDomainKind.ContinentalShelf &&
                double.IsFinite(distLand[i]) &&
                distLand[i] > maxShelfKm)
            {
                maxShelfKm = distLand[i];
            }
        }

        return maxShelfKm > meanCellKm * 0.5
            ? maxShelfKm
            : Math.Max(meanCellKm * 1.5, 160.0 * shelfScale);
    }

    private static GridVector OrientForelandTowardContinentalSide(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IReadOnlyList<GridPoint> points,
        GridVector direction,
        double beltHalfWidthKm,
        IGridTopology topology,
        CellMetricRow[] rows)
    {
        var positiveScore = 0.0;
        var negativeScore = 0.0;
        var step = Math.Max(1, points.Count / 12);
        var probeDistKm = beltHalfWidthKm * 1.15;

        for (var i = 0; i < points.Count; i += step)
        {
            var pt = points[i];
            var row = rows[pt.Y];
            var dx = (int)Math.Round((direction.X * probeDistKm) / Math.Max(1e-3, row.StepXKm));
            var dy = (int)Math.Round((direction.Y * probeDistKm) / Math.Max(1e-3, row.StepYKm));

            if (topology.TryResolve(pt, dx, dy, out var posPt))
                positiveScore += ContinentalForelandScore(mask, architecture, posPt);
            if (topology.TryResolve(pt, -dx, -dy, out var negPt))
                negativeScore += ContinentalForelandScore(mask, architecture, negPt);
        }

        // Only flip when the primary direction clearly misses continental crust while the opposite side has substantial land.
        if (positiveScore < 0.25 && negativeScore > positiveScore + 0.5)
            return new GridVector(-direction.X, -direction.Y);

        return direction;
    }

    private static double ContinentalForelandScore(MapMask mask, CrustalArchitectureMap architecture, GridPoint pt)
    {
        if (architecture.IsCratonPlatform(pt))
            return 1.3;
        if (mask.IsLand(pt) && !architecture.IsCratonShield(pt))
            return 1.0;
        if (architecture.GetBaseDomain(pt) == BaseCrustalDomainKind.ContinentalShelf)
            return 0.45;
        return 0.0;
    }

    private static GridVector ComputePerpendicularFallback(
        IReadOnlyList<GridPoint> points,
        IGridTopology topology,
        CellMetricRow[] rows)
    {
        if (points.Count < 2)
            return new GridVector(1.0, 0.0);

        var first = points[0];
        var last = points[^1];
        var dxKm = GridTopologyMath.WrappedDeltaX(topology, last.X - first.X) * 0.5 * (rows[first.Y].StepXKm + rows[last.Y].StepXKm);
        var dyKm = (last.Y - first.Y) * 0.5 * (rows[first.Y].StepYKm + rows[last.Y].StepYKm);
        var len = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
        return len > 1e-6 ? new GridVector(-dyKm / len, dxKm / len) : new GridVector(1.0, 0.0);
    }

    private static double KindPriorityWeight(SedimentaryBasinKind kind) => kind switch
    {
        SedimentaryBasinKind.RiftGraben => 1.35,
        SedimentaryBasinKind.Aulacogen => 1.32,
        SedimentaryBasinKind.BackArc => 1.22,
        SedimentaryBasinKind.Foreland => 1.20,
        SedimentaryBasinKind.PassiveMargin => 1.00,
        SedimentaryBasinKind.Intermontane => 0.95,
        SedimentaryBasinKind.IntracratonicSag => 0.88,
        _ => 0.0
    };

    private static double MaxBaseThicknessKm(SedimentaryBasinKind kind) => kind switch
    {
        SedimentaryBasinKind.PassiveMargin => 12.0,
        SedimentaryBasinKind.Foreland => 8.2,
        SedimentaryBasinKind.IntracratonicSag => 5.2,
        SedimentaryBasinKind.RiftGraben => 10.2,
        SedimentaryBasinKind.Aulacogen => 10.2,
        SedimentaryBasinKind.BackArc => 7.2,
        SedimentaryBasinKind.Intermontane => 4.2,
        _ => 0.0
    };

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private static double SmoothFalloff(double normalizedDistance) =>
        TectonicNoise.SmoothStep(1.0 - Math.Clamp(normalizedDistance, 0.0, 1.0));

    private static double WrapDeltaDouble(double delta, int width)
    {
        var half = width * 0.5;
        if (delta > half)
            return delta - width;
        if (delta < -half)
            return delta + width;
        return delta;
    }

    private struct BasinCellCandidate
    {
        public SedimentaryBasinKind Kind;
        public double ThicknessKm;
        public double PriorityScore;
        public double AgeMa;
        public double GradientCPerKm;
        public int? RelatedOrogenId;
        public int? RelatedRiftId;
        public double SecondaryThicknessKm;
    }

    private sealed record RawBasinComponent(
        SedimentaryBasinKind Kind,
        int? RelatedOrogenId,
        int? RelatedRiftId,
        int MinCellIndex,
        List<int> Cells);
}
