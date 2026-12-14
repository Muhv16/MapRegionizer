using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.ElevationGridMath;
using static MapRegionizer.Core.Terrain.ElevationNoise;

namespace MapRegionizer.Core.Terrain;

internal sealed class ElevationComposer
{
    private readonly ElevationNoise _noise;

    public ElevationComposer(ElevationNoise noise)
    {
        _noise = noise;
    }

    public ElevationRasterSet Compose(
        ElevationInput context,
        IsostaticBaseFields isostaticFields,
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
                var domain = context.Domains.TryGetValue(context.PlateDomains.GetPlate(point).Value, out var foundDomain) ? foundDomain : null;
                var activity = domain?.Activity ?? 0.5;
                var distToWaterKm = context.DistanceToWaterKm[index];
                var coastalInfluence = double.IsFinite(distToWaterKm)
                    ? Math.Clamp(1.0 - distToWaterKm / coastInfluenceSpanKm, 0.0, 1.0)
                    : 0.0;

                baseElevation[index] = isostaticFields.BaseElevation[index];

                tectonicElevation[index] = ComputeTectonicContribution(
                    isLandLike,
                    crust,
                    coastal,
                    activity,
                    tectonicFields.Uplift[index],
                    tectonicFields.Subsidence[index],
                    tectonicFields.Volcanism[index],
                    tectonicFields.HeatFlow[index],
                    tectonicFields.SedimentSupply[index],
                    tectonicFields.RidgeMask[index],
                    tectonicFields.CollisionMask[index],
                    tectonicFields.MassifMask[index],
                    tectonicFields.ForelandMask[index],
                    tectonicFields.OrogenProvince[index],
                    tectonicFields.OrogenStrength[index],
                    mountainFields.MountainPassPotential[index],
                    mountainFields.RidgeContinuity[index],
                    mountainFields.FoothillInfluence[index],
                    basinFields.BasinInfluence[index],
                    tectonicFields.SubductionMask[index],
                    tectonicFields.RiftProvince[index],
                    tectonicFields.RiftGraben[index],
                    tectonicFields.RiftShoulder[index],
                    tectonicFields.RiftHeat[index],
                    tectonicFields.RiftBreakup[index],
                    tectonicFields.PassiveMask[index],
                    coastalInfluence,
                    distToWaterKm,
                    context.Options);

                roughness[index] = ComputeRoughness(
                    isLandLike,
                    crust,
                    coastal,
                    tectonicFields.Uplift[index],
                    tectonicFields.Volcanism[index],
                    tectonicFields.RidgeMask[index],
                    tectonicFields.CollisionMask[index],
                    tectonicFields.OrogenProvince[index],
                    tectonicFields.RiftGraben[index],
                    tectonicFields.RiftShoulder[index],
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
                var noiseAmplitude = (isLandLike ? 210.0 : 85.0 * context.Options.SeaDepthScale) * context.Options.Roughness * roughness[index] * coastDampening;
                var broadWeight = isLandLike ? 0.45 : 0.25;
                var shapedNoise = detail * noiseAmplitude + broad * noiseAmplitude * broadWeight;

                var preNoise = baseElevation[index] + tectonicElevation[index];
                if (isLandLike && preNoise < 90.0 && shapedNoise < 0.0)
                {
                    // Prevent negative detail noise from pulling low coastal plains down into the 1 m land clamp.
                    shapedNoise *= Math.Clamp((preNoise - 14.0) / 76.0, 0.0, 1.0);
                }

                elevation[index] = (preNoise + shapedNoise) * context.Options.ReliefScale;
            }
        }

        ApplyLargeBasins(context.Mask, elevation, basinFields.BasinInfluence, context.DistanceToWater, coastalFields.ShelfWidth);
        ApplyMountainCrossSection(context.Mask, elevation, mountainFields.RidgeContinuity, mountainFields.MountainPassPotential, mountainFields.FoothillInfluence, basinFields.BasinInfluence, context.DistanceToWater, coastalFields.ShelfWidth);
        ApplyBathymetricStructure(context, isostaticFields, elevation, tectonicFields.RiftProvince, tectonicFields.RiftGraben);
        ApplyIslandProfiles(context.Mask, context.Features.Islands, elevation, roughness, context.DistanceToLand, context.Options, context.GridTopology);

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
        CoastalZoneKind coastal,
        double plateActivity,
        double uplift,
        double subsidence,
        double volcanism,
        double heatFlow,
        double sedimentSupply,
        double ridge,
        double collision,
        double massif,
        double foreland,
        double orogenProvince,
        double orogenStrength,
        double mountainPassPotential,
        double ridgeContinuity,
        double foothillInfluence,
        double basinInfluence,
        double subduction,
        double riftProvince,
        double riftGraben,
        double riftShoulder,
        double riftHeat,
        double riftBreakup,
        double passive,
        double coastalInfluence,
        double distToWaterKm,
        ElevationGenerationOptions options)
    {
        if (!isLand)
        {
            // Ocean cooling, MOR axial morphology, subduction trenches, submarine volcanic arcs,
            // oceanic plateaus, seamounts, and passive/active shelves are now owned physically by
            // IsostaticBaseFieldBuilder. Keep only residual submarine rift/back-arc trough modulation.
            var oceanRift =
                -Math.Clamp(riftGraben, 0.0, 1.6) * options.RiftInfluence * 140.0
                - Math.Clamp(riftProvince, 0.0, 1.4) * options.RiftInfluence * 45.0
                - Math.Clamp(riftBreakup, 0.0, 1.2) * options.RiftInfluence * 20.0;
            if (crust == CrustKind.Rift)
                oceanRift -= options.RiftInfluence * 30.0;

            return oceanRift * options.SeaDepthScale;
        }

        var activity = 0.65 + Math.Clamp(plateActivity, 0, 1.5) * 0.35;
        var mountains = options.Mountaininess * activity;
        var contribution = 0.0;

        var passDampening = 1.0 - mountainPassPotential * 0.44;
        var ridgeStrength = 0.55 + ridgeContinuity * 0.45;
        var provinceHighland = Math.Clamp(orogenProvince * 0.62 + orogenStrength * 0.82, 0, 1.4);
        var mountainContext = Math.Clamp(collision * 0.55 + massif * 0.85 + provinceHighland * 0.38 + ridgeContinuity * 0.32, 0, 1);
        var regionalUpliftMeters = 280 + mountainContext * 360 + Math.Clamp(volcanism, 0, 2) * 80;
        var subductionMeters = 190 + coastalInfluence * 130 + Math.Clamp(volcanism, 0, 2) * 70;

        contribution += Math.Clamp(uplift, 0, 2) * regionalUpliftMeters * mountains;
        contribution += collision * passDampening * ridgeStrength * 1500 * mountains;
        contribution += massif * passDampening * (0.72 + ridgeContinuity * 0.38) * 3200 * mountains;
        contribution += provinceHighland * 620 * mountains;
        contribution += Math.Max(foreland, foothillInfluence) * 360 * mountains;
        contribution += subduction * subductionMeters * mountains;
        contribution += Math.Clamp(volcanism, 0, 2) * options.VolcanismInfluence * 660;
        contribution += ridge * 30;
        contribution += Math.Clamp(heatFlow, 0, 2) * 80;
        contribution += Math.Clamp(riftShoulder, 0, 1.4) * options.RiftInfluence * 145;
        contribution += Math.Clamp(riftHeat, 0, 1.6) * options.RiftInfluence * 36;

        // Passive-margin subsidence and coastal sedimentary tapering are now handled cleanly by
        // IsostaticBaseFieldBuilder (multiplicative positive taper + SedimentaryBasins load).
        // Damp residual interior subsidence smoothly near coasts so passive margins never collapse to 1 m.
        var interiorRatio = double.IsFinite(distToWaterKm)
            ? SmoothStep(Math.Clamp(distToWaterKm / 170.0, 0.0, 1.0))
            : 1.0;

        var nonRiftSubsidence =
            Math.Clamp(subsidence, 0, 2) * 95.0 * interiorRatio +
            Math.Clamp(sedimentSupply, 0, 2) * 20.0 * interiorRatio +
            basinInfluence * 165.0 * interiorRatio +
            passive * 18.0 * interiorRatio;

        var riftSubsidence =
            Math.Clamp(riftGraben, 0, 1.6) * options.RiftInfluence * 360.0 +
            Math.Clamp(riftProvince, 0, 1.4) * options.RiftInfluence * 82.0 +
            Math.Clamp(riftBreakup, 0, 1.2) * options.RiftInfluence * 26.0 +
            (crust == CrustKind.Rift ? options.RiftInfluence * 80.0 : 0.0);

        contribution -= nonRiftSubsidence;
        contribution -= riftSubsidence * (0.30 + 0.70 * interiorRatio);

        if (crust == CrustKind.Arc)
            contribution += options.VolcanismInfluence * 380;

        // Suppress accidental negative coastal cliffs from legacy residual signals on non-rift shores.
        if (contribution < 0.0 && riftGraben < 0.15 && coastalInfluence > 0.35)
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
        double uplift,
        double volcanism,
        double ridge,
        double collision,
        double orogenProvince,
        double riftGraben,
        double riftShoulder,
        double basinInfluence,
        double lipPlateauMask,
        double trenchDepthFactor,
        double oceanicPlateauFactor,
        ElevationGenerationOptions options)
    {
        var roughness = isLand ? 0.35 : 0.22;
        roughness += crust switch
        {
            CrustKind.Arc => 0.24,
            CrustKind.Rift => 0.18,
            CrustKind.Terrane => 0.14,
            CrustKind.Shelf => -0.12,
            CrustKind.Oceanic => -0.06,
            _ => 0
        };
        roughness += coastal is CoastalZoneKind.PassiveMargin or CoastalZoneKind.Shelf ? -0.12 : 0;
        roughness += Math.Clamp(uplift, 0, 1) * 0.22;
        roughness += Math.Clamp(volcanism, 0, 1) * 0.16;
        roughness += ridge * 0.18 + collision * 0.28 + orogenProvince * 0.18 + riftShoulder * 0.16 + riftGraben * 0.08;
        roughness -= basinInfluence * (isLand ? 0.18 : 0.06);

        if (isLand && lipPlateauMask > 0.05)
        {
            // Flat basalt tableland interiors stay smoother; steep escarpment rims (mask ~0.3..0.6) stay rugged.
            var rimFactor = 1.0 - Math.Abs(lipPlateauMask - 0.45) / 0.45;
            roughness += Math.Clamp(rimFactor, 0.0, 1.0) * 0.12 - Math.Max(0.0, lipPlateauMask - 0.65) * 0.18;
        }
        else if (!isLand)
        {
            roughness += trenchDepthFactor * 0.22 + oceanicPlateauFactor * 0.10;
        }

        return Math.Clamp(roughness * (0.55 + options.Roughness), 0.05, 1.0);
    }

    internal static void ApplyLargeBasins(MapMask mask, double[] elevation, double[] basinInfluence, double[] distanceToWater, double shelfWidth)
    {
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                if (!mask.IsLand(point))
                    continue;

                var index = y * mask.Width + x;
                var basin = basinInfluence[index];
                if (basin <= 0.025)
                    continue;

                var interior = Math.Clamp((distanceToWater[index] - shelfWidth) / Math.Max(1.0, shelfWidth * 6.0), 0, 1);
                var target = 150.0 + interior * 290.0;
                var basinProfile = SmoothStep(Math.Clamp((basin - 0.025) / 0.82, 0, 1));
                var flatten = basinProfile * (0.16 + interior * 0.24);
                elevation[index] = elevation[index] * (1.0 - flatten) + target * flatten;
            }
        }
    }

    internal static void ApplyMountainCrossSection(
        MapMask mask,
        double[] elevation,
        double[] ridgeContinuity,
        double[] mountainPassPotential,
        double[] foothillInfluence,
        double[] basinInfluence,
        double[] distanceToWater,
        double shelfWidth)
    {
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                if (!mask.IsLand(point))
                    continue;

                var index = y * mask.Width + x;
                var ridge = ridgeContinuity[index];
                var foothill = foothillInfluence[index];
                var pass = mountainPassPotential[index];
                var basin = basinInfluence[index];
                var interior = Math.Clamp((distanceToWater[index] - shelfWidth * 0.7) / Math.Max(1.0, shelfWidth * 5.5), 0, 1);

                var mainRidge = SmoothStep(Math.Clamp((ridge - 0.56) / 0.34, 0, 1)) * (1.0 - pass * 0.48);
                var steepSlope = SmoothStep(Math.Clamp((ridge * 0.55 + foothill * 0.55 - 0.28) / 0.54, 0, 1)) * (1.0 - mainRidge * 0.62);
                var foothillBelt = SmoothStep(Math.Clamp((foothill - 0.10) / 0.62, 0, 1)) * (1.0 - mainRidge * 0.84) * (1.0 - pass * 0.20);
                var forelandBasin = SmoothStep(Math.Clamp((basin * 0.78 + foothill * 0.32 - ridge * 0.42 - 0.18) / 0.62, 0, 1));

                elevation[index] += mainRidge * 360.0;
                elevation[index] += steepSlope * 180.0;

                if (foothillBelt > 0.02)
                {
                    var foothillTarget = 420.0 + interior * 260.0 + steepSlope * 180.0;
                    var blend = foothillBelt * 0.22;
                    elevation[index] = elevation[index] * (1.0 - blend) + Math.Max(elevation[index], foothillTarget) * blend;
                }

                if (forelandBasin > 0.02)
                {
                    var basinTarget = 180.0 + interior * 260.0;
                    var blend = forelandBasin * (0.10 + interior * 0.14);
                    elevation[index] = elevation[index] * (1.0 - blend) + basinTarget * blend;
                }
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

    internal void ApplyIslandProfiles(MapMask mask, IReadOnlyList<TectonicIsland> islands, double[] elevation, double[] roughness, double[] distanceToLand, ElevationGenerationOptions options, IGridTopology? topology = null)
    {
        var smallIslandAreaScale = Math.Max(1.0, Math.Min(mask.Width, mask.Height) * 0.10);
        var effectiveTopology = topology ?? new CylindricalXTopology(mask.Width, mask.Height);

        foreach (var island in islands)
        {
            var islandSize = Math.Clamp(Math.Sqrt(Math.Max(1.0, island.Area)) / smallIslandAreaScale, 0, 1);
            var reliefFactor = Lerp(options.SmallIslandReliefFactor, 1.0, islandSize);
            var radius = Math.Clamp(Math.Sqrt(Math.Max(1.0, island.Area)) * 1.65, 3.0, 26.0);
            var stampRadius = (int)Math.Ceiling(radius * 2.2);
            var angle = Hash01(island.Center.X, island.Center.Y, island.PlateId.Value + 1901) * Math.PI * 2.0;
            var axisX = Math.Cos(angle);
            var axisY = Math.Sin(angle);

            foreach (var point in PointsInRadius(mask.Width, mask.Height, island.Center, stampRadius, effectiveTopology))
            {
                var index = point.Y * mask.Width + point.X;
                var dx = GridTopologyMath.WrappedDeltaX(effectiveTopology, point.X - island.Center.X);
                var dy = point.Y - island.Center.Y;
                var radialDistance = Math.Sqrt(dx * dx + dy * dy);
                var radial = Math.Clamp(1.0 - radialDistance / Math.Max(1.0, radius), 0, 1);
                var projection = dx * axisX + dy * axisY;
                var sideDistance = Math.Abs(dx * -axisY + dy * axisX);
                var axial = Math.Clamp(1.0 - Math.Abs(projection) / Math.Max(1.0, radius * 1.8), 0, 1);
                var narrowRidge = Math.Clamp(1.0 - sideDistance / Math.Max(1.0, radius * 0.32), 0, 1) * axial;
                var peakNoise = SmoothStep(Math.Clamp((SmoothNoise(point.X + 19, point.Y - 31, island.PlateId.Value + 1931, 6.5) - 0.42) / 0.40, 0, 1));
                var largeIslandPeakGate = SmoothStep(Math.Clamp((islandSize - 0.24) / 0.77, 0, 1));

                switch (island.Kind)
                {
                    case IslandKind.VolcanicArc:
                        if (mask.IsLand(point))
                        {
                            var cone = Math.Pow(radial, 1.55);
                            elevation[index] += cone * 920 * reliefFactor;
                            roughness[index] = Math.Clamp(roughness[index] + cone * 0.28 * reliefFactor, 0, 1);
                        }
                        break;
                    case IslandKind.ShelfArchipelago:
                        if (mask.IsLand(point))
                        {
                            var lowTarget = 60 + SmoothNoise(point.X, point.Y, island.PlateId.Value + 1911, 7.0) * 120;
                            elevation[index] = elevation[index] * 0.45 + lowTarget * 0.55;
                            roughness[index] = Math.Clamp(roughness[index] * 0.62, 0.04, 1);
                        }
                        else
                        {
                            var shelfNoise = SmoothNoise(point.X, point.Y, island.PlateId.Value + 1917, 13.0) * 0.45
                                + SmoothNoise(point.X - 37, point.Y + 23, island.PlateId.Value + 1921, 28.0) * 0.55;
                            var lobeNoise = SmoothNoise(point.X + 11, point.Y - 43, island.PlateId.Value + 1927, 7.0);
                            var alongAxis = Math.Clamp(0.72 + axial * 0.42, 0.62, 1.14);
                            var crossAxis = Math.Clamp(1.12 - sideDistance / Math.Max(1.0, radius * 2.1), 0.62, 1.12);
                            var localShelfExtent = radius * (0.72 + shelfNoise * 0.82 + lobeNoise * 0.28) * alongAxis * crossAxis;
                            if (distanceToLand[index] <= localShelfExtent)
                            {
                                var shelf = SmoothStep(Math.Clamp(1.0 - distanceToLand[index] / Math.Max(1.0, localShelfExtent), 0, 1));
                                var targetDepth = -285 + shelf * 225 + (shelfNoise - 0.5) * 42.0;
                                elevation[index] = Math.Max(elevation[index], targetDepth);
                            }
                        }
                        break;
                    case IslandKind.Microcontinent:
                        if (mask.IsLand(point))
                        {
                            var relief = (_noise.FractalNoise(point.X + 41, point.Y - 17, 18.0, 4) - 0.35) * 420 * reliefFactor;
                            elevation[index] += (radial * 160 * reliefFactor) + relief;
                            roughness[index] = Math.Clamp(roughness[index] + (0.10 + radial * 0.08) * reliefFactor, 0, 1);
                        }
                        break;
                    case IslandKind.UpliftedRidge:
                        if (mask.IsLand(point))
                        {
                            var ridge = Math.Pow(narrowRidge, 1.2);
                            elevation[index] += ridge * 520 * reliefFactor;
                            roughness[index] = Math.Clamp(roughness[index] + ridge * 0.18 * reliefFactor, 0, 1);
                        }
                        break;
                    case IslandKind.Hotspot:
                        if (mask.IsLand(point))
                        {
                            var chain = Math.Max(Math.Pow(radial, 1.8), Math.Pow(narrowRidge, 1.35) * 0.72);
                            var ageGradient = Math.Clamp(0.65 + projection / Math.Max(1.0, radius * 3.2), 0.35, 1.15);
                            elevation[index] += chain * ageGradient * 820 * reliefFactor;
                            roughness[index] = Math.Clamp(roughness[index] + chain * 0.24 * reliefFactor, 0, 1);
                        }
                        break;
                }

                if (mask.IsLand(point))
                {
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
