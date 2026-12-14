using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Generates multi-age orogenic fold-belt provinces from three geological sources:
/// (1) active collisional, transpressional, and accretionary plate boundaries (<see cref="OrogenicEpoch.Alpine"/>),
/// (2) active ocean-continent subduction volcanic-arc belts (<see cref="OrogenStyle.SubductionArc"/>) anchored on
/// <see cref="PlateBoundarySegment.VolcanicArcPoints"/>, and
/// (3) ancient inter-cratonic and accretionary fold belts (<see cref="OrogenicEpoch.Mesozoic"/> through
/// <see cref="OrogenicEpoch.Precambrian"/>) with optional intraplate reactivation near distant collisions.
/// </summary>
internal sealed class OrogenProvinceGenerator
{
    public OrogenProvinceMap Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicHistory history,
        TectonicBoundaryMap boundaries,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(plateDomains);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));
        var minRunCells = Math.Clamp(Math.Min(width, height) / 18, 2, 4);
        var maxRunGapKm = Math.Max(meanCellKm * 3.5, 210.0);
        var coastalArcSnapRadiusKm = Math.Max(meanCellKm * 2.5, Math.Clamp(characteristicExtentKm * 0.045, 260.0, 460.0));

        var influence = new double[length];
        var strength = new double[length];
        var axis = new double[length];
        var provinceId = new int[length];
        var ageMa = new double[length];
        Array.Fill(ageMa, double.NaN);
        var epoch = new byte[length];
        var style = new byte[length];
        var exhumationLevel = new double[length];
        var ophioliteSuture = new double[length];
        var dominanceScore = new double[length];

        var plateById = plateDomains.Domains.ToDictionary(d => d.Id);
        var cratonFractionByPlate = ComputeCratonFractionByPlate(architecture, plateDomains, width, height);
        var distToCollisionKm = BuildActiveCollisionDistanceKm(width, height, topology, rows, boundaries, characteristicExtentKm);

        var provinces = new List<OrogenProvince>();
        var nextId = 1;

        // Source 1: Active collisional, transpressional, and accretionary belts (Alpine, 0..66 Ma).
        foreach (var segment in boundaries.Segments)
        {
            if (segment.BoundaryMode is not (BoundaryMode.ContinentContinentCollision or BoundaryMode.Transpression or BoundaryMode.AccretionaryBoundary))
                continue;

            var runs = ExtractContinentalRuns(mask, architecture, segment.Points, topology, rows, minRunCells, maxRunGapKm);
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                var beltStyle = segment.BoundaryMode switch
                {
                    BoundaryMode.ContinentContinentCollision => OrogenStyle.Collisional,
                    BoundaryMode.Transpression => OrogenStyle.Transpressional,
                    _ => OrogenStyle.Accretionary
                };

                var hash = TectonicNoise.Hash01(segment.Id, runIdx, unchecked(spatialNoiseSeed ^ 0x51A1));
                var segActivity = Math.Clamp(segment.Activity * Math.Clamp(options.Activity, 0.25, 2.0), 0.22, 1.35);
                var beltAge = Math.Clamp(
                    (beltStyle == OrogenStyle.Collisional ? 6.0 : 10.0) + (1.0 - Math.Min(1.0, segActivity)) * 22.0 + hash * 28.0,
                    3.0,
                    62.0);
                var beltEpoch = TectonicChronology.EpochFromAge(beltAge);
                var exhumation = TectonicChronology.ComputeExhumationLevel(beltAge);
                var peakCrustKm = beltStyle switch
                {
                    OrogenStyle.Collisional => Math.Clamp(55.0 + segActivity * 13.0 + segment.Convergence * 6.0, 55.0, 75.0),
                    OrogenStyle.Transpressional => Math.Clamp(46.0 + segActivity * 10.0, 46.0, 62.0),
                    _ => Math.Clamp(45.0 + segActivity * 10.0, 45.0, 60.0)
                };

                var hasOphiolite = beltStyle == OrogenStyle.Collisional || (beltStyle == OrogenStyle.Accretionary && segActivity >= 0.45);
                var (overridingPlate, forelandDir) = ResolveCollisionalAsymmetry(
                    run,
                    segment.PlateA,
                    segment.PlateB,
                    plateDomains,
                    plateById,
                    cratonFractionByPlate,
                    topology);

                var baseWidthKm = beltStyle switch
                {
                    OrogenStyle.Collisional => ClampPhysicalWidthKm(190.0 + segActivity * 145.0, meanCellKm * 1.6, Math.Min(420.0, characteristicExtentKm * 0.14)),
                    OrogenStyle.Transpressional => ClampPhysicalWidthKm(115.0 + segActivity * 90.0, meanCellKm * 1.3, Math.Min(260.0, characteristicExtentKm * 0.10)),
                    _ => ClampPhysicalWidthKm(135.0 + segActivity * 100.0, meanCellKm * 1.4, Math.Min(290.0, characteristicExtentKm * 0.11))
                };

                var meanScore = Math.Clamp(
                    (beltStyle == OrogenStyle.Collisional ? 0.80 : 0.68) + segActivity * 0.18,
                    0.55,
                    1.0);

                var province = new OrogenProvince(
                    nextId++,
                    run,
                    beltAge,
                    Math.Clamp(segActivity, 0.25, 1.25),
                    meanScore,
                    baseWidthKm / meanCellKm,
                    SourceLineamentId: null,
                    SourceBoundarySegmentId: segment.Id,
                    Style: beltStyle,
                    Epoch: beltEpoch,
                    ExhumationLevel: exhumation,
                    PeakCrustThicknessKm: peakCrustKm,
                    HasOphioliteSuture: hasOphiolite,
                    SuturePoints: hasOphiolite ? run : null,
                    OverridingPlate: overridingPlate,
                    ForelandDirection: forelandDir,
                    IsReactivated: false);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    baseWidthKm,
                    spatialNoiseSeed,
                    influence,
                    strength,
                    axis,
                    provinceId,
                    ageMa,
                    epoch,
                    style,
                    exhumationLevel,
                    ophioliteSuture,
                    dominanceScore);
            }
        }

        // Source 2: Active Andean / Cordilleran ocean-continent subduction arc belts (Alpine, 0..66 Ma).
        foreach (var segment in boundaries.Segments)
        {
            if (segment.BoundaryMode is not (BoundaryMode.OceanContinentSubduction or BoundaryMode.ObliqueSubduction or BoundaryMode.OceanOceanSubduction))
                continue;
            if (segment.OverridingPlate is not { } overridingPlate)
                continue;

            var candidateArc = segment.VolcanicArcPoints;
            if (candidateArc is null || candidateArc.Count < minRunCells)
                continue;

            var slabDip = segment.SlabDipDegrees ?? 40.0;
            // Shallower slab dip (flat-slab subduction) drives a broader Cordilleran/Andean orogenic belt inland.
            var shallowFactor = Math.Clamp((70.0 - slabDip) / 50.0, 0.0, 1.0);

            // Keep runs of the volcanic arc that overlie continental land (Andean / Cordilleran or major arc islands).
            // For active continental margins, snap offshore shelf/slope arc segments onto adjacent overriding land
            // using a resolution-independent physical kilometer search radius and a gentle inland offset.
            var arcRuns = segment.BoundaryMode is BoundaryMode.OceanContinentSubduction or BoundaryMode.ObliqueSubduction
                ? ExtractCoastalSubductionLandRuns(
                    mask,
                    architecture,
                    plateDomains,
                    candidateArc,
                    overridingPlate,
                    topology,
                    rows,
                    meanCellKm,
                    coastalArcSnapRadiusKm,
                    Math.Clamp(55.0 + shallowFactor * 60.0, 45.0, 125.0),
                    minRunCells,
                    maxRunGapKm)
                : ExtractOverridingLandRuns(mask, plateDomains, candidateArc, overridingPlate, topology, rows, minRunCells, maxRunGapKm);

            for (var runIdx = 0; runIdx < arcRuns.Count; runIdx++)
            {
                var run = arcRuns[runIdx];
                var hash = TectonicNoise.Hash01(segment.Id, runIdx, unchecked(spatialNoiseSeed ^ 0x52B7));
                var segActivity = Math.Clamp(segment.Activity * Math.Clamp(options.Activity, 0.25, 2.0), 0.24, 1.35);

                var beltAge = Math.Clamp(3.0 + (1.0 - Math.Min(1.0, segActivity)) * 18.0 + hash * 28.0, 2.0, 56.0);
                var beltEpoch = TectonicChronology.EpochFromAge(beltAge);
                var exhumation = TectonicChronology.ComputeExhumationLevel(beltAge);
                var peakCrustKm = Math.Clamp(45.0 + segActivity * 11.0 + shallowFactor * 9.0, 45.0, 65.0);
                var forelandDir = ComputeArcForelandDirection(segment.Points, run, topology);

                var rawWidthKm = TectonicNoise.Lerp(105.0, 310.0, shallowFactor) * (0.78 + Math.Min(1.2, segActivity) * 0.30);
                var baseWidthKm = ClampPhysicalWidthKm(rawWidthKm, meanCellKm * 1.2, Math.Min(370.0, characteristicExtentKm * 0.13));
                var meanScore = Math.Clamp(0.68 + segActivity * 0.18 + shallowFactor * 0.06, 0.52, 0.94);

                var province = new OrogenProvince(
                    nextId++,
                    run,
                    beltAge,
                    Math.Clamp(segActivity, 0.25, 1.25),
                    meanScore,
                    baseWidthKm / meanCellKm,
                    SourceLineamentId: null,
                    SourceBoundarySegmentId: segment.Id,
                    Style: OrogenStyle.SubductionArc,
                    Epoch: beltEpoch,
                    ExhumationLevel: exhumation,
                    PeakCrustThicknessKm: peakCrustKm,
                    HasOphioliteSuture: false,
                    SuturePoints: null,
                    OverridingPlate: overridingPlate,
                    ForelandDirection: forelandDir,
                    IsReactivated: false);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    baseWidthKm,
                    spatialNoiseSeed,
                    influence,
                    strength,
                    axis,
                    provinceId,
                    ageMa,
                    epoch,
                    style,
                    exhumationLevel,
                    ophioliteSuture,
                    dominanceScore);
            }
        }

        // Source 3: Ancient fold belts (Mesozoic, Hercynian, Caledonian, Baikalian, Precambrian) from Wilson-cycle
        // dated inter-cratonic and accretionary sutures — preserved independently of modern plate-boundary proximity.
        var ancientCandidates = ResolveAncientCandidates(history);
        var reactivationMinKm = Math.Max(meanCellKm * 3.0, 300.0);
        var reactivationMaxKm = Math.Min(1800.0, characteristicExtentKm * 0.28);

        foreach (var candidate in ancientCandidates)
        {
            var runs = ExtractContinentalRuns(mask, architecture, candidate.Points, topology, rows, minRunCells, maxRunGapKm);
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                var beltAge = Math.Max(67.0, candidate.AgeMa);
                var beltEpoch = candidate.Epoch != OrogenicEpoch.None
                    ? candidate.Epoch
                    : TectonicChronology.EpochFromAge(beltAge);
                var exhumation = TectonicChronology.ComputeExhumationLevel(beltAge);

                // Check for far-field intraplate reactivation (Tian Shan / Altai style) near major modern collisions.
                var meanCollisionDistKm = ComputeMeanDistanceKm(run, width, distToCollisionKm);
                var canReactivate = beltEpoch is OrogenicEpoch.Mesozoic or OrogenicEpoch.Hercynian or OrogenicEpoch.Caledonian &&
                                    (candidate.IsInterCratonic || candidate.Intensity >= 0.60) &&
                                    double.IsFinite(meanCollisionDistKm) &&
                                    meanCollisionDistKm >= reactivationMinKm &&
                                    meanCollisionDistKm <= reactivationMaxKm &&
                                    options.Activity >= 0.45;
                var reactivateHash = TectonicNoise.Hash01(candidate.Id, runIdx, unchecked(spatialNoiseSeed ^ 0x53C3));
                var isReactivated = canReactivate && reactivateHash < 0.28;
                var reactivationStrength = isReactivated
                    ? TectonicNoise.SmoothStep(1.0 - (meanCollisionDistKm - reactivationMinKm) / Math.Max(1.0, reactivationMaxKm - reactivationMinKm))
                    : 0.0;

                var beltStyle = isReactivated
                    ? OrogenStyle.IntraplateReactivated
                    : candidate.Style != OrogenStyle.None
                        ? candidate.Style
                        : candidate.IsInterCratonic ? OrogenStyle.Collisional : OrogenStyle.Accretionary;

                var peakCrustKm = beltEpoch switch
                {
                    OrogenicEpoch.Mesozoic => 45.0 + candidate.Intensity * 7.0,
                    OrogenicEpoch.Hercynian => 41.0 + candidate.Intensity * 6.0,
                    OrogenicEpoch.Caledonian => 39.0 + candidate.Intensity * 5.0,
                    OrogenicEpoch.Baikalian => 38.0 + candidate.Intensity * 4.0,
                    _ => 37.0 + candidate.Intensity * 3.5
                };
                if (isReactivated)
                    peakCrustKm += 7.0 + reactivationStrength * 8.0;

                var hasOphiolite = candidate.IsInterCratonic ||
                                   (beltStyle == OrogenStyle.Accretionary && candidate.Intensity >= 0.72);
                var forelandDir = ResolveAncientForelandDirection(run, architecture, candidate.IsInterCratonic, topology);

                var ageWidthBoost = beltEpoch switch
                {
                    OrogenicEpoch.Mesozoic => 1.05,
                    OrogenicEpoch.Hercynian => 1.14,
                    OrogenicEpoch.Caledonian => 1.22,
                    OrogenicEpoch.Baikalian => 1.28,
                    _ => 1.34
                };
                var baseWidthKm = ClampPhysicalWidthKm(
                    (130.0 + candidate.Intensity * 105.0) * ageWidthBoost,
                    meanCellKm * 1.4,
                    Math.Min(330.0, characteristicExtentKm * 0.12));

                var meanScore = beltEpoch switch
                {
                    OrogenicEpoch.Mesozoic => Math.Clamp(0.28 + candidate.Intensity * 0.15, 0.24, 0.44),
                    OrogenicEpoch.Hercynian => Math.Clamp(0.18 + candidate.Intensity * 0.11, 0.15, 0.30),
                    OrogenicEpoch.Caledonian => Math.Clamp(0.12 + candidate.Intensity * 0.08, 0.10, 0.21),
                    OrogenicEpoch.Baikalian => Math.Clamp(0.08 + candidate.Intensity * 0.06, 0.07, 0.15),
                    _ => Math.Clamp(0.05 + candidate.Intensity * 0.05, 0.05, 0.10)
                };
                if (isReactivated)
                    meanScore = Math.Clamp(meanScore + 0.38 + reactivationStrength * 0.24, 0.54, 0.88);

                var activity = isReactivated
                    ? Math.Clamp(0.62 + reactivationStrength * 0.42, 0.50, 1.15)
                    : Math.Clamp(candidate.Intensity * 0.78, 0.20, 0.92);

                var province = new OrogenProvince(
                    nextId++,
                    run,
                    beltAge,
                    activity,
                    meanScore,
                    baseWidthKm / meanCellKm,
                    SourceLineamentId: candidate.SourceLineamentId,
                    SourceBoundarySegmentId: null,
                    Style: beltStyle,
                    Epoch: beltEpoch,
                    ExhumationLevel: exhumation,
                    PeakCrustThicknessKm: Math.Clamp(peakCrustKm, 36.0, 68.0),
                    HasOphioliteSuture: hasOphiolite,
                    SuturePoints: hasOphiolite ? run : null,
                    OverridingPlate: null,
                    ForelandDirection: forelandDir,
                    IsReactivated: isReactivated);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    baseWidthKm,
                    spatialNoiseSeed,
                    influence,
                    strength,
                    axis,
                    provinceId,
                    ageMa,
                    epoch,
                    style,
                    exhumationLevel,
                    ophioliteSuture,
                    dominanceScore);
            }
        }

        return new OrogenProvinceMap(
            width,
            height,
            provinces,
            influence,
            strength,
            axis,
            provinceId,
            ageMa,
            epoch,
            style,
            exhumationLevel,
            ophioliteSuture);
    }

    private static void StampProvince(
        MapMask mask,
        PlateDomainMap plateDomains,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        OrogenProvince province,
        double baseWidthKm,
        int spatialNoiseSeed,
        double[] influence,
        double[] strength,
        double[] axis,
        int[] provinceId,
        double[] ageMa,
        byte[] epoch,
        byte[] style,
        double[] exhumationLevel,
        double[] ophioliteSuture,
        double[] dominanceScore)
    {
        var points = province.AxisPoints;
        if (points.Count == 0)
            return;

        var width = mask.Width;
        var height = mask.Height;
        var taperLength = Math.Clamp(points.Count * 0.16, 1.5, 6.0);
        var reliefDecay = TectonicChronology.ReliefDecayForAge(province.Age);
        if (province.IsReactivated)
            reliefDecay = Math.Max(reliefDecay, 0.56 + Math.Clamp(province.Activity - 0.5, 0.0, 0.6) * 0.45);

        var baseReliefStrength = Math.Clamp(province.MeanScore * province.Activity * reliefDecay, 0.06, 1.0);
        var youthFactor = 1.0 / (1.0 + Math.Max(0.0, province.Age) / 180.0);
        var dominanceMultiplier = (0.42 + 0.58 * youthFactor) * (province.IsReactivated ? 1.18 : 1.0);

        var widthWavelengthKm = Math.Max(meanCellKm * 6.0, baseWidthKm * 2.6);
        var breakupWavelengthKm = Math.Max(meanCellKm * 4.0, baseWidthKm * 1.15);
        var ophioliteWavelengthKm = Math.Max(meanCellKm * 3.0, baseWidthKm * 0.85);
        var widthSeed = unchecked(spatialNoiseSeed ^ (province.Id * 6131) ^ 0x2503);
        var breakupSeed = unchecked(spatialNoiseSeed ^ (province.Id * 6733) ^ 0x2521);
        var ophioliteSeed = unchecked(spatialNoiseSeed ^ (province.Id * 7127) ^ 0x2579);

        var hasAsymmetry = province.ForelandDirection.HasValue &&
                           province.Style is OrogenStyle.Collisional or OrogenStyle.SubductionArc;
        var forelandDir = province.ForelandDirection ?? default;
        var restrictToOverridingPlate = province.Style == OrogenStyle.SubductionArc && province.OverridingPlate.HasValue;
        var overridingPlate = province.OverridingPlate ?? default;

        // Ophiolite intensity scales gently with exhumation: strongest when eroded to crustal roots (Hercynian/Caledonian)
        // and along active collisional sutures, slightly weaker in deeply metamorphosed Precambrian roots.
        var ophioliteEpochScale = province.Epoch switch
        {
            OrogenicEpoch.Alpine => 0.92,
            OrogenicEpoch.Mesozoic => 0.95,
            OrogenicEpoch.Hercynian => 1.00,
            OrogenicEpoch.Caledonian => 0.95,
            OrogenicEpoch.Baikalian => 0.80,
            OrogenicEpoch.Precambrian => 0.65,
            _ => 0.85
        };

        for (var i = 0; i < points.Count; i++)
        {
            var center = points[i];
            var endDist = Math.Min(i, points.Count - 1 - i);
            var taper = points.Count <= 3
                ? 1.0
                : 0.35 + 0.65 * TectonicNoise.SmoothStep(Math.Clamp((endDist + 0.5) / taperLength, 0.0, 1.0));

            var widthNoise = TectonicNoise.SamplePhysicalField(
                spatialContext,
                topology,
                rows,
                width,
                height,
                center.X,
                center.Y,
                widthWavelengthKm,
                widthSeed,
                octaves: 2);
            var breakupNoise = TectonicNoise.SamplePhysicalField(
                spatialContext,
                topology,
                rows,
                width,
                height,
                center.X,
                center.Y,
                breakupWavelengthKm,
                breakupSeed,
                octaves: 2);

            var localWidthKm = Math.Max(
                meanCellKm * 1.15,
                baseWidthKm * TectonicNoise.Lerp(0.56, 1.48, widthNoise) * (0.55 + taper * 0.45));
            var localStrength = baseReliefStrength * taper * (0.48 + breakupNoise * 0.62);
            var maxReachKm = localWidthKm * 1.30;

            if (mask.IsLand(center) && (!restrictToOverridingPlate || plateDomains.GetPlate(center) == overridingPlate))
            {
                var centerIdx = center.Y * width + center.X;
                axis[centerIdx] = Math.Max(axis[centerIdx], province.MeanScore * taper);
            }

            var centerRow = rows[center.Y];
            var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 4));
            var minStepXKm = Math.Max(meanCellKm * 0.25, centerRow.StepXKm);
            var radiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / minStepXKm), 1, Math.Max(2, width / 4));

            for (var dy = -radiusY; dy <= radiusY; dy++)
            {
                for (var dx = -radiusX; dx <= radiusX; dx++)
                {
                    if (!topology.TryResolve(center, dx, dy, out var stamped))
                        continue;

                    if (!mask.IsLand(stamped))
                        continue;

                    if (restrictToOverridingPlate && plateDomains.GetPlate(stamped) != overridingPlate)
                        continue;

                    var rowMetric = rows[stamped.Y];
                    var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                    var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                    var distKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                    if (distKm > maxReachKm)
                        continue;

                    var sideWidthKm = localWidthKm;
                    if (hasAsymmetry && distKm > 1e-6)
                    {
                        var dot = (dxKm * forelandDir.X + dyKm * forelandDir.Y) / distKm;
                        // Collisional: wider high-plateau hinterland opposite the subducting foreland;
                        // SubductionArc: wider inland back-arc flank along ForelandDirection (away from trench).
                        var sideScale = province.Style == OrogenStyle.Collisional
                            ? TectonicNoise.Lerp(1.25, 0.85, (dot + 1.0) * 0.5)
                            : TectonicNoise.Lerp(0.78, 1.22, (dot + 1.0) * 0.5);
                        sideWidthKm = localWidthKm * sideScale;
                    }

                    if (distKm > sideWidthKm)
                        continue;

                    var falloff = TectonicNoise.SmoothStep(Math.Clamp(1.0 - distKm / Math.Max(1e-3, sideWidthKm), 0.0, 1.0));
                    if (falloff <= 0.0)
                        continue;

                    var idx = stamped.Y * width + stamped.X;
                    var localInfluence = falloff * province.MeanScore * (0.68 + taper * 0.32);
                    var cellStrength = falloff * localStrength;

                    if (localInfluence > influence[idx])
                        influence[idx] = localInfluence;
                    if (cellStrength > strength[idx])
                        strength[idx] = cellStrength;

                    if (province.HasOphioliteSuture)
                    {
                        var ophioliteWidthKm = Math.Max(meanCellKm * 1.05, localWidthKm * 0.24);
                        if (distKm <= ophioliteWidthKm)
                        {
                            var ophNoise = TectonicNoise.SamplePhysicalField(
                                spatialContext,
                                topology,
                                rows,
                                width,
                                height,
                                stamped.X,
                                stamped.Y,
                                ophioliteWavelengthKm,
                                ophioliteSeed,
                                octaves: 2);
                            // Ophiolites occur as discontinuous tectonic slivers ("beads") along the closure suture.
                            var beadGate = TectonicNoise.SmoothStep((ophNoise - 0.22) / 0.55);
                            var ophFalloff = TectonicNoise.SmoothStep(1.0 - distKm / Math.Max(1e-3, ophioliteWidthKm));
                            var ophValue = Math.Clamp(ophFalloff * beadGate * ophioliteEpochScale * taper, 0.0, 1.0);
                            if (ophValue > ophioliteSuture[idx])
                                ophioliteSuture[idx] = ophValue;
                        }
                    }

                    if (falloff >= 0.14)
                    {
                        var dominance = falloff * (0.35 + 0.65 * province.MeanScore) * dominanceMultiplier;
                        if (dominance > dominanceScore[idx])
                        {
                            dominanceScore[idx] = dominance;
                            provinceId[idx] = province.Id;
                            ageMa[idx] = province.Age;
                            epoch[idx] = (byte)province.Epoch;
                            style[idx] = (byte)province.Style;
                            exhumationLevel[idx] = province.ExhumationLevel;
                        }
                    }
                }
            }
        }
    }

    private static IReadOnlyList<AncientCandidate> ResolveAncientCandidates(TectonicHistory history)
    {
        if (history.DatedSutures is { Count: > 0 } dated)
        {
            return dated
                .Select(s => new AncientCandidate(s.Id, s.Points, s.AgeMa, s.Epoch, s.Style, s.IsInterCratonic, s.Intensity, s.SourceLineamentId))
                .ToArray();
        }

        // Compatibility fallback if a synthetic/custom TectonicHistory only populates legacy Lineaments.
        return history.Lineaments
            .Where(l => l.Kind is TectonicFeatureKind.Suture or TectonicFeatureKind.Orogen && l.Points.Count >= 2)
            .Select(l =>
            {
                var age = Math.Max(67.0, l.Age);
                var ep = TectonicChronology.EpochFromAge(age);
                var st = l.Kind == TectonicFeatureKind.Suture ? OrogenStyle.Collisional : OrogenStyle.Accretionary;
                return new AncientCandidate(l.Id, l.Points, age, ep, st, l.Kind == TectonicFeatureKind.Suture, l.Intensity, l.Id);
            })
            .ToArray();
    }

    private static double[] BuildActiveCollisionDistanceKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicBoundaryMap boundaries,
        double characteristicExtentKm)
    {
        var sourceMask = new bool[width * height];
        var anySource = false;

        foreach (var seg in boundaries.Segments)
        {
            if (seg.BoundaryMode is BoundaryMode.ContinentContinentCollision ||
                (seg.BoundaryMode == BoundaryMode.Transpression && seg.Activity >= 0.75))
            {
                foreach (var p in seg.Points)
                {
                    sourceMask[p.Y * width + p.X] = true;
                    anySource = true;
                }
            }
        }

        if (!anySource)
        {
            var inf = new double[width * height];
            Array.Fill(inf, double.PositiveInfinity);
            return inf;
        }

        return TectonicSpatialMath.ComputeWeightedDistanceKm(
            width,
            height,
            topology,
            rows,
            idx => sourceMask[idx],
            maxDistanceKm: Math.Min(2600.0, characteristicExtentKm * 0.42));
    }

    private static Dictionary<TectonicPlateId, double> ComputeCratonFractionByPlate(
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        int width,
        int height)
    {
        var cratonCells = new Dictionary<TectonicPlateId, int>();
        var totalCells = new Dictionary<TectonicPlateId, int>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pid = plateDomains.GetPlate(x, y);
                totalCells[pid] = totalCells.GetValueOrDefault(pid) + 1;
                if (architecture.GetCratonId(x, y) > 0)
                    cratonCells[pid] = cratonCells.GetValueOrDefault(pid) + 1;
            }
        }

        var result = new Dictionary<TectonicPlateId, double>(totalCells.Count);
        foreach (var (pid, total) in totalCells)
            result[pid] = total == 0 ? 0.0 : cratonCells.GetValueOrDefault(pid) / (double)total;

        return result;
    }

    private static List<IReadOnlyList<GridPoint>> ExtractContinentalRuns(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IReadOnlyList<GridPoint> points,
        IGridTopology topology,
        CellMetricRow[] rows,
        int minRunCells,
        double maxGapKm)
    {
        var runs = new List<IReadOnlyList<GridPoint>>();
        var current = new List<GridPoint>();

        foreach (var point in points)
        {
            var isContinentalContext = IsLandOrNearContinental(mask, architecture, point, topology);
            if (isContinentalContext)
            {
                if (current.Count > 0 && IsSpatialGapKm(current[^1], point, topology, rows, maxGapKm))
                {
                    if (current.Count >= minRunCells)
                        runs.Add(current.ToArray());
                    current.Clear();
                }

                if (current.Count == 0 || current[^1] != point)
                    current.Add(point);
                continue;
            }

            if (current.Count >= minRunCells)
                runs.Add(current.ToArray());
            current.Clear();
        }

        if (current.Count >= minRunCells)
            runs.Add(current.ToArray());

        return runs;
    }

    private static List<IReadOnlyList<GridPoint>> ExtractOverridingLandRuns(
        MapMask mask,
        PlateDomainMap plateDomains,
        IReadOnlyList<GridPoint> arcPoints,
        TectonicPlateId overridingPlate,
        IGridTopology topology,
        CellMetricRow[] rows,
        int minRunCells,
        double maxGapKm)
    {
        var runs = new List<IReadOnlyList<GridPoint>>();
        var current = new List<GridPoint>();

        foreach (var point in arcPoints)
        {
            if (plateDomains.GetPlate(point) != overridingPlate)
            {
                FlushRun(runs, current, minRunCells);
                continue;
            }

            var landHit = mask.IsLand(point);
            if (!landHit)
            {
                foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                {
                    if (topology.TryResolve(point, dx, dy, out var neighbor) &&
                        mask.IsLand(neighbor) &&
                        plateDomains.GetPlate(neighbor) == overridingPlate)
                    {
                        landHit = true;
                        break;
                    }
                }
            }

            if (landHit)
            {
                if (current.Count > 0 && IsSpatialGapKm(current[^1], point, topology, rows, maxGapKm))
                    FlushRun(runs, current, minRunCells);

                if (current.Count == 0 || current[^1] != point)
                    current.Add(point);
            }
            else
            {
                FlushRun(runs, current, minRunCells);
            }
        }

        FlushRun(runs, current, minRunCells);
        return runs;
    }

    private static List<IReadOnlyList<GridPoint>> ExtractCoastalSubductionLandRuns(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        IReadOnlyList<GridPoint> arcPoints,
        TectonicPlateId overridingPlate,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double snapRadiusKm,
        double inlandNudgeKm,
        int minRunCells,
        double maxGapKm)
    {
        var runs = new List<IReadOnlyList<GridPoint>>();
        var current = new List<GridPoint>();

        foreach (var point in arcPoints)
        {
            if (TryProjectArcPointToOverridingLand(
                mask,
                architecture,
                plateDomains,
                point,
                overridingPlate,
                topology,
                rows,
                meanCellKm,
                snapRadiusKm,
                inlandNudgeKm,
                out var projected))
            {
                if (current.Count > 0 && IsSpatialGapKm(current[^1], projected, topology, rows, maxGapKm))
                    FlushRun(runs, current, minRunCells);

                AppendBridgedLandPoint(current, projected, mask, plateDomains, overridingPlate, topology);
            }
            else
            {
                FlushRun(runs, current, minRunCells);
            }
        }

        FlushRun(runs, current, minRunCells);
        return runs;
    }

    private static bool TryProjectArcPointToOverridingLand(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        GridPoint origin,
        TectonicPlateId overridingPlate,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double snapRadiusKm,
        double inlandNudgeKm,
        out GridPoint projected)
    {
        if (mask.IsLand(origin) && plateDomains.GetPlate(origin) == overridingPlate)
        {
            projected = origin;
            return true;
        }

        // Fast physical-distance rejection for open-ocean arc segments far from any continental margin.
        if (architecture.GetDistanceToLandKm(origin) > snapRadiusKm)
        {
            projected = default;
            return false;
        }

        var stepX = Math.Max(1e-3, rows[origin.Y].StepXKm);
        var stepY = Math.Max(1e-3, rows[origin.Y].StepYKm);
        var radiusX = Math.Min(mask.Width / 2, Math.Max(1, (int)Math.Ceiling(snapRadiusKm / stepX)));
        var radiusY = Math.Min(mask.Height - 1, Math.Max(1, (int)Math.Ceiling(snapRadiusKm / stepY)));
        var snapRadiusSq = snapRadiusKm * snapRadiusKm;

        var bestDistSq = double.PositiveInfinity;
        var best = default(GridPoint);
        var foundAny = false;

        for (var dy = -radiusY; dy <= radiusY; dy++)
        {
            var dyKm = dy * stepY;
            var dyKmSq = dyKm * dyKm;
            if (dyKmSq > snapRadiusSq)
                continue;

            for (var dx = -radiusX; dx <= radiusX; dx++)
            {
                var dxKm = dx * stepX;
                var dSq = dxKm * dxKm + dyKmSq;
                if (dSq > snapRadiusSq || dSq >= bestDistSq)
                    continue;

                if (!topology.TryResolve(origin, dx, dy, out var candidate))
                    continue;

                if (!mask.IsLand(candidate) || plateDomains.GetPlate(candidate) != overridingPlate)
                    continue;

                bestDistSq = dSq;
                best = candidate;
                foundAny = true;
            }
        }

        if (!foundAny)
        {
            projected = default;
            return false;
        }

        // Nudge snapped shoreline points slightly inland so Andean/Cordilleran axes track inside the continent
        // rather than hugging the 1-cell beach edge, while respecting narrow peninsulas and plate boundaries.
        projected = NudgeInlandFromShore(
            mask,
            architecture,
            plateDomains,
            origin,
            best,
            overridingPlate,
            topology,
            rows,
            meanCellKm,
            inlandNudgeKm);
        return true;
    }

    private static GridPoint NudgeInlandFromShore(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        GridPoint offshoreOrigin,
        GridPoint shoreHit,
        TectonicPlateId overridingPlate,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double inlandNudgeKm)
    {
        var baseDx = GridTopologyMath.WrappedDeltaX(topology, shoreHit.X - offshoreOrigin.X);
        var baseDy = shoreHit.Y - offshoreOrigin.Y;
        var row = rows[shoreHit.Y];
        var dxKm = baseDx * row.StepXKm;
        var dyKm = baseDy * row.StepYKm;
        var lenKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
        if (lenKm <= 1e-6 || inlandNudgeKm <= meanCellKm * 0.5)
            return shoreHit;

        var uxKm = dxKm / lenKm;
        var uyKm = dyKm / lenKm;
        var steps = Math.Clamp((int)Math.Ceiling(inlandNudgeKm / Math.Max(1e-3, meanCellKm * 0.65)), 1, 8);
        var best = shoreHit;
        var bestWaterKm = architecture.GetDistanceToWaterKm(shoreHit);

        for (var s = 1; s <= steps; s++)
        {
            var distKm = inlandNudgeKm * (s / (double)steps);
            var offX = (int)Math.Round((uxKm * distKm) / Math.Max(1e-3, row.StepXKm));
            var offY = (int)Math.Round((uyKm * distKm) / Math.Max(1e-3, row.StepYKm));
            if (!topology.TryResolve(shoreHit, offX, offY, out var candidate))
                break;

            if (!mask.IsLand(candidate) || plateDomains.GetPlate(candidate) != overridingPlate)
                break;

            var waterKm = architecture.GetDistanceToWaterKm(candidate);
            if (waterKm + meanCellKm * 0.35 < bestWaterKm)
                break;

            best = candidate;
            bestWaterKm = Math.Max(bestWaterKm, waterKm);
        }

        return best;
    }

    private static void AppendBridgedLandPoint(
        List<GridPoint> current,
        GridPoint next,
        MapMask mask,
        PlateDomainMap plateDomains,
        TectonicPlateId overridingPlate,
        IGridTopology topology)
    {
        if (current.Count == 0)
        {
            current.Add(next);
            return;
        }

        var prev = current[^1];
        if (prev == next)
            return;

        var dx = GridTopologyMath.WrappedDeltaX(topology, next.X - prev.X);
        var dy = next.Y - prev.Y;
        var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (steps > 1)
        {
            for (var s = 1; s < steps; s++)
            {
                var sx = (int)Math.Round(dx * (s / (double)steps));
                var sy = (int)Math.Round(dy * (s / (double)steps));
                if (topology.TryResolve(prev, sx, sy, out var mid) &&
                    mask.IsLand(mid) &&
                    plateDomains.GetPlate(mid) == overridingPlate &&
                    current[^1] != mid)
                {
                    current.Add(mid);
                }
            }
        }

        if (current[^1] != next)
            current.Add(next);
    }

    private static bool IsSpatialGapKm(
        GridPoint previous,
        GridPoint current,
        IGridTopology topology,
        CellMetricRow[] rows,
        double maxGapKm)
    {
        var dx = GridTopologyMath.WrappedDeltaX(topology, current.X - previous.X);
        var dy = current.Y - previous.Y;
        var midY = Math.Clamp((previous.Y + current.Y) / 2, 0, rows.Length - 1);
        var dxKm = dx * rows[midY].StepXKm;
        var dyKm = dy * rows[midY].StepYKm;
        return Math.Sqrt(dxKm * dxKm + dyKm * dyKm) > maxGapKm;
    }

    private static void FlushRun(List<IReadOnlyList<GridPoint>> runs, List<GridPoint> current, int minRunCells)
    {
        if (current.Count >= minRunCells)
            runs.Add(current.ToArray());
        current.Clear();
    }

    private static bool IsLandOrNearContinental(MapMask mask, CrustalArchitectureMap architecture, GridPoint point, IGridTopology topology)
    {
        if (mask.IsLand(point))
            return true;

        var dom = architecture.GetBaseDomain(point);
        if (dom is BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin)
            return true;

        if (dom == BaseCrustalDomainKind.ContinentalShelf)
        {
            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (topology.TryResolve(point, dx, dy, out var neighbor) && mask.IsLand(neighbor))
                    return true;
            }
        }

        return false;
    }

    private static (TectonicPlateId OverridingPlate, GridVector ForelandDirection) ResolveCollisionalAsymmetry(
        IReadOnlyList<GridPoint> run,
        TectonicPlateId plateA,
        TectonicPlateId plateB,
        PlateDomainMap plateDomains,
        Dictionary<TectonicPlateId, PlateDomain> plateById,
        Dictionary<TectonicPlateId, double> cratonFractionByPlate,
        IGridTopology topology)
    {
        // The colder, more cratonized/thicker plate acts as the rigid subducting foreland (e.g., India);
        // the softer/less-cratonized plate becomes the overriding plate hosting a broad high plateau (e.g., Tibet).
        var rigidityA = cratonFractionByPlate.GetValueOrDefault(plateA) * 0.65 +
                        (plateById.TryGetValue(plateA, out var domA) ? domA.Thickness * 0.35 : 0.35);
        var rigidityB = cratonFractionByPlate.GetValueOrDefault(plateB) * 0.65 +
                        (plateById.TryGetValue(plateB, out var domB) ? domB.Thickness * 0.35 : 0.35);

        var forelandPlate = rigidityA >= rigidityB ? plateA : plateB;
        var overridingPlate = forelandPlate == plateA ? plateB : plateA;

        var fx = 0.0;
        var fy = 0.0;
        foreach (var point in run)
        {
            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(point, dx, dy, out var neighbor))
                    continue;

                var neighborPlate = plateDomains.GetPlate(neighbor);
                if (neighborPlate == forelandPlate)
                {
                    fx += dx;
                    fy += dy;
                }
                else if (neighborPlate == overridingPlate)
                {
                    fx -= dx;
                    fy -= dy;
                }
            }
        }

        var len = Math.Sqrt(fx * fx + fy * fy);
        var forelandDir = len > 1e-6 ? new GridVector(fx / len, fy / len) : ComputePerpendicularFallback(run, topology);
        return (overridingPlate, forelandDir);
    }

    private static GridVector ComputeArcForelandDirection(
        IReadOnlyList<GridPoint> trenchPoints,
        IReadOnlyList<GridPoint> arcPoints,
        IGridTopology topology)
    {
        if (trenchPoints.Count == 0 || arcPoints.Count == 0)
            return ComputePerpendicularFallback(arcPoints, topology);

        var trenchMid = trenchPoints[trenchPoints.Count / 2];
        var arcMid = arcPoints[arcPoints.Count / 2];
        var dx = GridTopologyMath.WrappedDeltaX(topology, arcMid.X - trenchMid.X);
        var dy = arcMid.Y - trenchMid.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        return len > 1e-6 ? new GridVector(dx / len, dy / len) : ComputePerpendicularFallback(arcPoints, topology);
    }

    private static GridVector ResolveAncientForelandDirection(
        IReadOnlyList<GridPoint> run,
        CrustalArchitectureMap architecture,
        bool isInterCratonic,
        IGridTopology topology)
    {
        var fx = 0.0;
        var fy = 0.0;

        foreach (var point in run)
        {
            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(point, dx, dy, out var neighbor))
                    continue;

                var cid = architecture.GetCratonId(neighbor);
                if (!isInterCratonic)
                {
                    // For accretionary belts, point toward the interior craton foreland.
                    if (cid > 0)
                    {
                        fx += dx;
                        fy += dy;
                    }
                    else
                    {
                        fx -= dx;
                        fy -= dy;
                    }
                }
                else if (cid > 0)
                {
                    // For inter-cratonic sutures, orient consistently toward lower-ID craton.
                    var sign = (cid & 1) == 0 ? 1.0 : -1.0;
                    fx += dx * sign;
                    fy += dy * sign;
                }
            }
        }

        var len = Math.Sqrt(fx * fx + fy * fy);
        return len > 1e-6 ? new GridVector(fx / len, fy / len) : ComputePerpendicularFallback(run, topology);
    }

    private static GridVector ComputePerpendicularFallback(IReadOnlyList<GridPoint> points, IGridTopology topology)
    {
        if (points.Count < 2)
            return new GridVector(1.0, 0.0);

        var dx = GridTopologyMath.WrappedDeltaX(topology, points[^1].X - points[0].X);
        var dy = points[^1].Y - points[0].Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        return len > 1e-6 ? new GridVector(-dy / len, dx / len) : new GridVector(1.0, 0.0);
    }

    private static double ComputeMeanDistanceKm(IReadOnlyList<GridPoint> points, int width, double[] distanceKm)
    {
        var sum = 0.0;
        var finiteCount = 0;
        foreach (var point in points)
        {
            var d = distanceKm[point.Y * width + point.X];
            if (!double.IsFinite(d))
                continue;

            sum += d;
            finiteCount++;
        }

        return finiteCount == 0 ? double.PositiveInfinity : sum / finiteCount;
    }

    private static double ClampPhysicalWidthKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private sealed record AncientCandidate(
        int Id,
        IReadOnlyList<GridPoint> Points,
        double AgeMa,
        OrogenicEpoch Epoch,
        OrogenStyle Style,
        bool IsInterCratonic,
        double Intensity,
        int? SourceLineamentId);
}
