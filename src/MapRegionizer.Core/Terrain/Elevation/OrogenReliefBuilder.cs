using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using static MapRegionizer.Core.Terrain.ElevationNoise;

namespace MapRegionizer.Core.Terrain;

internal sealed record OrogenReliefFields(
    double[] ReliefMeters,
    double[] PlateauTargetMeters,
    double[] PlateauBlend,
    double[] RidgeContinuity,
    double[] MountainPassPotential,
    double[] FoothillInfluence,
    double[] StructuralRoughness,
    double[] RidgeProtection);

/// <summary>
/// Builds multi-age, style-aware, resolution-independent orogenic mountain relief directly from
/// <see cref="OrogenProvinceMap"/> and continental <see cref="PlateBoundarySegment.VolcanicArcPoints"/>.
/// Uses per-province curvilinear strike/cross-strike coordinates in physical kilometers, anisotropic
/// fold-and-thrust fabric, 3D domain-warped ridged multifractals, natural transverse mountain passes,
/// asymmetric foreland/hinterland profiles, high orogenic plateaus (Tibet / Altiplano style),
/// cascading foothills, and discrete continental stratovolcanic cones.
/// </summary>
internal sealed class OrogenReliefBuilder
{
    public OrogenReliefFields Build(ElevationInput context, IsostaticBaseFields isostaticFields)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(isostaticFields);

        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var length = context.Length;

        var reliefMeters = new double[length];
        var plateauTargetMeters = new double[length];
        var plateauBlend = new double[length];
        var ridgeContinuity = new double[length];
        var mountainPassPotential = new double[length];
        var foothillInfluence = new double[length];
        var structuralRoughness = new double[length];
        var ridgeProtection = new double[length];

        var options = context.Options;
        var mountainScale = Math.Max(0.0, options.Mountaininess / 0.8);
        var ancientScale = Math.Clamp(options.AncientOrogenReliefFactor, 0.0, 2.5);
        var plateauScale = Math.Clamp(options.PlateauInfluence, 0.0, 2.5);
        var volcanismScale = Math.Clamp(options.VolcanismInfluence / 0.6, 0.0, 2.2);

        if (mountainScale <= 0.0 && ancientScale <= 0.0 && volcanismScale <= 0.0)
        {
            return new OrogenReliefFields(
                reliefMeters,
                plateauTargetMeters,
                plateauBlend,
                ridgeContinuity,
                mountainPassPotential,
                foothillInfluence,
                structuralRoughness,
                ridgeProtection);
        }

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

        // Index boundary segments by ID for SlabDipDegrees & kinematic lookup.
        var segmentById = new Dictionary<int, PlateBoundarySegment>(context.Boundaries.Segments.Count);
        foreach (var seg in context.Boundaries.Segments)
            segmentById[seg.Id] = seg;

        var provinces = context.OrogenProvinces.Provinces;
        if (provinces.Count > 0)
        {
            // Reusable per-province Dijkstra buffers (zero large allocations inside the province loop).
            var visitEpoch = new int[length];
            var distKm = new double[length];
            var nearestAxis = new int[length];
            var queue = new PriorityQueue<int, (double Dist, int Index)>();
            var visitedCells = new List<int>(4096);
            var currentEpoch = 0;

            foreach (var province in provinces)
            {
                if (province.AxisPoints.Count == 0)
                    continue;

                var isAncient = province.Epoch is not (OrogenicEpoch.None or OrogenicEpoch.Alpine) &&
                                !province.IsReactivated &&
                                province.Style != OrogenStyle.IntraplateReactivated;
                var effectiveScale = isAncient
                    ? Math.Clamp(0.25 + 0.75 * mountainScale, 0.0, 2.5) * ancientScale
                    : mountainScale;
                if (effectiveScale <= 1e-4)
                    continue;

                currentEpoch++;
                ProcessProvince(
                    context,
                    isostaticFields,
                    province,
                    segmentById,
                    isLandLike,
                    effectiveScale,
                    plateauScale,
                    visitEpoch,
                    currentEpoch,
                    distKm,
                    nearestAxis,
                    queue,
                    visitedCells,
                    reliefMeters,
                    plateauTargetMeters,
                    plateauBlend,
                    ridgeContinuity,
                    mountainPassPotential,
                    foothillInfluence,
                    structuralRoughness,
                    ridgeProtection);
            }
        }
        else
        {
            // Synthetic fallback when only raw OrogenProvince rasters or collision boundaries are supplied.
            ApplyRasterFallback(
                context,
                isLandLike,
                mountainScale,
                ancientScale,
                reliefMeters,
                ridgeContinuity,
                mountainPassPotential,
                foothillInfluence,
                structuralRoughness,
                ridgeProtection);
        }

        // Add discrete continental stratovolcanic edifices along active VolcanicArcPoints (Andes/Cascades/Kamchatka).
        if (volcanismScale > 0.0 && mountainScale > 0.0)
        {
            ApplyContinentalVolcanicArcCones(
                context,
                isLandLike,
                volcanismScale,
                mountainScale,
                reliefMeters,
                ridgeContinuity,
                structuralRoughness,
                ridgeProtection);
        }

        return new OrogenReliefFields(
            reliefMeters,
            plateauTargetMeters,
            plateauBlend,
            ridgeContinuity,
            mountainPassPotential,
            foothillInfluence,
            structuralRoughness,
            ridgeProtection);
    }

    private static void ProcessProvince(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
        OrogenProvince province,
        IReadOnlyDictionary<int, PlateBoundarySegment> segmentById,
        bool[] isLandLike,
        double reliefMultiplier,
        double plateauScale,
        int[] visitEpoch,
        int epochToken,
        double[] distKm,
        int[] nearestAxis,
        PriorityQueue<int, (double Dist, int Index)> queue,
        List<int> visitedCells,
        double[] reliefMeters,
        double[] plateauTargetMeters,
        double[] plateauBlend,
        double[] ridgeContinuity,
        double[] mountainPassPotential,
        double[] foothillInfluence,
        double[] structuralRoughness,
        double[] ridgeProtection)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;
        var meanCellKm = metrics.MeanCellKm;
        var extentKm = metrics.CharacteristicExtentKm;

        var profile = ResolveEpochStyleProfile(province);
        var baseHalfWidthKm = ClampPhysicalKm(
            Math.Max(province.BaseWidth * meanCellKm * 1.28, profile.MinHalfWidthKm),
            meanCellKm * 1.45,
            Math.Min(profile.MaxHalfWidthKm, extentKm * 0.16));

        // Foothills and branching spurs extend broadly beyond the main structural spine.
        var maxReachKm = baseHalfWidthKm * 1.85;

        // Build local smoothed tangents, consistent oriented normals, cumulative arclengths, and physical
        // water-aware endpoint plunges so belts smoothly descend toward straits and coastlines.
        var axisMeta = BuildAxisKinematics(province, metrics, topology, isLandLike, context.DistanceToWaterKm, meanCellKm);

        queue.Clear();
        visitedCells.Clear();

        var restrictToOverridingPlate = province.Style == OrogenStyle.SubductionArc && province.OverridingPlate.HasValue;
        var overridingPlateId = province.OverridingPlate?.Value ?? 0;

        for (var i = 0; i < province.AxisPoints.Count; i++)
        {
            var pt = province.AxisPoints[i];
            if ((uint)pt.X >= (uint)width || (uint)pt.Y >= (uint)height)
                continue;

            var idx = pt.Y * width + pt.X;
            if (!isLandLike[idx])
                continue;

            if (restrictToOverridingPlate && context.PlateDomains.GetPlate(pt).Value != overridingPlateId)
                continue;

            if (visitEpoch[idx] != epochToken || distKm[idx] > 0.0)
            {
                visitEpoch[idx] = epochToken;
                distKm[idx] = 0.0;
                nearestAxis[idx] = i;
                queue.Enqueue(idx, (0.0, idx));
            }
        }

        if (queue.Count == 0)
            return;

        // Fast bounded multi-source Dijkstra strictly across land-like cells inside maxReachKm.
        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currIdx, out var prio);
            if (prio.Dist > distKm[currIdx] + 1e-9)
                continue;

            visitedCells.Add(currIdx);

            var cx = currIdx % width;
            var cy = currIdx / width;
            var current = new GridPoint(cx, cy);

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var nIdx = neighbor.Y * width + neighbor.X;
                if (!isLandLike[nIdx])
                    continue;

                if (restrictToOverridingPlate && context.PlateDomains.GetPlate(neighbor).Value != overridingPlateId)
                    continue;

                var nextDist = prio.Dist + TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist > maxReachKm)
                    continue;

                if (visitEpoch[nIdx] == epochToken && nextDist >= distKm[nIdx] - 1e-9)
                    continue;

                visitEpoch[nIdx] = epochToken;
                distKm[nIdx] = nextDist;
                nearestAxis[nIdx] = nearestAxis[currIdx];
                queue.Enqueue(nIdx, (nextDist, nIdx));
            }
        }

        if (visitedCells.Count == 0)
            return;

        // Resolve linked subduction slab dip (for Altiplano-style shallow-slab plateaus) and overriding plate.
        PlateBoundarySegment? linkedSegment = null;
        if (province.SourceBoundarySegmentId.HasValue)
            segmentById.TryGetValue(province.SourceBoundarySegmentId.Value, out linkedSegment);

        var slabDipDegrees = linkedSegment?.SlabDipDegrees ?? 42.0;
        var hasCollisionalPlateau =
            plateauScale > 0.0 &&
            province.Epoch == OrogenicEpoch.Alpine &&
            province.Style == OrogenStyle.Collisional &&
            (province.PeakCrustThicknessKm >= 57.0 || baseHalfWidthKm >= 240.0);
        var hasSubductionPlateau =
            plateauScale > 0.0 &&
            province.Epoch == OrogenicEpoch.Alpine &&
            province.Style == OrogenStyle.SubductionArc &&
            (slabDipDegrees <= 38.0 || province.PeakCrustThicknessKm >= 58.0);

        var activityFactor = Math.Clamp(0.62 + province.Activity * 0.48, 0.55, 1.32);
        var youthFactor = Math.Clamp(1.0 - province.ExhumationLevel, 0.05, 1.0);
        var crustBonusFactor = Math.Clamp(0.84 + (province.PeakCrustThicknessKm - 42.0) * 0.011, 0.78, 1.24);
        var beltAmplitude = profile.PeakStructuralMeters * activityFactor * crustBonusFactor * reliefMultiplier;

        var saltBase = unchecked(province.Id * 7919 ^ ((int)province.Epoch * 131) ^ ((int)province.Style * 977));
        var widthSalt = unchecked(saltBase ^ 0x2101);
        var foldSalt = unchecked(saltBase ^ 0x2203);
        var ridgeSalt = unchecked(saltBase ^ 0x2309);
        var passSalt = unchecked(saltBase ^ 0x2417);
        var spurSalt = unchecked(saltBase ^ 0x252B);
        var plateauSalt = unchecked(saltBase ^ 0x263F);
        var massifSalt = unchecked(saltBase ^ 0x2753);
        var warpSalt = unchecked(saltBase ^ 0x2867);

        var hasAsymmetry = province.ForelandDirection.HasValue &&
                           province.Style is OrogenStyle.Collisional or OrogenStyle.SubductionArc;

        // Evaluate sculpted structural relief across every visited cell of this province.
        for (var v = 0; v < visitedCells.Count; v++)
        {
            var idx = visitedCells[v];
            var x = idx % width;
            var y = idx / width;

            var anchorIdx = nearestAxis[idx];
            var anchor = province.AxisPoints[anchorIdx];
            var meta = axisMeta[anchorIdx];

            // Wrap-aware physical vector from nearest spine point to cell.
            var wrappedDx = GridTopologyMath.WrappedDeltaX(topology, x - anchor.X);
            var dy = y - anchor.Y;
            var avgStepX = 0.5 * (rows[anchor.Y].StepXKm + rows[y].StepXKm);
            var avgStepY = 0.5 * (rows[anchor.Y].StepYKm + rows[y].StepYKm);
            var dxKm = wrappedDx * avgStepX;
            var dyKm = dy * avgStepY;

            // Curvilinear coordinates: alongStrikeKm along spine, signedCrossKm perpendicular (>0 toward ForelandDirection).
            var alongStrikeKm = meta.CumulativeArcKm + dxKm * meta.TangentX + dyKm * meta.TangentY;
            var signedCrossKm = dxKm * meta.NormalX + dyKm * meta.NormalY;
            var radialDistKm = distKm[idx];

            // Organic lateral meandering & width swelling so belts never look like smooth uniform tubes.
            var widthWave = noise.DomainWarpedFbm(
                x,
                y,
                Math.Max(meanCellKm * 4.5, baseHalfWidthKm * 2.4),
                Math.Max(meanCellKm * 3.0, baseHalfWidthKm * 1.4),
                baseHalfWidthKm * 0.45,
                widthSalt,
                octaves: 3);
            var lateralShift = (noise.Fbm(x, y, Math.Max(meanCellKm * 3.5, baseHalfWidthKm * 1.8), warpSalt, octaves: 2) - 0.5) * 2.0;
            var localHalfWidthKm = baseHalfWidthKm * Lerp(0.68, 1.42, widthWave) * (0.58 + 0.42 * meta.Taper);

            // Asymmetric flank width matching OrogenProvinceGenerator conventions:
            //   Collisional: signedCrossKm > 0 is steeper foreland thrust front (0.82x), < 0 is wider hinterland/plateau (1.32x).
            //   SubductionArc: signedCrossKm > 0 is wider inland back-arc/Altiplano (1.26x), < 0 is steeper coastal forearc (0.76x).
            var sideWidthKm = localHalfWidthKm;
            var isPlateauSide = false;
            if (hasAsymmetry)
            {
                var sideFraction = Math.Clamp(signedCrossKm / Math.Max(1.0, localHalfWidthKm * 0.55), -1.0, 1.0);
                var sideT = (sideFraction + 1.0) * 0.5;
                if (province.Style == OrogenStyle.Collisional)
                {
                    sideWidthKm = localHalfWidthKm * Lerp(1.32, 0.82, sideT);
                    isPlateauSide = signedCrossKm <= localHalfWidthKm * 0.14;
                }
                else
                {
                    sideWidthKm = localHalfWidthKm * Lerp(0.76, 1.26, sideT);
                    isPlateauSide = signedCrossKm >= -localHalfWidthKm * 0.14;
                }
            }

            // 1. 3D spherical domain-warped ridged multifractal for branching transverse spurs & jagged alpine massifs.
            var ridged3D = noise.DomainWarpedRidged(
                x,
                y,
                wavelengthKm: profile.RidgedWavelengthKm,
                warpWavelengthKm: profile.RidgedWavelengthKm * 1.45,
                warpAmplitudeKm: profile.RidgedWavelengthKm * 0.36,
                salt: ridgeSalt,
                octaves: 4,
                sharpness: profile.RidgedSharpness);

            // Domain-warp the belt cross-section outward along branching ridged spurs and inward along valley mouths
            // so mountain ranges form ragged, dendritic silhouettes instead of smooth straight ribbons.
            var spurExtensionKm = (ridged3D - 0.44) * sideWidthKm * 0.72 + lateralShift * sideWidthKm * 0.24;
            var warpedCrossKm = signedCrossKm + lateralShift * sideWidthKm * 0.28;
            var warpedDistKm = Math.Max(0.0, radialDistKm - spurExtensionKm);

            var foothillOuterKm = sideWidthKm * profile.FoothillReachMultiplier;
            if (warpedDistKm > foothillOuterKm && radialDistKm > foothillOuterKm)
                continue;

            var uCore = Math.Clamp(warpedDistKm / Math.Max(1.0, sideWidthKm), 0.0, 1.6);
            var uRaw = Math.Clamp(radialDistKm / Math.Max(1.0, sideWidthKm), 0.0, 1.6);
            var uFoot = Math.Clamp(Math.Min(warpedDistKm, radialDistKm) / Math.Max(1.0, foothillOuterKm), 0.0, 1.0);

            // 2. Anisotropic strike-aligned fold-and-thrust fabric (parallel sub-ranges + longitudinal valleys).
            var foldFabric = noise.AnisotropicFoldFabric(
                alongStrikeKm,
                warpedCrossKm,
                profile.StrikeWavelengthKm,
                profile.CrossWavelengthKm,
                foldSalt,
                octaves: 3,
                sharpness: profile.FoldSharpness);

            // Secondary high-frequency peak prominence for sharp alpine summits and craggy crests.
            var peakCluster = noise.RidgedMultifractal(
                x,
                y,
                wavelengthKm: Math.Max(meanCellKm * 2.2, profile.RidgedWavelengthKm * 0.48),
                salt: spurSalt,
                octaves: 2,
                sharpness: 1.4 + youthFactor * 0.8);

            // 3. Long-wavelength along-strike massif segmentation: breaks ancient craton-rim sutures into
            //    organic discrete ranges and eroded lowlands (Urals/Appalachians/Scandes) while keeping active
            //    Alpine and Andean cordilleras strongly continuous.
            var massifNoise = noise.DomainWarpedFbm(
                x,
                y,
                wavelengthKm: profile.MassifWavelengthKm,
                warpWavelengthKm: profile.MassifWavelengthKm * 0.65,
                warpAmplitudeKm: profile.MassifWavelengthKm * 0.25,
                salt: massifSalt,
                octaves: 3);
            var massifPresence = Lerp(
                profile.MinMassifFloor,
                1.0,
                SmoothStep(Math.Clamp((massifNoise - profile.MassifThreshold) / Math.Max(0.12, 1.0 - profile.MassifThreshold), 0.0, 1.0)));

            // 4. Natural irregular transverse mountain passes (3D warped fBm saddles, avoiding regular zebra stripes).
            var passField = noise.DomainWarpedFbm(
                x,
                y,
                wavelengthKm: profile.PassSpacingKm,
                warpWavelengthKm: profile.PassSpacingKm * 0.85,
                warpAmplitudeKm: profile.PassSpacingKm * 0.34,
                salt: passSalt,
                octaves: 3);
            var passDetail = noise.Fbm(x, y, Math.Max(meanCellKm * 2.5, profile.PassSpacingKm * 0.45), unchecked(passSalt ^ 0x19), octaves: 2);
            var passScore = passField * 0.72 + passDetail * 0.28;
            var passGate = SmoothStep(Math.Clamp((passScore - 0.54) / 0.20, 0.0, 1.0));
            var passAttenuation = 1.0 - passGate * profile.PassCutDepth;

            // 5. Cross-strike structural profile: wide multi-ridge massif + subdued spine + branching spurs.
            var coreEnvelope = SmoothStep(Math.Clamp(1.0 - uCore, 0.0, 1.0));
            var axialBackbone = Math.Exp(-uCore * uCore * profile.AxialFocus);

            double structuralShape;
            if (province.Style == OrogenStyle.IntraplateReactivated || province.IsReactivated)
            {
                // Block-faulted horst-and-graben (Tian Shan / Altai / Rockies): bold parallel horst ranges
                // separated by deep intermontane valleys.
                var horstContrast = SmoothStep(Math.Clamp((foldFabric - 0.22) / 0.56, 0.0, 1.0));
                var structuralMix = horstContrast * 0.62 + ridged3D * 0.38;
                structuralShape = coreEnvelope * (0.24 + 0.76 * Math.Max(structuralMix, axialBackbone * (0.38 + 0.62 * ridged3D)));
            }
            else if (province.Epoch == OrogenicEpoch.Hercynian)
            {
                // Classic Ural / Appalachian valley-and-ridge parallel folds.
                var parallelRidges = Math.Pow(foldFabric, 1.12);
                var structuralMix = parallelRidges * 0.60 + ridged3D * 0.40;
                structuralShape = coreEnvelope * (0.22 + 0.78 * Math.Max(structuralMix, axialBackbone * (0.36 + 0.46 * foldFabric)));
            }
            else if (province.Epoch == OrogenicEpoch.Caledonian)
            {
                // Broad plateau-like upland massifs and rounded fjell ridges (Scandes / Scottish Highlands).
                var broadMassif = SmoothStep(Math.Clamp(1.0 - uCore * 0.86, 0.0, 1.0));
                var structuralMix = foldFabric * 0.48 + ridged3D * 0.52;
                structuralShape = broadMassif * (0.32 + 0.68 * structuralMix);
            }
            else if (province.Epoch is OrogenicEpoch.Baikalian or OrogenicEpoch.Precambrian)
            {
                // Rolling ancient upland ridges and monadnock chains.
                var structuralMix = foldFabric * 0.48 + ridged3D * 0.52;
                structuralShape = coreEnvelope * (0.26 + 0.74 * structuralMix);
            }
            else
            {
                // Alpine (Collisional / SubductionArc / Transpressional) & Mesozoic:
                // dramatic branching alpine crests, parallel thrust sheets, and rocky summits.
                var combinedFabric = foldFabric * 0.50 + ridged3D * 0.50;
                var crestBody = Math.Max(combinedFabric, axialBackbone * (0.45 + 0.55 * ridged3D));
                var summitBoost = Math.Pow(Math.Clamp(axialBackbone * 0.55 + combinedFabric * 0.45, 0.0, 1.0), 1.9) * peakCluster * (0.18 + 0.20 * youthFactor);
                structuralShape = coreEnvelope * (0.24 + 0.76 * crestBody + summitBoost);
            }

            // Modulate by along-strike massif segmentation, physical endpoint plunge, and transverse mountain pass cuts.
            var coreRelief = beltAmplitude * structuralShape * massifPresence * Lerp(0.26, 1.0, meta.Taper) * passAttenuation;

            // 6. Cascading foothill & piedmont belt extending broadly beyond the core mountain front.
            var foothillFalloff = SmoothStep(1.0 - uFoot);
            var piedmontNoise = noise.Fbm(x, y, Math.Max(meanCellKm * 3.0, 260.0), unchecked(saltBase ^ 0x2741), octaves: 2);
            var foothillBelt = foothillFalloff * (0.56 + 0.44 * piedmontNoise) * (0.45 + 0.55 * massifPresence) * Lerp(0.38, 1.0, meta.Taper);
            var foothillRelief = profile.FoothillMeters * activityFactor * reliefMultiplier * foothillBelt * (0.42 + 0.58 * (foldFabric * 0.45 + ridged3D * 0.55));

            // 7. Physical shoreline & strait damping (cell-center offset by 0.5*step so shoreline cells taper
            //    consistently across 400x200..2048x1024; active Andean arcs climb rapidly over ~115 km while
            //    collisional belts plunge over ~205 km into coastal foothills instead of ending as sheer strait walls).
            var distToWaterKm = context.DistanceToWaterKm[idx];
            var localStepKm = 0.5 * (rows[y].StepXKm + rows[y].StepYKm);
            var effectiveCoastDistKm = EffectiveCoastDistanceKm(distToWaterKm, localStepKm);
            var coastRamp = 1.0;
            if (double.IsFinite(effectiveCoastDistKm))
            {
                var (coastWindowKm, coastFloor) = province.Style switch
                {
                    OrogenStyle.SubductionArc => (115.0, 0.14),
                    OrogenStyle.Transpressional => (125.0, 0.12),
                    OrogenStyle.Collisional when province.Epoch == OrogenicEpoch.Alpine => (205.0, 0.06),
                    _ => (155.0, 0.08)
                };

                if (effectiveCoastDistKm < coastWindowKm)
                {
                    coastRamp = Lerp(coastFloor, 1.0, SmoothStep(Math.Clamp(effectiveCoastDistKm / coastWindowKm, 0.0, 1.0)));
                    coreRelief *= coastRamp;
                    foothillRelief *= Math.Max(coastRamp, Lerp(0.24, 1.0, coastRamp));
                }
            }

            // Keep foothills subordinate inside the core crest while smoothly carpeting the outer piedmont.
            var totalCellRelief = Math.Max(coreRelief, foothillRelief) + Math.Min(coreRelief, foothillRelief) * 0.22;

            // Combine overlapping belts cleanly (smooth dominant + 14% secondary reinforcement avoids spikes at junctions).
            var existingRelief = reliefMeters[idx];
            if (totalCellRelief > 0.5)
            {
                reliefMeters[idx] = Math.Max(existingRelief, totalCellRelief) + Math.Min(existingRelief, totalCellRelief) * 0.14;
            }

            // 8. High Orogenic Plateaus (Tibet behind wide Alpine collisions; Altiplano behind flat-slab Andean arcs).
            //    High plateaus require genuine continental interior confinement behind marginal cordilleras and
            //    never terminate as sheer 3500..4200 m walls directly on a coastline or narrow strait.
            if (hasCollisionalPlateau || hasSubductionPlateau)
            {
                var localCrustKm = context.CrustFields.GetCrustThicknessKm(x, y);
                var onOverriding = !province.OverridingPlate.HasValue ||
                                   context.PlateDomains.GetPlate(x, y) == province.OverridingPlate.Value;
                var landEnclosure = context.LandEnclosure[idx];

                if (hasCollisionalPlateau && isPlateauSide && onOverriding && uRaw <= 1.08)
                {
                    var interiorCoastGate = double.IsFinite(effectiveCoastDistKm)
                        ? SmoothStep(Math.Clamp((effectiveCoastDistKm - 120.0) / 160.0, 0.0, 1.0))
                        : 1.0;
                    var interiorEnclosureGate = SmoothStep(Math.Clamp((landEnclosure - 0.50) / 0.25, 0.0, 1.0));
                    var plateauInteriorGate = interiorCoastGate * interiorEnclosureGate;

                    if (plateauInteriorGate > 0.02)
                    {
                        var crustScore = localCrustKm > 1.0
                            ? SmoothStep(Math.Clamp((localCrustKm - 51.0) / 14.0, 0.0, 1.0))
                            : SmoothStep(Math.Clamp((province.PeakCrustThicknessKm - 56.0) / 14.0, 0.0, 1.0));

                        var plateauFootprint = SmoothStep(Math.Clamp((1.05 - uRaw) / 0.34, 0.0, 1.0)) *
                                               SmoothStep(Math.Clamp(meta.Taper / 0.55, 0.0, 1.0));
                        var blend = Math.Clamp(crustScore * plateauFootprint * plateauInteriorGate * 0.82 * Math.Min(1.25, plateauScale), 0.0, 0.88);
                        if (blend > 0.04)
                        {
                            var undulation = (noise.DomainWarpedFbm(x, y, 560.0, 320.0, 110.0, plateauSalt, octaves: 3) - 0.5) * 2.0;
                            var targetMeters = Lerp(2750.0, 4200.0, crustScore) + undulation * 240.0;
                            targetMeters *= Math.Clamp(0.65 + 0.35 * reliefMultiplier, 0.4, 1.45);
                            if (blend > plateauBlend[idx])
                            {
                                plateauBlend[idx] = blend;
                                plateauTargetMeters[idx] = targetMeters;
                            }
                        }
                    }
                }
                else if (hasSubductionPlateau && isPlateauSide && onOverriding && uRaw <= 1.00)
                {
                    var interiorCoastGate = double.IsFinite(effectiveCoastDistKm)
                        ? SmoothStep(Math.Clamp((effectiveCoastDistKm - 95.0) / 135.0, 0.0, 1.0))
                        : 1.0;
                    var interiorEnclosureGate = SmoothStep(Math.Clamp((landEnclosure - 0.45) / 0.25, 0.0, 1.0));
                    var plateauInteriorGate = interiorCoastGate * interiorEnclosureGate;

                    if (plateauInteriorGate > 0.02)
                    {
                        var shallowSlabScore = Math.Clamp((42.0 - slabDipDegrees) / 22.0, 0.0, 1.0);
                        var crustScore = localCrustKm > 1.0
                            ? SmoothStep(Math.Clamp((localCrustKm - 50.0) / 12.0, 0.0, 1.0))
                            : SmoothStep(Math.Clamp((province.PeakCrustThicknessKm - 55.0) / 10.0, 0.0, 1.0));
                        var altiplanoScore = Math.Max(shallowSlabScore * 0.85, crustScore * 0.78);
                        var plateauFootprint = SmoothStep(Math.Clamp((0.98 - uRaw) / 0.32, 0.0, 1.0)) *
                                               SmoothStep(Math.Clamp(meta.Taper / 0.55, 0.0, 1.0));
                        var blend = Math.Clamp(altiplanoScore * plateauFootprint * plateauInteriorGate * 0.76 * Math.Min(1.25, plateauScale), 0.0, 0.84);
                        if (blend > 0.04)
                        {
                            var undulation = (noise.DomainWarpedFbm(x, y, 480.0, 280.0, 95.0, plateauSalt, octaves: 3) - 0.5) * 2.0;
                            var targetMeters = Lerp(2650.0, 3850.0, altiplanoScore) + undulation * 220.0;
                            targetMeters *= Math.Clamp(0.65 + 0.35 * reliefMultiplier, 0.4, 1.45);
                            if (blend > plateauBlend[idx])
                            {
                                plateauBlend[idx] = blend;
                                plateauTargetMeters[idx] = targetMeters;
                            }
                        }
                    }
                }
            }

            // 9. Honest RidgeContinuity, MountainPassPotential, FoothillInfluence, Roughness, and Erosion Protection
            //    spanning ALL orogenic epochs (eliminates the old <= 0.42 cap!).
            var coastRidgeScale = Lerp(0.30, 1.0, coastRamp);
            var localRidgeSignal = coreEnvelope *
                                   massifPresence *
                                   Math.Clamp(foldFabric * 0.46 + ridged3D * 0.44 + axialBackbone * 0.24, 0.0, 1.0) *
                                   Lerp(0.34, 1.0, meta.Taper) *
                                   coastRidgeScale *
                                   (1.0 - passGate * 0.45);
            var cellRidge = Math.Clamp(localRidgeSignal * profile.MaxRidgeContinuity * Math.Clamp(activityFactor, 0.65, 1.15), 0.0, 1.0);
            if (cellRidge > ridgeContinuity[idx])
                ridgeContinuity[idx] = cellRidge;

            // Foothill field spans the entire piedmont & upland skirt (including ancient belts) while dipping slightly on sharp peaks.
            var cellFoothill = Math.Clamp(
                foothillBelt * profile.FoothillProminence * Math.Clamp(0.75 + 0.25 * activityFactor, 0.65, 1.15) * (1.0 - cellRidge * 0.20),
                0.0,
                1.0);
            if (cellFoothill > foothillInfluence[idx])
                foothillInfluence[idx] = cellFoothill;

            // Mountain pass potential peaks where natural cross-saddles cut across mountain massifs.
            var passContext = SmoothStep(Math.Clamp((coreEnvelope * massifPresence - 0.14) / 0.52, 0.0, 1.0));
            var cellPass = Math.Clamp(passContext * passGate * (0.45 + 0.55 * profile.MaxRidgeContinuity), 0.0, 1.0);
            if (cellPass > mountainPassPotential[idx])
                mountainPassPotential[idx] = cellPass;

            // Structural roughness reflects geological youth and steepness.
            var cellRoughness = Math.Clamp(
                (coreEnvelope * massifPresence * (0.28 + 0.52 * youthFactor) + foothillBelt * 0.20) * (0.50 + 0.50 * ridged3D),
                0.0,
                1.0);
            if (cellRoughness > structuralRoughness[idx])
                structuralRoughness[idx] = cellRoughness;

            // Erosion protection keeps crisp mountain ridges and parallel folds sharp during ErosionPass.
            var cellProtection = Math.Clamp(cellRidge * (0.72 + 0.28 * youthFactor) + coreEnvelope * massifPresence * 0.18, 0.0, 0.94);
            if (cellProtection > ridgeProtection[idx])
                ridgeProtection[idx] = cellProtection;
        }
    }

    private static void ApplyContinentalVolcanicArcCones(
        ElevationInput context,
        bool[] isLandLike,
        double volcanismScale,
        double mountainScale,
        double[] reliefMeters,
        double[] ridgeContinuity,
        double[] structuralRoughness,
        double[] ridgeProtection)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var metrics = context.Metrics;
        var rows = metrics.Rows;
        var topology = context.GridTopology;
        var noise = context.Noise3D;
        var meanCellKm = metrics.MeanCellKm;
        var extentKm = metrics.CharacteristicExtentKm;

        var coneSpacingKm = ClampPhysicalKm(220.0, meanCellKm * 2.1, extentKm * 0.075);
        var baseConeRadiusKm = ClampPhysicalKm(95.0, meanCellKm * 1.15, extentKm * 0.042);

        foreach (var seg in context.Boundaries.Segments)
        {
            if (seg.VolcanicArcPoints is not { Count: > 0 } arcPoints)
                continue;

            var segActivity = Math.Clamp(seg.Activity, 0.35, 1.30);
            var overridingPlateId = seg.OverridingPlate?.Value ?? 0;
            var distAccumKm = coneSpacingKm * 0.6;
            GridPoint? prevLandPt = null;

            for (var k = 0; k < arcPoints.Count; k++)
            {
                var pt = arcPoints[k];
                if ((uint)pt.X >= (uint)width || (uint)pt.Y >= (uint)height)
                    continue;

                var ptIdx = pt.Y * width + pt.X;
                if (!isLandLike[ptIdx])
                    continue;

                if (overridingPlateId > 0 && context.PlateDomains.GetPlate(pt).Value != overridingPlateId)
                    continue;

                if (prevLandPt.HasValue)
                    distAccumKm += metrics.DistanceKm(prevLandPt.Value, pt);
                prevLandPt = pt;

                if (distAccumKm < coneSpacingKm)
                    continue;

                distAccumKm = 0.0;

                // Deterministic per-volcano prominence & slightly varied radius (Andean stratovolcano edifices).
                var coneHash = HashUnit(pt.X, pt.Y, unchecked(seg.Id * 4099 ^ 0x3A17));
                var coneRadiusKm = baseConeRadiusKm * Lerp(0.78, 1.28, coneHash);
                var coneHeightMeters = (780.0 + 960.0 * coneHash) * segActivity * Math.Min(1.65, volcanismScale) * Math.Clamp(0.45 + 0.55 * mountainScale, 0.25, 1.8);

                var stepX = Math.Max(1e-3, rows[pt.Y].StepXKm);
                var stepY = Math.Max(1e-3, rows[pt.Y].StepYKm);
                var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling((coneRadiusKm * 1.2) / stepX)));
                var radiusY = Math.Min(height - 1, Math.Max(1, (int)Math.Ceiling((coneRadiusKm * 1.2) / stepY)));

                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!topology.TryResolve(pt, dx, dy, out var target))
                            continue;

                        var tIdx = target.Y * width + target.X;
                        if (!isLandLike[tIdx])
                            continue;

                        var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                        if (dKm > coneRadiusKm * 1.18)
                            continue;

                        var flankNoise = noise.Fbm(target.X, target.Y, Math.Max(meanCellKm * 2.0, 120.0), unchecked(seg.Id * 911 ^ 0x3B23), octaves: 2);
                        var localR = coneRadiusKm * Lerp(0.82, 1.16, flankNoise);
                        if (dKm > localR)
                            continue;

                        // Steep concave-flank stratovolcano profile with gentle attenuation right at the beach edge
                        // (preserves tall coastal volcanoes like Kamchatka/Andes/Etna while preventing raw shoreline cliffs).
                        var norm = 1.0 - dKm / localR;
                        var coneProfile = Math.Pow(SmoothStep(norm), 1.65);
                        var targetStepKm = 0.5 * (rows[target.Y].StepXKm + rows[target.Y].StepYKm);
                        var targetCoastKm = EffectiveCoastDistanceKm(context.DistanceToWaterKm[tIdx], targetStepKm);
                        var coneCoastRamp = double.IsFinite(targetCoastKm) && targetCoastKm < 70.0
                            ? Lerp(0.32, 1.0, SmoothStep(Math.Clamp(targetCoastKm / 70.0, 0.0, 1.0)))
                            : 1.0;
                        var uplift = coneHeightMeters * coneProfile * coneCoastRamp;

                        reliefMeters[tIdx] += uplift * (0.72 + 0.28 * coneProfile);
                        ridgeContinuity[tIdx] = Math.Max(ridgeContinuity[tIdx], Math.Clamp(coneProfile * coneCoastRamp * 0.85, 0.0, 1.0));
                        structuralRoughness[tIdx] = Math.Max(structuralRoughness[tIdx], Math.Clamp(coneProfile * coneCoastRamp * 0.78, 0.0, 1.0));
                        ridgeProtection[tIdx] = Math.Max(ridgeProtection[tIdx], Math.Clamp(coneProfile * coneCoastRamp * 0.92, 0.0, 0.95));
                    }
                }
            }
        }
    }

    private static void ApplyRasterFallback(
        ElevationInput context,
        bool[] isLandLike,
        double mountainScale,
        double ancientScale,
        double[] reliefMeters,
        double[] ridgeContinuity,
        double[] mountainPassPotential,
        double[] foothillInfluence,
        double[] structuralRoughness,
        double[] ridgeProtection)
    {
        var width = context.Mask.Width;
        var height = context.Mask.Height;
        var noise = context.Noise3D;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isLandLike[idx])
                    continue;

                var infl = Math.Clamp(context.OrogenProvinces.GetInfluence(x, y), 0.0, 1.2);
                var strength = Math.Clamp(context.OrogenProvinces.GetStrength(x, y), 0.0, 1.2);
                if (infl <= 0.02 && strength <= 0.02)
                    continue;

                var epoch = context.OrogenProvinces.GetEpoch(x, y);
                var isAncient = epoch is not (OrogenicEpoch.None or OrogenicEpoch.Alpine);
                var scale = isAncient ? ancientScale * (0.25 + 0.75 * mountainScale) : mountainScale;
                var peakMeters = epoch switch
                {
                    OrogenicEpoch.Alpine => 3100.0,
                    OrogenicEpoch.Mesozoic => 1350.0,
                    OrogenicEpoch.Hercynian => 820.0,
                    OrogenicEpoch.Caledonian => 620.0,
                    OrogenicEpoch.Baikalian => 380.0,
                    OrogenicEpoch.Precambrian => 260.0,
                    _ => 1100.0
                };

                var ridged = noise.DomainWarpedRidged(x, y, 280.0, 420.0, 95.0, salt: 0x2F01, octaves: 3, sharpness: 1.6);
                var signal = Math.Clamp(Math.Max(strength, infl * 0.75), 0.0, 1.0);
                reliefMeters[idx] = peakMeters * scale * signal * (0.35 + 0.65 * ridged);
                ridgeContinuity[idx] = Math.Clamp(signal * (isAncient ? 0.55 : 0.85) * (0.5 + 0.5 * ridged), 0.0, 1.0);
                foothillInfluence[idx] = Math.Clamp(infl * 0.85, 0.0, 1.0);
                mountainPassPotential[idx] = Math.Clamp(infl * (1.0 - ridged) * 0.45, 0.0, 1.0);
                structuralRoughness[idx] = Math.Clamp(signal * (isAncient ? 0.45 : 0.78), 0.0, 1.0);
                ridgeProtection[idx] = Math.Clamp(ridgeContinuity[idx] * 0.85, 0.0, 0.90);
            }
        }
    }

    /// <summary>
    /// Computes smoothed physical tangent/normal vectors, cumulative along-strike arclength in km, and
    /// physical-kilometer water-aware endpoint plunges for every point in <see cref="OrogenProvince.AxisPoints"/>.
    /// Splits contiguous land runs across open-water straits and bays so mountain chains naturally plunge
    /// toward sea level instead of terminating as abrupt vertical walls on narrow straits or small islands.
    /// </summary>
    private static AxisPointKinematics[] BuildAxisKinematics(
        OrogenProvince province,
        TerrainSpatialMetrics metrics,
        IGridTopology topology,
        bool[] isLandLike,
        double[] distanceToWaterKm,
        double meanCellKm)
    {
        var points = province.AxisPoints;
        var count = points.Count;
        var result = new AxisPointKinematics[count];
        var width = metrics.Width;
        var height = metrics.Height;
        var rows = metrics.Rows;
        var jumpThresholdKm = Math.Max(meanCellKm * 3.5, 220.0);

        var hasForeland = province.ForelandDirection.HasValue &&
                          (Math.Abs(province.ForelandDirection.Value.X) > 1e-6 || Math.Abs(province.ForelandDirection.Value.Y) > 1e-6);
        var foreX = province.ForelandDirection?.X ?? 0.0;
        var foreY = province.ForelandDirection?.Y ?? 1.0;

        bool IsValidLand(GridPoint p) =>
            (uint)p.X < (uint)width && (uint)p.Y < (uint)height && isLandLike[p.Y * width + p.X];

        var waterPlungeKm = province.Style == OrogenStyle.SubductionArc ? 155.0 : 250.0;
        const double interiorTaperKm = 180.0;
        const double waterEndpointProximityKm = 135.0;

        // Partition AxisPoints into continuous land-only runs split at spatial jumps and water/strait crossings.
        var runStart = 0;
        var runIndex = 0;
        while (runStart < count)
        {
            while (runStart < count && !IsValidLand(points[runStart]))
                runStart++;
            if (runStart >= count)
                break;

            var runEnd = runStart;
            while (runEnd + 1 < count &&
                   IsValidLand(points[runEnd + 1]) &&
                   metrics.DistanceKm(points[runEnd], points[runEnd + 1]) <= jumpThresholdKm &&
                   !SegmentCrossesWater(points[runEnd], points[runEnd + 1], isLandLike, width, height, topology))
            {
                runEnd++;
            }

            var runLen = runEnd - runStart + 1;
            var localArcKm = new double[runLen];
            for (var k = 1; k < runLen; k++)
                localArcKm[k] = localArcKm[k - 1] + metrics.DistanceKm(points[runStart + k - 1], points[runStart + k]);
            var runLengthKm = localArcKm[runLen - 1];

            var startPt = points[runStart];
            var endPt = points[runEnd];
            var startStepKm = 0.5 * (rows[startPt.Y].StepXKm + rows[startPt.Y].StepYKm);
            var endStepKm = 0.5 * (rows[endPt.Y].StepXKm + rows[endPt.Y].StepYKm);
            var startEffCoastKm = EffectiveCoastDistanceKm(distanceToWaterKm[startPt.Y * width + startPt.X], startStepKm);
            var endEffCoastKm = EffectiveCoastDistanceKm(distanceToWaterKm[endPt.Y * width + endPt.X], endStepKm);

            var startAtWater =
                (runStart > 0 && (!IsValidLand(points[runStart - 1]) || SegmentCrossesWater(points[runStart - 1], startPt, isLandLike, width, height, topology))) ||
                (double.IsFinite(startEffCoastKm) && startEffCoastKm < waterEndpointProximityKm);
            var endAtWater =
                (runEnd + 1 < count && (!IsValidLand(points[runEnd + 1]) || SegmentCrossesWater(endPt, points[runEnd + 1], isLandLike, width, height, topology))) ||
                (double.IsFinite(endEffCoastKm) && endEffCoastKm < waterEndpointProximityKm);

            var startSpanKm = startAtWater
                ? Math.Max(meanCellKm * 1.4, waterPlungeKm)
                : Math.Max(meanCellKm * 1.2, Math.Min(interiorTaperKm, Math.Max(meanCellKm * 1.2, runLengthKm * 0.35)));
            var endSpanKm = endAtWater
                ? Math.Max(meanCellKm * 1.4, waterPlungeKm)
                : Math.Max(meanCellKm * 1.2, Math.Min(interiorTaperKm, Math.Max(meanCellKm * 1.2, runLengthKm * 0.35)));
            var startFloor = startAtWater ? 0.12 : 0.32;
            var endFloor = endAtWater ? 0.12 : 0.32;

            var baseArcOffsetKm = runIndex * 1150.0; // Deterministic phase offset between separate runs of the same belt.

            for (var i = runStart; i <= runEnd; i++)
            {
                var k = i - runStart;
                var arcKm = baseArcOffsetKm + localArcKm[k];

                // Compute smooth local chord tangent across window +-3 points inside the current run.
                var prevIdx = Math.Max(runStart, i - 3);
                var nextIdx = Math.Min(runEnd, i + 3);

                double tx, ty;
                if (nextIdx > prevIdx)
                {
                    var pA = points[prevIdx];
                    var pB = points[nextIdx];
                    var dx = GridTopologyMath.WrappedDeltaX(topology, pB.X - pA.X);
                    var dy = pB.Y - pA.Y;
                    var midY = Math.Clamp((pA.Y + pB.Y) / 2, 0, metrics.Height - 1);
                    var dxKm = dx * rows[midY].StepXKm;
                    var dyKm = dy * rows[midY].StepYKm;
                    var len = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                    if (len > 1e-6)
                    {
                        tx = dxKm / len;
                        ty = dyKm / len;
                    }
                    else
                    {
                        tx = -foreY;
                        ty = foreX;
                    }
                }
                else
                {
                    // Single-point isolated run: tangent perpendicular to ForelandDirection (or E-W fallback).
                    var fLen = Math.Sqrt(foreX * foreX + foreY * foreY);
                    if (fLen > 1e-6)
                    {
                        tx = -foreY / fLen;
                        ty = foreX / fLen;
                    }
                    else
                    {
                        tx = 1.0;
                        ty = 0.0;
                    }
                }

                // Orient normal consistently with ForelandDirection when available so signedCrossKm > 0
                // reliably identifies the foreland (Collisional) or inland back-arc (SubductionArc) side.
                var nx = -ty;
                var ny = tx;
                if (hasForeland && (nx * foreX + ny * foreY) < 0.0)
                {
                    nx = -nx;
                    ny = -ny;
                    tx = -tx;
                    ty = -ty;
                }

                double taper;
                if (runLen == 1 && !startAtWater && !endAtWater)
                {
                    taper = 0.85;
                }
                else
                {
                    var distFromStartKm = localArcKm[k];
                    var distFromEndKm = runLengthKm - distFromStartKm;
                    var tStart = Lerp(startFloor, 1.0, SmoothStep(Math.Clamp((distFromStartKm + 0.5 * meanCellKm) / startSpanKm, 0.0, 1.0)));
                    var tEnd = Lerp(endFloor, 1.0, SmoothStep(Math.Clamp((distFromEndKm + 0.5 * meanCellKm) / endSpanKm, 0.0, 1.0)));
                    taper = Math.Min(tStart, tEnd);
                }

                result[i] = new AxisPointKinematics(arcKm, tx, ty, nx, ny, taper);
            }

            runStart = runEnd + 1;
            runIndex++;
        }

        return result;
    }

    private static bool SegmentCrossesWater(
        GridPoint a,
        GridPoint b,
        bool[] isLandLike,
        int width,
        int height,
        IGridTopology topology)
    {
        var dx = GridTopologyMath.WrappedDeltaX(topology, b.X - a.X);
        var dy = b.Y - a.Y;
        var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (steps <= 1)
            return false;

        for (var s = 1; s < steps; s++)
        {
            var sx = (int)Math.Round(dx * (s / (double)steps));
            var sy = (int)Math.Round(dy * (s / (double)steps));
            if (!topology.TryResolve(a, sx, sy, out var mid) ||
                (uint)mid.X >= (uint)width ||
                (uint)mid.Y >= (uint)height ||
                !isLandLike[mid.Y * width + mid.X])
            {
                return true;
            }
        }

        return false;
    }

    private static double EffectiveCoastDistanceKm(double distToWaterKm, double localStepKm) =>
        double.IsFinite(distToWaterKm)
            ? Math.Max(0.0, distToWaterKm - 0.5 * localStepKm)
            : double.PositiveInfinity;

    private static EpochStyleProfile ResolveEpochStyleProfile(OrogenProvince province)
    {
        if (province.IsReactivated || province.Style == OrogenStyle.IntraplateReactivated)
        {
            return new EpochStyleProfile(
                PeakStructuralMeters: 2250.0,
                FoothillMeters: 560.0,
                MinHalfWidthKm: 250.0,
                MaxHalfWidthKm: 520.0,
                FoothillReachMultiplier: 1.56,
                StrikeWavelengthKm: 510.0,
                CrossWavelengthKm: 155.0,
                FoldSharpness: 1.90,
                RidgedWavelengthKm: 320.0,
                RidgedSharpness: 1.80,
                AxialFocus: 2.8,
                PassSpacingKm: 520.0,
                PassCutDepth: 0.44,
                MaxRidgeContinuity: 0.88,
                FoothillProminence: 0.84,
                MassifWavelengthKm: 1150.0,
                MassifThreshold: 0.22,
                MinMassifFloor: 0.48);
        }

        if (province.Epoch == OrogenicEpoch.Alpine)
        {
            return province.Style switch
            {
                OrogenStyle.Collisional => new EpochStyleProfile(
                    PeakStructuralMeters: 2850.0,
                    FoothillMeters: 760.0,
                    MinHalfWidthKm: 300.0,
                    MaxHalfWidthKm: 680.0,
                    FoothillReachMultiplier: 1.62,
                    StrikeWavelengthKm: 560.0,
                    CrossWavelengthKm: 165.0,
                    FoldSharpness: 1.95,
                    RidgedWavelengthKm: 320.0,
                    RidgedSharpness: 1.90,
                    AxialFocus: 3.0,
                    PassSpacingKm: 540.0,
                    PassCutDepth: 0.48,
                    MaxRidgeContinuity: 1.00,
                    FoothillProminence: 0.95,
                    MassifWavelengthKm: 1350.0,
                    MassifThreshold: 0.14,
                    MinMassifFloor: 0.68),

                OrogenStyle.SubductionArc => new EpochStyleProfile(
                    PeakStructuralMeters: 3050.0,
                    FoothillMeters: 640.0,
                    MinHalfWidthKm: 225.0,
                    MaxHalfWidthKm: 500.0,
                    FoothillReachMultiplier: 1.56,
                    StrikeWavelengthKm: 490.0,
                    CrossWavelengthKm: 145.0,
                    FoldSharpness: 1.90,
                    RidgedWavelengthKm: 290.0,
                    RidgedSharpness: 1.85,
                    AxialFocus: 3.4,
                    PassSpacingKm: 490.0,
                    PassCutDepth: 0.45,
                    MaxRidgeContinuity: 0.96,
                    FoothillProminence: 0.88,
                    MassifWavelengthKm: 1250.0,
                    MassifThreshold: 0.16,
                    MinMassifFloor: 0.65),

                OrogenStyle.Transpressional => new EpochStyleProfile(
                    PeakStructuralMeters: 2150.0,
                    FoothillMeters: 480.0,
                    MinHalfWidthKm: 170.0,
                    MaxHalfWidthKm: 350.0,
                    FoothillReachMultiplier: 1.50,
                    StrikeWavelengthKm: 410.0,
                    CrossWavelengthKm: 125.0,
                    FoldSharpness: 2.00,
                    RidgedWavelengthKm: 270.0,
                    RidgedSharpness: 1.90,
                    AxialFocus: 3.8,
                    PassSpacingKm: 460.0,
                    PassCutDepth: 0.42,
                    MaxRidgeContinuity: 0.88,
                    FoothillProminence: 0.78,
                    MassifWavelengthKm: 1050.0,
                    MassifThreshold: 0.22,
                    MinMassifFloor: 0.52),

                _ => new EpochStyleProfile(
                    PeakStructuralMeters: 2350.0,
                    FoothillMeters: 520.0,
                    MinHalfWidthKm: 210.0,
                    MaxHalfWidthKm: 430.0,
                    FoothillReachMultiplier: 1.54,
                    StrikeWavelengthKm: 490.0,
                    CrossWavelengthKm: 145.0,
                    FoldSharpness: 1.80,
                    RidgedWavelengthKm: 300.0,
                    RidgedSharpness: 1.75,
                    AxialFocus: 3.2,
                    PassSpacingKm: 500.0,
                    PassCutDepth: 0.44,
                    MaxRidgeContinuity: 0.86,
                    FoothillProminence: 0.82,
                    MassifWavelengthKm: 1100.0,
                    MassifThreshold: 0.20,
                    MinMassifFloor: 0.55)
            };
        }

        // Pre-Alpine ancient fold belts: unmistakable multi-age relief hierarchy
        // Mesozoic > Hercynian >= Caledonian > Baikalian > Precambrian > CratonPlatform,
        // with natural along-strike breakup into discrete ranges & eroded lowlands.
        return province.Epoch switch
        {
            OrogenicEpoch.Mesozoic => new EpochStyleProfile(
                PeakStructuralMeters: 1850.0,
                FoothillMeters: 480.0,
                MinHalfWidthKm: 230.0,
                MaxHalfWidthKm: 460.0,
                FoothillReachMultiplier: 1.54,
                StrikeWavelengthKm: 580.0,
                CrossWavelengthKm: 165.0,
                FoldSharpness: 1.60,
                RidgedWavelengthKm: 340.0,
                RidgedSharpness: 1.52,
                AxialFocus: 2.8,
                PassSpacingKm: 560.0,
                PassCutDepth: 0.40,
                MaxRidgeContinuity: 0.74,
                FoothillProminence: 0.80,
                MassifWavelengthKm: 1050.0,
                MassifThreshold: 0.22,
                MinMassifFloor: 0.40),

            OrogenicEpoch.Hercynian => new EpochStyleProfile(
                PeakStructuralMeters: 1320.0,
                FoothillMeters: 360.0,
                MinHalfWidthKm: 215.0,
                MaxHalfWidthKm: 430.0,
                FoothillReachMultiplier: 1.50,
                StrikeWavelengthKm: 640.0,
                CrossWavelengthKm: 150.0,
                FoldSharpness: 1.38,
                RidgedWavelengthKm: 360.0,
                RidgedSharpness: 1.30,
                AxialFocus: 2.3,
                PassSpacingKm: 580.0,
                PassCutDepth: 0.36,
                MaxRidgeContinuity: 0.58,
                FoothillProminence: 0.74,
                MassifWavelengthKm: 980.0,
                MassifThreshold: 0.26,
                MinMassifFloor: 0.34),

            OrogenicEpoch.Caledonian => new EpochStyleProfile(
                PeakStructuralMeters: 1020.0,
                FoothillMeters: 300.0,
                MinHalfWidthKm: 225.0,
                MaxHalfWidthKm: 450.0,
                FoothillReachMultiplier: 1.48,
                StrikeWavelengthKm: 640.0,
                CrossWavelengthKm: 185.0,
                FoldSharpness: 1.15,
                RidgedWavelengthKm: 400.0,
                RidgedSharpness: 1.12,
                AxialFocus: 2.0,
                PassSpacingKm: 610.0,
                PassCutDepth: 0.32,
                MaxRidgeContinuity: 0.46,
                FoothillProminence: 0.68,
                MassifWavelengthKm: 960.0,
                MassifThreshold: 0.28,
                MinMassifFloor: 0.30),

            OrogenicEpoch.Baikalian => new EpochStyleProfile(
                PeakStructuralMeters: 460.0,
                FoothillMeters: 170.0,
                MinHalfWidthKm: 195.0,
                MaxHalfWidthKm: 390.0,
                FoothillReachMultiplier: 1.42,
                StrikeWavelengthKm: 600.0,
                CrossWavelengthKm: 205.0,
                FoldSharpness: 1.00,
                RidgedWavelengthKm: 420.0,
                RidgedSharpness: 1.00,
                AxialFocus: 1.8,
                PassSpacingKm: 640.0,
                PassCutDepth: 0.28,
                MaxRidgeContinuity: 0.30,
                FoothillProminence: 0.50,
                MassifWavelengthKm: 920.0,
                MassifThreshold: 0.32,
                MinMassifFloor: 0.20),

            _ => new EpochStyleProfile(
                PeakStructuralMeters: 270.0,
                FoothillMeters: 115.0,
                MinHalfWidthKm: 180.0,
                MaxHalfWidthKm: 360.0,
                FoothillReachMultiplier: 1.38,
                StrikeWavelengthKm: 600.0,
                CrossWavelengthKm: 220.0,
                FoldSharpness: 0.90,
                RidgedWavelengthKm: 450.0,
                RidgedSharpness: 0.90,
                AxialFocus: 1.7,
                PassSpacingKm: 660.0,
                PassCutDepth: 0.24,
                MaxRidgeContinuity: 0.20,
                FoothillProminence: 0.38,
                MassifWavelengthKm: 900.0,
                MassifThreshold: 0.34,
                MinMassifFloor: 0.18)
        };
    }

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private readonly record struct AxisPointKinematics(
        double CumulativeArcKm,
        double TangentX,
        double TangentY,
        double NormalX,
        double NormalY,
        double Taper);

    private readonly record struct EpochStyleProfile(
        double PeakStructuralMeters,
        double FoothillMeters,
        double MinHalfWidthKm,
        double MaxHalfWidthKm,
        double FoothillReachMultiplier,
        double StrikeWavelengthKm,
        double CrossWavelengthKm,
        double FoldSharpness,
        double RidgedWavelengthKm,
        double RidgedSharpness,
        double AxialFocus,
        double PassSpacingKm,
        double PassCutDepth,
        double MaxRidgeContinuity,
        double FoothillProminence,
        double MassifWavelengthKm,
        double MassifThreshold,
        double MinMassifFloor);
}
