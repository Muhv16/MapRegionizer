using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.ElevationNoise;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Builds authoritative, resolution-independent sedimentary basin fields directly from
/// <see cref="SedimentaryBasinMap"/> (<c>SedimentThicknessKm</c>, <c>BasinKind</c>, <c>BasinAgeMa</c>).
/// Produces a vivid, smoothed <c>BasinInfluence</c> raster in <c>[0, 1]</c> and per-kind basin leveling
/// metadata that separates lowland plains (<see cref="SedimentaryBasinKind.Foreland"/>,
/// <see cref="SedimentaryBasinKind.IntracratonicSag"/>, <see cref="SedimentaryBasinKind.PassiveMargin"/>,
/// <see cref="SedimentaryBasinKind.Aulacogen"/>, <see cref="SedimentaryBasinKind.BackArc"/>),
/// active <see cref="SedimentaryBasinKind.RiftGraben"/> valley floors, and elevated
/// <see cref="SedimentaryBasinKind.Intermontane"/> basins (leveled against their surrounding mountain floor
/// rather than dragged down toward sea level).
/// </summary>
internal sealed class BasinFieldBuilder
{
    public BasinFields Build(
        ElevationInput context,
        TectonicFields tectonicFields,
        MountainFields mountainFields,
        ExtensionalAndIntraplateFields extensionalFields)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(tectonicFields);
        ArgumentNullException.ThrowIfNull(mountainFields);
        ArgumentNullException.ThrowIfNull(extensionalFields);

        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var meanCellKm = metrics.MeanCellKm;
        var extentKm = metrics.CharacteristicExtentKm;

        var isLandLike = new bool[length];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var pt = new GridPoint(x, y);
                isLandLike[rowOffset + x] =
                    context.Mask.IsLand(pt) ||
                    context.WaterBodyTopology?.IsInlandWater(pt) == true;
            }
        }

        if (HasAuthoritativeSedimentaryBasins(context.SedimentaryBasins))
        {
            return BuildFromSedimentaryBasins(
                context,
                mountainFields,
                extensionalFields,
                isLandLike,
                meanCellKm,
                extentKm);
        }

        return BuildFallback(
            context,
            tectonicFields,
            mountainFields,
            isLandLike,
            meanCellKm,
            extentKm);
    }

    private static bool HasAuthoritativeSedimentaryBasins(SedimentaryBasinMap? basins)
    {
        if (basins is null)
            return false;
        if (basins.Basins.Count > 0)
            return true;

        var kindSpan = basins.BasinKindSpan;
        for (var i = 0; i < kindSpan.Length; i++)
        {
            if (kindSpan[i] != (byte)SedimentaryBasinKind.None)
                return true;
        }

        return false;
    }

    private static BasinFields BuildFromSedimentaryBasins(
        ElevationInput context,
        MountainFields mountainFields,
        ExtensionalAndIntraplateFields extensionalFields,
        bool[] isLandLike,
        double meanCellKm,
        double extentKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var noise = context.Noise3D;
        var sedBasins = context.SedimentaryBasins!;

        var rawInfluence = new double[length];
        var landWeight = new double[length];
        var dominantKind = new byte[length];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                landWeight[idx] = 1.0;

                var kind = sedBasins.GetBasinKind(x, y);
                var thickKm = sedBasins.GetSedimentThicknessKm(x, y);
                if (kind == SedimentaryBasinKind.None || !double.IsFinite(thickKm) || thickKm < 0.25)
                    continue;

                dominantKind[idx] = (byte)kind;

                var (refThicknessKm, baseWeight) = kind switch
                {
                    SedimentaryBasinKind.PassiveMargin => (5.2, 0.84),
                    SedimentaryBasinKind.Foreland => (5.4, 0.96),
                    SedimentaryBasinKind.IntracratonicSag => (3.8, 0.94),
                    SedimentaryBasinKind.RiftGraben => (5.8, 1.00),
                    SedimentaryBasinKind.Aulacogen => (5.8, 0.96),
                    SedimentaryBasinKind.BackArc => (4.8, 0.90),
                    SedimentaryBasinKind.Intermontane => (2.8, 0.90),
                    _ => (4.5, 0.85)
                };

                var normalizedThick = Math.Clamp(thickKm / refThicknessKm, 0.0, 1.35);
                var signal = Math.Clamp(Math.Pow(normalizedThick, 0.74) * baseWeight, 0.0, 1.0);

                // Keep intermontane basins intact inside fold belts; gently damp foreland/passive where sharp ridges rise.
                if (kind != SedimentaryBasinKind.Intermontane)
                {
                    var ridgeDamp = 1.0 - SmoothStep(Math.Clamp((mountainFields.RidgeContinuity[idx] - 0.32) / 0.45, 0.0, 1.0)) * 0.72;
                    var shoulderDamp = 1.0 - SmoothStep(Math.Clamp((extensionalFields.RiftShoulderIntensity[idx] - 0.35) / 0.40, 0.0, 1.0)) * 0.65;
                    signal *= Math.Min(ridgeDamp, shoulderDamp);
                }

                rawInfluence[idx] = Math.Clamp(signal, 0.0, 1.0);
            }
        }

        // Land-masked physical Gaussian feathering (~65 km) preserves vivid basin cores while smoothing edges seamlessly.
        var sigmaKm = ClampPhysicalKm(65.0, meanCellKm * 0.68, extentKm * 0.030);
        var smoothWeight = metrics.SmoothFieldPhysicalKm(landWeight, sigmaKm, passes: 2);
        var smoothInfluence = metrics.SmoothFieldPhysicalKm(rawInfluence, sigmaKm, passes: 2);

        var basinInfluence = new double[length];
        var flattenWeight = new double[length];
        var targetElevationMeters = new double[length];
        Array.Fill(targetElevationMeters, double.NaN);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                var smoothed = smoothWeight[idx] > 1e-6 ? smoothInfluence[idx] / smoothWeight[idx] : rawInfluence[idx];
                // Keep narrow rift grabens, aulacogens, and intermontane pockets sharp rather than diluted by narrow width.
                var kind = (SedimentaryBasinKind)dominantKind[idx];
                var coreRetention = kind is SedimentaryBasinKind.RiftGraben or SedimentaryBasinKind.Aulacogen or SedimentaryBasinKind.Intermontane
                    ? 0.58
                    : 0.32;
                var combined = Math.Clamp(Math.Max(smoothed, rawInfluence[idx] * coreRetention + smoothed * (1.0 - coreRetention)), 0.0, 1.0);
                basinInfluence[idx] = combined;

                if (combined <= 0.04)
                    continue;

                var distToWaterKm = context.DistanceToWaterKm[idx];
                var coastRatio = double.IsFinite(distToWaterKm)
                    ? SmoothStep(Math.Clamp(distToWaterKm / 260.0, 0.0, 1.0))
                    : 1.0;
                var interiorRatio = double.IsFinite(distToWaterKm)
                    ? SmoothStep(Math.Clamp((distToWaterKm - 120.0) / 880.0, 0.0, 1.0))
                    : 1.0;

                var thickKm = sedBasins.GetSedimentThicknessKm(x, y);
                var gentleRelief = (noise.Fbm(x, y, 480.0, salt: 0x7211, octaves: 2) - 0.5) * 65.0;
                var ridge = mountainFields.RidgeContinuity[idx];
                var foothill = mountainFields.FoothillInfluence[idx];
                var mountainQuiet = 1.0 - SmoothStep(Math.Clamp((ridge - 0.22) / 0.36, 0.0, 1.0));
                var shoulderQuiet = 1.0 - SmoothStep(Math.Clamp((extensionalFields.RiftShoulderIntensity[idx] - 0.30) / 0.38, 0.0, 1.0));
                var quietFactor = Math.Min(mountainQuiet, shoulderQuiet);

                switch (kind)
                {
                    case SedimentaryBasinKind.PassiveMargin:
                        {
                            // Smooth coastal plain sloping gently seaward (20..190 m).
                            var target = Math.Clamp(22.0 + coastRatio * 155.0 + gentleRelief * 0.45 * coastRatio, 18.0, 210.0);
                            targetElevationMeters[idx] = target;
                            flattenWeight[idx] = Math.Clamp(combined * (0.28 + 0.26 * Math.Clamp(thickKm / 5.5, 0.0, 1.0)) * quietFactor, 0.0, 0.54);
                            break;
                        }
                    case SedimentaryBasinKind.Foreland:
                        {
                            // Low flat foreland trough (100..350 m) rising gently to alluvial piedmont aprons (350..540 m) along mountain toes.
                            var piedmontRise = Math.Clamp(foothill, 0.0, 1.0) * 215.0;
                            var target = Math.Clamp(105.0 + interiorRatio * 205.0 + piedmontRise + gentleRelief * 0.65, 65.0, 560.0);
                            var foothillDamp = 1.0 - SmoothStep(Math.Clamp((foothill - 0.48) / 0.42, 0.0, 1.0)) * 0.58;
                            targetElevationMeters[idx] = target;
                            flattenWeight[idx] = Math.Clamp(combined * (0.30 + 0.28 * Math.Clamp(thickKm / 6.0, 0.0, 1.0)) * quietFactor * foothillDamp, 0.0, 0.56);
                            break;
                        }
                    case SedimentaryBasinKind.IntracratonicSag:
                        {
                            // Broad flat cratonic depression (95..320 m), clearly lower and smoother than surrounding shields/platforms.
                            var thickPull = Math.Clamp(thickKm * 18.0, 0.0, 75.0);
                            var target = Math.Clamp(155.0 + interiorRatio * 175.0 - thickPull + gentleRelief * 0.55, 75.0, 340.0);
                            targetElevationMeters[idx] = target;
                            flattenWeight[idx] = Math.Clamp(combined * (0.36 + 0.28 * Math.Clamp(thickKm / 4.2, 0.0, 1.0)) * quietFactor, 0.0, 0.64);
                            break;
                        }
                    case SedimentaryBasinKind.Aulacogen:
                        {
                            // Broad shallow continental river corridor (85..245 m, tapering smoothly toward coast).
                            var target = Math.Clamp(Lerp(34.0, 115.0 + interiorRatio * 125.0, coastRatio) + gentleRelief * 0.40, 28.0, 255.0);
                            targetElevationMeters[idx] = target;
                            flattenWeight[idx] = Math.Clamp(combined * 0.46 * quietFactor, 0.0, 0.52);
                            break;
                        }
                    case SedimentaryBasinKind.BackArc:
                        {
                            var target = Math.Clamp(Lerp(35.0, 110.0 + interiorRatio * 145.0, coastRatio) + gentleRelief * 0.45, 28.0, 270.0);
                            targetElevationMeters[idx] = target;
                            flattenWeight[idx] = Math.Clamp(combined * 0.40 * quietFactor, 0.0, 0.48);
                            break;
                        }
                    case SedimentaryBasinKind.RiftGraben:
                        {
                            // Active rift graben floors keep their extensional depth; TargetElevationMeters stays NaN so
                            // ElevationComposer performs local valley-floor smoothing without lifting deep grabens up.
                            targetElevationMeters[idx] = double.NaN;
                            flattenWeight[idx] = Math.Clamp(combined * 0.45 * shoulderQuiet, 0.0, 0.50);
                            break;
                        }
                    case SedimentaryBasinKind.Intermontane:
                        {
                            // Elevated intermontane basins keep TargetElevationMeters = NaN so ElevationComposer computes
                            // a high local mountain-floor target (~500..2800 m) from surrounding fold-belt topography!
                            targetElevationMeters[idx] = double.NaN;
                            flattenWeight[idx] = Math.Clamp(combined * (0.44 + 0.24 * Math.Clamp(thickKm / 3.2, 0.0, 1.0)), 0.0, 0.68);
                            break;
                        }
                    default:
                        {
                            // Feathered basin margin outside exact basin polygon: gentle transition leveling.
                            var target = Math.Clamp(110.0 + interiorRatio * 210.0 + gentleRelief * 0.50, 45.0, 360.0);
                            targetElevationMeters[idx] = target;
                            flattenWeight[idx] = Math.Clamp(combined * 0.22 * quietFactor, 0.0, 0.24);
                            break;
                        }
                }
            }
        }

        return new BasinFields(
            basinInfluence,
            flattenWeight,
            targetElevationMeters,
            dominantKind,
            HasAuthoritativeBasins: true);
    }

    private static BasinFields BuildFallback(
        ElevationInput context,
        TectonicFields tectonicFields,
        MountainFields mountainFields,
        bool[] isLandLike,
        double meanCellKm,
        double extentKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var noise = context.Noise3D;

        var raw = new double[length];
        var landWeight = new double[length];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                landWeight[idx] = 1.0;
                var quietRelief = 1.0 - Math.Clamp(mountainFields.RidgeContinuity[idx] * 0.85 + mountainFields.FoothillInfluence[idx] * 0.35, 0.0, 1.0);
                var distKm = context.DistanceToWaterKm[idx];
                var interior = double.IsFinite(distKm)
                    ? SmoothStep(Math.Clamp((distKm - 150.0) / 750.0, 0.0, 1.0))
                    : 1.0;

                var broadNoise = noise.Fbm(x, y, 1200.0, salt: 0x7101, octaves: 3);
                var tectonicBasin =
                    tectonicFields.Subsidence[idx] * 0.52 +
                    tectonicFields.SedimentSupply[idx] * 0.28 +
                    tectonicFields.PassiveMask[idx] * 0.26 +
                    tectonicFields.RiftGraben[idx] * 0.34;
                var broadBasin = Math.Max(0.0, broadNoise - 0.38) * interior * 0.72;
                raw[idx] = Math.Clamp((tectonicBasin + broadBasin) * quietRelief, 0.0, 1.0);
            }
        }

        var sigmaKm = ClampPhysicalKm(125.0, meanCellKm * 0.90, extentKm * 0.05);
        var smoothWeight = metrics.SmoothFieldPhysicalKm(landWeight, sigmaKm, passes: 2);
        var smoothRaw = metrics.SmoothFieldPhysicalKm(raw, sigmaKm, passes: 2);

        var basinInfluence = new double[length];
        var flattenWeight = new double[length];
        var targetElevationMeters = new double[length];
        Array.Fill(targetElevationMeters, double.NaN);
        var dominantKind = new byte[length];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                var val = smoothWeight[idx] > 1e-6 ? smoothRaw[idx] / smoothWeight[idx] : raw[idx];
                var normalized = SmoothStep(Math.Clamp((val - 0.04) / 0.72, 0.0, 1.0));
                basinInfluence[idx] = normalized;

                if (normalized <= 0.04)
                    continue;

                var distKm = context.DistanceToWaterKm[idx];
                var interior = double.IsFinite(distKm)
                    ? SmoothStep(Math.Clamp((distKm - 120.0) / 880.0, 0.0, 1.0))
                    : 1.0;
                var quiet = 1.0 - SmoothStep(Math.Clamp((mountainFields.RidgeContinuity[idx] - 0.25) / 0.38, 0.0, 1.0));
                targetElevationMeters[idx] = 140.0 + interior * 230.0;
                flattenWeight[idx] = normalized * (0.18 + interior * 0.24) * quiet;
            }
        }

        return new BasinFields(
            basinInfluence,
            flattenWeight,
            targetElevationMeters,
            dominantKind,
            HasAuthoritativeBasins: false);
    }

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }
}
