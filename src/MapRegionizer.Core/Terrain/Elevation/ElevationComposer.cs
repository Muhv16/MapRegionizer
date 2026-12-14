using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.ElevationNoise;

namespace MapRegionizer.Core.Terrain;

internal sealed class ElevationComposer
{
    public ElevationComposer(ElevationNoise noise)
    {
        ArgumentNullException.ThrowIfNull(noise);
    }

    public ElevationRasterSet Compose(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        OrogenReliefFields orogenRelief,
        ExtensionalAndIntraplateFields extensionalFields,
        TectonicFields tectonicFields,
        CoastalFields coastalFields,
        MountainFields mountainFields,
        BasinFields basinFields)
    {
        var elevation = new double[context.Length];
        var baseElevation = new double[context.Length];
        var tectonicElevation = new double[context.Length];
        var roughness = new double[context.Length];
        var erosionMask = new double[context.Length];
        var terrainClasses = new byte[context.Length];
        var noise3D = context.Noise3D;
        var coastInfluenceSpanKm = Math.Max(160.0, coastalFields.PassiveShelfWidthKm * 1.45 + 120.0);

        for (var y = 0; y < context.Mask.Height; y++)
        {
            for (var x = 0; x < context.Mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                var index = y * context.Mask.Width + x;
                var isLand = context.Mask.IsLand(point);
                var isInlandWater = !isLand && context.WaterBodyTopology?.IsInlandWater(point) == true;
                var isLandLike = isLand || isInlandWater;
                var crust = context.CrustFields.GetCrust(point);
                var coastal = context.CrustFields.GetCoastalZone(point);
                var distToWaterKm = context.DistanceToWaterKm[index];
                var coastalInfluence = double.IsFinite(distToWaterKm)
                    ? Math.Clamp(1.0 - distToWaterKm / coastInfluenceSpanKm, 0.0, 1.0)
                    : 0.0;

                baseElevation[index] = isostaticFields.BaseElevation[index];

                tectonicElevation[index] = ComputeTectonicContribution(
                    isLandLike,
                    crust,
                    orogenRelief.ReliefMeters[index],
                    orogenRelief.RidgeContinuity[index],
                    extensionalFields.ReliefMeters[index],
                    extensionalFields.RiftShoulderIntensity[index],
                    extensionalFields.RiftGrabenIntensity[index],
                    tectonicFields.Subsidence[index],
                    tectonicFields.Volcanism[index],
                    tectonicFields.HeatFlow[index],
                    tectonicFields.SedimentSupply[index],
                    basinFields.BasinInfluence[index],
                    basinFields.HasAuthoritativeBasins,
                    tectonicFields.RiftProvince[index],
                    tectonicFields.RiftGraben[index],
                    tectonicFields.RiftBreakup[index],
                    tectonicFields.PassiveMask[index],
                    coastalInfluence,
                    distToWaterKm,
                    context.Options);

                // Apply high orogenic plateau floor (Tibet / Altiplano) without clipping taller marginal crests.
                var prePlateau = baseElevation[index] + tectonicElevation[index];
                if (isLandLike && orogenRelief.PlateauBlend[index] > 0.01 && orogenRelief.PlateauTargetMeters[index] > prePlateau)
                {
                    var plateauLift = (orogenRelief.PlateauTargetMeters[index] - prePlateau) * orogenRelief.PlateauBlend[index];
                    tectonicElevation[index] += plateauLift;
                    prePlateau += plateauLift;
                }

                roughness[index] = ComputeRoughness(
                    isLandLike,
                    crust,
                    coastal,
                    tectonicFields.Volcanism[index],
                    tectonicFields.RidgeMask[index],
                    orogenRelief.StructuralRoughness[index],
                    orogenRelief.PlateauBlend[index],
                    extensionalFields.StructuralRoughness[index],
                    extensionalFields.RiftGrabenIntensity[index],
                    extensionalFields.RiftShoulderIntensity[index],
                    basinFields.BasinInfluence[index],
                    isostaticFields.LipPlateauMask[index],
                    isostaticFields.TrenchDepthFactor[index],
                    isostaticFields.OceanicPlateauFactor[index],
                    context.Options);

                // Seam-free, resolution-independent zero-mean 3D structural noise.
                var detail = (noise3D.Fbm(x, y, wavelengthKm: 230.0, salt: 0x3101, octaves: 4) - 0.5) * 2.0;
                var broad = (noise3D.Fbm(x, y, wavelengthKm: 720.0, salt: 0x3107, octaves: 3) - 0.5) * 2.0;
                var coastDampening = isLandLike
                    ? (double.IsFinite(distToWaterKm) ? Math.Clamp(distToWaterKm / 145.0, 0.16, 1.0) : 1.0)
                    : (double.IsFinite(context.DistanceToLandKm[index]) ? Math.Clamp(context.DistanceToLandKm[index] / 145.0, 0.12, 1.0) : 1.0);
                var noiseAmplitude = (isLandLike ? 200.0 : 85.0 * context.Options.SeaDepthScale) * context.Options.Roughness * roughness[index] * coastDampening;
                var broadWeight = isLandLike ? 0.45 : 0.25;
                var shapedNoise = detail * noiseAmplitude + broad * noiseAmplitude * broadWeight;

                if (isLandLike && prePlateau < 90.0 && shapedNoise < 0.0)
                {
                    // Prevent negative detail noise from pulling low coastal plains down into the 1 m land clamp.
                    shapedNoise *= Math.Clamp((prePlateau - 14.0) / 76.0, 0.0, 1.0);
                }

                var combinedElevation = (prePlateau + shapedNoise) * context.Options.ReliefScale;
                if (isLandLike && combinedElevation > 6100.0)
                {
                    // Soft glacial-buzzsaw / gravitational summit compression above 6100 m prevents flat-topped
                    // 8500 m clipping while keeping individual Himalayan summits sharp up to ~7400..8100 m.
                    var excess = combinedElevation - 6100.0;
                    var ceilingRoom = Math.Max(400.0, context.Options.MaxElevationMeters - 6100.0);
                    combinedElevation = 6100.0 + (excess * ceilingRoom) / (excess + ceilingRoom * 0.95);
                }

                elevation[index] = combinedElevation;
            }
        }

        ApplySedimentaryBasins(context, elevation, roughness, basinFields, orogenRelief, extensionalFields);
        ApplyBathymetricStructure(context, isostaticFields, elevation, tectonicFields.RiftProvince, tectonicFields.RiftGraben);
        ApplyIslandProfiles(context, isostaticFields, orogenRelief, elevation, roughness);

        return new ElevationRasterSet(
            elevation,
            baseElevation,
            tectonicElevation,
            roughness,
            erosionMask,
            terrainClasses,
            mountainFields.MountainPassPotential,
            mountainFields.RidgeContinuity,
            mountainFields.FoothillInfluence,
            basinFields.BasinInfluence);
    }

    internal static double ComputeTectonicContribution(
        bool isLand,
        CrustKind crust,
        double orogenReliefMeters,
        double orogenRidgeContinuity,
        double extensionalReliefMeters,
        double extensionalShoulder,
        double extensionalGraben,
        double subsidence,
        double volcanism,
        double heatFlow,
        double sedimentSupply,
        double basinInfluence,
        bool hasAuthoritativeBasins,
        double riftProvince,
        double riftGraben,
        double riftBreakup,
        double passive,
        double coastalInfluence,
        double distToWaterKm,
        ElevationGenerationOptions options)
    {
        if (!isLand)
        {
            // Ocean cooling, MOR axial morphology, subduction trenches, submarine volcanic arcs,
            // oceanic plateaus, seamounts, and passive/active shelves are owned physically by
            // IsostaticBaseFieldBuilder. Keep only residual submarine rift/back-arc trough modulation.
            var oceanRift =
                -Math.Clamp(riftGraben, 0.0, 1.6) * options.RiftInfluence * 140.0
                - Math.Clamp(riftProvince, 0.0, 1.4) * options.RiftInfluence * 45.0
                - Math.Clamp(riftBreakup, 0.0, 1.2) * options.RiftInfluence * 20.0;
            if (crust == CrustKind.Rift)
                oceanRift -= options.RiftInfluence * 30.0;

            return oceanRift * options.SeaDepthScale;
        }

        // Authoritative multi-age orogenic relief (OrogenReliefBuilder) + physical continental rifts,
        // diffuse extension, aulacogens, shield/greenstone sculpting, and active plume edifices
        // (ExtensionalAndIntraplateBuilder).
        var contribution = orogenReliefMeters + extensionalReliefMeters;

        // Modest residual volcanism/heat-flow outside active orogen cores (e.g., isolated arc islands
        // and non-orogenic volcanic centers); damped inside strong orogen belts to prevent double-counting.
        var nonOrogenFactor = Math.Clamp(1.0 - orogenRidgeContinuity * 0.80, 0.20, 1.0);
        contribution += Math.Clamp(volcanism, 0.0, 2.0) * options.VolcanismInfluence * 240.0 * nonOrogenFactor;
        contribution += Math.Clamp(heatFlow, 0.0, 2.0) * 30.0 * nonOrogenFactor;
        if (crust == CrustKind.Arc)
            contribution += options.VolcanismInfluence * 195.0 * nonOrogenFactor;

        var interiorRatio = double.IsFinite(distToWaterKm)
            ? SmoothStep(Math.Clamp(distToWaterKm / 170.0, 0.0, 1.0))
            : 1.0;

        // Damp residual interior subsidence smoothly near coasts, active mountain belts, and rift shoulders.
        var mountainQuiet = Math.Clamp(1.0 - orogenRidgeContinuity * 0.90, 0.10, 1.0);
        var shoulderQuiet = Math.Clamp(1.0 - extensionalShoulder * 0.85, 0.15, 1.0);
        if (hasAuthoritativeBasins)
        {
            // Sedimentary isostatic load is owned by IsostaticBaseFieldBuilder and kind-aware leveling by
            // ApplySedimentaryBasins; keep only light non-basin residual subsidence outside mountain/rift flanks.
            var residualSubsidence = Math.Clamp(subsidence, 0.0, 1.6) * 28.0 * interiorRatio * mountainQuiet * shoulderQuiet;
            contribution -= residualSubsidence;
        }
        else
        {
            var fallbackSubsidence =
                (Math.Clamp(subsidence, 0.0, 2.0) * 75.0 +
                 Math.Clamp(sedimentSupply, 0.0, 2.0) * 16.0 +
                 basinInfluence * 130.0 +
                 passive * 14.0) * interiorRatio * mountainQuiet * shoulderQuiet;
            contribution -= fallbackSubsidence;
        }

        // Suppress accidental negative coastal cliffs from residual signals on non-rift shores.
        var activeGraben = Math.Max(extensionalGraben, riftGraben);
        if (contribution < 0.0 && activeGraben < 0.15 && coastalInfluence > 0.35)
        {
            var shoreGuard = 1.0 - SmoothStep(Math.Clamp((coastalInfluence - 0.35) / 0.55, 0.0, 1.0)) * 0.85;
            contribution *= shoreGuard;
        }

        return contribution;
    }

    internal static double ComputeRoughness(
        bool isLand,
        CrustKind crust,
        CoastalZoneKind coastal,
        double volcanism,
        double ridge,
        double orogenStructuralRoughness,
        double plateauBlend,
        double extensionalStructuralRoughness,
        double riftGraben,
        double riftShoulder,
        double basinInfluence,
        double lipPlateauMask,
        double trenchDepthFactor,
        double oceanicPlateauFactor,
        ElevationGenerationOptions options)
    {
        var roughness = isLand ? 0.32 : 0.22;
        roughness += crust switch
        {
            CrustKind.Arc => 0.18,
            CrustKind.Rift => 0.12,
            CrustKind.Terrane => 0.10,
            CrustKind.Shelf => -0.12,
            CrustKind.Oceanic => -0.06,
            _ => 0
        };
        roughness += coastal is CoastalZoneKind.PassiveMargin or CoastalZoneKind.Shelf ? -0.10 : 0;
        roughness += Math.Clamp(volcanism, 0, 1) * 0.12;
        roughness += ridge * (isLand ? 0.05 : 0.18) + riftShoulder * 0.18;
        roughness -= basinInfluence * (isLand ? 0.20 : 0.06);

        if (isLand)
        {
            // Young alpine ridges, volcanic cones, rift border scarps, horsts, and shield ridges raise roughness;
            // broad high orogenic plateau interiors and sediment-filled graben floors stay gentler.
            roughness += Math.Max(orogenStructuralRoughness * 0.44, extensionalStructuralRoughness * 0.42);
            if (riftGraben > 0.20 && riftShoulder < 0.20)
                roughness -= riftGraben * 0.10;
            if (plateauBlend > 0.15 && orogenStructuralRoughness < 0.65)
                roughness -= plateauBlend * 0.14;

            if (lipPlateauMask > 0.05)
            {
                var rimFactor = 1.0 - Math.Abs(lipPlateauMask - 0.45) / 0.45;
                roughness += Math.Clamp(rimFactor, 0.0, 1.0) * 0.12 - Math.Max(0.0, lipPlateauMask - 0.65) * 0.18;
            }
        }
        else
        {
            roughness += trenchDepthFactor * 0.22 + oceanicPlateauFactor * 0.10;
        }

        return Math.Clamp(roughness * (0.55 + options.Roughness), 0.05, 1.0);
    }

    internal static void ApplySedimentaryBasins(
        ElevationInput context,
        double[] elevation,
        double[] roughness,
        BasinFields basinFields,
        OrogenReliefFields orogenRelief,
        ExtensionalAndIntraplateFields extensionalFields)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;
        var reliefScale = context.Options.ReliefScale;

        // Check whether any intermontane or rift-graben basin needs a local land-smoothed reference floor.
        var needsLocalFloor = false;
        var kindArray = basinFields.DominantBasinKind;
        for (var i = 0; i < length; i++)
        {
            var k = (SedimentaryBasinKind)kindArray[i];
            if (k is SedimentaryBasinKind.Intermontane or SedimentaryBasinKind.RiftGraben)
            {
                needsLocalFloor = true;
                break;
            }
        }

        double[]? localLandFloor = null;
        if (needsLocalFloor)
        {
            var landWeight = new double[length];
            var weightedElev = new double[length];
            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var pt = new GridPoint(x, y);
                    var idx = rowOffset + x;
                    if (!context.Mask.IsLand(pt) && context.WaterBodyTopology?.IsInlandWater(pt) != true)
                        continue;

                    landWeight[idx] = 1.0;
                    weightedElev[idx] = elevation[idx];
                }
            }

            var metrics = context.Metrics;
            var sigmaKm = Math.Clamp(135.0, metrics.MeanCellKm * 1.15, Math.Max(metrics.MeanCellKm * 1.15, metrics.CharacteristicExtentKm * 0.055));
            var smoothW = metrics.SmoothFieldPhysicalKm(landWeight, sigmaKm, passes: 2);
            var smoothE = metrics.SmoothFieldPhysicalKm(weightedElev, sigmaKm, passes: 2);
            localLandFloor = new double[length];
            for (var i = 0; i < length; i++)
                localLandFloor[i] = smoothW[i] > 1e-6 ? smoothE[i] / smoothW[i] : elevation[i];
        }

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var point = new GridPoint(x, y);
                if (!context.Mask.IsLand(point) && context.WaterBodyTopology?.IsInlandWater(point) != true)
                    continue;

                var idx = rowOffset + x;
                var flatten = basinFields.FlattenWeight[idx];
                var basinInf = basinFields.BasinInfluence[idx];
                if (flatten <= 1e-4 && basinInf <= 0.04)
                    continue;

                var kind = (SedimentaryBasinKind)kindArray[idx];
                if (kind == SedimentaryBasinKind.Intermontane && localLandFloor is not null)
                {
                    // Intermontane basins (Tarim, Fergana, Andean/Tibetan valleys) level onto a high local
                    // mountain-framed floor (~500..2800 m) without ever dragging high belts down to 150 m!
                    var sedKm = context.SedimentaryBasins?.GetSedimentThicknessKm(x, y) ?? 1.8;
                    var surroundingFloor = localLandFloor[idx];
                    var highFloorTarget = Math.Clamp(
                        surroundingFloor * 0.78 - sedKm * 28.0 * reliefScale,
                        Math.Min(surroundingFloor * 0.72, 260.0 * reliefScale),
                        3150.0 * Math.Max(0.5, reliefScale));

                    // Only level downward or gently smooth to the intermontane floor so basins stay lower than rim crests.
                    var target = Math.Min(elevation[idx], highFloorTarget);
                    elevation[idx] = Lerp(elevation[idx], target, flatten);
                    roughness[idx] = Math.Clamp(roughness[idx] * (1.0 - basinInf * 0.44), 0.05, 1.0);
                    continue;
                }

                if (kind == SedimentaryBasinKind.RiftGraben && localLandFloor is not null)
                {
                    // Active rift grabens keep their full extensional depression depth; gently plane bumps on the valley floor.
                    var valleyTarget = Math.Min(elevation[idx], localLandFloor[idx] * 0.82);
                    var grabenSmooth = flatten * 0.38 * (1.0 - extensionalFields.RiftShoulderIntensity[idx] * 0.85);
                    if (grabenSmooth > 1e-4)
                        elevation[idx] = Lerp(elevation[idx], valleyTarget, grabenSmooth);
                    roughness[idx] = Math.Clamp(roughness[idx] * (1.0 - basinInf * 0.34), 0.05, 1.0);
                    continue;
                }

                var rawTarget = basinFields.TargetElevationMeters[idx];
                if (!double.IsFinite(rawTarget) || flatten <= 1e-4)
                    continue;

                var scaledTarget = rawTarget * reliefScale;
                // Do not let passive/foreland/sag leveling artificially pull down an overlapping mountain peak or rift shoulder.
                var localElevation = elevation[idx];
                var effectiveFlatten = flatten;
                if (orogenRelief.PlateauBlend[idx] > 0.20)
                    effectiveFlatten *= 1.0 - Math.Min(0.85, orogenRelief.PlateauBlend[idx]);

                elevation[idx] = Lerp(localElevation, scaledTarget, effectiveFlatten);
                roughness[idx] = Math.Clamp(roughness[idx] * (1.0 - effectiveFlatten * 0.36), 0.05, 1.0);
            }
        }
    }

    internal static void ApplyBathymetricStructure(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        double[] elevation,
        double[] riftProvince,
        double[] riftGraben)
    {
        var mask = context.Mask;
        var waterBodyTopology = context.WaterBodyTopology;
        var noise3D = context.Noise3D;
        var options = context.Options;
        var scale = options.SeaDepthScale * options.ReliefScale;

        for (var y = 0; y < mask.Height; y++)
        {
            var rowOffset = y * mask.Width;
            for (var x = 0; x < mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                if (mask.IsLand(point))
                    continue;
                if (waterBodyTopology is not null && !waterBodyTopology.IsOceanicWater(point))
                    continue;

                var index = rowOffset + x;
                var distKm = context.DistanceToLandKm[index];
                var shelfProx = double.IsFinite(distKm)
                    ? Math.Clamp(1.0 - distKm / 260.0, 0.0, 1.0)
                    : 0.0;
                var deepProx = double.IsFinite(distKm)
                    ? Math.Clamp((distKm - 260.0) / 700.0, 0.0, 1.0)
                    : 1.0;
                var enclosure = context.LandEnclosure[index];

                // Subtle seam-free physical-km bathymetric micro-structure (shallow banks, strait channels, abyssal hills);
                // major ridges, trenches, plateaus, and shelves are already formed in IsostaticBaseFieldBuilder.
                var bankNoise = noise3D.Fbm(x, y, wavelengthKm: 280.0, salt: 0x5A01, octaves: 2);
                var channelNoise = noise3D.Fbm(x, y, wavelengthKm: 240.0, salt: 0x5A07, octaves: 2);
                var abyssalNoise = noise3D.Fbm(x, y, wavelengthKm: 620.0, salt: 0x5A11, octaves: 2);

                var shallowBank = shelfProx * Math.Clamp(bankNoise - 0.45, 0.0, 1.0) * 65.0;
                var straitChannel = Math.Clamp(enclosure - 0.35, 0.0, 1.0) * Math.Clamp(channelNoise - 0.48, 0.0, 1.0) * 140.0;
                var riftTrough = (riftProvince[index] * 0.20 + riftGraben[index] * 0.55) * 90.0 * options.RiftInfluence;
                var abyssalUndulation = deepProx * (1.0 - isostaticFields.OceanicPlateauFactor[index] * 0.6) * (abyssalNoise - 0.5) * 180.0;

                elevation[index] += (shallowBank - straitChannel - riftTrough + abyssalUndulation) * scale;
                elevation[index] = Math.Clamp(elevation[index], options.MinOceanDepthMeters, options.MaxSeaElevationMeters);
            }
        }
    }

    internal static void ApplyIslandProfiles(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        OrogenReliefFields orogenRelief,
        double[] elevation,
        double[] roughness)
    {
        var islands = context.Features.Islands;
        if (islands.Count == 0)
            return;

        var mask = context.Mask;
        var width = mask.Width;
        var height = mask.Height;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise3D = context.Noise3D;
        var options = context.Options;
        var architecture = context.CrustalArchitecture;

        Dictionary<int, ContinentalComponent>? componentById = null;
        if (architecture is not null && architecture.LandComponents.Count > 0)
        {
            componentById = new Dictionary<int, ContinentalComponent>(architecture.LandComponents.Count);
            foreach (var comp in architecture.LandComponents)
                componentById[comp.Id] = comp;
        }

        var referenceRadiusKm = Math.Min(520.0, Math.Max(metrics.MeanCellKm * 3.5, metrics.CharacteristicExtentKm * 0.026));
        var volcanismFactor = Math.Clamp(0.45 + 0.55 * (options.VolcanismInfluence / 0.6), 0.15, 1.80);
        var reliefScale = options.ReliefScale;
        var seaDepthScale = options.SeaDepthScale;

        foreach (var island in islands)
        {
            if ((uint)island.Center.X >= (uint)width || (uint)island.Center.Y >= (uint)height)
                continue;

            var compId = architecture?.GetLandComponentId(island.Center) ?? 0;
            double areaKm2;
            if (compId > 0 && componentById is not null && componentById.TryGetValue(compId, out var comp))
                areaKm2 = Math.Max(1.0, comp.AreaKm2);
            else
                areaKm2 = Math.Max(1.0, island.Area) * rows[island.Center.Y].AreaKm2;

            var equivRadiusKm = Math.Sqrt(areaKm2 / Math.PI);
            var islandSize = Math.Clamp(equivRadiusKm / Math.Max(1.0, referenceRadiusKm), 0.0, 1.0);
            var reliefFactor = Lerp(options.SmallIslandReliefFactor, 1.0, islandSize);
            var profileRadiusKm = Math.Clamp(
                equivRadiusKm * 1.48,
                Math.Max(metrics.MeanCellKm * 1.8, 95.0),
                Math.Min(metrics.CharacteristicExtentKm * 0.16, 1350.0));
            var maxStampKm = profileRadiusKm * (island.Kind == IslandKind.ShelfArchipelago ? 1.95 : 1.72);

            var centerRow = rows[island.Center.Y];
            var radiusY = Math.Clamp((int)Math.Ceiling(maxStampKm / Math.Max(1e-3, centerRow.StepYKm)), 1, height - 1);

            // Deterministic strike orientation keyed to plate and physical coordinates (scale-stable).
            var unit = metrics.GetUnitVector(island.Center.X, island.Center.Y);
            var angleKeyX = (int)Math.Round(unit.X * 1000.0);
            var angleKeyY = (int)Math.Round((unit.Y + unit.Z) * 1000.0);
            var angle = Hash01(angleKeyX, angleKeyY, unchecked(island.PlateId.Value * 1901 ^ (int)island.Kind * 313)) * Math.PI * 2.0;
            var axisX = Math.Cos(angle);
            var axisY = Math.Sin(angle);
            var islandSalt = unchecked(island.PlateId.Value * 3917 ^ ((int)island.Kind * 577) ^ 0x6A11);

            var featureWaveKm = Math.Clamp(profileRadiusKm * 0.65, Math.Max(metrics.MeanCellKm * 2.0, 120.0), 460.0);
            var largeIslandPeakGate = SmoothStep(Math.Clamp((islandSize - 0.22) / 0.74, 0.0, 1.0));
            var needsOceanShoal = island.Kind == IslandKind.ShelfArchipelago;
            var needsLandRidged = island.Kind is IslandKind.VolcanicArc or IslandKind.UpliftedRidge or IslandKind.Hotspot;

            for (var dy = -radiusY; dy <= radiusY; dy++)
            {
                var probeY = island.Center.Y + dy;
                if ((uint)probeY >= (uint)height)
                    continue;

                var rowMetric = rows[probeY];
                var avgStepX = 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                var avgStepY = 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                var dyKm = dy * avgStepY;
                var rowRadiusX = Math.Clamp((int)Math.Ceiling(maxStampKm / Math.Max(metrics.MeanCellKm * 0.25, avgStepX)), 1, width / 2);

                for (var dx = -rowRadiusX; dx <= rowRadiusX; dx++)
                {
                    if (!topology.TryResolve(island.Center, dx, dy, out var point))
                        continue;

                    var isLand = mask.IsLand(point);
                    if (!isLand && !needsOceanShoal)
                        continue;

                    // Strictly scope land island shaping to the owning LandComponent so nearby continents are untouched.
                    if (isLand && compId > 0 && architecture is not null && architecture.GetLandComponentId(point) != compId)
                        continue;

                    var dxKm = dx * avgStepX;
                    var radialKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                    if (radialKm > maxStampKm)
                        continue;

                    var index = point.Y * width + point.X;
                    var radial = Math.Clamp(1.0 - radialKm / profileRadiusKm, 0.0, 1.0);
                    var projectionKm = dxKm * axisX + dyKm * axisY;
                    var sideKm = Math.Abs(-dxKm * axisY + dyKm * axisX);
                    var axial = Math.Clamp(1.0 - Math.Abs(projectionKm) / (profileRadiusKm * 1.65), 0.0, 1.0);
                    var narrowRidge = Math.Clamp(1.0 - sideKm / (profileRadiusKm * 0.34), 0.0, 1.0) * axial;

                    if (!isLand)
                    {
                        if (context.WaterBodyTopology is null || context.WaterBodyTopology.IsOceanicWater(point))
                        {
                            // Continuous domain-warped shallow shoal bank without hard circular shelf discs.
                            var trench = isostaticFields.TrenchDepthFactor[index];
                            var distToLandKm = context.DistanceToLandKm[index];
                            if (trench < 0.25 && double.IsFinite(distToLandKm) && distToLandKm <= profileRadiusKm * 1.72)
                            {
                                var shelfWarp = noise3D.DomainWarpedFbm(
                                    point.X,
                                    point.Y,
                                    Math.Max(metrics.MeanCellKm * 3.0, 320.0),
                                    Math.Max(metrics.MeanCellKm * 2.0, 210.0),
                                    75.0,
                                    unchecked(islandSalt ^ 0x43),
                                    octaves: 2);
                                var localShoalKm = profileRadiusKm * (0.74 + shelfWarp * 0.78) * Math.Clamp(0.75 + axial * 0.35, 0.68, 1.10);
                                if (distToLandKm <= localShoalKm)
                                {
                                    var shoal = SmoothStep(Math.Clamp(1.0 - distToLandKm / Math.Max(1.0, localShoalKm), 0.0, 1.0));
                                    var targetDepth = (-220.0 + shoal * 185.0 + (shelfWarp - 0.5) * 32.0) * seaDepthScale * reliefScale;
                                    var blend = shoal * (1.0 - trench * 3.0) * 0.45;
                                    if (targetDepth > elevation[index] && blend > 0.0)
                                        elevation[index] = Math.Clamp(Lerp(elevation[index], targetDepth, blend), options.MinOceanDepthMeters, options.MaxSeaElevationMeters);
                                }
                            }
                        }

                        continue;
                    }

                    var peakNoiseRaw = noise3D.Fbm(point.X, point.Y, featureWaveKm, unchecked(islandSalt ^ 0x13), octaves: 3);
                    var peakNoise = SmoothStep(Math.Clamp((peakNoiseRaw - 0.38) / 0.44, 0.0, 1.0));
                    var ridgedTex = needsLandRidged
                        ? noise3D.DomainWarpedRidged(
                            point.X,
                            point.Y,
                            featureWaveKm,
                            featureWaveKm * 0.72,
                            featureWaveKm * 0.22,
                            unchecked(islandSalt ^ 0x29),
                            octaves: 3,
                            sharpness: 1.50)
                        : 0.5;

                    switch (island.Kind)
                    {
                        case IslandKind.VolcanicArc:
                            {
                                // Damp where continental OrogenReliefBuilder already built a tall volcanic arc spine.
                                var arcGuard = 1.0 - SmoothStep(Math.Clamp((orogenRelief.ReliefMeters[index] - 600.0) / 1400.0, 0.0, 1.0)) * 0.72;
                                var cone = Math.Max(Math.Pow(radial, 1.48), Math.Pow(narrowRidge, 1.32) * 0.78);
                                elevation[index] += cone * (0.72 + ridgedTex * 0.50) * 960.0 * reliefFactor * volcanismFactor * reliefScale * arcGuard;
                                roughness[index] = Math.Clamp(roughness[index] + cone * 0.26 * reliefFactor * arcGuard, 0.05, 1.0);
                                break;
                            }

                        case IslandKind.ShelfArchipelago:
                            {
                                var orogenQuiet = 1.0 - SmoothStep(Math.Clamp((orogenRelief.RidgeContinuity[index] - 0.25) / 0.35, 0.0, 1.0));
                                if (orogenQuiet > 0.05)
                                {
                                    var lowNoise = noise3D.Fbm(point.X, point.Y, Math.Max(metrics.MeanCellKm * 2.0, 180.0), unchecked(islandSalt ^ 0x37), octaves: 2);
                                    var lowTarget = (58.0 + lowNoise * 135.0) * reliefScale;
                                    var blend = 0.52 * orogenQuiet;
                                    elevation[index] = Lerp(elevation[index], lowTarget, blend);
                                    roughness[index] = Math.Clamp(roughness[index] * Lerp(1.0, 0.64, orogenQuiet), 0.04, 1.0);
                                }

                                break;
                            }

                        case IslandKind.Microcontinent:
                            {
                                var orogenQuiet = 1.0 - SmoothStep(Math.Clamp((orogenRelief.RidgeContinuity[index] - 0.40) / 0.40, 0.0, 1.0)) * 0.65;
                                var interiorWarp = noise3D.DomainWarpedFbm(
                                    point.X,
                                    point.Y,
                                    Math.Max(metrics.MeanCellKm * 2.5, featureWaveKm * 1.1),
                                    Math.Max(metrics.MeanCellKm * 2.0, featureWaveKm * 0.75),
                                    featureWaveKm * 0.25,
                                    unchecked(islandSalt ^ 0x59),
                                    octaves: 3);
                                var relief = ((interiorWarp - 0.36) * 380.0 + radial * 175.0) * reliefFactor * reliefScale * orogenQuiet;
                                elevation[index] += relief;
                                roughness[index] = Math.Clamp(roughness[index] + (0.08 + radial * 0.08) * reliefFactor * orogenQuiet, 0.05, 1.0);
                                break;
                            }

                        case IslandKind.UpliftedRidge:
                            {
                                var ridge = Math.Pow(narrowRidge, 1.18);
                                elevation[index] += ridge * (0.74 + ridgedTex * 0.46) * 580.0 * reliefFactor * reliefScale;
                                roughness[index] = Math.Clamp(roughness[index] + ridge * 0.20 * reliefFactor, 0.05, 1.0);
                                break;
                            }

                        case IslandKind.Hotspot:
                            {
                                var chain = Math.Max(Math.Pow(radial, 1.68), Math.Pow(narrowRidge, 1.35) * 0.72);
                                var ageGradient = Math.Clamp(0.68 + projectionKm / Math.Max(1.0, profileRadiusKm * 2.8), 0.35, 1.18);
                                elevation[index] += chain * ageGradient * (0.74 + ridgedTex * 0.46) * 880.0 * reliefFactor * volcanismFactor * reliefScale;
                                roughness[index] = Math.Clamp(roughness[index] + chain * 0.24 * reliefFactor, 0.05, 1.0);
                                break;
                            }
                    }

                    var peakPotential = ComputeIslandPeakPotential(island.Kind, radial, narrowRidge, peakNoise) * largeIslandPeakGate;
                    ApplySmallIslandReliefCeiling(island.Kind, islandSize, options.SmallIslandReliefFactor, peakPotential, index, elevation);
                }
            }
        }
    }

    internal static double ComputeIslandPeakPotential(IslandKind kind, double radial, double narrowRidge, double peakNoise)
    {
        return kind switch
        {
            IslandKind.VolcanicArc => Math.Pow(radial, 2.5) * (0.30 + peakNoise * 0.70),
            IslandKind.Hotspot => Math.Max(Math.Pow(radial, 2.8), Math.Pow(narrowRidge, 2.1) * 0.82) * (0.34 + peakNoise * 0.66),
            IslandKind.Microcontinent => Math.Pow(radial, 2.2) * peakNoise * 0.48,
            IslandKind.UpliftedRidge => Math.Pow(narrowRidge, 1.7) * (0.42 + peakNoise * 0.58),
            _ => 0.0
        };
    }

    internal static void ApplySmallIslandReliefCeiling(IslandKind kind, double islandSize, double smallIslandReliefFactor, double peakPotential, int index, double[] elevation)
    {
        var ceilingSizeStrength = 1.0 - SmoothStep(Math.Clamp((islandSize - 0.35) / 0.35, 0, 1));
        var reliefCeilingStrength = Math.Clamp(1.0 - smallIslandReliefFactor, 0, 1);
        var ceilingStrength = ceilingSizeStrength * reliefCeilingStrength;
        if (ceilingStrength <= 0)
            return;

        var broadCeiling = kind switch
        {
            IslandKind.VolcanicArc => 1150.0 + islandSize * 1850.0,
            IslandKind.Hotspot => 1250.0 + islandSize * 1750.0,
            IslandKind.Microcontinent => 850.0 + islandSize * 1450.0,
            IslandKind.UpliftedRidge => 720.0 + islandSize * 1250.0,
            IslandKind.ShelfArchipelago => 280.0 + islandSize * 520.0,
            _ => 900.0 + islandSize * 1300.0
        };
        var peakAllowance = kind switch
        {
            IslandKind.VolcanicArc => 4600.0,
            IslandKind.Hotspot => 3300.0,
            IslandKind.Microcontinent => 2950.0,
            IslandKind.UpliftedRidge => 1500.0,
            _ => 0.0
        };
        var ceiling = broadCeiling + peakAllowance * Math.Clamp(peakPotential, 0, 1);

        if (elevation[index] <= ceiling)
            return;

        var unrestrictedExcessScale = 1.0;
        var restrictedExcessScale = Math.Clamp(smallIslandReliefFactor * Lerp(0.35, 0.62, peakPotential), 0.02, 1.0);
        var excessScale = Lerp(unrestrictedExcessScale, restrictedExcessScale, ceilingStrength);
        elevation[index] = ceiling + (elevation[index] - ceiling) * excessScale;
    }
}
