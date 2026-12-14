using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using static MapRegionizer.Core.Terrain.ElevationNoise;

namespace MapRegionizer.Core.Terrain;

internal sealed record IsostaticBaseFields(
    double[] BaseElevation,
    double[] ActiveMarginFactor,
    double[] LipPlateauMask,
    double[] TrenchDepthFactor,
    double[] OceanicPlateauFactor);

/// <summary>
/// Builds the physical isostatic land base (Airy crustal root buoyancy, Pratt lithospheric buoyancy,
/// sedimentary basin load equilibrium, craton shield domes, continental macro-watershed swells,
/// young mantle plume thermal swells, stepped flood-basalt LIP plateaus, and positive multiplicative
/// passive/active coastal tapers) and continuous physical ocean bathymetry (Parsons-Sclater / Stein-Stein
/// lithosphere cooling, spreading-rate-dependent MOR axial morphology, asymmetric subduction trenches with
/// outer flexural rises, continuous domain-warped continental shelves and sigmoidal slopes, submarine
/// volcanic arc ridges, oceanic basalt plateaus, and age-progressive seamount/guyot plume chains).
/// </summary>
internal sealed class IsostaticBaseFieldBuilder
{
    private const double ReferenceContinentCrustKm = 36.5;
    private const double ReferenceContinentLithKm = 125.0;
    private const double ReferenceContinentElevationMeters = 235.0;

    public IsostaticBaseFields Build(ElevationInput context, CoastalFields coastalFields)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(coastalFields);

        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var noise = context.Noise3D;
        var options = context.Options;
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

        // 1. Precompute physical-kilometer distance and metadata fields for active boundaries and arcs.
        var activeMarginRadiusKm = ClampPhysicalKm(420.0, meanCellKm * 1.4, extentKm * 0.14);
        var activeMarginFactor = BuildActiveMarginFactor(context, activeMarginRadiusKm);

        var morMaxDistKm = ClampPhysicalKm(360.0, meanCellKm * 1.5, extentKm * 0.12);
        var morField = BuildMidOceanRidgeField(context, morMaxDistKm);

        var trenchMaxDistKm = ClampPhysicalKm(290.0, meanCellKm * 1.6, extentKm * 0.10);
        var trenchField = BuildSubductionTrenchField(context, trenchMaxDistKm);

        var arcMaxDistKm = ClampPhysicalKm(190.0, meanCellKm * 1.3, extentKm * 0.08);
        var arcField = BuildSubmarineVolcanicArcField(context, arcMaxDistKm);

        // 2. Flexurally smoothed continental crust thickness, lithospheric thickness, and shield exposure.
        var flexuralSigmaKm = ClampPhysicalKm(65.0, meanCellKm * 0.65, extentKm * 0.032);
        var (flexCrustKm, flexLithKm, flexShieldExposure) = BuildFlexuralContinentalFields(context, isLandLike, flexuralSigmaKm);

        // 3. Mantle plume thermal swells (land & ocean) and oceanic seamount/guyot chains.
        var (landPlumeSwell, oceanPlumeSwell, oceanSeamountUplift) = BuildPlumeTopographyFields(context, isLandLike);

        // 4. Large Igneous Provinces: stepped continental flood-basalt plateaus & submarine oceanic plateaus.
        var (landLipPlateau, lipPlateauMask, oceanLipPlateau, oceanicPlateauFactor) = BuildLargeIgneousTopographyFields(context, isLandLike);

        // 5. Assemble final per-cell physical base elevation (land isostasy + ocean bathymetry).
        var baseElevation = new double[length];
        var trenchDepthFactor = new double[length];

        var passiveTaperKm = ClampPhysicalKm(225.0, meanCellKm * 1.35, extentKm * 0.11);
        var activeTaperKm = ClampPhysicalKm(95.0, meanCellKm * 0.95, extentKm * 0.055);
        var passiveShelfKm = coastalFields.PassiveShelfWidthKm;
        var activeShelfKm = coastalFields.ActiveShelfWidthKm;
        var passiveSlopeKm = ClampPhysicalKm(185.0, meanCellKm * 1.2, extentKm * 0.09);
        var activeSlopeKm = ClampPhysicalKm(95.0, meanCellKm * 0.9, extentKm * 0.055);
        var trenchHalfWidthKm = ClampPhysicalKm(92.0, meanCellKm * 1.20, extentKm * 0.048);
        var morHalfWidthKm = ClampPhysicalKm(185.0, meanCellKm * 1.45, extentKm * 0.085);
        var arcHalfWidthKm = ClampPhysicalKm(155.0, meanCellKm * 1.35, extentKm * 0.070);

        var volcanismScale = Math.Clamp(options.VolcanismInfluence / 0.6, 0.0, 2.2);
        var mountainRootScale = Math.Clamp(0.35 + 0.65 * (options.Mountaininess / 0.8), 0.15, 2.0);
        var ancientReliefScale = Math.Clamp(options.AncientOrogenReliefFactor, 0.0, 2.5);
        var plateauScale = Math.Clamp(options.PlateauInfluence, 0.0, 2.5);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            var localStepKm = 0.5 * (metrics.Rows[y].StepXKm + metrics.Rows[y].StepYKm);

            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var activeMargin = activeMarginFactor[idx];

                if (isLandLike[idx])
                {
                    baseElevation[idx] = ComputeIsostaticLandBase(
                        context,
                        x,
                        y,
                        idx,
                        localStepKm,
                        activeMargin,
                        flexCrustKm[idx],
                        flexLithKm[idx],
                        flexShieldExposure[idx],
                        landPlumeSwell[idx],
                        landLipPlateau[idx],
                        lipPlateauMask[idx],
                        passiveTaperKm,
                        activeTaperKm,
                        mountainRootScale,
                        ancientReliefScale);
                }
                else
                {
                    baseElevation[idx] = ComputePhysicalOceanBase(
                        context,
                        x,
                        y,
                        idx,
                        localStepKm,
                        activeMargin,
                        morField,
                        trenchField,
                        arcField,
                        oceanPlumeSwell[idx],
                        oceanSeamountUplift[idx],
                        oceanLipPlateau[idx],
                        oceanicPlateauFactor[idx],
                        passiveShelfKm,
                        activeShelfKm,
                        passiveSlopeKm,
                        activeSlopeKm,
                        trenchHalfWidthKm,
                        morHalfWidthKm,
                        arcHalfWidthKm,
                        volcanismScale,
                        plateauScale,
                        out var localTrenchFactor);
                    trenchDepthFactor[idx] = localTrenchFactor;
                }
            }
        }

        return new IsostaticBaseFields(
            baseElevation,
            activeMarginFactor,
            lipPlateauMask,
            trenchDepthFactor,
            oceanicPlateauFactor);
    }

    private static double ComputeIsostaticLandBase(
        ElevationInput context,
        int x,
        int y,
        int idx,
        double localStepKm,
        double activeMargin,
        double crustKm,
        double lithKm,
        double shieldExposure,
        double plumeSwellMeters,
        double lipPlateauMeters,
        double lipMask,
        double passiveTaperKm,
        double activeTaperKm,
        double mountainRootScale,
        double ancientReliefScale)
    {
        var noise = context.Noise3D;
        var crustKind = context.CrustFields.GetCrust(x, y);
        var provinceKind = context.CrustFields.GetProvinceKind(x, y);
        var orogenEpoch = context.OrogenProvinces.GetEpoch(x, y);

        var distToWaterKm = context.DistanceToWaterKm[idx];
        var effectiveCoastDistKm = double.IsFinite(distToWaterKm)
            ? Math.Max(0.0, distToWaterKm - 0.5 * localStepKm)
            : double.PositiveInfinity;

        // 1. Airy isostatic crustal-root buoyancy (concave above 46.5 km so thickened Alpine roots
        //    form realistic 1.5..3.0 km mountain pedestals without over-clipping structural ridges/passes).
        //    Deep orogenic roots (> 42 km) are flexurally attenuated near thin oceanic/strait margins and on
        //    narrow islands/peninsulas where lateral continental confinement is absent.
        var deltaT = crustKm - ReferenceContinentCrustKm;
        double airyMeters;
        if (deltaT >= 0.0)
        {
            var moderateExcess = Math.Min(deltaT, 10.0);
            var deepRootExcess = Math.Max(0.0, deltaT - 10.0);

            // Allow AncientOrogenReliefFactor to tune non-Alpine ancient fold-belt crustal root prominence.
            var isAncientOrogen = orogenEpoch is not (OrogenicEpoch.None or OrogenicEpoch.Alpine) ||
                                  provinceKind == TectonicProvinceKind.AncientFoldBelt;
            if (isAncientOrogen && orogenEpoch != OrogenicEpoch.Alpine)
            {
                var ancientExcess = Math.Max(0.0, crustKm - 38.5);
                var platformPart = Math.Min(moderateExcess, Math.Max(0.0, 38.5 - ReferenceContinentCrustKm));
                airyMeters = platformPart * 102.0 + ancientExcess * 102.0 * ancientReliefScale;
            }
            else
            {
                // Scale deep Alpine roots (> 42 km) gently with Mountaininess and lithospheric coastal confinement
                // while keeping platforms and normal cratons unaffected.
                var normalPart = Math.Min(moderateExcess, Math.Max(0.0, 42.0 - ReferenceContinentCrustKm));
                var upperModerate = Math.Max(0.0, moderateExcess - normalPart);
                var rootCoastFactor = double.IsFinite(effectiveCoastDistKm)
                    ? Lerp(0.28, 1.0, SmoothStep(Math.Clamp(effectiveCoastDistKm / 145.0, 0.0, 1.0)))
                    : 1.0;
                var rootEnclosureFactor = Lerp(0.45, 1.0, SmoothStep(Math.Clamp((context.LandEnclosure[idx] - 0.28) / 0.34, 0.0, 1.0)));
                var deepRootConfinement = Math.Min(rootCoastFactor, Lerp(rootCoastFactor, rootEnclosureFactor, 0.55));
                airyMeters = normalPart * 102.0 + (upperModerate * 102.0 + deepRootExcess * 72.0) * mountainRootScale * deepRootConfinement;
            }
        }
        else
        {
            // Gently lower thinned continental crust without driving coastal plains negative.
            airyMeters = Math.Max(-190.0, deltaT * 24.0);
        }

        // 2. Pratt lithospheric mantle thermal buoyancy (cold dense craton keels compensate thickened
        //    craton crust so platforms stay around ~280..380 m; hot thinned asthenosphere adds buoyancy).
        var deltaL = lithKm - ReferenceContinentLithKm;
        var prattMeters = deltaL >= 0.0
            ? -Math.Min(285.0, deltaL * 2.55)
            : Math.Min(165.0, -deltaL * 2.40);

        // 3. Sedimentary basin flexural load & cover equilibrium.
        var basinKind = context.SedimentaryBasins?.GetBasinKind(x, y) ?? SedimentaryBasinKind.None;
        var sedThickKm = context.SedimentaryBasins?.GetSedimentThicknessKm(x, y) ?? 0.0;
        var sedimentAdjustment = 0.0;
        var basinDamping = 0.0;

        if (sedThickKm > 0.01 && basinKind != SedimentaryBasinKind.None)
        {
            switch (basinKind)
            {
                case SedimentaryBasinKind.IntracratonicSag:
                    sedimentAdjustment = -Math.Clamp(sedThickKm * 42.0, 0.0, 225.0);
                    basinDamping = Math.Clamp(sedThickKm / 3.5, 0.25, 0.85);
                    break;
                case SedimentaryBasinKind.Foreland:
                    // Attenuate foreland pull where an adjacent thick Alpine root dominates.
                    var rootGuard = 1.0 - SmoothStep(Math.Clamp((crustKm - 44.0) / 10.0, 0.0, 1.0));
                    sedimentAdjustment = -Math.Clamp(sedThickKm * 36.0, 0.0, 235.0) * rootGuard;
                    basinDamping = Math.Clamp(sedThickKm / 4.5, 0.25, 0.80) * rootGuard;
                    break;
                case SedimentaryBasinKind.PassiveMargin:
                    sedimentAdjustment = -Math.Clamp(sedThickKm * 18.0, 0.0, 115.0);
                    basinDamping = Math.Clamp(sedThickKm / 5.0, 0.20, 0.70);
                    break;
                case SedimentaryBasinKind.Aulacogen:
                    sedimentAdjustment = -Math.Clamp(sedThickKm * 28.0, 0.0, 165.0);
                    basinDamping = Math.Clamp(sedThickKm / 4.5, 0.20, 0.75);
                    break;
                case SedimentaryBasinKind.RiftGraben:
                case SedimentaryBasinKind.BackArc:
                    sedimentAdjustment = -Math.Clamp(sedThickKm * 24.0, 0.0, 145.0);
                    basinDamping = Math.Clamp(sedThickKm / 5.0, 0.15, 0.65);
                    break;
                case SedimentaryBasinKind.Intermontane:
                    // Preserve high intermontane basin elevation relative to its surrounding fold belt.
                    sedimentAdjustment = -Math.Clamp(sedThickKm * 20.0, 0.0, 85.0);
                    basinDamping = Math.Clamp(sedThickKm / 4.0, 0.25, 0.75);
                    break;
            }
        }
        else if (provinceKind == TectonicProvinceKind.IntracratonicBasin)
        {
            sedimentAdjustment = -110.0;
            basinDamping = 0.55;
        }
        else if (provinceKind == TectonicProvinceKind.ForelandBasin)
        {
            sedimentAdjustment = -95.0;
            basinDamping = 0.50;
        }

        // 4. Exposed crystalline craton shield domes & rolling upland macro-relief.
        var shieldSignal = SmoothStep(Math.Clamp((shieldExposure - 0.34) / 0.52, 0.0, 1.0));
        var shieldMeters = 0.0;
        if (shieldSignal > 1e-4)
        {
            var shieldDome = noise.DomainWarpedFbm(x, y, 980.0, 520.0, 180.0, salt: 0x4A11, octaves: 3);
            var shieldRolling = noise.Fbm(x, y, 360.0, salt: 0x4A17, octaves: 3);
            shieldMeters = shieldSignal * (145.0 + shieldDome * 290.0 + shieldRolling * 115.0);
        }

        // 5. Broad continental macro-watershed swells & mesoscale undulations (prevents flat pancake continents
        //    and guides realistic continental-scale river drainage divides).
        var macroWatershed = (noise.DomainWarpedFbm(x, y, 1850.0, 920.0, 320.0, salt: 0x4B21, octaves: 3) - 0.5) * 2.0;
        var mesoUndulation = (noise.Fbm(x, y, 740.0, salt: 0x4B29, octaves: 3) - 0.5) * 2.0;
        var flatMask = Math.Clamp(1.0 - Math.Max(basinDamping * 0.65, lipMask * 0.55), 0.25, 1.0);
        var macroMeters = (macroWatershed * 135.0 + mesoUndulation * 65.0) * flatMask;

        // Subtle terrane/arc baseline buoyancy when CrustThicknessKm is synthetic or minimal.
        var crustKindBonus = crustKind switch
        {
            CrustKind.Arc => 95.0,
            CrustKind.Terrane => 45.0,
            _ => 0.0
        };

        // Fallback when TectonicHistory LIP metadata is absent (e.g., minimal synthetic test setups).
        var fallbackLipMeters = lipPlateauMeters <= 0.0 &&
                                context.TectonicHistory?.LargeIgneousProvinces is not { Count: > 0 } &&
                                provinceKind == TectonicProvinceKind.LargeIgneousProvince
            ? 420.0 * Math.Clamp(context.Options.PlateauInfluence, 0.0, 2.5)
            : 0.0;

        // Combine regional continental equilibrium (always strictly positive inland unless deep rift graben).
        var rawEquilibrium =
            ReferenceContinentElevationMeters +
            airyMeters +
            prattMeters +
            sedimentAdjustment +
            shieldMeters +
            macroMeters +
            crustKindBonus +
            plumeSwellMeters +
            lipPlateauMeters +
            fallbackLipMeters;

        var minEquilibrium = provinceKind == TectonicProvinceKind.ContinentalRift ? 42.0 : 82.0;
        var inlandEquilibrium = Math.Max(minEquilibrium, rawEquilibrium);

        // 6. Multiplicative positive coastal taper (passive: wide gentle coastal plains;
        //    active: steep rapid rise for Andean/Cordilleran margins; zero negative base on passive coasts!).
        var widthNoise = noise.DomainWarpedFbm(x, y, 680.0, 360.0, 140.0, salt: 0x4C31, octaves: 2);
        var localTaperKm = Lerp(passiveTaperKm, activeTaperKm, activeMargin) * Math.Clamp(0.72 + widthNoise * 0.56, 0.65, 1.35);

        var coastFloorNoise = noise.Fbm(x, y, 260.0, salt: 0x4C39, octaves: 2);
        var passiveCoastFloor = 16.0 + coastFloorNoise * 22.0; // 16..38 m natural beach/coastal lowland transition
        var activeCoastFloor = 38.0 + coastFloorNoise * 62.0;  // 38..100 m steeper active margin cliffs/forearc
        var coastFloor = Lerp(passiveCoastFloor, activeCoastFloor, activeMargin);

        double coastalTaper;
        if (!double.IsFinite(distToWaterKm))
        {
            coastalTaper = 1.0;
        }
        else
        {
            // Offset by half a cell so the outermost land ring sits right at the coastal transition
            // consistently across coarse (400x200) and high-resolution (1024x512+) grids.
            var effectiveDistKm = Math.Max(0.0, distToWaterKm - 0.50 * localStepKm);
            var normalized = Math.Clamp(effectiveDistKm / Math.Max(1.0, localTaperKm), 0.0, 1.0);
            var smooth = SmoothStep(normalized);
            var exponent = Lerp(0.86, 0.68, activeMargin);
            coastalTaper = Math.Pow(smooth, exponent);
        }

        // Keep shoreline floor gently bounded below equilibrium if equilibrium is low.
        var effectiveFloor = Math.Min(coastFloor, inlandEquilibrium);
        var result = effectiveFloor + (inlandEquilibrium - effectiveFloor) * coastalTaper;

        return double.IsFinite(result)
            ? Math.Clamp(result, context.Options.MinLandElevationMeters, context.Options.MaxElevationMeters)
            : ReferenceContinentElevationMeters;
    }

    private static double ComputePhysicalOceanBase(
        ElevationInput context,
        int x,
        int y,
        int idx,
        double localStepKm,
        double activeMargin,
        MorDistanceField morField,
        TrenchDistanceField trenchField,
        VolcanicArcField arcField,
        double oceanPlumeSwellMeters,
        double oceanSeamountUpliftMeters,
        double oceanLipPlateauMeters,
        double oceanicPlateauFactor,
        double passiveShelfKm,
        double activeShelfKm,
        double passiveSlopeKm,
        double activeSlopeKm,
        double trenchHalfWidthKm,
        double morHalfWidthKm,
        double arcHalfWidthKm,
        double volcanismScale,
        double plateauScale,
        out double trenchFactor)
    {
        var noise = context.Noise3D;
        var options = context.Options;
        var crustKind = context.CrustFields.GetCrust(x, y);
        var provinceKind = context.CrustFields.GetProvinceKind(x, y);

        // 1. Parsons-Sclater / Stein-Stein thermal plate cooling depth from oceanic lithosphere age.
        var oceanicAge = context.CrustFields.GetOceanicAge(x, y);
        if (!double.IsFinite(oceanicAge))
        {
            // On shelf/slope cells where OceanicAge is NaN, estimate mature margin basement age
            // (smoothly blended into the continental shelf/slope curve below).
            oceanicAge = double.IsFinite(morField.DistanceKm[idx])
                ? Math.Clamp(morField.DistanceKm[idx] / 32.0, 8.0, 140.0)
                : Lerp(110.0, 68.0, activeMargin);
        }

        oceanicAge = Math.Clamp(oceanicAge, 0.0, 220.0);
        var youngAge = Math.Min(oceanicAge, 75.0);
        var oldAge = Math.Max(0.0, oceanicAge - 75.0);
        // Smooth hydrothermal regularization around t=0 avoids a 1-cell cusp at the MOR crest:
        // -2550 m at 0 Ma -> -5085 m at 75 Ma -> asymptotic -5815 m at 220 Ma.
        const double ageRegularization = 1.8;
        var rootCooling = Math.Sqrt(youngAge + ageRegularization) - Math.Sqrt(ageRegularization);
        var thermalDepth = -2550.0 - 342.0 * rootCooling - 800.0 * (1.0 - Math.Exp(-oldAge / 65.0));

        // Broad abyssal plain & fracture-zone topographic undulation.
        var abyssalMacro = (noise.DomainWarpedFbm(x, y, 1250.0, 620.0, 220.0, salt: 0x5101, octaves: 3) - 0.5) * 2.0;
        var abyssalMeso = (noise.Fbm(x, y, 420.0, salt: 0x5107, octaves: 3) - 0.5) * 2.0;
        var deepDepth = thermalDepth + abyssalMacro * 175.0 + abyssalMeso * 70.0;

        // Warm back-arc oceanic basins sit moderately shallower than cold abyssal plains.
        if (provinceKind == TectonicProvinceKind.BackArcOceanic)
        {
            var lithKm = context.CrustFields.GetLithosphereThicknessKm(x, y);
            var warmFactor = lithKm > 1.0 ? Math.Clamp((75.0 - lithKm) / 45.0, 0.0, 1.0) : 0.45;
            deepDepth += 320.0 + warmFactor * 480.0;
        }

        // 2. Mid-Ocean Ridge axial morphology (slow-spreading axial rift valley vs fast-spreading dome).
        var morDistKm = morField.DistanceKm[idx];
        if (double.IsFinite(morDistKm) && morDistKm < morHalfWidthKm * 2.2)
        {
            var spreadRate = morField.SpreadingRate[idx];
            var morActivity = Math.Clamp(morField.Activity[idx], 0.35, 1.3);
            var segNoise = 0.76 + noise.Fbm(x, y, 360.0, salt: 0x5203, octaves: 2) * 0.48;
            var slowness = 1.0 - SmoothStep(Math.Clamp((spreadRate - 0.55) / 0.55, 0.0, 1.0));
            var normalizedMor = morDistKm / Math.Max(1.0, morHalfWidthKm);

            // Broad axial crest dome (fast spreading peaks on axis; slow spreading has raised flanks + axial rift).
            var dome = Math.Exp(-normalizedMor * normalizedMor * 1.05);
            var fastDomeMeters = (210.0 + 100.0 * morActivity) * dome * segNoise;

            // Slow-spreading flanks peaking around ~0.58 * morHalfWidthKm + softer axial rift valley on crest.
            var flankCenter = normalizedMor - 0.58;
            var flankRidge = Math.Exp(-flankCenter * flankCenter * 2.9);
            var axialValley = Math.Exp(-normalizedMor * normalizedMor * 4.8);
            var slowStructureMeters = ((265.0 + 105.0 * morActivity) * flankRidge - (260.0 + 110.0 * morActivity) * axialValley) * segNoise;

            var morOffset = Lerp(fastDomeMeters, slowStructureMeters, slowness);
            if (morField.IsBackArc[idx])
                morOffset *= 0.65;

            deepDepth += morOffset;
        }

        // 3. Asymmetric deep subduction trenches (deepest along axis & SubductingPlate) + outer flexural rise.
        trenchFactor = 0.0;
        var trenchDistKm = trenchField.DistanceKm[idx];
        if (double.IsFinite(trenchDistKm) && trenchDistKm < trenchHalfWidthKm * 3.0)
        {
            var cellPlate = context.PlateDomains.GetPlate(x, y).Value;
            var subPlate = trenchField.SubductingPlateId[idx];
            // Rasterized boundary cells can lie on either side of the plate interface; treat the immediate
            // trench axis (<= ~1 cell) as full trench depth while keeping off-axis asymmetry on SubductingPlate.
            var onTrenchAxis = trenchDistKm <= Math.Max(localStepKm * 1.05, 45.0);
            var onSubductingSide = subPlate == 0 || cellPlate == subPlate || onTrenchAxis;

            var slabAge = trenchField.SlabAgeMa[idx] > 0.0 ? trenchField.SlabAgeMa[idx] : oceanicAge;
            var ageFactor = Math.Clamp(0.48 + (slabAge / 150.0) * 0.65, 0.48, 1.20);
            var convFactor = Math.Clamp(0.46 + trenchField.Convergence[idx] * 0.56 + trenchField.Activity[idx] * 0.24, 0.48, 1.35);
            var alongNoise = 0.82 + noise.Fbm(x, y, 300.0, salt: 0x5309, octaves: 2) * 0.36;

            var baseTrenchDrop = trenchField.IsOceanOcean[idx]
                ? 3100.0
                : trenchField.IsAccretionary[idx]
                    ? 1350.0
                    : 2650.0;

            if (onSubductingSide)
            {
                var u = trenchDistKm / Math.Max(1.0, trenchHalfWidthKm);
                var troughProfile = Math.Exp(-u * u * 1.75);
                var trenchDrop = baseTrenchDrop * ageFactor * convFactor * alongNoise * troughProfile;
                deepDepth -= trenchDrop;
                trenchFactor = Math.Clamp(troughProfile * convFactor, 0.0, 1.0);

                // Outer flexural rise (elastic plate bending bulge seaward of trench at ~1.6..2.7 * halfWidth).
                if (subPlate == 0 || cellPlate == subPlate)
                {
                    var bulgeCenter = u - 1.90;
                    var outerRise = Math.Exp(-bulgeCenter * bulgeCenter * 2.1) * 230.0 * Math.Clamp(ageFactor * 0.85, 0.4, 1.1);
                    deepDepth += outerRise;
                }
            }
            else
            {
                // Steeper forearc inner wall descending into the trench on the overriding plate.
                var uOver = trenchDistKm / Math.Max(1.0, trenchHalfWidthKm * 0.62);
                var forearcTrough = Math.Exp(-uOver * uOver * 2.1) * 0.58;
                deepDepth -= baseTrenchDrop * 0.68 * ageFactor * convFactor * alongNoise * forearcTrough;
                trenchFactor = Math.Clamp(forearcTrough * 0.65, 0.0, 1.0);
            }
        }

        // 4. Submarine volcanic arc ridges along VolcanicArcPoints (broad submerged ridge on overriding plate).
        var arcDistKm = arcField.DistanceKm[idx];
        if (double.IsFinite(arcDistKm) && arcDistKm < arcHalfWidthKm * 1.8 && volcanismScale > 0.0)
        {
            var arcNorm = Math.Clamp(1.0 - arcDistKm / Math.Max(1.0, arcHalfWidthKm * 1.6), 0.0, 1.0);
            var arcRidge = SmoothStep(arcNorm);
            var arcPeaks = noise.Fbm(x, y, 260.0, salt: 0x5407, octaves: 3);
            var arcStrength = arcRidge * (0.55 + arcPeaks * 0.45) * Math.Clamp(arcField.Activity[idx], 0.45, 1.25);
            // Submarine volcanic arc ridge rises broadly to ~-2300..-1050 m (avoiding razor-thin bright cyan threads).
            var targetArcDepth = Lerp(-2350.0, -1050.0, Math.Clamp(arcStrength * volcanismScale, 0.0, 1.0));
            var arcBlend = Math.Clamp(arcRidge * 0.72 * Math.Min(1.15, volcanismScale), 0.0, 0.80);
            if (targetArcDepth > deepDepth)
                deepDepth = Lerp(deepDepth, targetArcDepth, arcBlend);
        }
        else if (crustKind == CrustKind.Arc && volcanismScale > 0.0)
        {
            deepDepth = Math.Min(-850.0, deepDepth + 750.0 * Math.Min(1.3, volcanismScale));
        }

        // 5. Oceanic basalt plateaus (LIPs) & fallback for thickened oceanic plateau crust.
        if (oceanLipPlateauMeters > 1.0)
        {
            var plateauDepth = Math.Min(-420.0, deepDepth + oceanLipPlateauMeters);
            // Flat-topped Ontong Java / Kerguelen style submarine plateau crest at ~-1650..-520 m.
            var crestTarget = Lerp(-1650.0, -520.0, Math.Clamp(oceanicPlateauFactor, 0.0, 1.0));
            var plateauBlend = Math.Clamp(oceanicPlateauFactor * 0.88 * Math.Min(1.25, plateauScale), 0.0, 0.92);
            deepDepth = Math.Max(plateauDepth, Lerp(deepDepth, crestTarget, plateauBlend));
        }
        else if (provinceKind == TectonicProvinceKind.OceanicPlateau && plateauScale > 0.0)
        {
            var crustKm = context.CrustFields.GetCrustThicknessKm(x, y);
            var thickBonus = crustKm > 10.0 ? (crustKm - 8.5) * 215.0 : 2200.0;
            deepDepth = Math.Min(-520.0, deepDepth + thickBonus * plateauScale);
        }

        // 6. Oceanic mantle plume broad swells & age-progressive seamount/guyot chains.
        if (oceanPlumeSwellMeters > 0.5 || oceanSeamountUpliftMeters > 0.5)
        {
            var plumeTotal = oceanPlumeSwellMeters + oceanSeamountUpliftMeters;
            deepDepth = Math.Min(-110.0, deepDepth + plumeTotal);
        }

        // 7. Continuous domain-warped continental shelf & sigmoidal continental slope (zero discrete rings!).
        var distToLandKm = context.DistanceToLandKm[idx];
        double bathymetry;

        if (!double.IsFinite(distToLandKm))
        {
            bathymetry = deepDepth;
        }
        else
        {
            var shelfWarp = noise.DomainWarpedFbm(x, y, 760.0, 380.0, 150.0, salt: 0x5501, octaves: 3);
            var edgeDetail = noise.Fbm(x, y, 290.0, salt: 0x5509, octaves: 2);
            var bankNoise = noise.Fbm(x, y, 340.0, salt: 0x5513, octaves: 2);

            var widthMod = Math.Clamp(0.68 + shelfWarp * 0.68, 0.64, 1.38);
            var localShelfKm = Lerp(passiveShelfKm, activeShelfKm, activeMargin) * widthMod;
            // Steeply narrow the forearc wall when a subduction trench lies directly offshore (Peru-Chile style).
            var trenchSlopeCompression = Lerp(1.0, 0.56, trenchFactor);
            var localSlopeKm = Lerp(passiveSlopeKm, activeSlopeKm, activeMargin) *
                               Math.Clamp(0.76 + edgeDetail * 0.48, 0.72, 1.28) *
                               trenchSlopeCompression;

            // Offset by half a cell so the shoreline ring starts cleanly right off the beach.
            var effectiveDistKm = Math.Max(0.0, distToLandKm - 0.45 * localStepKm);
            // Organic lateral warping of the shelf edge (proportional to shelf width so active margins stay crisp).
            var edgeWarpKm = (edgeDetail - 0.5) * Math.Min(localShelfKm * 0.42, 65.0);
            var warpedDistKm = Math.Max(0.0, effectiveDistKm + edgeWarpKm);

            if (localShelfKm <= 1e-3)
            {
                var tSlopeZero = Math.Clamp(warpedDistKm / Math.Max(1.0, localSlopeKm * 1.45), 0.0, 1.0);
                var slopeCurveZero = SmoothStep(tSlopeZero);
                var shoreDepthZero = -18.0 - (1.0 - bankNoise) * 14.0;
                bathymetry = Lerp(shoreDepthZero, deepDepth, slopeCurveZero);
            }
            else
            {
                var tShelf = Math.Clamp(warpedDistKm / localShelfKm, 0.0, 1.0);
                // Continuous shelf profile: -15 m at shore -> -210 m at the shelf break, with gentle banks/shoals.
                var shelfDepth = -15.0 - Math.Pow(tShelf, 1.38) * 195.0 + (bankNoise - 0.5) * 38.0 * (1.0 - tShelf * 0.35);
                shelfDepth = Math.Clamp(shelfDepth, -245.0, -5.0);

                if (warpedDistKm <= localShelfKm)
                {
                    // Gentle preview of the slope near the outer shelf edge for C1 smoothness.
                    var outerShelfRamp = SmoothStep(Math.Clamp((tShelf - 0.82) / 0.18, 0.0, 1.0));
                    var slopePreview = Lerp(shelfDepth, Math.Max(deepDepth, -680.0), outerShelfRamp * 0.14);
                    bathymetry = slopePreview;
                }
                else
                {
                    // Smooth sigmoidal continental slope transitioning seamlessly from shelf break into deep ocean.
                    var tSlope = Math.Clamp((warpedDistKm - localShelfKm) / Math.Max(1.0, localSlopeKm * 1.50), 0.0, 1.0);
                    // Add a subtle continental rise apron at the base of passive slopes.
                    var slopeCurve = SmoothStep(tSlope);
                    var riseShaping = Lerp(Math.Pow(slopeCurve, 0.92), Math.Pow(slopeCurve, 0.78), activeMargin);
                    var shelfEdgeStart = Lerp(shelfDepth, Math.Max(deepDepth, -680.0), 0.14);
                    bathymetry = Lerp(shelfEdgeStart, deepDepth, riseShaping);
                }
            }

            // 8. Semi-enclosed & epicontinental sea shallowing (from physical-km LandEnclosure),
            //    preserving deep active trenches and submarine rift troughs.
            var enclosure = context.LandEnclosure[idx];
            if (enclosure > 0.44 && distToLandKm <= 620.0 && trenchFactor < 0.25)
            {
                var enclosureStrength = SmoothStep(Math.Clamp((enclosure - 0.44) / 0.38, 0.0, 1.0));
                var distRatio = Math.Clamp(distToLandKm / 620.0, 0.0, 1.0);
                var enclosedTarget = -140.0 - distRatio * 1350.0;
                var blend = enclosureStrength * (1.0 - trenchFactor * 3.0) * 0.52;
                if (enclosedTarget > bathymetry && blend > 0.0)
                    bathymetry = Lerp(bathymetry, enclosedTarget, blend);
            }
        }

        // Apply SeaDepthScale and honor configured bathymetry bounds.
        var scaled = bathymetry * options.SeaDepthScale;
        if (!double.IsFinite(scaled))
            scaled = -3600.0 * options.SeaDepthScale;

        return Math.Clamp(scaled, options.MinOceanDepthMeters, options.MaxSeaElevationMeters);
    }

    private static double[] BuildActiveMarginFactor(ElevationInput context, double radiusKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;

        var activeBoundarySeeds = new bool[length];
        var anySeed = false;

        foreach (var seg in context.Boundaries.Segments)
        {
            var isActiveMarginBoundary = seg.BoundaryMode is
                BoundaryMode.OceanContinentSubduction or
                BoundaryMode.OceanOceanSubduction or
                BoundaryMode.ObliqueSubduction or
                BoundaryMode.AccretionaryBoundary or
                BoundaryMode.ContinentContinentCollision or
                BoundaryMode.Transpression or
                BoundaryMode.PureTransform;

            if (!isActiveMarginBoundary)
                continue;

            foreach (var pt in seg.Points)
            {
                activeBoundarySeeds[pt.Y * width + pt.X] = true;
                anySeed = true;
            }
        }

        var distToActiveKm = anySeed
            ? TectonicSpatialMath.ComputeWeightedDistanceKm(width, height, topology, rows, i => activeBoundarySeeds[i], radiusKm * 1.25)
            : Fill(length, double.PositiveInfinity);

        // Combine smooth boundary proximity with smoothed CoastalZoneKind.ActiveMargin so there are never sharp steps.
        var rawCoastalActive = new double[length];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var boundaryProx = double.IsFinite(distToActiveKm[idx])
                    ? SmoothStep(Math.Clamp(1.0 - distToActiveKm[idx] / Math.Max(1.0, radiusKm), 0.0, 1.0))
                    : 0.0;
                var coastalTag = context.CrustFields.GetCoastalZone(x, y) == CoastalZoneKind.ActiveMargin ? 0.85 : 0.0;
                var activeRiftCoast = context.RiftProvinces.GetRiftInfluence(x, y) >= 0.35 &&
                                      context.DistanceToWaterKm[idx] <= 260.0
                    ? 0.55
                    : 0.0;

                rawCoastalActive[idx] = Math.Max(boundaryProx, Math.Max(coastalTag, activeRiftCoast));
            }
        }

        var smoothSigmaKm = ClampPhysicalKm(95.0, metrics.MeanCellKm * 0.85, metrics.CharacteristicExtentKm * 0.045);
        var smoothed = metrics.SmoothFieldPhysicalKm(rawCoastalActive, smoothSigmaKm);
        for (var i = 0; i < length; i++)
            smoothed[i] = Math.Clamp(smoothed[i], 0.0, 1.0);

        return smoothed;
    }

    private static (double[] CrustKm, double[] LithKm, double[] ShieldExposure) BuildFlexuralContinentalFields(
        ElevationInput context,
        bool[] isLandLike,
        double sigmaKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;

        var landWeight = new double[length];
        var weightedCrust = new double[length];
        var weightedLith = new double[length];
        var weightedShield = new double[length];

        var hasArchitecture = context.CrustalArchitecture is not null;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                landWeight[idx] = 1.0;

                var rawCrust = context.CrustFields.GetCrustThicknessKm(x, y);
                if (!double.IsFinite(rawCrust) || rawCrust <= 1.0)
                {
                    rawCrust = context.CrustFields.GetCrust(x, y) switch
                    {
                        CrustKind.Arc => 44.0,
                        CrustKind.Terrane => 40.0,
                        CrustKind.Rift => 30.0,
                        CrustKind.Shelf => 32.5,
                        _ => ReferenceContinentCrustKm
                    };
                }

                var rawLith = context.CrustFields.GetLithosphereThicknessKm(x, y);
                if (!double.IsFinite(rawLith) || rawLith <= 1.0)
                {
                    rawLith = context.CrustFields.GetCratonId(x, y) > 0 ? 195.0 : ReferenceContinentLithKm;
                }

                var rawShield = hasArchitecture
                    ? Math.Clamp(context.CrustalArchitecture!.GetCratonShieldExposure(x, y), 0.0, 1.0)
                    : context.CrustFields.GetProvinceKind(x, y) == TectonicProvinceKind.CratonShield ? 0.85 : 0.0;

                weightedCrust[idx] = rawCrust;
                weightedLith[idx] = rawLith;
                weightedShield[idx] = rawShield;
            }
        }

        // Masked normalized Gaussian blur prevents ocean crust (6..8 km) from leaking into coastal continents.
        var smoothWeight = metrics.SmoothFieldPhysicalKm(landWeight, sigmaKm);
        var smoothCrust = metrics.SmoothFieldPhysicalKm(weightedCrust, sigmaKm);
        var smoothLith = metrics.SmoothFieldPhysicalKm(weightedLith, sigmaKm);
        var smoothShield = metrics.SmoothFieldPhysicalKm(weightedShield, sigmaKm);

        var flexCrust = new double[length];
        var flexLith = new double[length];
        var flexShield = new double[length];

        for (var i = 0; i < length; i++)
        {
            if (!isLandLike[i])
                continue;

            var w = smoothWeight[i];
            if (w > 1e-6)
            {
                flexCrust[i] = smoothCrust[i] / w;
                flexLith[i] = smoothLith[i] / w;
                flexShield[i] = Math.Clamp(smoothShield[i] / w, 0.0, 1.0);
            }
            else
            {
                flexCrust[i] = weightedCrust[i];
                flexLith[i] = weightedLith[i];
                flexShield[i] = weightedShield[i];
            }
        }

        return (flexCrust, flexLith, flexShield);
    }

    private static (double[] LandSwell, double[] OceanSwell, double[] OceanSeamounts) BuildPlumeTopographyFields(
        ElevationInput context,
        bool[] isLandLike)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;

        var landSwell = new double[length];
        var oceanSwell = new double[length];
        var oceanSeamounts = new double[length];

        var volcanismScale = Math.Clamp(context.Options.VolcanismInfluence / 0.6, 0.0, 2.2);
        if (volcanismScale <= 0.0)
            return (landSwell, oceanSwell, oceanSeamounts);

        var tracks = context.TectonicHistory?.PlumeTracks;
        if (tracks is { Count: > 0 })
        {
            foreach (var track in tracks)
            {
                var intensity = Math.Clamp(track.Intensity, 0.30, 1.35);
                var count = Math.Min(track.TrackPoints.Count, track.TrackAgesMa.Count);
                var distSinceSeamountKm = double.PositiveInfinity;
                var seamountSpacingKm = ClampPhysicalKm(260.0, metrics.MeanCellKm * 1.9, metrics.CharacteristicExtentKm * 0.08);
                GridPoint? prevPoint = null;

                for (var k = 0; k < count; k++)
                {
                    var pt = track.TrackPoints[k];
                    var ageMa = Math.Max(0.0, track.TrackAgesMa[k]);
                    if (prevPoint.HasValue)
                        distSinceSeamountKm += metrics.DistanceKm(prevPoint.Value, pt);
                    prevPoint = pt;

                    var thermalDecayLand = Math.Exp(-ageMa / 34.0);
                    var thermalDecayOcean = Math.Exp(-ageMa / 58.0);
                    var seamountDecay = Math.Exp(-ageMa / 85.0);

                    var ptIdx = pt.Y * width + pt.X;
                    var isLandOrigin = isLandLike[ptIdx];
                    var spawnSeamountHere = !isLandOrigin && (k == 0 || distSinceSeamountKm >= seamountSpacingKm);
                    if (spawnSeamountHere)
                        distSinceSeamountKm = 0.0;

                    var hasLandSwell = thermalDecayLand >= 0.05;
                    var hasOceanSwell = thermalDecayOcean >= 0.06;
                    var hasSeamount = spawnSeamountHere && seamountDecay >= 0.08;
                    if (!hasLandSwell && !hasOceanSwell && !hasSeamount)
                        continue;

                    var swellRadiusKm = isLandOrigin
                        ? ClampPhysicalKm((440.0 + intensity * 240.0) * (0.65 + 0.35 * thermalDecayLand), metrics.MeanCellKm * 1.45, metrics.CharacteristicExtentKm * 0.12)
                        : ClampPhysicalKm((310.0 + intensity * 150.0) * (0.68 + 0.32 * thermalDecayOcean), metrics.MeanCellKm * 1.4, metrics.CharacteristicExtentKm * 0.10);

                    // Broad discrete seamount/guyot shields (spaced ~260 km along track) avoid 1-pixel laser streaks.
                    var seamountRadiusKm = ClampPhysicalKm(135.0 + intensity * 50.0, metrics.MeanCellKm * 1.25, metrics.CharacteristicExtentKm * 0.055);
                    var activeSwellReachKm = (hasLandSwell || hasOceanSwell) ? swellRadiusKm * 1.18 : 0.0;
                    var activeSeamountReachKm = hasSeamount ? seamountRadiusKm * 1.12 : 0.0;
                    var effectiveReachKm = Math.Max(activeSwellReachKm, activeSeamountReachKm);
                    if (effectiveReachKm <= 0.0)
                        continue;

                    var effectiveReachKm2 = effectiveReachKm * effectiveReachKm;
                    var upperSwellRadiusKm = swellRadiusKm * 1.22;
                    var landSwellAmp = (360.0 + 480.0 * intensity) * thermalDecayLand * volcanismScale;
                    var oceanSwellAmp = (220.0 + 320.0 * intensity) * thermalDecayOcean * volcanismScale;
                    var hasLandDome = ageMa <= 8.0;
                    var landDomeAmp = hasLandDome ? (180.0 + 160.0 * intensity) * (1.0 - ageMa / 8.0) * volcanismScale : 0.0;
                    var upperDomeRadiusKm = hasLandDome ? ClampPhysicalKm(155.0, metrics.MeanCellKm * 1.1, upperSwellRadiusKm * 0.55) : 0.0;
                    var seamountBaseAmp = (1150.0 + 1350.0 * intensity) * seamountDecay * volcanismScale;
                    var swellNoiseWavelength = Math.Max(metrics.MeanCellKm * 2.5, swellRadiusKm * 0.75);
                    var swellWarpWavelength = Math.Max(metrics.MeanCellKm * 2.0, swellRadiusKm * 0.50);
                    var swellWarpAmp = swellRadiusKm * 0.22;
                    var swellSalt = unchecked(0x6101 ^ (track.Id * 313));
                    var seamountSalt = unchecked(0x6143 ^ (track.Id * 577));
                    var seamountNoiseWavelength = Math.Max(metrics.MeanCellKm * 2.0, 180.0);

                    var stepX = Math.Max(1e-3, rows[pt.Y].StepXKm);
                    var stepY = Math.Max(1e-3, rows[pt.Y].StepYKm);
                    var radiusY = Math.Min(height - 1, Math.Max(1, (int)Math.Ceiling(effectiveReachKm / stepY)));

                    for (var dy = -radiusY; dy <= radiusY; dy++)
                    {
                        var dyKm = dy * stepY;
                        var remKm2 = effectiveReachKm2 - dyKm * dyKm;
                        if (remKm2 < 0.0)
                            continue;

                        var rowRadiusX = Math.Min(width / 2, (int)Math.Floor(Math.Sqrt(remKm2) / stepX));

                        for (var dx = -rowRadiusX; dx <= rowRadiusX; dx++)
                        {
                            if (!topology.TryResolve(pt, dx, dy, out var target))
                                continue;

                            var dxKm = dx * stepX;
                            var dKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                            if (dKm > effectiveReachKm)
                                continue;

                            var tIdx = target.Y * width + target.X;

                            if (isLandLike[tIdx])
                            {
                                if (!hasLandSwell || dKm > activeSwellReachKm)
                                    continue;

                                // Exact branch-and-bound upper envelope before invoking 3D domain-warped noise.
                                var upperBell = SmoothStep(Math.Clamp(1.0 - dKm / upperSwellRadiusKm, 0.0, 1.0));
                                var upperMeters = landSwellAmp * upperBell;
                                if (hasLandDome && dKm < upperDomeRadiusKm)
                                    upperMeters += landDomeAmp * Math.Pow(SmoothStep(1.0 - dKm / upperDomeRadiusKm), 1.35);

                                if (upperMeters <= landSwell[tIdx])
                                    continue;

                                var shapeNoise = noise.DomainWarpedFbm(
                                    target.X,
                                    target.Y,
                                    swellNoiseWavelength,
                                    swellWarpWavelength,
                                    swellWarpAmp,
                                    salt: swellSalt,
                                    octaves: 3);
                                var localSwellRadius = swellRadiusKm * Math.Clamp(0.74 + shapeNoise * 0.48, 0.70, 1.22);
                                if (dKm > localSwellRadius)
                                    continue;

                                var bell = SmoothStep(1.0 - dKm / localSwellRadius);
                                var swellMeters = landSwellAmp * bell;

                                // Subtle local volcanic dome right over the active hotspot head (< 8 Ma).
                                if (hasLandDome)
                                {
                                    var domeRadiusKm = ClampPhysicalKm(155.0, metrics.MeanCellKm * 1.1, localSwellRadius * 0.55);
                                    if (dKm < domeRadiusKm)
                                    {
                                        var dome = Math.Pow(SmoothStep(1.0 - dKm / domeRadiusKm), 1.35);
                                        swellMeters += landDomeAmp * dome;
                                    }
                                }

                                if (swellMeters > landSwell[tIdx])
                                    landSwell[tIdx] = swellMeters;
                            }
                            else
                            {
                                var canImproveOceanSwell = hasOceanSwell &&
                                    dKm <= activeSwellReachKm &&
                                    oceanSwellAmp * SmoothStep(Math.Clamp(1.0 - dKm / upperSwellRadiusKm, 0.0, 1.0)) > oceanSwell[tIdx];

                                if (canImproveOceanSwell)
                                {
                                    var shapeNoise = noise.DomainWarpedFbm(
                                        target.X,
                                        target.Y,
                                        swellNoiseWavelength,
                                        swellWarpWavelength,
                                        swellWarpAmp,
                                        salt: swellSalt,
                                        octaves: 3);
                                    var localSwellRadius = swellRadiusKm * Math.Clamp(0.74 + shapeNoise * 0.48, 0.70, 1.22);
                                    if (dKm <= localSwellRadius)
                                    {
                                        var swellBell = SmoothStep(1.0 - dKm / localSwellRadius);
                                        var oSwell = oceanSwellAmp * swellBell;
                                        if (oSwell > oceanSwell[tIdx])
                                            oceanSwell[tIdx] = oSwell;
                                    }
                                }

                                // Spaced volcanic seamount / guyot edifices sinking with age along the Hawaiian-Emperor style chain.
                                if (hasSeamount && dKm <= activeSeamountReachKm)
                                {
                                    var upperCone = Math.Pow(SmoothStep(Math.Clamp(1.0 - dKm / activeSeamountReachKm, 0.0, 1.0)), 1.45);
                                    if (seamountBaseAmp * upperCone * 1.10 > oceanSeamounts[tIdx])
                                    {
                                        var peakNoise = noise.Fbm(target.X, target.Y, seamountNoiseWavelength, salt: seamountSalt, octaves: 2);
                                        var localSeamountR = seamountRadiusKm * (0.78 + peakNoise * 0.34);
                                        if (dKm <= localSeamountR)
                                        {
                                            var cone = Math.Pow(SmoothStep(1.0 - dKm / localSeamountR), 1.45);
                                            var seamountHeight = seamountBaseAmp * cone * (0.65 + peakNoise * 0.45);
                                            if (seamountHeight > oceanSeamounts[tIdx])
                                                oceanSeamounts[tIdx] = seamountHeight;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        else if (context.TectonicHistory?.Hotspots is { Count: > 0 } legacyHotspots)
        {
            // Minimal fallback when only legacy point hotspots are provided without PlumeTracks.
            var radiusKm = ClampPhysicalKm(360.0, metrics.MeanCellKm * 1.4, metrics.CharacteristicExtentKm * 0.10);
            foreach (var pt in legacyHotspots)
            {
                var stepX = Math.Max(1e-3, rows[pt.Y].StepXKm);
                var stepY = Math.Max(1e-3, rows[pt.Y].StepYKm);
                var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling(radiusKm / stepX)));
                var radiusY = Math.Min(height - 1, Math.Max(1, (int)Math.Ceiling(radiusKm / stepY)));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                        if (dKm > radiusKm)
                            continue;

                        var tIdx = target.Y * width + target.X;
                        var bell = SmoothStep(1.0 - dKm / radiusKm);
                        if (isLandLike[tIdx])
                            landSwell[tIdx] = Math.Max(landSwell[tIdx], 520.0 * bell * volcanismScale);
                        else
                            oceanSeamounts[tIdx] = Math.Max(oceanSeamounts[tIdx], 1650.0 * Math.Pow(bell, 1.5) * volcanismScale);
                    }
                }
            }
        }

        return (landSwell, oceanSwell, oceanSeamounts);
    }

    private static (double[] LandLipMeters, double[] LandLipMask, double[] OceanLipMeters, double[] OceanLipFactor) BuildLargeIgneousTopographyFields(
        ElevationInput context,
        bool[] isLandLike)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;

        var landLipMeters = new double[length];
        var landLipMask = new double[length];
        var oceanLipMeters = new double[length];
        var oceanLipFactor = new double[length];

        var plateauScale = Math.Clamp(context.Options.PlateauInfluence, 0.0, 2.5);
        if (plateauScale <= 0.0)
            return (landLipMeters, landLipMask, oceanLipMeters, oceanLipFactor);

        var lips = context.TectonicHistory?.LargeIgneousProvinces;
        if (lips is not { Count: > 0 })
            return (landLipMeters, landLipMask, oceanLipMeters, oceanLipFactor);

        foreach (var lip in lips)
        {
            if (lip.Kind is not (LargeIgneousProvinceKind.ContinentalFloodBasalt or LargeIgneousProvinceKind.OceanicPlateau))
                continue;

            var radiusKm = Math.Max(metrics.MeanCellKm * 1.15, lip.RadiusKm);
            var intensity = Math.Clamp(lip.Intensity, 0.35, 1.30);
            var stepX = Math.Max(1e-3, rows[lip.Center.Y].StepXKm);
            var stepY = Math.Max(1e-3, rows[lip.Center.Y].StepYKm);
            var maxLipReachKm = radiusKm * 1.32;
            var maxLipReachKm2 = maxLipReachKm * maxLipReachKm;
            var radiusY = Math.Min(height - 1, Math.Max(1, (int)Math.Ceiling(maxLipReachKm / stepY)));

            var ageMa = Math.Max(0.0, lip.AgeMa);

            for (var dy = -radiusY; dy <= radiusY; dy++)
            {
                var dyKm = dy * stepY;
                var remKm2 = maxLipReachKm2 - dyKm * dyKm;
                if (remKm2 < 0.0)
                    continue;

                var rowRadiusX = Math.Min(width / 2, (int)Math.Floor(Math.Sqrt(remKm2) / stepX));

                for (var dx = -rowRadiusX; dx <= rowRadiusX; dx++)
                {
                    if (!topology.TryResolve(lip.Center, dx, dy, out var target))
                        continue;

                    var tIdx = target.Y * width + target.X;
                    var isLand = isLandLike[tIdx];

                    if (lip.Kind == LargeIgneousProvinceKind.ContinentalFloodBasalt && !isLand)
                        continue;
                    if (lip.Kind == LargeIgneousProvinceKind.OceanicPlateau && isLand)
                        continue;

                    var dKm = Math.Sqrt(dx * dx * stepX * stepX + dyKm * dyKm);
                    if (dKm > maxLipReachKm)
                        continue;
                    var shapeNoise = noise.DomainWarpedFbm(
                        target.X,
                        target.Y,
                        Math.Max(metrics.MeanCellKm * 2.2, radiusKm * 0.58),
                        Math.Max(metrics.MeanCellKm * 1.8, radiusKm * 0.42),
                        radiusKm * 0.25,
                        salt: unchecked(0x6311 ^ (lip.Id * 6133)),
                        octaves: 3);
                    var localRadiusKm = radiusKm * Math.Clamp(0.64 + shapeNoise * 0.68, 0.58, 1.32);
                    if (dKm > localRadiusKm)
                        continue;

                    var r = dKm / localRadiusKm;
                    if (lip.Kind == LargeIgneousProvinceKind.ContinentalFloodBasalt)
                    {
                        // Flat-topped stepped basalt trap plateau (steep perimeter escarpment + subtle inner bench).
                        var outerEscarpment = SmoothStep(Math.Clamp((1.0 - r) / 0.34, 0.0, 1.0));
                        var innerBench = SmoothStep(Math.Clamp((0.72 - r) / 0.22, 0.0, 1.0));
                        var surfaceVariation = (noise.Fbm(target.X, target.Y, 260.0, salt: unchecked(0x6359 ^ (lip.Id * 197)), octaves: 2) - 0.5) * 0.10;
                        var profile = Math.Clamp(outerEscarpment * 0.78 + innerBench * 0.22 + surfaceVariation * outerEscarpment, 0.0, 1.05);

                        var ageFactor = 0.28 + 0.72 * Math.Exp(-ageMa / 210.0);
                        // CrustThicknessKm already includes ~4.5 km of LIP magmatic underplating (~+350..450 m);
                        // stepped trap surface adds the sharp-rimmed tableland contrast (+340..+820 m).
                        var meters = (340.0 + 460.0 * intensity) * ageFactor * profile * plateauScale;

                        if (meters > landLipMeters[tIdx])
                            landLipMeters[tIdx] = meters;
                        if (profile > landLipMask[tIdx])
                            landLipMask[tIdx] = Math.Clamp(profile, 0.0, 1.0);
                    }
                    else
                    {
                        // Broad flat-topped submarine oceanic basalt plateau (Ontong Java / Kerguelen style).
                        var plateauProfile = SmoothStep(Math.Clamp((1.0 - r) / 0.38, 0.0, 1.0));
                        var ageFactor = 0.56 + 0.44 * Math.Exp(-ageMa / 200.0);
                        var meters = (2850.0 + 1450.0 * intensity) * ageFactor * plateauProfile * plateauScale;
                        var factor = Math.Clamp(plateauProfile * Math.Min(1.15, intensity), 0.0, 1.0);

                        if (meters > oceanLipMeters[tIdx])
                            oceanLipMeters[tIdx] = meters;
                        if (factor > oceanLipFactor[tIdx])
                            oceanLipFactor[tIdx] = factor;
                    }
                }
            }
        }

        return (landLipMeters, landLipMask, oceanLipMeters, oceanLipFactor);
    }

    private static MorDistanceField BuildMidOceanRidgeField(ElevationInput context, double maxDistanceKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var rows = context.Metrics.Rows;
        var topology = context.GridTopology;

        var dist = Fill(length, double.PositiveInfinity);
        var spreadRate = new double[length];
        var activity = new double[length];
        var isBackArc = new bool[length];
        var queue = new PriorityQueue<int, (double Dist, int Index)>();

        foreach (var seg in context.Boundaries.Segments)
        {
            if (seg.BoundaryMode is not (BoundaryMode.MidOceanRidge or BoundaryMode.BackArcSpreading))
                continue;

            var spread = seg.SpreadingRate ?? Math.Clamp(seg.Divergence, 0.35, 1.8);
            var act = Math.Clamp(seg.Activity, 0.25, 1.35);
            var backArc = seg.BoundaryMode == BoundaryMode.BackArcSpreading;

            foreach (var pt in seg.Points)
            {
                var idx = pt.Y * width + pt.X;
                if (dist[idx] > 0.0 || act > activity[idx])
                {
                    dist[idx] = 0.0;
                    spreadRate[idx] = spread;
                    activity[idx] = act;
                    isBackArc[idx] = backArc;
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

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist > maxDistanceKm || nextDist >= dist[nIdx] - 1e-9)
                    continue;

                dist[nIdx] = nextDist;
                spreadRate[nIdx] = spreadRate[currentIdx];
                activity[nIdx] = activity[currentIdx];
                isBackArc[nIdx] = isBackArc[currentIdx];
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        return new MorDistanceField(dist, spreadRate, activity, isBackArc);
    }

    private static TrenchDistanceField BuildSubductionTrenchField(ElevationInput context, double maxDistanceKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var rows = context.Metrics.Rows;
        var topology = context.GridTopology;

        var dist = Fill(length, double.PositiveInfinity);
        var subPlate = new int[length];
        var slabAge = new double[length];
        var convergence = new double[length];
        var activity = new double[length];
        var isOceanOcean = new bool[length];
        var isAccretionary = new bool[length];
        var queue = new PriorityQueue<int, (double Dist, int Index)>();

        foreach (var seg in context.Boundaries.Segments)
        {
            if (seg.BoundaryMode is not (
                BoundaryMode.OceanOceanSubduction or
                BoundaryMode.OceanContinentSubduction or
                BoundaryMode.ObliqueSubduction or
                BoundaryMode.AccretionaryBoundary))
            {
                continue;
            }

            var subId = seg.SubductingPlate?.Value ?? 0;
            var age = seg.SubductingOceanicAge ?? seg.MeanOceanicAge ?? 90.0;
            var conv = Math.Clamp(seg.Convergence, 0.25, 1.5);
            var act = Math.Clamp(seg.Activity, 0.25, 1.35);
            var oceanOcean = seg.BoundaryMode == BoundaryMode.OceanOceanSubduction;
            var accretionary = seg.BoundaryMode == BoundaryMode.AccretionaryBoundary;

            foreach (var pt in seg.Points)
            {
                var idx = pt.Y * width + pt.X;
                if (dist[idx] > 0.0 || conv > convergence[idx])
                {
                    dist[idx] = 0.0;
                    subPlate[idx] = subId;
                    slabAge[idx] = age;
                    convergence[idx] = conv;
                    activity[idx] = act;
                    isOceanOcean[idx] = oceanOcean;
                    isAccretionary[idx] = accretionary;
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

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist > maxDistanceKm || nextDist >= dist[nIdx] - 1e-9)
                    continue;

                dist[nIdx] = nextDist;
                subPlate[nIdx] = subPlate[currentIdx];
                slabAge[nIdx] = slabAge[currentIdx];
                convergence[nIdx] = convergence[currentIdx];
                activity[nIdx] = activity[currentIdx];
                isOceanOcean[nIdx] = isOceanOcean[currentIdx];
                isAccretionary[nIdx] = isAccretionary[currentIdx];
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        return new TrenchDistanceField(dist, subPlate, slabAge, convergence, activity, isOceanOcean, isAccretionary);
    }

    private static VolcanicArcField BuildSubmarineVolcanicArcField(ElevationInput context, double maxDistanceKm)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var rows = context.Metrics.Rows;
        var topology = context.GridTopology;

        var dist = Fill(length, double.PositiveInfinity);
        var activity = new double[length];
        var ownerPlate = new int[length];
        var queue = new PriorityQueue<int, (double Dist, int Index)>();

        foreach (var seg in context.Boundaries.Segments)
        {
            if (seg.VolcanicArcPoints is not { Count: > 0 } arcPoints)
                continue;

            var act = Math.Clamp(seg.Activity, 0.30, 1.35);
            var overridingId = seg.OverridingPlate?.Value ?? 0;

            foreach (var pt in arcPoints)
            {
                var idx = pt.Y * width + pt.X;
                if (dist[idx] > 0.0 || act > activity[idx])
                {
                    dist[idx] = 0.0;
                    activity[idx] = act;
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
                if (requiredPlate > 0 && context.PlateDomains.GetPlate(neighbor).Value != requiredPlate)
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist > maxDistanceKm || nextDist >= dist[nIdx] - 1e-9)
                    continue;

                dist[nIdx] = nextDist;
                activity[nIdx] = activity[currentIdx];
                ownerPlate[nIdx] = requiredPlate;
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        return new VolcanicArcField(dist, activity);
    }

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private static double[] Fill(int length, double value)
    {
        var array = new double[length];
        Array.Fill(array, value);
        return array;
    }

    private sealed record MorDistanceField(
        double[] DistanceKm,
        double[] SpreadingRate,
        double[] Activity,
        bool[] IsBackArc);

    private sealed record TrenchDistanceField(
        double[] DistanceKm,
        int[] SubductingPlateId,
        double[] SlabAgeMa,
        double[] Convergence,
        double[] Activity,
        bool[] IsOceanOcean,
        bool[] IsAccretionary);

    private sealed record VolcanicArcField(
        double[] DistanceKm,
        double[] Activity);
}
