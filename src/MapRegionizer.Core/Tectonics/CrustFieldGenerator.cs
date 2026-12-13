using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Authoritative final synthesis of crustal, lithospheric, age, magmatic, and tectonic-province fields
/// (<see cref="CrustFieldMap"/>) executed after <see cref="PlateDomainMap"/>, <see cref="TectonicBoundaryMap"/>,
/// <see cref="TectonicHistory"/>, <see cref="OrogenProvinceMap"/>, <see cref="RiftProvinceMap"/>, and
/// <see cref="SedimentaryBasinMap"/>.
/// </summary>
internal sealed class CrustFieldGenerator
{
    private const double MaxOceanicAgeMa = 220.0;
    private const double KimberliteMinLithosphereKm = 160.0;

    public CrustFieldMap Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        TectonicHistory history,
        OrogenProvinceMap orogenProvinces,
        RiftProvinceMap riftProvinces,
        SedimentaryBasinMap sedimentaryBasins,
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
        ArgumentNullException.ThrowIfNull(sedimentaryBasins);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));

        var crust = new byte[length];
        var coastal = new byte[length];
        var oceanicAge = Fill(length, double.NaN);
        var continentalAge = Fill(length, double.NaN);
        var lastRiftingAge = Fill(length, double.NaN);
        var lastOrogenyAge = Fill(length, double.NaN);
        var lastVolcanismAge = Fill(length, double.NaN);
        var provinceKind = new byte[length];
        var crustThicknessKm = new double[length];
        var lithosphereThicknessKm = new double[length];
        var magmatismKind = new byte[length];
        var magmatismIntensity = new double[length];
        var ophioliteIntensity = new double[length];
        var cratonId = architecture.CratonIdSpan.ToArray();

        var cratonById = architecture.Cratons.ToDictionary(c => c.Id);
        var orogenById = orogenProvinces.Provinces.ToDictionary(p => p.Id);

        // Precompute physical-kilometer distance rasters to active tectonic structures.
        var morHalfWidthKm = ClampPhysicalKm(135.0, meanCellKm * 0.95, Math.Min(260.0, characteristicExtentKm * 0.08));
        var morMagmaHalfWidthKm = ClampPhysicalKm(210.0, meanCellKm * 1.15, Math.Min(360.0, characteristicExtentKm * 0.11));
        var trenchHalfWidthKm = ClampPhysicalKm(85.0, meanCellKm * 0.85, Math.Min(190.0, characteristicExtentKm * 0.06));
        var arcCrustRadiusKm = ClampPhysicalKm(95.0, meanCellKm * 0.90, Math.Min(210.0, characteristicExtentKm * 0.07));
        var arcVolcRadiusKm = ClampPhysicalKm(165.0, meanCellKm * 1.10, Math.Min(310.0, characteristicExtentKm * 0.10));
        var activeMarginBandKm = ClampPhysicalKm(
            260.0 * Math.Clamp(options.ShelfWidthFactor, 0.5, 2.0),
            meanCellKm * 1.15,
            Math.Min(480.0, characteristicExtentKm * 0.13));
        var shallowSeaWidthKm = ClampPhysicalKm(
            380.0 * Math.Clamp(options.ShelfWidthFactor, 0.5, 2.0),
            meanCellKm * 1.6,
            Math.Min(760.0, characteristicExtentKm * 0.16));
        var backArcHalfWidthKm = ClampPhysicalKm(180.0, meanCellKm * 1.0, Math.Min(340.0, characteristicExtentKm * 0.10));

        var distToMorKm = ComputeDistanceToBoundaryModesKm(
            width, height, topology, rows, boundaries,
            mode => mode == BoundaryMode.MidOceanRidge,
            maxDistanceKm: morMagmaHalfWidthKm * 1.8);

        var distToBackArcBoundaryKm = ComputeDistanceToBoundaryModesKm(
            width, height, topology, rows, boundaries,
            mode => mode == BoundaryMode.BackArcSpreading,
            maxDistanceKm: backArcHalfWidthKm * 1.6);

        var distToTrenchKm = ComputeDistanceToBoundaryModesKm(
            width, height, topology, rows, boundaries,
            mode => IsSubductionMode(mode),
            maxDistanceKm: Math.Max(activeMarginBandKm * 1.4, trenchHalfWidthKm * 2.0));

        var distToActiveMarginBoundaryKm = ComputeDistanceToBoundaryModesKm(
            width, height, topology, rows, boundaries,
            mode => IsActiveMarginBoundaryMode(mode),
            maxDistanceKm: activeMarginBandKm * 1.3);

        var (distToArcKm, arcActivityField, arcOceanicFlag) = BuildVolcanicArcFields(
            width, height, topology, rows, plateDomains, boundaries,
            maxDistanceKm: Math.Max(activeMarginBandKm, arcVolcRadiusKm * 1.4));

        // Rasterize rift province provenance (kind & youngest age), greenstone belts, plume tracks, and LIPs.
        var (riftDominantKind, riftMinAge, riftProvinceWeight) = RasterizeRiftProvenance(
            width, height, topology, rows, riftProvinces, meanCellKm);

        var (greenstoneIntensity, greenstoneAge) = RasterizeGreenstoneBelts(
            width, height, topology, rows, architecture, history, meanCellKm);

        var (plumeIntensity, plumeAge, plumeIsOceanic) = RasterizePlumeTracks(
            mask, architecture, topology, rows, history, meanCellKm);

        var (lipIntensity, lipKind, lipMagmatism, lipAge) = RasterizeLargeIgneousProvinces(
            mask, architecture, spatialContext, topology, rows, history, distToMorKm, morHalfWidthKm, meanCellKm, spatialNoiseSeed);

        // 1. Authoritative oceanic crust age from real MOR / BackArcSpreading segments (with medial-axis fallback).
        var rawOceanicAge = ComputeOceanicAgeFromRidges(
            mask, architecture, plateDomains, boundaries, spatialContext, topology, rows, spatialNoiseSeed);

        // 2. Primary CrustKind & CoastalZoneKind + OphioliteIntensity.
        var baseDomains = architecture.BaseDomainSpan;
        var distToLandKm = architecture.DistanceToLandKmSpan;
        var distToWaterKm = architecture.DistanceToWaterKmSpan;
        var isContinentalBase = new bool[length];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var isLand = mask.IsLand(new GridPoint(x, y));
                var baseDom = (BaseCrustalDomainKind)baseDomains[idx];
                var isInlandWater = !isLand && baseDom == BaseCrustalDomainKind.InlandWater;
                var continental = isLand || isInlandWater;
                isContinentalBase[idx] = continental;

                var ophiolite = Math.Clamp(orogenProvinces.GetOphioliteSuture(x, y), 0.0, 1.0);
                ophioliteIntensity[idx] = ophiolite;

                var orogenStyle = orogenProvinces.GetStyle(x, y);
                var orogenEpoch = orogenProvinces.GetEpoch(x, y);
                var orogenInfluence = orogenProvinces.GetInfluence(x, y);
                var orogenAxis = orogenProvinces.GetAxis(x, y);

                var riftGraben = riftProvinces.GetGrabenMask(x, y);
                var riftAxis = riftProvinces.GetRiftAxis(x, y);
                var riftInfluence = riftProvinces.GetRiftInfluence(x, y);
                var isActiveRiftCell = riftDominantKind[idx] is (byte)RiftProvinceKind.ContinentalRift
                    or (byte)RiftProvinceKind.DiffuseExtension
                    or (byte)RiftProvinceKind.BackArcExtension;

                var nearActiveMargin =
                    distToTrenchKm[idx] <= activeMarginBandKm ||
                    (distToArcKm[idx] <= activeMarginBandKm * 0.85 && distToWaterKm[idx] <= activeMarginBandKm) ||
                    distToActiveMarginBoundaryKm[idx] <= activeMarginBandKm * 0.65;

                var onVolcanicArc = distToArcKm[idx] <= arcCrustRadiusKm;

                if (continental)
                {
                    if (distToWaterKm[idx] <= activeMarginBandKm)
                    {
                        coastal[idx] = nearActiveMargin
                            ? (byte)CoastalZoneKind.ActiveMargin
                            : (byte)CoastalZoneKind.PassiveMargin;
                    }
                    else
                    {
                        coastal[idx] = (byte)CoastalZoneKind.None;
                    }

                    if (onVolcanicArc || (orogenStyle == OrogenStyle.SubductionArc && orogenEpoch == OrogenicEpoch.Alpine && orogenAxis >= 0.45))
                    {
                        crust[idx] = (byte)CrustKind.Arc;
                    }
                    else if ((isActiveRiftCell && (riftGraben >= 0.28 || riftAxis >= 0.36)) ||
                             (riftDominantKind[idx] == (byte)RiftProvinceKind.Aulacogen && riftGraben >= 0.46))
                    {
                        crust[idx] = (byte)CrustKind.Rift;
                    }
                    else if (ophiolite >= 0.30 || (orogenStyle == OrogenStyle.Accretionary && orogenInfluence >= 0.42))
                    {
                        crust[idx] = (byte)CrustKind.Terrane;
                    }
                    else
                    {
                        crust[idx] = (byte)CrustKind.Continental;
                    }
                }
                else if (baseDom == BaseCrustalDomainKind.ContinentalShelf)
                {
                    coastal[idx] = nearActiveMargin
                        ? (byte)CoastalZoneKind.ActiveMargin
                        : (byte)CoastalZoneKind.Shelf;

                    if (onVolcanicArc)
                        crust[idx] = (byte)CrustKind.Arc;
                    else if (isActiveRiftCell && riftGraben >= 0.40)
                        crust[idx] = (byte)CrustKind.Rift;
                    else
                        crust[idx] = (byte)CrustKind.Shelf;
                }
                else if (baseDom == BaseCrustalDomainKind.ContinentalSlope)
                {
                    coastal[idx] = nearActiveMargin
                        ? (byte)CoastalZoneKind.ActiveMargin
                        : (byte)CoastalZoneKind.Slope;

                    if (onVolcanicArc)
                    {
                        crust[idx] = (byte)CrustKind.Arc;
                    }
                    else
                    {
                        crust[idx] = (byte)CrustKind.Oceanic;
                    }
                }
                else
                {
                    // Deep oceanic floor beyond shelf and slope: ShallowSea is strictly controlled by
                    // physical DistanceToLandKm (with smooth 3D noise), NEVER by distant rift lineaments.
                    var shallowNoise = TectonicNoise.SamplePhysicalField(
                        spatialContext, topology, rows, width, height, x, y,
                        wavelengthKm: Math.Max(meanCellKm * 5.0, 950.0),
                        seed: unchecked(spatialNoiseSeed ^ 0x41B9),
                        octaves: 2);
                    var localShallowKm = shallowSeaWidthKm * Math.Clamp(0.72 + shallowNoise * 0.62, 0.68, 1.38);

                    if (distToLandKm[idx] <= localShallowKm)
                    {
                        coastal[idx] = nearActiveMargin
                            ? (byte)CoastalZoneKind.ActiveMargin
                            : (byte)CoastalZoneKind.ShallowSea;
                    }
                    else
                    {
                        coastal[idx] = (byte)CoastalZoneKind.None;
                    }

                    crust[idx] = onVolcanicArc
                        ? (byte)CrustKind.Arc
                        : (byte)CrustKind.Oceanic;
                }

                // Assign OceanicAge strictly to oceanic/non-shelf marine crust (finite in [0, 220] Ma).
                if (!continental && baseDom != BaseCrustalDomainKind.ContinentalShelf)
                {
                    var age = rawOceanicAge[idx];
                    if (!double.IsFinite(age))
                        age = 85.0;
                    oceanicAge[idx] = Math.Clamp(age, 0.0, MaxOceanicAgeMa);
                }
            }
        }

        // 3. Coherent ContinentalAge across all continental and shelf cells (zero white noise, strictly >= 0).
        ComputeContinentalAge(
            mask,
            architecture,
            cratonById,
            orogenProvinces,
            distToArcKm,
            arcCrustRadiusKm,
            greenstoneIntensity,
            greenstoneAge,
            plumeIntensity,
            plumeAge,
            isContinentalBase,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            options,
            spatialNoiseSeed,
            continentalAge);

        // 4. Synchronized event ages (LastOrogenyAge, LastRiftingAge, LastVolcanismAge),
        //    physical CrustThicknessKm & LithosphereThicknessKm, MagmatismKind/Intensity, and TectonicProvinceKind.
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var continental = isContinentalBase[idx];
                var baseDom = (BaseCrustalDomainKind)baseDomains[idx];
                var cellCrust = (CrustKind)crust[idx];
                var cellCoastal = (CoastalZoneKind)coastal[idx];
                var cellCratonId = cratonId[idx];
                var isShield = architecture.IsCratonShield(x, y);
                var isPlatform = architecture.IsCratonPlatform(x, y);

                var orogenId = orogenProvinces.GetProvinceId(x, y);
                var orogenEpoch = orogenProvinces.GetEpoch(x, y);
                var orogenStyle = orogenProvinces.GetStyle(x, y);
                var orogenInfluence = orogenProvinces.GetInfluence(x, y);
                var orogenStrength = orogenProvinces.GetStrength(x, y);
                var orogenAxis = orogenProvinces.GetAxis(x, y);
                var orogenAge = orogenProvinces.GetAgeMa(x, y);
                var ophiolite = ophioliteIntensity[idx];

                var riftInfluence = riftProvinces.GetRiftInfluence(x, y);
                var riftAxis = riftProvinces.GetRiftAxis(x, y);
                var riftGraben = riftProvinces.GetGrabenMask(x, y);
                var riftHeat = riftProvinces.GetHeatFlowMask(x, y);
                var riftBreakup = riftProvinces.GetBreakupMask(x, y);
                var hasRiftKind = riftProvinceWeight[idx] > 0.0;
                var rKind = (RiftProvinceKind)riftDominantKind[idx];

                var basinKind = sedimentaryBasins.GetBasinKind(x, y);
                var sedThickKm = sedimentaryBasins.GetSedimentThicknessKm(x, y);
                var basinAge = sedimentaryBasins.GetBasinAgeMa(x, y);

                var smoothNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext, topology, rows, width, height, x, y,
                    wavelengthKm: Math.Max(meanCellKm * 4.5, 800.0),
                    seed: unchecked(spatialNoiseSeed ^ 0x62C3),
                    octaves: 2);

                // --- Event ages ---
                if (orogenId > 0 && double.IsFinite(orogenAge))
                {
                    lastOrogenyAge[idx] = Math.Max(0.0, orogenAge);
                }

                var riftingAge = double.NaN;
                if (hasRiftKind && double.IsFinite(riftMinAge[idx]) && (riftInfluence >= 0.08 || riftGraben >= 0.06))
                {
                    riftingAge = MinAge(riftingAge, riftMinAge[idx]);
                }

                if (basinKind is SedimentaryBasinKind.RiftGraben or SedimentaryBasinKind.Aulacogen or SedimentaryBasinKind.PassiveMargin &&
                    double.IsFinite(basinAge))
                {
                    riftingAge = MinAge(riftingAge, basinAge);
                }

                if (distToBackArcBoundaryKm[idx] <= backArcHalfWidthKm)
                {
                    riftingAge = MinAge(riftingAge, 4.0 + (distToBackArcBoundaryKm[idx] / Math.Max(1.0, backArcHalfWidthKm)) * 14.0);
                }

                lastRiftingAge[idx] = riftingAge;

                var volcanismAge = double.NaN;
                if (!continental && distToMorKm[idx] <= morMagmaHalfWidthKm)
                {
                    var morAge = double.IsFinite(oceanicAge[idx])
                        ? Math.Min(oceanicAge[idx], 15.0)
                        : (distToMorKm[idx] / Math.Max(1.0, morMagmaHalfWidthKm)) * 10.0;
                    volcanismAge = MinAge(volcanismAge, morAge);
                }

                if (distToArcKm[idx] <= arcVolcRadiusKm)
                {
                    var arcAge = (distToArcKm[idx] / Math.Max(1.0, arcVolcRadiusKm)) * 22.0;
                    volcanismAge = MinAge(volcanismAge, arcAge);
                }

                if (hasRiftKind && riftHeat >= 0.22 && double.IsFinite(riftMinAge[idx]) && riftMinAge[idx] <= 45.0)
                {
                    volcanismAge = MinAge(volcanismAge, riftMinAge[idx]);
                }

                if (plumeIntensity[idx] >= 0.16 && double.IsFinite(plumeAge[idx]))
                {
                    volcanismAge = MinAge(volcanismAge, plumeAge[idx]);
                }

                if (lipIntensity[idx] >= 0.22 && double.IsFinite(lipAge[idx]))
                {
                    volcanismAge = MinAge(volcanismAge, lipAge[idx]);
                }

                if (orogenStyle is OrogenStyle.SubductionArc or OrogenStyle.Accretionary &&
                    orogenInfluence >= 0.32 &&
                    double.IsFinite(orogenAge))
                {
                    volcanismAge = MinAge(volcanismAge, orogenAge);
                }

                lastVolcanismAge[idx] = volcanismAge;

                // --- Crustal thickness (km) ---
                double crustKm;
                if (!continental && baseDom == BaseCrustalDomainKind.DeepOcean)
                {
                    var oAge = double.IsFinite(oceanicAge[idx]) ? oceanicAge[idx] : 80.0;
                    crustKm = 6.3 + Math.Clamp(oAge / 180.0, 0.0, 1.0) * 2.2 + (smoothNoise - 0.5) * 1.1;
                    if (distToMorKm[idx] <= morHalfWidthKm)
                    {
                        var morProx = 1.0 - distToMorKm[idx] / Math.Max(1.0, morHalfWidthKm);
                        crustKm -= morProx * 0.6;
                    }

                    if (lipIntensity[idx] >= 0.20 && lipKind[idx] == (byte)LargeIgneousProvinceKind.OceanicPlateau)
                    {
                        crustKm += lipIntensity[idx] * 18.0;
                    }

                    if (distToArcKm[idx] <= arcVolcRadiusKm)
                    {
                        var arcProx = TectonicNoise.SmoothStep(1.0 - distToArcKm[idx] / Math.Max(1.0, arcVolcRadiusKm));
                        crustKm += arcProx * (11.0 + arcActivityField[idx] * 5.0);
                    }

                    if (plumeIntensity[idx] >= 0.20)
                    {
                        crustKm += plumeIntensity[idx] * 6.5;
                    }

                    crustKm = Math.Clamp(crustKm, 6.0, 32.0);
                }
                else if (!continental && baseDom == BaseCrustalDomainKind.ContinentalSlope)
                {
                    crustKm = 16.0 + (smoothNoise - 0.5) * 4.0 + Math.Clamp(sedThickKm * 0.35, 0.0, 3.5);
                    if (distToArcKm[idx] <= arcVolcRadiusKm)
                    {
                        var arcProx = TectonicNoise.SmoothStep(1.0 - distToArcKm[idx] / Math.Max(1.0, arcVolcRadiusKm));
                        crustKm += arcProx * 8.0;
                    }

                    crustKm = Math.Clamp(crustKm, 12.0, 28.0);
                }
                else if (!continental && baseDom == BaseCrustalDomainKind.ContinentalShelf)
                {
                    crustKm = 25.0 + (smoothNoise - 0.5) * 4.5 + Math.Clamp(sedThickKm * 0.28, 0.0, 3.2);
                    if (isActiveRiftCell(hasRiftKind, rKind))
                    {
                        crustKm -= riftGraben * 5.5 + riftBreakup * 3.0;
                    }

                    if (distToArcKm[idx] <= arcVolcRadiusKm)
                    {
                        var arcProx = TectonicNoise.SmoothStep(1.0 - distToArcKm[idx] / Math.Max(1.0, arcVolcRadiusKm));
                        crustKm += arcProx * 6.5;
                    }

                    crustKm = Math.Clamp(crustKm, 18.0, 34.0);
                }
                else
                {
                    // Continental land & inland water.
                    var baseContKm = cellCratonId > 0
                        ? 39.5 + (smoothNoise - 0.5) * 3.0
                        : 36.5 + (smoothNoise - 0.5) * 3.5;

                    if (orogenId > 0 && orogenById.TryGetValue(orogenId, out var orogenProv))
                    {
                        var rawFactor = Math.Clamp(Math.Max(orogenInfluence * 0.72 + orogenAxis * 0.28, orogenStrength), 0.0, 1.0);
                        // Broad Airy isostatic root profile so mountain belt cores maintain full thickened roots.
                        var rootFactor = Math.Pow(rawFactor, orogenEpoch == OrogenicEpoch.Alpine ? 0.45 : 0.65);
                        var targetPeakKm = Math.Max(baseContKm + 2.0, orogenProv.PeakCrustThicknessKm);
                        baseContKm = TectonicNoise.Lerp(baseContKm, targetPeakKm, rootFactor);

                        if (orogenEpoch == OrogenicEpoch.Alpine &&
                            orogenStyle == OrogenStyle.Collisional &&
                            (orogenStrength >= 0.30 || orogenInfluence >= 0.35))
                        {
                            baseContKm = Math.Max(baseContKm, 50.5);
                        }
                    }

                    // Active extensional rift thinning vs partially recovered buried aulacogens.
                    if (riftGraben > 0.02 || riftInfluence > 0.05)
                    {
                        var isAulacogen = hasRiftKind && rKind == RiftProvinceKind.Aulacogen;
                        var thinKm = isAulacogen
                            ? riftGraben * 6.0 + riftInfluence * 2.0
                            : riftGraben * 11.5 + riftBreakup * 4.5 + riftInfluence * 2.5;
                        baseContKm -= thinKm;
                    }

                    // Slight passive-margin coastal crustal taper and LIP magmatic underplating.
                    if (basinKind == SedimentaryBasinKind.PassiveMargin && distToWaterKm[idx] <= activeMarginBandKm)
                    {
                        var coastProximity = 1.0 - distToWaterKm[idx] / Math.Max(1.0, activeMarginBandKm);
                        baseContKm -= coastProximity * 5.0;
                    }

                    if (lipIntensity[idx] >= 0.25 && lipKind[idx] == (byte)LargeIgneousProvinceKind.ContinentalFloodBasalt)
                    {
                        baseContKm += lipIntensity[idx] * 4.5;
                    }

                    crustKm = Math.Clamp(baseContKm, 21.0, 76.0);
                }

                crustThicknessKm[idx] = Math.Round(crustKm, 2);

                // --- Lithospheric thickness (km) ---
                double lithKm;
                if (!continental && baseDom is BaseCrustalDomainKind.DeepOcean or BaseCrustalDomainKind.ContinentalSlope)
                {
                    var oAge = double.IsFinite(oceanicAge[idx]) ? oceanicAge[idx] : 70.0;
                    // Half-space / plate cooling model: ~12 km at MOR crest, ~85..100 km in old ocean.
                    lithKm = 11.5 + 9.0 * Math.Sqrt(Math.Max(0.0, oAge));
                    if (distToMorKm[idx] <= morHalfWidthKm)
                    {
                        var morProx = 1.0 - distToMorKm[idx] / Math.Max(1.0, morHalfWidthKm);
                        lithKm = TectonicNoise.Lerp(lithKm, 13.0 + oAge * 0.6, morProx * 0.85);
                    }

                    if (distToBackArcBoundaryKm[idx] <= backArcHalfWidthKm || riftHeat >= 0.25)
                    {
                        lithKm = Math.Min(lithKm, 48.0 - riftHeat * 22.0);
                    }

                    if (plumeIntensity[idx] >= 0.25 && double.IsFinite(plumeAge[idx]) && plumeAge[idx] <= 35.0)
                    {
                        lithKm -= plumeIntensity[idx] * 18.0;
                    }

                    lithKm = Math.Clamp(lithKm, 10.0, 105.0);
                }
                else if (!continental && baseDom == BaseCrustalDomainKind.ContinentalShelf)
                {
                    lithKm = 105.0 + (smoothNoise - 0.5) * 18.0;
                    if (cellCoastal == CoastalZoneKind.ActiveMargin)
                        lithKm -= 22.0;
                    if (riftHeat > 0.10)
                        lithKm -= riftHeat * 36.0;
                    lithKm = Math.Clamp(lithKm, 55.0, 145.0);
                }
                else
                {
                    if (cellCratonId > 0 && cratonById.TryGetValue(cellCratonId, out var craton))
                    {
                        var shieldBoost = isShield ? 12.0 : 0.0;
                        lithKm = craton.LithosphereThicknessKm + shieldBoost + (smoothNoise - 0.5) * 16.0;
                        // Ensure cold cratonic keels stay strictly thick (>= 160 km) unless actively rifted apart.
                        lithKm = Math.Clamp(lithKm, 162.0, 250.0);
                    }
                    else
                    {
                        var cAge = double.IsFinite(continentalAge[idx]) ? continentalAge[idx] : 420.0;
                        var ageBonus = Math.Clamp((cAge - 150.0) / 1400.0, 0.0, 1.0) * 34.0;
                        lithKm = 112.0 + ageBonus + (smoothNoise - 0.5) * 14.0;
                    }

                    if (orogenEpoch == OrogenicEpoch.Alpine && orogenInfluence >= 0.25)
                    {
                        var targetOrogenLith = orogenStyle == OrogenStyle.SubductionArc ? 86.0 : 108.0;
                        var blend = Math.Clamp(orogenInfluence * 0.70 + orogenAxis * 0.30, 0.0, 0.90);
                        lithKm = TectonicNoise.Lerp(lithKm, targetOrogenLith, blend);
                    }

                    if (riftHeat > 0.08 || riftGraben > 0.08)
                    {
                        var isAulacogen = hasRiftKind && rKind == RiftProvinceKind.Aulacogen;
                        var targetRiftLith = isAulacogen ? 115.0 : 62.0;
                        var riftBlend = Math.Clamp(Math.Max(riftHeat, riftGraben) * (isAulacogen ? 0.45 : 0.85), 0.0, 0.88);
                        lithKm = TectonicNoise.Lerp(lithKm, targetRiftLith, riftBlend);
                    }

                    if (distToArcKm[idx] <= arcVolcRadiusKm)
                    {
                        var arcProx = TectonicNoise.SmoothStep(1.0 - distToArcKm[idx] / Math.Max(1.0, arcVolcRadiusKm));
                        lithKm = TectonicNoise.Lerp(lithKm, 82.0, arcProx * 0.72);
                    }

                    if (plumeIntensity[idx] >= 0.30 && double.IsFinite(plumeAge[idx]) && plumeAge[idx] <= 45.0 && cellCratonId == 0)
                    {
                        lithKm -= plumeIntensity[idx] * 22.0;
                    }

                    lithKm = Math.Clamp(lithKm, 52.0, 255.0);
                }

                lithosphereThicknessKm[idx] = Math.Round(lithKm, 2);

                // --- MagmatismKind & MagmatismIntensity ---
                var (mKind, mIntensity) = ClassifyMagmatism(
                    continental,
                    baseDom,
                    lithKm,
                    distToMorKm[idx],
                    morMagmaHalfWidthKm,
                    distToBackArcBoundaryKm[idx],
                    backArcHalfWidthKm,
                    distToArcKm[idx],
                    arcVolcRadiusKm,
                    arcActivityField[idx],
                    orogenEpoch,
                    orogenStyle,
                    orogenInfluence,
                    orogenStrength,
                    orogenAxis,
                    hasRiftKind,
                    rKind,
                    riftInfluence,
                    riftGraben,
                    riftHeat,
                    plumeIntensity[idx],
                    plumeAge[idx],
                    plumeIsOceanic[idx],
                    lipIntensity[idx],
                    (LargeIgneousProvinceKind)lipKind[idx],
                    (MagmatismKind)lipMagmatism[idx]);

                magmatismKind[idx] = (byte)mKind;
                magmatismIntensity[idx] = mKind == MagmatismKind.None ? 0.0 : Math.Round(Math.Clamp(mIntensity, 0.01, 1.0), 4);

                // --- Authoritative TectonicProvinceKind ---
                provinceKind[idx] = (byte)ClassifyProvince(
                    continental,
                    baseDom,
                    cellCrust,
                    cellCoastal,
                    cellCratonId,
                    isShield,
                    isPlatform,
                    distToTrenchKm[idx],
                    trenchHalfWidthKm,
                    distToMorKm[idx],
                    morHalfWidthKm,
                    distToArcKm[idx],
                    arcCrustRadiusKm,
                    distToBackArcBoundaryKm[idx],
                    backArcHalfWidthKm,
                    distToWaterKm[idx],
                    activeMarginBandKm,
                    orogenId,
                    orogenEpoch,
                    orogenStyle,
                    orogenInfluence,
                    orogenStrength,
                    orogenAxis,
                    ophiolite,
                    hasRiftKind,
                    rKind,
                    riftInfluence,
                    riftAxis,
                    riftGraben,
                    basinKind,
                    sedThickKm,
                    greenstoneIntensity[idx],
                    lipIntensity[idx],
                    (LargeIgneousProvinceKind)lipKind[idx]);
            }
        }

        return new CrustFieldMap(
            width,
            height,
            crust,
            coastal,
            oceanicAge,
            continentalAge,
            lastRiftingAge,
            lastOrogenyAge,
            lastVolcanismAge,
            provinceKind,
            crustThicknessKm,
            lithosphereThicknessKm,
            magmatismKind,
            magmatismIntensity,
            ophioliteIntensity,
            cratonId);
    }

    private static bool isActiveRiftCell(bool hasRiftKind, RiftProvinceKind kind) =>
        hasRiftKind && kind is RiftProvinceKind.ContinentalRift or RiftProvinceKind.DiffuseExtension or RiftProvinceKind.BackArcExtension;

    private static double[] ComputeOceanicAgeFromRidges(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        int spatialNoiseSeed)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var baseDomains = architecture.BaseDomainSpan;

        var age = new double[length];
        var localHalfRate = new double[length];
        Array.Fill(age, double.PositiveInfinity);
        var queue = new PriorityQueue<int, (double Age, int Index)>();

        void EnqueueSeed(int idx, double spreadingNorm, double initialAge = 0.0)
        {
            var rate = TectonicSpatialMath.CharacteristicHalfSpreadingKmPerMa * Math.Clamp(spreadingNorm, 0.35, 2.4);
            if (initialAge < age[idx] - 1e-9 || (Math.Abs(initialAge - age[idx]) <= 1e-9 && rate > localHalfRate[idx]))
            {
                age[idx] = initialAge;
                localHalfRate[idx] = rate;
                queue.Enqueue(idx, (initialAge, idx));
            }
        }

        // Build trench mask so MOR spreading ages never leak backwards across convergent subduction trenches.
        var trenchEdgeMask = new bool[length];
        var hasLongMor = boundaries.Segments.Any(s =>
            s.BoundaryMode is BoundaryMode.MidOceanRidge or BoundaryMode.BackArcSpreading && s.Points.Count >= 4);

        foreach (var seg in boundaries.Segments)
        {
            if (!IsSubductionMode(seg.BoundaryMode))
                continue;

            foreach (var pt in seg.Points)
            {
                trenchEdgeMask[pt.Y * width + pt.X] = true;
                var ptPlate = plateDomains.GetPlate(pt);
                foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                {
                    if (topology.TryResolve(pt, dx, dy, out var neighbor) && plateDomains.GetPlate(neighbor) != ptPlate)
                        trenchEdgeMask[neighbor.Y * width + neighbor.X] = true;
                }
            }
        }

        var morSeedCount = 0;
        foreach (var seg in boundaries.Segments)
        {
            if (seg.BoundaryMode is not (BoundaryMode.MidOceanRidge or BoundaryMode.BackArcSpreading))
                continue;
            if (hasLongMor && seg.Points.Count < 4)
                continue;

            var spread = seg.SpreadingRate ?? Math.Max(0.35, seg.Divergence);
            foreach (var pt in seg.Points)
            {
                var idx = pt.Y * width + pt.X;
                if (mask.IsLand(pt) || (BaseCrustalDomainKind)baseDomains[idx] == BaseCrustalDomainKind.InlandWater)
                    continue;

                EnqueueSeed(idx, spread, 0.0);
                morSeedCount++;
            }
        }

        // Run spreading-rate weighted Dijkstra across marine water cells while respecting subduction trenches.
        void RunDijkstra()
        {
            while (queue.Count > 0)
            {
                queue.TryDequeue(out var currentIdx, out var prio);
                if (prio.Age > age[currentIdx] + 1e-9)
                    continue;

                var cx = currentIdx % width;
                var cy = currentIdx / width;
                var current = new GridPoint(cx, cy);
                var currentPlate = plateDomains.GetPlate(cx, cy);
                var rate = localHalfRate[currentIdx];

                foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                {
                    if (!topology.TryResolve(current, dx, dy, out var neighbor))
                        continue;

                    var nIdx = neighbor.Y * width + neighbor.X;
                    var nDom = architecture.GetBaseDomain(neighbor);
                    if (nDom is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin or BaseCrustalDomainKind.InlandWater)
                        continue;

                    // Subduction trenches represent sharp age discontinuities between old subducting slabs and overriding plates.
                    if (plateDomains.GetPlate(neighbor) != currentPlate && (trenchEdgeMask[currentIdx] || trenchEdgeMask[nIdx]))
                        continue;

                    var stepKm = TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                    var nextAge = prio.Age + stepKm / rate;
                    if (nextAge >= age[nIdx] - 1e-9)
                        continue;

                    age[nIdx] = nextAge;
                    localHalfRate[nIdx] = rate;
                    queue.Enqueue(nIdx, (nextAge, nIdx));
                }
            }
        }

        if (morSeedCount > 0)
            RunDijkstra();

        // Fallback for ocean basins cut off by subduction trenches or lacking a local MOR:
        // seed remaining infinite marine cells from OceanMedialAxisScore ridges or deepest unreached ocean cells.
        var fallbackCount = 0;
        var medial = architecture.OceanMedialAxisScoreSpan;
        var distToLand = architecture.DistanceToLandKmSpan;
        var deepestIdx = -1;
        var deepestDist = -1.0;

        for (var i = 0; i < length; i++)
        {
            var dom = (BaseCrustalDomainKind)baseDomains[i];
            if (dom is not (BaseCrustalDomainKind.DeepOcean or BaseCrustalDomainKind.ContinentalSlope))
                continue;

            if (double.IsFinite(age[i]))
                continue;

            if (distToLand[i] > deepestDist)
            {
                deepestDist = distToLand[i];
                deepestIdx = i;
            }

            if (medial[i] >= 0.48)
            {
                // Non-MOR medial fallback starts as mature oceanic crust (~36 Ma) so real MORs stay distinctly youngest.
                EnqueueSeed(i, 0.88, morSeedCount == 0 ? 4.0 : 36.0);
                fallbackCount++;
            }
        }

        if (fallbackCount == 0 && deepestIdx >= 0)
        {
            EnqueueSeed(deepestIdx, 0.85, morSeedCount == 0 ? 15.0 : 48.0);
            fallbackCount++;
        }

        if (fallbackCount > 0)
            RunDijkstra();

        // Add subtle long-wavelength fracture-zone offset variation (±3.5 Ma) outside the ridge crest
        // so isochrons stay smooth and monotonically increasing away from MORs.
        var result = new double[length];
        Array.Fill(result, double.NaN);
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var dom = (BaseCrustalDomainKind)baseDomains[idx];
                if (dom is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin or BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.ContinentalShelf)
                    continue;

                var raw = age[idx];
                if (!double.IsFinite(raw))
                {
                    result[idx] = 85.0;
                    continue;
                }

                var modulation = raw <= 2.0
                    ? 0.0
                    : (TectonicNoise.SamplePhysicalField(spatialContext, topology, rows, width, height, x, y, 1100.0, unchecked(spatialNoiseSeed ^ 0x1A73), 2) - 0.5) * 6.0 * Math.Min(1.0, raw / 18.0);
                result[idx] = Math.Clamp(raw + modulation, 0.0, MaxOceanicAgeMa);
            }
        }

        return result;
    }

    private static void ComputeContinentalAge(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IReadOnlyDictionary<int, CratonCore> cratonById,
        OrogenProvinceMap orogenProvinces,
        double[] distToArcKm,
        double arcCrustRadiusKm,
        double[] greenstoneIntensity,
        double[] greenstoneAge,
        double[] plumeIntensity,
        double[] plumeAge,
        bool[] isContinentalBase,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed,
        double[] continentalAge)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var baseDomains = architecture.BaseDomainSpan;
        var cratonIds = architecture.CratonIdSpan;
        var landCompIds = architecture.LandComponentIdSpan;
        var historyScale = 0.50 + Math.Clamp(options.HistoryDepth, 0.0, 1.5) * 0.50;

        // First assign authoritative domain ages on cratons and orogens, and collect seeds for outward accretion decay.
        var coreDist = new double[length];
        var inheritedAge = new double[length];
        Array.Fill(coreDist, double.PositiveInfinity);
        var queue = new PriorityQueue<int, (double Dist, int Index)>();

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var baseDom = (BaseCrustalDomainKind)baseDomains[idx];
                var isContOrShelf = isContinentalBase[idx] || baseDom == BaseCrustalDomainKind.ContinentalShelf;
                if (!isContOrShelf)
                    continue;

                var provinceNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext, topology, rows, width, height, x, y,
                    wavelengthKm: Math.Max(meanCellKm * 6.0, 1050.0),
                    seed: unchecked(spatialNoiseSeed ^ 0x57E1),
                    octaves: 2);

                var cid = cratonIds[idx];
                var orogenId = orogenProvinces.GetProvinceId(x, y);
                var orogenInfluence = orogenProvinces.GetInfluence(x, y);
                var orogenStrength = orogenProvinces.GetStrength(x, y);
                var orogenAxis = orogenProvinces.GetAxis(x, y);
                var orogenAge = orogenProvinces.GetAgeMa(x, y);
                var orogenEpoch = orogenProvinces.GetEpoch(x, y);

                if (cid > 0 && cratonById.TryGetValue(cid, out var craton))
                {
                    // Coherent craton domain age (Archean / Paleoproterozoic) with gentle long-wavelength internal terrane variation.
                    var age = Math.Clamp(craton.FormationAgeMa + (provinceNoise - 0.5) * 220.0, 1600.0, 3800.0);
                    if (greenstoneIntensity[idx] >= 0.35 && double.IsFinite(greenstoneAge[idx]))
                    {
                        var gBlend = Math.Clamp((greenstoneIntensity[idx] - 0.30) / 0.60, 0.0, 0.80);
                        age = TectonicNoise.Lerp(age, greenstoneAge[idx], gBlend);
                    }

                    // Active young orogen overprinting a craton edge partially rejuvenates crustal age near the belt axis.
                    if (orogenId > 0 && orogenEpoch == OrogenicEpoch.Alpine && double.IsFinite(orogenAge) && orogenInfluence >= 0.40)
                    {
                        var rework = Math.Clamp((orogenStrength * 0.60 + orogenAxis * 0.40 - 0.25) / 0.65, 0.0, 0.55);
                        age = TectonicNoise.Lerp(age, Math.Max(15.0, orogenAge), rework);
                    }

                    continentalAge[idx] = age;
                    coreDist[idx] = 0.0;
                    inheritedAge[idx] = age;
                    queue.Enqueue(idx, (0.0, idx));
                }
                else if (orogenId > 0 && double.IsFinite(orogenAge) && orogenInfluence >= 0.24)
                {
                    // Coherent fold-belt domain age matching OrogenProvinceMap.AgeMa.
                    var jitter = (provinceNoise - 0.5) * Math.Min(70.0, Math.Max(8.0, orogenAge * 0.14));
                    var age = Math.Max(1.0, orogenAge + jitter);
                    if (orogenEpoch == OrogenicEpoch.Alpine && distToArcKm[idx] <= arcCrustRadiusKm)
                    {
                        age = Math.Clamp(age, 1.0, 66.0);
                    }

                    continentalAge[idx] = age;
                    coreDist[idx] = 0.0;
                    inheritedAge[idx] = age;
                    queue.Enqueue(idx, (0.0, idx));
                }
                else if (distToArcKm[idx] <= arcCrustRadiusKm)
                {
                    var arcAge = Math.Clamp(6.0 + (distToArcKm[idx] / Math.Max(1.0, arcCrustRadiusKm)) * 45.0 + (provinceNoise - 0.5) * 16.0, 1.0, 66.0);
                    continentalAge[idx] = arcAge;
                    coreDist[idx] = 0.0;
                    inheritedAge[idx] = arcAge;
                    queue.Enqueue(idx, (0.0, idx));
                }
            }
        }

        // Propagate dated continental core ages outward across non-cratonic accretionary margins and shelves.
        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currentIdx, out var prio);
            if (prio.Dist > coreDist[currentIdx] + 1e-9)
                continue;

            var cx = currentIdx % width;
            var cy = currentIdx / width;
            var current = new GridPoint(cx, cy);

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                var nDom = (BaseCrustalDomainKind)baseDomains[nIdx];
                if (!isContinentalBase[nIdx] && nDom != BaseCrustalDomainKind.ContinentalShelf)
                    continue;

                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist >= coreDist[nIdx] - 1e-9)
                    continue;

                coreDist[nIdx] = nextDist;
                inheritedAge[nIdx] = inheritedAge[currentIdx];
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        // Fill remaining non-cratonic / shelf cells with outward-younging accretionary ages (or coherent component ages).
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var baseDom = (BaseCrustalDomainKind)baseDomains[idx];
                var isContOrShelf = isContinentalBase[idx] || baseDom == BaseCrustalDomainKind.ContinentalShelf;
                if (!isContOrShelf || double.IsFinite(continentalAge[idx]))
                    continue;

                var provinceNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext, topology, rows, width, height, x, y,
                    wavelengthKm: Math.Max(meanCellKm * 6.0, 1000.0),
                    seed: unchecked(spatialNoiseSeed ^ 0x57E9),
                    octaves: 2);

                double age;
                if (double.IsFinite(coreDist[idx]))
                {
                    // Outward-younging continental accretion gradient away from cratons and fold belts.
                    var sourceAge = Math.Min(inheritedAge[idx], 1450.0);
                    var decay = Math.Exp(-coreDist[idx] / 1200.0);
                    var shelfFactor = baseDom == BaseCrustalDomainKind.ContinentalShelf ? 0.65 : 1.0;
                    age = (140.0 + (sourceAge - 140.0) * decay) * shelfFactor * historyScale + (provinceNoise - 0.5) * 140.0;
                    age = Math.Clamp(age, 60.0, 1550.0);
                }
                else
                {
                    // Isolated island or microcontinent without cratons or orogens: coherent per-component basement age.
                    if (plumeIntensity[idx] >= 0.35 && double.IsFinite(plumeAge[idx]))
                    {
                        age = Math.Clamp(plumeAge[idx] + 12.0 + provinceNoise * 25.0, 2.0, 180.0);
                    }
                    else
                    {
                        var compId = landCompIds[idx];
                        var compHash = TectonicNoise.Hash01(compId, 19, unchecked(spatialNoiseSeed ^ 0x33D5));
                        var baseAge = (220.0 + compHash * 780.0) * historyScale;
                        if (baseDom == BaseCrustalDomainKind.ContinentalShelf)
                            baseAge *= 0.68;
                        age = Math.Clamp(baseAge + (provinceNoise - 0.5) * 160.0, 45.0, 1400.0);
                    }
                }

                continentalAge[idx] = age;
            }
        }

        // Two gentle boundary-only smoothing passes so domain edges blend organically while craton interiors
        // keep crisp high spatial autocorrelation and young active belts stay young.
        var buffer = new double[length];
        for (var pass = 0; pass < 2; pass++)
        {
            Array.Copy(continentalAge, buffer, length);
            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = rowOffset + x;
                    var selfAge = continentalAge[idx];
                    if (!double.IsFinite(selfAge))
                        continue;

                    // Preserve craton interiors and active arc axes without smearing across their cores.
                    var selfCraton = cratonIds[idx];
                    var selfOrogen = orogenProvinces.GetProvinceId(x, y);
                    var isBoundaryEdge = false;
                    var sum = 0.0;
                    var count = 0;
                    var pt = new GridPoint(x, y);

                    foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var neighbor))
                            continue;

                        var nIdx = neighbor.Y * width + neighbor.X;
                        var nAge = continentalAge[nIdx];
                        if (!double.IsFinite(nAge))
                            continue;

                        if (cratonIds[nIdx] != selfCraton || orogenProvinces.GetProvinceId(neighbor) != selfOrogen)
                            isBoundaryEdge = true;

                        sum += nAge;
                        count++;
                    }

                    if (!isBoundaryEdge || count == 0)
                        continue;

                    // Don't let ancient cratons bleed huge ages into active Alpine arcs/orogens.
                    var meanNeighbor = sum / count;
                    var weight = selfOrogen > 0 && orogenProvinces.GetEpoch(x, y) == OrogenicEpoch.Alpine ? 0.08 : 0.22;
                    buffer[idx] = Math.Max(1.0, TectonicNoise.Lerp(selfAge, meanNeighbor, weight));
                }
            }

            Array.Copy(buffer, continentalAge, length);
        }
    }

    private static (MagmatismKind Kind, double Intensity) ClassifyMagmatism(
        bool continental,
        BaseCrustalDomainKind baseDom,
        double lithKm,
        double distToMorKm,
        double morMagmaHalfWidthKm,
        double distToBackArcBoundaryKm,
        double backArcHalfWidthKm,
        double distToArcKm,
        double arcVolcRadiusKm,
        double arcActivity,
        OrogenicEpoch orogenEpoch,
        OrogenStyle orogenStyle,
        double orogenInfluence,
        double orogenStrength,
        double orogenAxis,
        bool hasRiftKind,
        RiftProvinceKind riftKind,
        double riftInfluence,
        double riftGraben,
        double riftHeat,
        double plumeIntensity,
        double plumeAge,
        bool plumeIsOceanic,
        double lipIntensity,
        LargeIgneousProvinceKind lipKind,
        MagmatismKind lipMagmatism)
    {
        var bestKind = MagmatismKind.None;
        var bestIntensity = 0.0;
        var bestScore = 0.0;

        void Consider(MagmatismKind kind, double intensity, double priorityWeight)
        {
            var clamped = Math.Clamp(intensity, 0.0, 1.0);
            if (clamped < 0.10)
                return;

            var score = clamped * priorityWeight;
            if (score > bestScore)
            {
                bestKind = kind;
                bestIntensity = clamped;
                bestScore = score;
            }
        }

        // 1. Specialized cratonic / intraplate complexes (Kimberlite, AlkalineCarbonatite, FloodBasaltLip).
        if (lipIntensity >= 0.20 && lipMagmatism != MagmatismKind.None)
        {
            if (lipKind == LargeIgneousProvinceKind.KimberliteField)
            {
                if (continental && lithKm >= KimberliteMinLithosphereKm)
                    Consider(MagmatismKind.Kimberlite, lipIntensity, 1.45);
            }
            else if (lipKind == LargeIgneousProvinceKind.AlkalineCarbonatiteComplex)
            {
                if (continental)
                    Consider(MagmatismKind.AlkalineCarbonatite, lipIntensity, 1.38);
            }
            else if (lipKind == LargeIgneousProvinceKind.ContinentalFloodBasalt)
            {
                if (continental || baseDom == BaseCrustalDomainKind.ContinentalShelf)
                    Consider(MagmatismKind.FloodBasaltLip, lipIntensity, 1.15);
            }
            else if (lipKind == LargeIgneousProvinceKind.OceanicPlateau)
            {
                if (!continental)
                    Consider(MagmatismKind.FloodBasaltLip, lipIntensity, 1.18);
            }
        }

        // 2. Active & fossil calc-alkaline subduction arcs.
        if (distToArcKm <= arcVolcRadiusKm)
        {
            var prox = TectonicNoise.SmoothStep(1.0 - distToArcKm / Math.Max(1.0, arcVolcRadiusKm));
            Consider(MagmatismKind.CalcAlkalineArc, prox * Math.Clamp(0.65 + arcActivity * 0.35, 0.55, 1.0), 1.30);
        }

        if (orogenStyle == OrogenStyle.SubductionArc && orogenInfluence >= 0.22)
        {
            var ageScale = orogenEpoch == OrogenicEpoch.Alpine ? 1.0 : 0.62;
            var intensity = (orogenAxis * 0.55 + orogenInfluence * 0.45) * ageScale;
            Consider(MagmatismKind.CalcAlkalineArc, intensity, orogenEpoch == OrogenicEpoch.Alpine ? 1.25 : 0.88);
        }
        else if (orogenStyle == OrogenStyle.Accretionary && orogenInfluence >= 0.30)
        {
            var intensity = (orogenAxis * 0.40 + orogenInfluence * 0.35) * (orogenEpoch == OrogenicEpoch.Alpine ? 0.85 : 0.55);
            Consider(MagmatismKind.CalcAlkalineArc, intensity, 0.78);
        }

        // 3. Collisional crustal-anatexis S-type felsic granites (Himalayas, Hercynian tin-tungsten belts).
        if (orogenStyle is OrogenStyle.Collisional or OrogenStyle.Transpressional && (orogenInfluence >= 0.28 || orogenAxis >= 0.28))
        {
            var styleScale = orogenStyle == OrogenStyle.Collisional ? 1.0 : 0.72;
            var ageScale = orogenEpoch == OrogenicEpoch.Alpine ? 0.95 : 0.72;
            var intensity = (orogenAxis * 0.50 + Math.Max(orogenStrength, orogenInfluence * 0.75) * 0.50) * styleScale * ageScale;
            Consider(MagmatismKind.FelsicCollision, intensity, orogenEpoch == OrogenicEpoch.Alpine ? 1.16 : 0.86);
        }

        // 4. Mid-ocean ridges and oceanic back-arc spreading.
        if (!continental && distToMorKm <= morMagmaHalfWidthKm)
        {
            var prox = TectonicNoise.SmoothStep(1.0 - distToMorKm / Math.Max(1.0, morMagmaHalfWidthKm));
            Consider(MagmatismKind.MidOceanRidge, prox * 0.96, 1.28);
        }

        if (!continental && distToBackArcBoundaryKm <= backArcHalfWidthKm)
        {
            var prox = TectonicNoise.SmoothStep(1.0 - distToBackArcBoundaryKm / Math.Max(1.0, backArcHalfWidthKm));
            Consider(MagmatismKind.MidOceanRidge, prox * 0.76, 1.08);
        }

        // 5. Continental rift tholeiitic / bimodal magmatism.
        if (hasRiftKind && (riftHeat >= 0.16 || riftGraben >= 0.24))
        {
            if (continental || baseDom == BaseCrustalDomainKind.ContinentalShelf)
            {
                var scale = riftKind == RiftProvinceKind.Aulacogen ? 0.52 : 0.92;
                var intensity = Math.Max(riftHeat * 0.85, riftGraben * 0.72 + riftInfluence * 0.20) * scale;
                Consider(MagmatismKind.TholeiiticRift, intensity, riftKind == RiftProvinceKind.Aulacogen ? 0.82 : 1.14);
            }
            else if (riftKind == RiftProvinceKind.BackArcExtension && (riftGraben >= 0.14 || riftInfluence >= 0.38))
            {
                Consider(MagmatismKind.MidOceanRidge, Math.Max(riftGraben * 1.25, riftInfluence * 0.76), 1.02);
            }
        }

        // 6. Mantle plume tracks (OceanHotspot over ocean; FloodBasaltLip over continents).
        if (plumeIntensity >= 0.18)
        {
            var ageDecay = double.IsFinite(plumeAge)
                ? Math.Clamp(1.0 - plumeAge / 140.0, 0.28, 1.0)
                : 0.65;
            if (!continental || plumeIsOceanic)
                Consider(MagmatismKind.OceanHotspot, plumeIntensity * ageDecay, 1.20);
            else
                Consider(MagmatismKind.FloodBasaltLip, plumeIntensity * ageDecay * 0.88, 1.04);
        }

        return (bestKind, bestIntensity);
    }

    private static TectonicProvinceKind ClassifyProvince(
        bool continental,
        BaseCrustalDomainKind baseDom,
        CrustKind cellCrust,
        CoastalZoneKind cellCoastal,
        int cellCratonId,
        bool isShield,
        bool isPlatform,
        double distToTrenchKm,
        double trenchHalfWidthKm,
        double distToMorKm,
        double morHalfWidthKm,
        double distToArcKm,
        double arcCrustRadiusKm,
        double distToBackArcBoundaryKm,
        double backArcHalfWidthKm,
        double distToWaterKm,
        double activeMarginBandKm,
        int orogenId,
        OrogenicEpoch orogenEpoch,
        OrogenStyle orogenStyle,
        double orogenInfluence,
        double orogenStrength,
        double orogenAxis,
        double ophiolite,
        bool hasRiftKind,
        RiftProvinceKind riftKind,
        double riftInfluence,
        double riftAxis,
        double riftGraben,
        SedimentaryBasinKind basinKind,
        double sedThickKm,
        double greenstoneIntensity,
        double lipIntensity,
        LargeIgneousProvinceKind lipKind)
    {
        if (!continental)
        {
            if (baseDom != BaseCrustalDomainKind.ContinentalShelf && distToTrenchKm <= trenchHalfWidthKm)
                return TectonicProvinceKind.OceanicTrench;

            if (baseDom == BaseCrustalDomainKind.DeepOcean && distToMorKm <= morHalfWidthKm)
                return TectonicProvinceKind.MidOceanRidge;

            if (cellCrust == CrustKind.Arc || distToArcKm <= arcCrustRadiusKm)
                return TectonicProvinceKind.OceanicArc;

            if (lipKind == LargeIgneousProvinceKind.OceanicPlateau && lipIntensity >= 0.28)
                return TectonicProvinceKind.OceanicPlateau;

            if (basinKind == SedimentaryBasinKind.BackArc ||
                distToBackArcBoundaryKm <= backArcHalfWidthKm ||
                (hasRiftKind && riftKind == RiftProvinceKind.BackArcExtension && riftInfluence >= 0.28))
            {
                return TectonicProvinceKind.BackArcOceanic;
            }

            if (baseDom is BaseCrustalDomainKind.ContinentalShelf or BaseCrustalDomainKind.ContinentalSlope)
            {
                return cellCoastal == CoastalZoneKind.ActiveMargin
                    ? TectonicProvinceKind.ActiveMargin
                    : TectonicProvinceKind.PassiveMarginShelf;
            }

            if (basinKind == SedimentaryBasinKind.PassiveMargin)
                return TectonicProvinceKind.PassiveMarginShelf;

            return TectonicProvinceKind.OceanicAbyssal;
        }

        // Continental land & inland water priority classification.
        if (ophiolite >= 0.50 && orogenId > 0)
            return TectonicProvinceKind.OphioliteSuture;

        if (orogenEpoch == OrogenicEpoch.Alpine && (orogenInfluence >= 0.32 || orogenStrength >= 0.28))
        {
            return orogenStyle == OrogenStyle.SubductionArc
                ? TectonicProvinceKind.ActiveSubductionOrogen
                : TectonicProvinceKind.ActiveCollisionalOrogen;
        }

        if (hasRiftKind &&
            riftKind is RiftProvinceKind.ContinentalRift or RiftProvinceKind.DiffuseExtension &&
            (riftGraben >= 0.26 || riftAxis >= 0.34))
        {
            return TectonicProvinceKind.ContinentalRift;
        }

        if (basinKind == SedimentaryBasinKind.RiftGraben)
            return TectonicProvinceKind.ContinentalRift;

        if (lipKind == LargeIgneousProvinceKind.ContinentalFloodBasalt && lipIntensity >= 0.28)
            return TectonicProvinceKind.LargeIgneousProvince;

        if (basinKind == SedimentaryBasinKind.Intermontane)
            return TectonicProvinceKind.IntermontaneBasin;

        if (basinKind == SedimentaryBasinKind.BackArc ||
            (hasRiftKind && riftKind == RiftProvinceKind.BackArcExtension && riftGraben >= 0.26))
        {
            return TectonicProvinceKind.BackArcBasin;
        }

        if (basinKind == SedimentaryBasinKind.Aulacogen ||
            (hasRiftKind && riftKind == RiftProvinceKind.Aulacogen && riftGraben >= 0.28))
        {
            return TectonicProvinceKind.Aulacogen;
        }

        // Ancient fold-belt cores take precedence over distal foreland tails, while thick foreland basins flank them.
        var isAncientBeltCore = orogenId > 0 &&
            orogenEpoch is not (OrogenicEpoch.None or OrogenicEpoch.Alpine) &&
            (orogenAxis >= 0.30 || orogenStrength >= 0.22 || (orogenInfluence >= 0.34 && sedThickKm < 1.8));

        if (isAncientBeltCore)
            return TectonicProvinceKind.AncientFoldBelt;

        if (basinKind == SedimentaryBasinKind.Foreland)
            return TectonicProvinceKind.ForelandBasin;

        if (orogenId > 0 && orogenEpoch is not (OrogenicEpoch.None or OrogenicEpoch.Alpine) && orogenInfluence >= 0.24)
            return TectonicProvinceKind.AncientFoldBelt;

        if (cellCratonId > 0 && greenstoneIntensity >= 0.42 && sedThickKm < 0.85)
            return TectonicProvinceKind.GreenstoneBelt;

        if (isShield)
            return TectonicProvinceKind.CratonShield;

        if (basinKind == SedimentaryBasinKind.IntracratonicSag)
            return TectonicProvinceKind.IntracratonicBasin;

        if (isPlatform)
            return TectonicProvinceKind.CratonPlatform;

        if (cellCoastal == CoastalZoneKind.ActiveMargin)
            return TectonicProvinceKind.ActiveMargin;

        if (basinKind == SedimentaryBasinKind.PassiveMargin ||
            cellCoastal == CoastalZoneKind.PassiveMargin ||
            distToWaterKm <= activeMarginBandKm * 0.75)
        {
            return TectonicProvinceKind.PassiveMarginShelf;
        }

        return sedThickKm >= 0.35
            ? TectonicProvinceKind.CratonPlatform
            : TectonicProvinceKind.AncientFoldBelt;
    }

    private static double[] ComputeDistanceToBoundaryModesKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicBoundaryMap boundaries,
        Func<BoundaryMode, bool> modePredicate,
        double maxDistanceKm)
    {
        var length = width * height;
        var mask = new bool[length];
        var any = false;
        foreach (var seg in boundaries.Segments)
        {
            if (!modePredicate(seg.BoundaryMode))
                continue;

            foreach (var pt in seg.Points)
            {
                mask[pt.Y * width + pt.X] = true;
                any = true;
            }
        }

        if (!any)
            return Fill(length, double.PositiveInfinity);

        return TectonicSpatialMath.ComputeWeightedDistanceKm(width, height, topology, rows, i => mask[i], maxDistanceKm);
    }

    private static (double[] DistKm, double[] Activity, bool[] IsOceanic) BuildVolcanicArcFields(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        double maxDistanceKm)
    {
        var length = width * height;
        var dist = Fill(length, double.PositiveInfinity);
        var activity = new double[length];
        var isOceanic = new bool[length];
        var ownerPlate = new short[length];
        var queue = new PriorityQueue<int, (double Dist, int Index)>();

        foreach (var seg in boundaries.Segments)
        {
            if (seg.VolcanicArcPoints is not { Count: > 0 } arcPoints)
                continue;

            var act = Math.Clamp(seg.Activity, 0.25, 1.3);
            var oceanArc = seg.BoundaryMode == BoundaryMode.OceanOceanSubduction;
            var overridingId = seg.OverridingPlate.HasValue ? (short)seg.OverridingPlate.Value.Value : (short)0;
            foreach (var pt in arcPoints)
            {
                var idx = pt.Y * width + pt.X;
                if (dist[idx] > 0.0 || act > activity[idx])
                {
                    dist[idx] = 0.0;
                    activity[idx] = act;
                    isOceanic[idx] = oceanArc;
                    ownerPlate[idx] = overridingId;
                    queue.Enqueue(idx, (0.0, idx));
                }
            }
        }

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currentIdx, out var prio);
            if (prio.Dist > dist[currentIdx] + 1e-9)
                continue;

            var cx = currentIdx % width;
            var cy = currentIdx / width;
            var current = new GridPoint(cx, cy);
            var requiredPlate = ownerPlate[currentIdx];

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;
                if (requiredPlate > 0 && plateDomains.GetPlate(neighbor).Value != requiredPlate)
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist > maxDistanceKm || nextDist >= dist[nIdx] - 1e-9)
                    continue;

                dist[nIdx] = nextDist;
                activity[nIdx] = activity[currentIdx];
                isOceanic[nIdx] = isOceanic[currentIdx];
                ownerPlate[nIdx] = requiredPlate;
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        return (dist, activity, isOceanic);
    }

    private static (byte[] DominantKind, double[] MinAge, double[] Weight) RasterizeRiftProvenance(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        RiftProvinceMap riftProvinces,
        double meanCellKm)
    {
        var length = width * height;
        var dominantKind = new byte[length];
        var minAge = Fill(length, double.NaN);
        var weight = new double[length];

        foreach (var province in riftProvinces.Provinces)
        {
            var radiusKm = Math.Max(meanCellKm * 1.5, province.BaseWidth * meanCellKm * 2.2);
            var age = Math.Max(0.0, province.Age);
            var kindPriority = province.Kind == RiftProvinceKind.Aulacogen ? 0.72 : 1.0;

            foreach (var pt in province.AxisPoints)
            {
                var stepX = Math.Max(1e-3, rows[pt.Y].StepXKm);
                var stepY = Math.Max(1e-3, rows[pt.Y].StepYKm);
                var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling(radiusKm / stepX)));
                var radiusY = Math.Min(height / 2, Math.Max(1, (int)Math.Ceiling(radiusKm / stepY)));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                        if (dKm > radiusKm)
                            continue;

                        var w = TectonicNoise.SmoothStep(1.0 - dKm / radiusKm) * province.Activity * kindPriority;
                        if (w <= 0.01)
                            continue;

                        var idx = target.Y * width + target.X;
                        minAge[idx] = MinAge(minAge[idx], age);
                        if (w > weight[idx])
                        {
                            weight[idx] = w;
                            dominantKind[idx] = (byte)province.Kind;
                        }
                    }
                }
            }
        }

        return (dominantKind, minAge, weight);
    }

    private static (double[] Intensity, double[] Age) RasterizeGreenstoneBelts(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        CrustalArchitectureMap architecture,
        TectonicHistory history,
        double meanCellKm)
    {
        var length = width * height;
        var intensity = new double[length];
        var age = Fill(length, double.NaN);

        if (history.GreenstoneBelts is not { Count: > 0 } belts)
            return (intensity, age);

        var cratonIds = architecture.CratonIdSpan;
        var halfWidthKm = Math.Max(meanCellKm * 0.85, 65.0);

        foreach (var belt in belts)
        {
            foreach (var pt in belt.Points)
            {
                var stepX = Math.Max(1e-3, rows[pt.Y].StepXKm);
                var stepY = Math.Max(1e-3, rows[pt.Y].StepYKm);
                var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling(halfWidthKm / stepX)));
                var radiusY = Math.Min(height / 2, Math.Max(1, (int)Math.Ceiling(halfWidthKm / stepY)));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var idx = target.Y * width + target.X;
                        if (cratonIds[idx] != belt.CratonId)
                            continue;

                        var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                        if (dKm > halfWidthKm)
                            continue;

                        var val = TectonicNoise.SmoothStep(1.0 - dKm / halfWidthKm) * Math.Clamp(belt.Intensity, 0.35, 1.0);
                        if (val > intensity[idx])
                        {
                            intensity[idx] = val;
                            age[idx] = belt.AgeMa;
                        }
                    }
                }
            }
        }

        return (intensity, age);
    }

    private static (double[] Intensity, double[] Age, bool[] IsOceanic) RasterizePlumeTracks(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicHistory history,
        double meanCellKm)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var intensity = new double[length];
        var age = Fill(length, double.NaN);
        var isOceanic = new bool[length];

        if (history.PlumeTracks is not { Count: > 0 } tracks)
            return (intensity, age, isOceanic);

        var baseDomains = architecture.BaseDomainSpan;

        foreach (var track in tracks)
        {
            var count = Math.Min(track.TrackPoints.Count, track.TrackAgesMa.Count);
            for (var k = 0; k < count; k++)
            {
                var pt = track.TrackPoints[k];
                var ptAge = Math.Max(0.0, track.TrackAgesMa[k]);
                var radiusKm = Math.Max(meanCellKm * 0.95, ptAge <= 15.0 ? 165.0 : 115.0);
                var ageWeight = Math.Clamp(1.0 - ptAge / 150.0, 0.25, 1.0);
                var ptOcean = !mask.IsLand(pt) && (BaseCrustalDomainKind)baseDomains[pt.Y * width + pt.X] != BaseCrustalDomainKind.InlandWater;

                var stepX = Math.Max(1e-3, rows[pt.Y].StepXKm);
                var stepY = Math.Max(1e-3, rows[pt.Y].StepYKm);
                var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling(radiusKm / stepX)));
                var radiusY = Math.Max(1, (int)Math.Ceiling(radiusKm / stepY));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                        if (dKm > radiusKm)
                            continue;

                        var val = TectonicNoise.SmoothStep(1.0 - dKm / radiusKm) * Math.Clamp(track.Intensity, 0.30, 1.2) * ageWeight;
                        var idx = target.Y * width + target.X;
                        if (val > intensity[idx])
                        {
                            intensity[idx] = Math.Clamp(val, 0.0, 1.0);
                            isOceanic[idx] = ptOcean;
                        }

                        if (val >= 0.14)
                        {
                            age[idx] = MinAge(age[idx], ptAge);
                        }
                    }
                }
            }
        }

        return (intensity, age, isOceanic);
    }

    private static (double[] Intensity, byte[] Kind, byte[] Magmatism, double[] Age) RasterizeLargeIgneousProvinces(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicHistory history,
        double[] distToMorKm,
        double morHalfWidthKm,
        double meanCellKm,
        int spatialNoiseSeed)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var intensity = new double[length];
        var kind = new byte[length];
        var magmatism = new byte[length];
        var age = Fill(length, double.NaN);

        if (history.LargeIgneousProvinces is not { Count: > 0 } lips)
            return (intensity, kind, magmatism, age);

        var baseDomains = architecture.BaseDomainSpan;
        var cratonIds = architecture.CratonIdSpan;

        foreach (var lip in lips)
        {
            var radiusKm = Math.Max(meanCellKm * 1.10, lip.RadiusKm);
            var stepX = Math.Max(1e-3, rows[lip.Center.Y].StepXKm);
            var stepY = Math.Max(1e-3, rows[lip.Center.Y].StepYKm);
            var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling((radiusKm * 1.25) / stepX)));
            var radiusY = Math.Max(1, (int)Math.Ceiling((radiusKm * 1.25) / stepY));

            for (var dy = -radiusY; dy <= radiusY; dy++)
            {
                for (var dx = -radiusX; dx <= radiusX; dx++)
                {
                    if (!topology.TryResolve(lip.Center, dx, dy, out var target))
                        continue;

                    var idx = target.Y * width + target.X;
                    var isLand = mask.IsLand(target);
                    var baseDom = (BaseCrustalDomainKind)baseDomains[idx];
                    var isContinental = isLand || baseDom == BaseCrustalDomainKind.InlandWater;

                    if (lip.Kind == LargeIgneousProvinceKind.KimberliteField && (!isContinental || cratonIds[idx] == 0))
                        continue;
                    if (lip.Kind == LargeIgneousProvinceKind.AlkalineCarbonatiteComplex && !isContinental)
                        continue;
                    if (lip.Kind == LargeIgneousProvinceKind.ContinentalFloodBasalt && !isContinental && baseDom != BaseCrustalDomainKind.ContinentalShelf)
                        continue;
                    if (lip.Kind == LargeIgneousProvinceKind.OceanicPlateau && (isContinental || distToMorKm[idx] <= morHalfWidthKm))
                        continue;

                    var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                    var shapeNoise = TectonicNoise.SamplePhysicalField(
                        spatialContext, topology, rows, width, height, target.X, target.Y,
                        wavelengthKm: Math.Max(meanCellKm * 2.5, radiusKm * 0.85),
                        seed: unchecked(spatialNoiseSeed ^ (lip.Id * 6133) ^ 0x29A1),
                        octaves: 2);
                    var localRadiusKm = radiusKm * Math.Clamp(0.72 + shapeNoise * 0.52, 0.68, 1.22);
                    if (dKm > localRadiusKm)
                        continue;

                    var val = TectonicNoise.SmoothStep(1.0 - dKm / localRadiusKm) * Math.Clamp(lip.Intensity, 0.35, 1.25);
                    if (val > intensity[idx])
                    {
                        intensity[idx] = Math.Clamp(val, 0.0, 1.0);
                        kind[idx] = (byte)lip.Kind;
                        magmatism[idx] = (byte)lip.MagmatismKind;
                        age[idx] = Math.Max(0.0, lip.AgeMa);
                    }
                }
            }
        }

        return (intensity, kind, magmatism, age);
    }

    private static bool IsSubductionMode(BoundaryMode mode) => mode is
        BoundaryMode.OceanOceanSubduction or
        BoundaryMode.OceanContinentSubduction or
        BoundaryMode.ObliqueSubduction or
        BoundaryMode.AccretionaryBoundary;

    private static bool IsActiveMarginBoundaryMode(BoundaryMode mode) => mode is
        BoundaryMode.OceanOceanSubduction or
        BoundaryMode.OceanContinentSubduction or
        BoundaryMode.ObliqueSubduction or
        BoundaryMode.AccretionaryBoundary or
        BoundaryMode.ContinentContinentCollision or
        BoundaryMode.Transpression or
        BoundaryMode.PureTransform;

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private static double MinAge(double existing, double candidate)
    {
        if (!double.IsFinite(candidate) || candidate < 0.0)
            return existing;
        return double.IsNaN(existing) ? candidate : Math.Min(existing, candidate);
    }

    private static double[] Fill(int length, double value)
    {
        var result = new double[length];
        Array.Fill(result, value);
        return result;
    }
}
