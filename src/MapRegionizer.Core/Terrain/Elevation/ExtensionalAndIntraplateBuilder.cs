using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using static MapRegionizer.Core.Terrain.ElevationNoise;

namespace MapRegionizer.Core.Terrain;

internal sealed record ExtensionalAndIntraplateFields(
    double[] ReliefMeters,
    double[] StructuralRoughness,
    double[] EscarpmentProtection,
    double[] RiftShoulderIntensity,
    double[] RiftGrabenIntensity);

/// <summary>
/// Builds resolution-independent continental extensional and intraplate relief in physical kilometers:
/// <list type="bullet">
/// <item><description>Active <see cref="RiftProvinceKind.ContinentalRift"/> systems: broad asthenospheric thermal swell, high asymmetric flexural footwall shoulders (steep inner border-fault scarp + gentle outer dip slope), and deep en-echelon graben valleys.</description></item>
/// <item><description><see cref="RiftProvinceKind.DiffuseExtension"/> (Basin &amp; Range style): thermally uplifted extended plateau sculpted into strike-aligned horst ranges and intermontane graben valleys.</description></item>
/// <item><description>Continental <see cref="RiftProvinceKind.BackArcExtension"/> depressions and buried ancient <see cref="RiftProvinceKind.Aulacogen"/> river troughs.</description></item>
/// <item><description>Exposed <see cref="TectonicProvinceKind.CratonShield"/> crystalline hummocky micro-relief and resistant Archean <see cref="GreenstoneBeltTrace"/> bedrock ridges.</description></item>
/// <item><description>Active continental <see cref="MantlePlumeTrack"/> volcanic edifices and perimeter escarpment protection for stepped flood-basalt LIP plateaus.</description></item>
/// </list>
/// </summary>
internal sealed class ExtensionalAndIntraplateBuilder
{
    public ExtensionalAndIntraplateFields Build(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        OrogenReliefFields orogenRelief)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(isostaticFields);
        ArgumentNullException.ThrowIfNull(orogenRelief);

        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;

        var reliefMeters = new double[length];
        var structuralRoughness = new double[length];
        var escarpmentProtection = new double[length];
        var riftShoulderIntensity = new double[length];
        var riftGrabenIntensity = new double[length];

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

        // 1. Extensional rifts (ContinentalRift, DiffuseExtension, continental BackArcExtension, Aulacogen).
        var riftScale = Math.Clamp(context.Options.RiftInfluence / 0.5, 0.0, 2.5);
        if (riftScale > 0.0)
        {
            ApplyExtensionalProvinces(
                context,
                isostaticFields,
                orogenRelief,
                isLandLike,
                riftScale,
                reliefMeters,
                structuralRoughness,
                escarpmentProtection,
                riftShoulderIntensity,
                riftGrabenIntensity);
        }

        // 2. Exposed crystalline shield rolling upland micro-sculpting & resistant Archean greenstone ridges.
        ApplyShieldAndGreenstoneSculpting(
            context,
            orogenRelief,
            isLandLike,
            reliefMeters,
            structuralRoughness,
            escarpmentProtection);

        // 3. Crisp active continental mantle-plume volcanic edifices & flood-basalt LIP escarpment protection.
        var volcanismScale = Math.Clamp(context.Options.VolcanismInfluence / 0.6, 0.0, 2.2);
        if (volcanismScale > 0.0)
        {
            ApplyActiveContinentalPlumeEdifices(
                context,
                isLandLike,
                volcanismScale,
                reliefMeters,
                structuralRoughness,
                escarpmentProtection);
        }

        ApplyLipEscarpmentProtection(isostaticFields, isLandLike, escarpmentProtection);

        return new ExtensionalAndIntraplateFields(
            reliefMeters,
            structuralRoughness,
            escarpmentProtection,
            riftShoulderIntensity,
            riftGrabenIntensity);
    }

    private static void ApplyExtensionalProvinces(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        OrogenReliefFields orogenRelief,
        bool[] isLandLike,
        double riftScale,
        double[] reliefMeters,
        double[] structuralRoughness,
        double[] escarpmentProtection,
        double[] riftShoulderIntensity,
        double[] riftGrabenIntensity)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;
        var meanCellKm = metrics.MeanCellKm;
        var extentKm = metrics.CharacteristicExtentKm;

        var provinces = context.RiftProvinces.Provinces;
        if (provinces.Count == 0)
        {
            ApplyRasterRiftFallback(
                context,
                isostaticFields,
                orogenRelief,
                isLandLike,
                riftScale,
                reliefMeters,
                structuralRoughness,
                escarpmentProtection,
                riftShoulderIntensity,
                riftGrabenIntensity);
            return;
        }

        // Accumulate per-mechanism envelopes across provinces/segments so en-echelon overlaps never double-stack.
        var thermalSwellMeters = new double[length];
        var shoulderMeters = new double[length];
        var grabenDropMeters = new double[length];
        var diffuseHorstPos = new double[length];
        var diffuseHorstNeg = new double[length];
        var aulacogenDropMeters = new double[length];

        var hasAulacogenProvince = false;

        foreach (var province in provinces)
        {
            if (province.Kind == RiftProvinceKind.Aulacogen)
                hasAulacogenProvince = true;

            var segments = ResolveProvinceSegments(province, metrics, topology);
            if (segments.Count == 0)
                continue;

            var activity = Math.Clamp(province.Activity, 0.18, 1.30);
            var saltBase = unchecked(province.Id * 6133 ^ ((int)province.Kind * 977) ^ 0x4E21);
            var swellSalt = unchecked(saltBase ^ 0x101);
            var shoulderSalt = unchecked(saltBase ^ 0x207);
            var diffuseSalt = unchecked(saltBase ^ 0x313);

            for (var segIdx = 0; segIdx < segments.Count; segIdx++)
            {
                var seg = segments[segIdx];
                if ((uint)seg.Center.X >= (uint)width || (uint)seg.Center.Y >= (uint)height)
                    continue;

                var centerRow = rows[seg.Center.Y];
                var localStepKm = Math.Max(1e-3, Math.Sqrt(centerRow.AreaKm2));
                var halfLengthKm = Math.Max(meanCellKm * 1.15, seg.Length * localStepKm * 0.54);
                var halfWidthKm = Math.Max(meanCellKm * 1.05, seg.Width * localStepKm);
                var segStrength = Math.Clamp(seg.Strength, 0.15, 1.30);
                var failedArmScale = seg.IsFailedArm ? 0.56 : 1.0;

                var dir = Normalize(seg.Direction);
                var normal = new GridVector(-dir.Y, dir.X);
                // Alternate master border-fault polarity across en-echelon segments (East African Rift half-graben style).
                var masterSideSign = ((province.Id + segIdx) & 1) == 0 ? 1.0 : -1.0;

                double swellHalfWidthKm;
                double swellHalfLengthKm;
                double outerShoulderEndKm;
                double grabenHalfWidthKm;
                double shoulderPeakKm;

                switch (province.Kind)
                {
                    case RiftProvinceKind.ContinentalRift:
                        swellHalfWidthKm = ClampPhysicalKm(365.0 + activity * 185.0, halfWidthKm * 2.2, extentKm * 0.14);
                        swellHalfLengthKm = Math.Max(halfLengthKm * 1.45, swellHalfWidthKm * 1.15);
                        grabenHalfWidthKm = Math.Max(meanCellKm * 0.85, halfWidthKm * 0.50);
                        shoulderPeakKm = Math.Max(grabenHalfWidthKm * 1.65, halfWidthKm * 0.90);
                        outerShoulderEndKm = shoulderPeakKm + Math.Max(halfWidthKm * 1.50, meanCellKm * 1.55);
                        break;
                    case RiftProvinceKind.DiffuseExtension:
                        swellHalfWidthKm = ClampPhysicalKm(295.0 + activity * 150.0, halfWidthKm * 1.85, extentKm * 0.12);
                        swellHalfLengthKm = Math.Max(halfLengthKm * 1.35, swellHalfWidthKm * 1.10);
                        grabenHalfWidthKm = Math.Max(meanCellKm * 0.85, halfWidthKm * 0.44);
                        shoulderPeakKm = Math.Max(grabenHalfWidthKm * 1.65, halfWidthKm * 0.92);
                        outerShoulderEndKm = shoulderPeakKm + Math.Max(halfWidthKm * 1.25, meanCellKm * 1.35);
                        break;
                    case RiftProvinceKind.BackArcExtension:
                        swellHalfWidthKm = halfWidthKm * 1.45;
                        swellHalfLengthKm = Math.Max(halfLengthKm * 1.20, swellHalfWidthKm);
                        grabenHalfWidthKm = Math.Max(meanCellKm * 0.85, halfWidthKm * 0.58);
                        shoulderPeakKm = halfWidthKm * 0.96;
                        outerShoulderEndKm = shoulderPeakKm + Math.Max(halfWidthKm * 0.85, meanCellKm * 1.10);
                        break;
                    default: // Aulacogen
                        swellHalfWidthKm = halfWidthKm * 1.30;
                        swellHalfLengthKm = Math.Max(halfLengthKm * 1.15, swellHalfWidthKm);
                        grabenHalfWidthKm = Math.Max(meanCellKm * 0.95, halfWidthKm * 0.78);
                        shoulderPeakKm = halfWidthKm * 1.05;
                        outerShoulderEndKm = shoulderPeakKm + Math.Max(halfWidthKm * 0.75, meanCellKm * 1.0);
                        break;
                }

                var maxReachKm = Math.Max(
                    Math.Max(swellHalfLengthKm, swellHalfWidthKm),
                    Math.Max(halfLengthKm * 1.12, outerShoulderEndKm));

                var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 3));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    var probeY = seg.Center.Y + dy;
                    if ((uint)probeY >= (uint)height)
                        continue;

                    var rowMetric = rows[probeY];
                    var avgStepX = 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                    var avgStepY = 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                    var dyKm = dy * avgStepY;
                    var rowRadiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(meanCellKm * 0.25, avgStepX)), 1, Math.Max(2, width / 3));

                    for (var dx = -rowRadiusX; dx <= rowRadiusX; dx++)
                    {
                        if (!topology.TryResolve(seg.Center, dx, dy, out var point))
                            continue;

                        var idx = point.Y * width + point.X;
                        if (!isLandLike[idx])
                            continue;

                        var dxKm = dx * avgStepX;

                        var alongKm = dxKm * dir.X + dyKm * dir.Y;
                        var acrossKm = dxKm * normal.X + dyKm * normal.Y;
                        var absAlong = Math.Abs(alongKm);
                        var absAcross = Math.Abs(acrossKm);

                        // Smooth elliptical broad thermal swell envelope.
                        var swellNorm = Math.Sqrt(
                            (alongKm / swellHalfLengthKm) * (alongKm / swellHalfLengthKm) +
                            (acrossKm / swellHalfWidthKm) * (acrossKm / swellHalfWidthKm));
                        var axial = SmoothFalloff(absAlong / (halfLengthKm * 1.08));

                        if (swellNorm >= 1.0 && (axial <= 0.0 || absAcross > outerShoulderEndKm))
                            continue;

                        var x = point.X;
                        var y = point.Y;

                        switch (province.Kind)
                        {
                            case RiftProvinceKind.ContinentalRift:
                                {
                                    // 1. Broad asthenospheric thermal swell (+300..+650 m).
                                    if (swellNorm < 1.0)
                                    {
                                        var swellBell = Math.Pow(SmoothStep(1.0 - swellNorm), 1.28);
                                        var swellBase = (310.0 + 315.0 * activity) * failedArmScale * swellBell;
                                        if (swellBase * 1.17 > thermalSwellMeters[idx])
                                        {
                                            var swellMod = 0.80 + noise.Fbm(x, y, 560.0, swellSalt, octaves: 2) * 0.36;
                                            var swell = swellBase * swellMod;
                                            if (swell > thermalSwellMeters[idx])
                                                thermalSwellMeters[idx] = swell;
                                        }
                                    }

                                    if (axial > 0.0)
                                    {
                                        // 2. Deep flat-floored en-echelon graben trough (-550..-1180 m relative to swell).
                                        if (absAcross < grabenHalfWidthKm * 1.12)
                                        {
                                            var uGraben = absAcross / grabenHalfWidthKm;
                                            var flatFloor = uGraben < 1.0
                                                ? SmoothStep(1.0 - Math.Pow(uGraben, 1.75))
                                                : 0.0;
                                            var grabenVal = flatFloor * axial * segStrength * failedArmScale;
                                            if (grabenVal > riftGrabenIntensity[idx])
                                                riftGrabenIntensity[idx] = Math.Clamp(grabenVal, 0.0, 1.0);

                                            var dropBase = (640.0 + 540.0 * Math.Min(1.2, segStrength)) * flatFloor * axial * failedArmScale;
                                            if (dropBase * 1.11 > grabenDropMeters[idx])
                                            {
                                                var floorVar = 0.86 + noise.Fbm(x, y, 220.0, unchecked(saltBase ^ 0x419), octaves: 2) * 0.24;
                                                var drop = dropBase * floorVar;
                                                if (drop > grabenDropMeters[idx])
                                                    grabenDropMeters[idx] = drop;
                                            }
                                        }

                                        // 3. High asymmetric border-fault shoulders (+650..+1550 m above plain with swell).
                                        var innerFootKm = grabenHalfWidthKm * 0.70;
                                        if (absAcross > innerFootKm && absAcross < outerShoulderEndKm)
                                        {
                                            double crossProfile;
                                            if (absAcross <= shoulderPeakKm)
                                            {
                                                // Steep inner fault scarp rising abruptly out of the graben floor.
                                                var tRise = Math.Clamp((absAcross - innerFootKm) / Math.Max(1.0, shoulderPeakKm - innerFootKm), 0.0, 1.0);
                                                crossProfile = Math.Pow(SmoothStep(tRise), 0.74);
                                            }
                                            else
                                            {
                                                // Long gentle flexural outer dip slope away from the rift rim.
                                                var tFall = Math.Clamp((absAcross - shoulderPeakKm) / Math.Max(1.0, outerShoulderEndKm - shoulderPeakKm), 0.0, 1.0);
                                                crossProfile = Math.Pow(SmoothStep(1.0 - tFall), 1.45);
                                            }

                                            var polarityBoost = (acrossKm * masterSideSign >= 0.0) ? 1.14 : 0.74;
                                            var intensity = Math.Clamp(crossProfile * axial * Math.Min(1.15, segStrength) * failedArmScale, 0.0, 1.0);
                                            if (intensity > riftShoulderIntensity[idx])
                                                riftShoulderIntensity[idx] = intensity;

                                            // Protect steep inner scarp and crest from erosion smoothing.
                                            var scarpProtect = Math.Clamp(crossProfile * axial * 0.82 * failedArmScale, 0.0, 0.84);
                                            if (scarpProtect > escarpmentProtection[idx])
                                                escarpmentProtection[idx] = scarpProtect;

                                            var shoulderBase = (560.0 + 480.0 * Math.Min(1.25, segStrength)) * polarityBoost * failedArmScale * crossProfile * axial;
                                            var maxPossibleRough = crossProfile * axial * 0.46 * failedArmScale;
                                            if (shoulderBase * 1.17 > shoulderMeters[idx] || maxPossibleRough > structuralRoughness[idx])
                                            {
                                                var ridgeTex = noise.DomainWarpedRidged(x, y, 250.0, 180.0, 55.0, shoulderSalt, octaves: 3, sharpness: 1.55);
                                                var shoulderLift = shoulderBase * (0.68 + ridgeTex * 0.48);
                                                if (shoulderLift > shoulderMeters[idx])
                                                    shoulderMeters[idx] = shoulderLift;

                                                var rough = Math.Clamp(crossProfile * axial * (0.24 + ridgeTex * 0.22) * failedArmScale, 0.0, 0.46);
                                                if (rough > structuralRoughness[idx])
                                                    structuralRoughness[idx] = rough;
                                            }
                                        }
                                    }

                                    break;
                                }

                            case RiftProvinceKind.DiffuseExtension:
                                {
                                    // Basin & Range style: thermally buoyant uplifted plateau + sub-parallel horsts & grabens.
                                    if (swellNorm < 1.0)
                                    {
                                        var swellBell = Math.Pow(SmoothStep(1.0 - swellNorm), 1.22);
                                        var swellBase = (255.0 + 270.0 * activity) * failedArmScale * swellBell;
                                        if (swellBase * 1.17 > thermalSwellMeters[idx])
                                        {
                                            var swellMod = 0.82 + noise.Fbm(x, y, 520.0, swellSalt, octaves: 2) * 0.34;
                                            var plateauSwell = swellBase * swellMod;
                                            if (plateauSwell > thermalSwellMeters[idx])
                                                thermalSwellMeters[idx] = plateauSwell;
                                        }
                                    }

                                    if (axial > 0.0)
                                    {
                                        // Central graben axis (suppresses horsts inside the active axial trough so rift valleys stay deep).
                                        var centralGrabenProf = 0.0;
                                        if (absAcross < grabenHalfWidthKm)
                                        {
                                            var uG = absAcross / grabenHalfWidthKm;
                                            centralGrabenProf = SmoothStep(1.0 - uG * uG);
                                            var drop = (355.0 + 305.0 * segStrength) * centralGrabenProf * axial * failedArmScale;
                                            if (drop > grabenDropMeters[idx])
                                                grabenDropMeters[idx] = drop;
                                            var gInt = Math.Clamp(centralGrabenProf * axial * segStrength * 0.76 * failedArmScale, 0.0, 1.0);
                                            if (gInt > riftGrabenIntensity[idx])
                                                riftGrabenIntensity[idx] = gInt;
                                        }

                                        var beltMask = SmoothFalloff(absAcross / (outerShoulderEndKm * 0.96)) * axial;
                                        if (beltMask > 0.01)
                                        {
                                            var maxHorst = 1.12 * (310.0 + 290.0 * segStrength) * beltMask * failedArmScale;
                                            var maxValley = (185.0 + 170.0 * segStrength) * beltMask * failedArmScale;
                                            if (maxHorst > diffuseHorstPos[idx] || maxValley > diffuseHorstNeg[idx])
                                            {
                                                // Elongated strike-parallel fault-block horsts and flat intermontane grabens.
                                                var strikeWaveKm = ClampPhysicalKm(330.0, meanCellKm * 2.8, 520.0);
                                                var crossWaveKm = ClampPhysicalKm(125.0, meanCellKm * 1.9, 210.0);
                                                var fabric = noise.AnisotropicFoldFabric(
                                                    alongKm,
                                                    acrossKm,
                                                    strikeWaveKm,
                                                    crossWaveKm,
                                                    diffuseSalt,
                                                    octaves: 2,
                                                    sharpness: 1.38);
                                                var signedBlock = (fabric - 0.46) * 2.0; // [-0.92..+1.08]
                                                if (signedBlock > 0.0)
                                                {
                                                    var grabenClear = 1.0 - centralGrabenProf * 0.85;
                                                    var horst = Math.Pow(Math.Clamp(signedBlock, 0.0, 1.1), 1.15) * (310.0 + 290.0 * segStrength) * beltMask * failedArmScale * grabenClear;
                                                    if (horst > diffuseHorstPos[idx])
                                                        diffuseHorstPos[idx] = horst;
                                                    var protect = Math.Clamp(signedBlock * beltMask * grabenClear * 0.62, 0.0, 0.65);
                                                    if (protect > escarpmentProtection[idx])
                                                        escarpmentProtection[idx] = protect;
                                                    var rough = Math.Clamp(signedBlock * beltMask * grabenClear * 0.34, 0.0, 0.36);
                                                    if (rough > structuralRoughness[idx])
                                                        structuralRoughness[idx] = rough;
                                                }
                                                else
                                                {
                                                    var valley = Math.Clamp(-signedBlock, 0.0, 1.0) * (185.0 + 170.0 * segStrength) * beltMask * failedArmScale;
                                                    if (valley > diffuseHorstNeg[idx])
                                                        diffuseHorstNeg[idx] = valley;
                                                }
                                            }
                                        }

                                        var innerFootKm = grabenHalfWidthKm * 0.80;
                                        if (absAcross > innerFootKm && absAcross < outerShoulderEndKm)
                                        {
                                            var crossProfile = absAcross <= shoulderPeakKm
                                                ? SmoothStep(Math.Clamp((absAcross - innerFootKm) / Math.Max(1.0, shoulderPeakKm - innerFootKm), 0.0, 1.0))
                                                : Math.Pow(SmoothStep(Math.Clamp(1.0 - (absAcross - shoulderPeakKm) / Math.Max(1.0, outerShoulderEndKm - shoulderPeakKm), 0.0, 1.0)), 1.35);
                                            var sInt = Math.Clamp(crossProfile * axial * segStrength * 0.68 * failedArmScale, 0.0, 1.0);
                                            if (sInt > riftShoulderIntensity[idx])
                                                riftShoulderIntensity[idx] = sInt;

                                            var shoulderBase = (290.0 + 265.0 * segStrength) * crossProfile * axial * failedArmScale;
                                            if (shoulderBase * 1.17 > shoulderMeters[idx])
                                            {
                                                var ridgeTex = noise.Fbm(x, y, 260.0, shoulderSalt, octaves: 2);
                                                var lift = shoulderBase * (0.74 + ridgeTex * 0.42);
                                                if (lift > shoulderMeters[idx])
                                                    shoulderMeters[idx] = lift;
                                            }
                                        }
                                    }

                                    break;
                                }

                            case RiftProvinceKind.BackArcExtension:
                                {
                                    // Continental back-arc depression (Pannonian / Taupo style): gentle graben trough + subtle rims.
                                    if (axial > 0.0 && absAcross < grabenHalfWidthKm * 1.15)
                                    {
                                        var trough = SmoothFalloff(absAcross / grabenHalfWidthKm);
                                        var drop = (165.0 + 185.0 * segStrength) * trough * axial * failedArmScale;
                                        if (drop > grabenDropMeters[idx])
                                            grabenDropMeters[idx] = drop;
                                        var gInt = Math.Clamp(trough * axial * segStrength * 0.60 * failedArmScale, 0.0, 1.0);
                                        if (gInt > riftGrabenIntensity[idx])
                                            riftGrabenIntensity[idx] = gInt;
                                    }

                                    if (axial > 0.0 && absAcross > grabenHalfWidthKm * 0.78 && absAcross < outerShoulderEndKm)
                                    {
                                        var rim = absAcross <= shoulderPeakKm
                                            ? SmoothStep((absAcross - grabenHalfWidthKm * 0.78) / Math.Max(1.0, shoulderPeakKm - grabenHalfWidthKm * 0.78))
                                            : SmoothStep(1.0 - (absAcross - shoulderPeakKm) / Math.Max(1.0, outerShoulderEndKm - shoulderPeakKm));
                                        var lift = (115.0 + 135.0 * segStrength) * rim * axial * failedArmScale;
                                        if (lift > shoulderMeters[idx])
                                            shoulderMeters[idx] = lift;
                                    }

                                    break;
                                }

                            default: // RiftProvinceKind.Aulacogen
                                {
                                    // Ancient failed continental rift arm: broad gentle river-guiding trough (-70..-200 m total).
                                    if (axial > 0.0 && absAcross < grabenHalfWidthKm * 1.35)
                                    {
                                        var trough = SmoothFalloff(absAcross / (grabenHalfWidthKm * 1.30));
                                        var agePreserve = 0.55 + 0.45 / (1.0 + Math.Max(0.0, province.Age) / 480.0);
                                        // Account for sedimentary load already subtracted in IsostaticBaseFieldBuilder on Aulacogen basins.
                                        var hasAulacogenBasin = context.SedimentaryBasins?.GetBasinKind(x, y) == SedimentaryBasinKind.Aulacogen;
                                        var baseDrop = hasAulacogenBasin ? 82.0 : 148.0;
                                        var drop = (baseDrop + 52.0 * segStrength) * agePreserve * trough * axial * failedArmScale;
                                        if (drop > aulacogenDropMeters[idx])
                                            aulacogenDropMeters[idx] = drop;
                                    }

                                    // Only younger aulacogens (< 300 Ma) retain minor eroded shoulder swells.
                                    if (province.Age < 300.0 && axial > 0.0 && absAcross > grabenHalfWidthKm * 0.82 && absAcross < outerShoulderEndKm)
                                    {
                                        var youngFactor = 1.0 - province.Age / 300.0;
                                        var rim = SmoothFalloff(Math.Abs(absAcross - shoulderPeakKm) / Math.Max(meanCellKm, halfWidthKm * 0.65));
                                        var lift = 55.0 * youngFactor * rim * axial * segStrength * failedArmScale;
                                        if (lift > shoulderMeters[idx])
                                            shoulderMeters[idx] = lift;
                                    }

                                    break;
                                }
                        }
                    }
                }
            }
        }

        // Optional fallback if TectonicHistory.Aulacogens exists without matching RiftProvince entries.
        if (!hasAulacogenProvince && context.TectonicHistory?.Aulacogens is { Count: > 0 } historyAulacogens)
        {
            StampHistoryAulacogens(context, isLandLike, historyAulacogens, aulacogenDropMeters);
        }

        // Combine envelopes cleanly on land, protecting active mountain crests and preventing coastal 1 m clamping.
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                var swell = thermalSwellMeters[idx];
                var shoulder = shoulderMeters[idx];
                var grabenDrop = grabenDropMeters[idx];
                var diffuseNet = diffuseHorstPos[idx] - diffuseHorstNeg[idx];
                var aulacogenDrop = aulacogenDropMeters[idx];

                if (swell <= 0.0 && shoulder <= 0.0 && grabenDrop <= 0.0 && Math.Abs(diffuseNet) <= 0.0 && aulacogenDrop <= 0.0)
                    continue;

                var distToWaterKm = context.DistanceToWaterKm[idx];
                var interiorFactor = double.IsFinite(distToWaterKm)
                    ? SmoothStep(Math.Clamp(distToWaterKm / 155.0, 0.0, 1.0))
                    : 1.0;
                var coastScale = 0.42 + 0.58 * interiorFactor;

                // Attenuate extensional signatures gently where a major active Alpine orogen spine dominates.
                var ridge = orogenRelief.RidgeContinuity[idx];
                var orogenGuard = 1.0 - SmoothStep(Math.Clamp((ridge - 0.48) / 0.40, 0.0, 1.0)) * 0.68;

                // Keep continuous graben valleys open where adjacent en-echelon segments overlap shoulders.
                var grabenCut = SmoothStep(Math.Clamp((riftGrabenIntensity[idx] - 0.24) / 0.44, 0.0, 1.0));
                var effectiveShoulder = shoulder * (1.0 - grabenCut * 0.80);

                var scaledSwell = swell * coastScale * orogenGuard * riftScale;
                var scaledShoulder = effectiveShoulder * (0.50 + 0.50 * interiorFactor) * orogenGuard * riftScale;
                var scaledDiffuse = diffuseNet * coastScale * orogenGuard * riftScale;
                var scaledGrabenDrop = grabenDrop * (0.48 + 0.52 * interiorFactor) * orogenGuard * riftScale;
                var scaledAulacogenDrop = aulacogenDrop * (0.32 + 0.68 * interiorFactor) * orogenGuard * Math.Min(1.5, riftScale);

                // Keep active graben/aulacogen valleys naturally depressed above coastal sea floor without hammering into 1 m Beach.
                var baseBeforeDrop = isostaticFields.BaseElevation[idx] + scaledSwell + scaledShoulder + Math.Max(0.0, scaledDiffuse);
                var safeFloor = Lerp(18.0, 58.0, interiorFactor);
                var maxAllowedDrop = Math.Max(0.0, baseBeforeDrop - safeFloor);
                var totalDrop = Math.Min(maxAllowedDrop, scaledGrabenDrop + scaledAulacogenDrop + Math.Max(0.0, -scaledDiffuse));

                var netRift = scaledSwell + scaledShoulder + Math.Max(0.0, scaledDiffuse) - totalDrop;
                reliefMeters[idx] += netRift;

                // Scale roughness/protection consistently with RiftInfluence & coastal/orogen guards.
                var guardFactor = Math.Clamp(coastScale * orogenGuard * Math.Min(1.25, riftScale), 0.0, 1.25);
                structuralRoughness[idx] = Math.Clamp(structuralRoughness[idx] * guardFactor, 0.0, 0.60);
                escarpmentProtection[idx] = Math.Clamp(escarpmentProtection[idx] * guardFactor, 0.0, 0.85);
            }
        }
    }

    private static void ApplyRasterRiftFallback(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        OrogenReliefFields orogenRelief,
        bool[] isLandLike,
        double riftScale,
        double[] reliefMeters,
        double[] structuralRoughness,
        double[] escarpmentProtection,
        double[] riftShoulderIntensity,
        double[] riftGrabenIntensity)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                var graben = Math.Clamp(context.RiftProvinces.GetGrabenMask(x, y), 0.0, 1.5);
                var shoulder = Math.Clamp(context.RiftProvinces.GetShoulderUpliftMask(x, y), 0.0, 1.5);
                var heat = Math.Clamp(context.RiftProvinces.GetHeatFlowMask(x, y), 0.0, 1.5);
                if (graben <= 0.01 && shoulder <= 0.01 && heat <= 0.01)
                    continue;

                var distToWaterKm = context.DistanceToWaterKm[idx];
                var interiorFactor = double.IsFinite(distToWaterKm)
                    ? SmoothStep(Math.Clamp(distToWaterKm / 155.0, 0.0, 1.0))
                    : 1.0;
                var orogenGuard = 1.0 - SmoothStep(Math.Clamp((orogenRelief.RidgeContinuity[idx] - 0.48) / 0.40, 0.0, 1.0)) * 0.65;

                var swell = heat * 360.0 * (0.45 + 0.55 * interiorFactor) * orogenGuard * riftScale;
                var shoulderLift = shoulder * 780.0 * (1.0 - Math.Clamp(graben * 0.75, 0.0, 0.80)) * (0.50 + 0.50 * interiorFactor) * orogenGuard * riftScale;
                var grabenDrop = graben * 720.0 * (0.48 + 0.52 * interiorFactor) * orogenGuard * riftScale;

                var safeFloor = Lerp(18.0, 58.0, interiorFactor);
                var maxAllowedDrop = Math.Max(0.0, isostaticFields.BaseElevation[idx] + swell + shoulderLift - safeFloor);
                reliefMeters[idx] += swell + shoulderLift - Math.Min(maxAllowedDrop, grabenDrop);

                riftShoulderIntensity[idx] = Math.Clamp(shoulder, 0.0, 1.0);
                riftGrabenIntensity[idx] = Math.Clamp(graben, 0.0, 1.0);
                structuralRoughness[idx] = Math.Clamp(shoulder * 0.30, 0.0, 0.45);
                escarpmentProtection[idx] = Math.Clamp(shoulder * 0.70, 0.0, 0.80);
            }
        }
    }

    private static void StampHistoryAulacogens(
        ElevationInput context,
        bool[] isLandLike,
        IReadOnlyList<AncientAulacogen> aulacogens,
        double[] aulacogenDropMeters)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var meanCellKm = metrics.MeanCellKm;

        foreach (var aulacogen in aulacogens)
        {
            if (aulacogen.Points.Count == 0)
                continue;

            var halfWidthKm = ClampPhysicalKm(aulacogen.WidthKm * 1.15, meanCellKm * 1.1, 185.0);
            var agePreserve = 0.55 + 0.45 / (1.0 + Math.Max(0.0, aulacogen.AgeMa) / 480.0);
            var peakDrop = (115.0 + 75.0 * Math.Clamp(aulacogen.Intensity, 0.2, 1.2)) * agePreserve;

            foreach (var pt in aulacogen.Points)
            {
                if ((uint)pt.X >= (uint)width || (uint)pt.Y >= (uint)height)
                    continue;

                var row = rows[pt.Y];
                var radiusX = Math.Clamp((int)Math.Ceiling(halfWidthKm / Math.Max(1e-3, row.StepXKm)), 1, width / 3);
                var radiusY = Math.Clamp((int)Math.Ceiling(halfWidthKm / Math.Max(1e-3, row.StepYKm)), 1, height / 3);

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var idx = target.Y * width + target.X;
                        if (!isLandLike[idx])
                            continue;

                        var dKm = Math.Sqrt(dx * dx * row.StepXKm * row.StepXKm + dy * dy * row.StepYKm * row.StepYKm);
                        if (dKm > halfWidthKm)
                            continue;

                        var drop = peakDrop * SmoothFalloff(dKm / halfWidthKm);
                        if (drop > aulacogenDropMeters[idx])
                            aulacogenDropMeters[idx] = drop;
                    }
                }
            }
        }
    }

    private static void ApplyShieldAndGreenstoneSculpting(
        ElevationInput context,
        OrogenReliefFields orogenRelief,
        bool[] isLandLike,
        double[] reliefMeters,
        double[] structuralRoughness,
        double[] escarpmentProtection)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;
        var meanCellKm = metrics.MeanCellKm;
        var hasArchitecture = context.CrustalArchitecture is not null;

        // 1. Mesoscale crystalline shield rolling domes & glaciated/eroded bedrock hummocks.
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                var shieldExposure = hasArchitecture
                    ? Math.Clamp(context.CrustalArchitecture!.GetCratonShieldExposure(x, y), 0.0, 1.0)
                    : context.CrustFields.GetProvinceKind(x, y) == TectonicProvinceKind.CratonShield ? 0.82 : 0.0;

                if (shieldExposure < 0.42)
                    continue;

                var shieldSignal = SmoothStep(Math.Clamp((shieldExposure - 0.42) / 0.46, 0.0, 1.0));
                var orogenQuiet = 1.0 - Math.Clamp(orogenRelief.RidgeContinuity[idx] * 0.80, 0.0, 0.80);
                var distToWaterKm = context.DistanceToWaterKm[idx];
                var coastTaper = double.IsFinite(distToWaterKm)
                    ? SmoothStep(Math.Clamp(distToWaterKm / 120.0, 0.0, 1.0))
                    : 1.0;

                var bedrockRidge = noise.DomainWarpedRidged(x, y, 290.0, 210.0, 75.0, salt: 0x4D11, octaves: 3, sharpness: 1.35);
                var hummock = noise.Fbm(x, y, 175.0, salt: 0x4D19, octaves: 2);
                // Strictly positive crystalline bedrock upland sculpting avoids false blue subsidence flecks in tectonic maps.
                var sculptMeters = (bedrockRidge * 115.0 + hummock * 50.0) * shieldSignal * orogenQuiet * coastTaper;

                reliefMeters[idx] += sculptMeters;
                var shieldRough = shieldSignal * orogenQuiet * (0.09 + bedrockRidge * 0.09);
                if (shieldRough > structuralRoughness[idx])
                    structuralRoughness[idx] = Math.Clamp(shieldRough, 0.0, 0.35);
            }
        }

        // 2. Resistant Archean greenstone belt bedrock ridges exposed inside craton shields.
        var greenstoneBelts = context.TectonicHistory?.GreenstoneBelts;
        if (greenstoneBelts is not { Count: > 0 })
            return;

        var greenstoneMeters = new double[context.Length];
        var greenstoneMask = new double[context.Length];

        foreach (var belt in greenstoneBelts)
        {
            if (belt.Points.Count == 0)
                continue;

            var intensity = Math.Clamp(belt.Intensity, 0.30, 1.25);
            var halfWidthKm = ClampPhysicalKm(68.0 + intensity * 38.0, meanCellKm * 0.95, 132.0);
            var salt = unchecked(belt.Id * 4729 ^ 0x4F33);

            foreach (var pt in belt.Points)
            {
                if ((uint)pt.X >= (uint)width || (uint)pt.Y >= (uint)height)
                    continue;

                var row = rows[pt.Y];
                var radiusX = Math.Clamp((int)Math.Ceiling(halfWidthKm * 1.15 / Math.Max(1e-3, row.StepXKm)), 1, width / 4);
                var radiusY = Math.Clamp((int)Math.Ceiling(halfWidthKm * 1.15 / Math.Max(1e-3, row.StepYKm)), 1, height / 4);

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var idx = target.Y * width + target.X;
                        if (!isLandLike[idx])
                            continue;

                        // Only exposed or thinly covered shield greenstone belts form topographic bedrock ridges.
                        var exposure = hasArchitecture
                            ? context.CrustalArchitecture!.GetCratonShieldExposure(target.X, target.Y)
                            : context.CrustFields.GetProvinceKind(target.X, target.Y) == TectonicProvinceKind.CratonShield ? 0.80 : 0.0;
                        var sedKm = context.SedimentaryBasins?.GetSedimentThicknessKm(target.X, target.Y) ?? 0.0;
                        var exposureWeight = exposure >= 0.34
                            ? SmoothStep(Math.Clamp((exposure - 0.34) / 0.34, 0.0, 1.0))
                            : (context.CrustFields.GetCratonId(target.X, target.Y) > 0 && sedKm < 0.85 ? 0.45 : 0.0);
                        if (exposureWeight <= 0.02)
                            continue;

                        var dKm = Math.Sqrt(dx * dx * row.StepXKm * row.StepXKm + dy * dy * row.StepYKm * row.StepYKm);
                        if (dKm > halfWidthKm)
                            continue;

                        var profile = SmoothFalloff(dKm / halfWidthKm);
                        var maskVal = profile * exposureWeight;
                        if (maskVal > greenstoneMask[idx])
                            greenstoneMask[idx] = maskVal;

                        var baseMeters = (125.0 + 135.0 * intensity) * profile * exposureWeight;
                        if (baseMeters * 1.21 > greenstoneMeters[idx])
                        {
                            var ridgeNoise = noise.DomainWarpedRidged(target.X, target.Y, 210.0, 150.0, 45.0, salt, octaves: 3, sharpness: 1.50);
                            var meters = baseMeters * (0.64 + ridgeNoise * 0.56);
                            if (meters > greenstoneMeters[idx])
                                greenstoneMeters[idx] = meters;
                        }
                    }
                }
            }
        }

        for (var i = 0; i < context.Length; i++)
        {
            if (greenstoneMeters[i] <= 0.0)
                continue;

            var orogenQuiet = 1.0 - Math.Clamp(orogenRelief.RidgeContinuity[i] * 0.78, 0.0, 0.78);
            var distToWaterKm = context.DistanceToWaterKm[i];
            var coastTaper = double.IsFinite(distToWaterKm)
                ? SmoothStep(Math.Clamp(distToWaterKm / 100.0, 0.0, 1.0))
                : 1.0;

            reliefMeters[i] += greenstoneMeters[i] * orogenQuiet * coastTaper;
            var gMask = greenstoneMask[i] * orogenQuiet * coastTaper;
            structuralRoughness[i] = Math.Clamp(Math.Max(structuralRoughness[i], gMask * 0.18), 0.0, 0.50);
            escarpmentProtection[i] = Math.Clamp(Math.Max(escarpmentProtection[i], gMask * 0.42), 0.0, 0.85);
        }
    }

    private static void ApplyActiveContinentalPlumeEdifices(
        ElevationInput context,
        bool[] isLandLike,
        double volcanismScale,
        double[] reliefMeters,
        double[] structuralRoughness,
        double[] escarpmentProtection)
    {
        var tracks = context.TectonicHistory?.PlumeTracks;
        if (tracks is not { Count: > 0 })
            return;

        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;
        var meanCellKm = metrics.MeanCellKm;

        var coneMeters = new double[context.Length];
        var coneMask = new double[context.Length];

        foreach (var track in tracks)
        {
            var intensity = Math.Clamp(track.Intensity, 0.30, 1.35);
            var count = Math.Min(track.TrackPoints.Count, track.TrackAgesMa.Count);
            var edificesPlaced = 0;

            for (var k = 0; k < count && edificesPlaced < 2; k++)
            {
                var pt = track.TrackPoints[k];
                var ageMa = Math.Max(0.0, track.TrackAgesMa[k]);
                if (k > 0 && ageMa > 6.5)
                    break;
                if ((uint)pt.X >= (uint)width || (uint)pt.Y >= (uint)height)
                    continue;
                if (!isLandLike[pt.Y * width + pt.X])
                    continue;

                // Place a primary shield volcano / caldera at the active head (k == 0) and optionally one slightly older cone.
                if (k > 0 && metrics.DistanceKm(track.TrackPoints[0], pt) < Math.Max(meanCellKm * 1.8, 125.0))
                    continue;

                edificesPlaced++;
                var ageWeight = Math.Exp(-ageMa / 7.5);
                var radiusKm = ClampPhysicalKm(82.0 + intensity * 44.0, meanCellKm * 1.05, 148.0);
                var row = rows[pt.Y];
                var radiusX = Math.Clamp((int)Math.Ceiling(radiusKm * 1.2 / Math.Max(1e-3, row.StepXKm)), 1, width / 4);
                var radiusY = Math.Clamp((int)Math.Ceiling(radiusKm * 1.2 / Math.Max(1e-3, row.StepYKm)), 1, height / 4);
                var salt = unchecked(track.Id * 5297 ^ (k * 313) ^ 0x511B);

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var idx = target.Y * width + target.X;
                        if (!isLandLike[idx])
                            continue;

                        var dKm = Math.Sqrt(dx * dx * row.StepXKm * row.StepXKm + dy * dy * row.StepYKm * row.StepYKm);
                        var shapeNoise = noise.Fbm(target.X, target.Y, Math.Max(meanCellKm * 2.0, 140.0), salt, octaves: 2);
                        var localRadiusKm = radiusKm * (0.78 + shapeNoise * 0.42);
                        if (dKm > localRadiusKm)
                            continue;

                        var u = dKm / localRadiusKm;
                        var cone = Math.Pow(SmoothStep(1.0 - u), 1.48);
                        var flankRidge = noise.RidgedMultifractal(target.X, target.Y, Math.Max(meanCellKm * 2.0, 135.0), unchecked(salt ^ 0x77), octaves: 2, sharpness: 1.45);
                        var uplift = (280.0 + 380.0 * intensity) * ageWeight * cone * (0.76 + flankRidge * 0.36) * volcanismScale;
                        var maskVal = cone * ageWeight;

                        if (uplift > coneMeters[idx])
                            coneMeters[idx] = uplift;
                        if (maskVal > coneMask[idx])
                            coneMask[idx] = maskVal;
                    }
                }
            }
        }

        for (var i = 0; i < context.Length; i++)
        {
            if (coneMeters[i] <= 0.0)
                continue;

            reliefMeters[i] += coneMeters[i];
            structuralRoughness[i] = Math.Clamp(Math.Max(structuralRoughness[i], coneMask[i] * 0.28), 0.0, 0.58);
            escarpmentProtection[i] = Math.Clamp(Math.Max(escarpmentProtection[i], coneMask[i] * 0.74), 0.0, 0.85);
        }
    }

    private static void ApplyLipEscarpmentProtection(
        IsostaticBaseFields isostaticFields,
        bool[] isLandLike,
        double[] escarpmentProtection)
    {
        var lipMask = isostaticFields.LipPlateauMask;
        for (var i = 0; i < lipMask.Length; i++)
        {
            if (!isLandLike[i])
                continue;

            var m = lipMask[i];
            if (m <= 0.12 || m >= 0.86)
                continue;

            var rimFactor = 1.0 - Math.Abs(m - 0.46) / 0.40;
            var protect = Math.Clamp(rimFactor, 0.0, 1.0) * 0.56;
            if (protect > escarpmentProtection[i])
                escarpmentProtection[i] = protect;
        }
    }

    private static IReadOnlyList<RiftProvinceSegment> ResolveProvinceSegments(
        RiftProvince province,
        TerrainSpatialMetrics metrics,
        IGridTopology topology)
    {
        if (province.Segments.Count > 0)
            return province.Segments;

        // Synthesize a single segment when a synthetic test builds a RiftProvince with AxisPoints only.
        var pts = province.AxisPoints;
        if (pts.Count == 0)
            return [];

        var center = pts[pts.Count / 2];
        var first = pts[0];
        var last = pts[^1];
        var dxCells = GridTopologyMath.WrappedDeltaX(topology, last.X - first.X);
        var dyCells = last.Y - first.Y;
        var row = metrics.Rows[center.Y];
        var dxKm = dxCells * row.StepXKm;
        var dyKm = dyCells * row.StepYKm;
        var lenKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
        var dir = lenKm > 1e-6 ? new GridVector(dxKm / lenKm, dyKm / lenKm) : new GridVector(1.0, 0.0);
        var localStepKm = Math.Max(1e-3, Math.Sqrt(row.AreaKm2));
        var lenCells = Math.Max(2.0, lenKm / localStepKm);
        var widthCells = Math.Max(1.5, province.BaseWidth);

        return [new RiftProvinceSegment(center, dir, lenCells, widthCells, Math.Clamp(province.Activity, 0.2, 1.2), IsFailedArm: false)];
    }

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private static double SmoothFalloff(double normalizedDistance) =>
        SmoothStep(1.0 - Math.Clamp(normalizedDistance, 0.0, 1.0));

    private static GridVector Normalize(GridVector vector)
    {
        var length = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y);
        return length <= 1e-9 ? new GridVector(1.0, 0.0) : new GridVector(vector.X / length, vector.Y / length);
    }
}
