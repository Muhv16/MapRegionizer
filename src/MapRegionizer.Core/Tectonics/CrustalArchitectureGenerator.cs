using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Extracts macro-crustal structure directly from the input land/water mask in physical kilometers:
/// spherical/planar distances, shelves, oceanic medial axes, major continents vs islands, craton cores,
/// continental crustal blocks, and inter-cratonic / accretionary paleo-suture candidates.
/// </summary>
internal sealed class CrustalArchitectureGenerator
{
    private const double EarthMajorContinentMinKm2 = 800_000.0;
    private const double EarthCratonAreaReferenceKm2 = 9_000_000.0;
    private readonly Random _random;

    public CrustalArchitectureGenerator(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        _random = random;
    }

    public CrustalArchitectureMap Generate(
        MapMask mask,
        WaterBodyTopology? waterBodyTopology,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));

        var isOcean = BuildOceanMask(mask, waterBodyTopology, width, height, out var oceanCount, out var landLikeCount);
        var (distanceToLandKm, distanceToWaterKm) = ComputePhysicalDistances(
            width,
            height,
            topology,
            rows,
            isOcean,
            oceanCount,
            landLikeCount,
            characteristicExtentKm);

        var minShelfKm = meanCellKm * 1.4;
        var maxShelfKm = Math.Max(minShelfKm, 420.0);
        var baseShelfKm = Math.Clamp(characteristicExtentKm * 0.022, minShelfKm, maxShelfKm) * options.ShelfWidthFactor;
        var baseDomain = BuildBaseDomainRaster(
            mask,
            spatialContext,
            topology,
            rows,
            isOcean,
            distanceToLandKm,
            baseShelfKm,
            meanCellKm,
            spatialNoiseSeed);

        var oceanMedialAxisScore = ComputeOceanMedialAxis(
            width,
            height,
            topology,
            rows,
            isOcean,
            distanceToLandKm,
            baseShelfKm,
            meanCellKm);

        var (landComponentId, landComponents) = ExtractLandComponents(
            mask,
            width,
            height,
            topology,
            rows,
            isOcean,
            distanceToWaterKm);

        var cratonId = new int[length];
        var continentalBlockId = new int[length];
        var cratonShieldExposure = new double[length];
        var cratons = BuildCratonsAndBlocks(
            mask,
            spatialContext,
            topology,
            rows,
            distanceToWaterKm,
            landComponentId,
            landComponents,
            baseDomain,
            cratonId,
            continentalBlockId,
            cratonShieldExposure,
            meanCellKm,
            options,
            spatialNoiseSeed);

        var paleoSutures = ExtractPaleoSutures(
            width,
            height,
            topology,
            isOcean,
            continentalBlockId,
            cratons.Count);

        return new CrustalArchitectureMap(
            width,
            height,
            landComponents,
            cratons,
            paleoSutures,
            distanceToLandKm,
            distanceToWaterKm,
            oceanMedialAxisScore,
            baseDomain,
            landComponentId,
            cratonId,
            continentalBlockId,
            cratonShieldExposure);
    }

    private static bool[] BuildOceanMask(
        MapMask mask,
        WaterBodyTopology? waterBodyTopology,
        int width,
        int height,
        out int oceanCount,
        out int landLikeCount)
    {
        var isOcean = new bool[width * height];
        oceanCount = 0;
        landLikeCount = 0;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var point = new GridPoint(x, y);
                var oceanic = !mask.IsLand(point) && (waterBodyTopology is null || waterBodyTopology.IsOceanicWater(point));
                isOcean[rowOffset + x] = oceanic;
                if (oceanic)
                    oceanCount++;
                else
                    landLikeCount++;
            }
        }

        return isOcean;
    }

    private static (double[] DistanceToLandKm, double[] DistanceToWaterKm) ComputePhysicalDistances(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        bool[] isOcean,
        int oceanCount,
        int landLikeCount,
        double characteristicExtentKm)
    {
        var length = width * height;
        var fallbackMaxKm = characteristicExtentKm * 0.5;

        if (oceanCount == 0)
        {
            var toLand = new double[length];
            var toWater = topology is OpenRectangularTopology
                ? TectonicSpatialMath.ComputeWeightedDistanceKm(
                    width,
                    height,
                    topology,
                    rows,
                    index => GridTopologyMath.IsOpenBoundary(topology, new GridPoint(index % width, index / width)))
                : Fill(length, fallbackMaxKm);
            SanitizeFinite(toWater, fallbackMaxKm);
            return (toLand, toWater);
        }

        if (landLikeCount == 0)
        {
            var toLand = Fill(length, fallbackMaxKm);
            var toWater = new double[length];
            return (toLand, toWater);
        }

        var distanceToLandKm = TectonicSpatialMath.ComputeWeightedDistanceKm(width, height, topology, rows, i => !isOcean[i]);
        var distanceToWaterKm = TectonicSpatialMath.ComputeWeightedDistanceKm(width, height, topology, rows, i => isOcean[i]);
        SanitizeFinite(distanceToLandKm, fallbackMaxKm);
        SanitizeFinite(distanceToWaterKm, fallbackMaxKm);
        return (distanceToLandKm, distanceToWaterKm);
    }

    private static byte[] BuildBaseDomainRaster(
        MapMask mask,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        bool[] isOcean,
        double[] distanceToLandKm,
        double baseShelfKm,
        double meanCellKm,
        int seed)
    {
        var width = mask.Width;
        var height = mask.Height;
        var domains = new byte[width * height];
        var shelfNoiseWavelengthKm = Math.Max(meanCellKm * 6.0, Math.Max(1.0, baseShelfKm) * 3.2);
        var noiseSeed = unchecked(seed ^ 0x10193);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isOcean[idx])
                {
                    domains[idx] = mask.IsLand(new GridPoint(x, y))
                        ? (byte)BaseCrustalDomainKind.ContinentalMargin
                        : (byte)BaseCrustalDomainKind.InlandWater;
                    continue;
                }

                if (baseShelfKm <= 1e-6)
                {
                    domains[idx] = (byte)BaseCrustalDomainKind.DeepOcean;
                    continue;
                }

                var variation = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    x,
                    y,
                    shelfNoiseWavelengthKm,
                    noiseSeed,
                    octaves: 3);
                var localShelfKm = baseShelfKm * TectonicNoise.Lerp(0.55, 1.45, variation);
                var localSlopeKm = localShelfKm * 1.85;
                var d = distanceToLandKm[idx];

                domains[idx] = d <= localShelfKm
                    ? (byte)BaseCrustalDomainKind.ContinentalShelf
                    : d <= localSlopeKm
                        ? (byte)BaseCrustalDomainKind.ContinentalSlope
                        : (byte)BaseCrustalDomainKind.DeepOcean;
            }
        }

        return domains;
    }

    private static double[] ComputeOceanMedialAxis(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        bool[] isOcean,
        double[] distanceToLandKm,
        double baseShelfKm,
        double meanCellKm)
    {
        var length = width * height;
        var scores = new double[length];
        if (width < 3 || height < 3)
            return scores;

        // One smoothing pass on ocean distance suppresses 1-cell bay jaggies without shifting basin midlines.
        var smoothedDist = SmoothOceanScalar(distanceToLandKm, isOcean, width, height, topology);
        var minMedialKm = Math.Max(baseShelfKm * 1.10, meanCellKm * 1.6);
        var minDim = Math.Min(width, height);
        var r1 = Math.Clamp((int)Math.Round(minDim * 0.015), 1, 5);
        var r2 = Math.Clamp(r1 * 2, r1 + 1, 10);

        ReadOnlySpan<(int Dx, int Dy)> axisPairs = [(1, 0), (0, 1), (1, 1), (1, -1)];
        var rawScores = new double[length];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isOcean[idx])
                    continue;

                var d = smoothedDist[idx];
                if (d <= meanCellKm * 0.5)
                    continue;

                var point = new GridPoint(x, y);
                var s1 = EvaluateRidgeProminence(point, d, r1, axisPairs, width, topology, rows, smoothedDist);
                var s2 = r2 > r1
                    ? EvaluateRidgeProminence(point, d, r2, axisPairs, width, topology, rows, smoothedDist)
                    : 0.0;
                var best = Math.Max(s1, s2 * 0.92);
                if (best <= 0.0)
                    continue;

                var depthGate = TectonicNoise.SmoothStep((d - minMedialKm * 0.60) / Math.Max(meanCellKm, minMedialKm * 0.85));
                rawScores[idx] = Math.Clamp(best * depthGate, 0.0, 1.0);
            }
        }

        // Light smoothing yields a continuous medial-axis ridge attractor for oceanic spreading centers.
        var smoothedScores = SmoothOceanScalar(rawScores, isOcean, width, height, topology);
        for (var i = 0; i < length; i++)
        {
            if (isOcean[i])
                scores[i] = Math.Clamp(Math.Max(rawScores[i] * 0.85, smoothedScores[i]), 0.0, 1.0);
        }

        return scores;
    }

    private static double EvaluateRidgeProminence(
        GridPoint center,
        double centerDistKm,
        int probeRadiusCells,
        ReadOnlySpan<(int Dx, int Dy)> axisPairs,
        int width,
        IGridTopology topology,
        CellMetricRow[] rows,
        double[] smoothedDistKm)
    {
        var best = 0.0;
        for (var i = 0; i < axisPairs.Length; i++)
        {
            var (dx, dy) = axisPairs[i];
            if (!topology.TryResolve(center, dx * probeRadiusCells, dy * probeRadiusCells, out var pPlus) ||
                !topology.TryResolve(center, -dx * probeRadiusCells, -dy * probeRadiusCells, out var pMinus))
                continue;

            var dPlus = smoothedDistKm[pPlus.Y * width + pPlus.X];
            var dMinus = smoothedDistKm[pMinus.Y * width + pMinus.X];
            var stepPlusKm = TectonicSpatialMath.StepCostKm(rows, center.Y, pPlus.Y, dx, dy) * probeRadiusCells;
            var stepMinusKm = TectonicSpatialMath.StepCostKm(rows, center.Y, pMinus.Y, -dx, -dy) * probeRadiusCells;
            var probeSpanKm = Math.Max(1e-3, stepPlusKm + stepMinusKm);

            // Reject monotonic slopes or valleys: require the center to sit at or near a local crest along this axis.
            if (centerDistKm < dPlus - 0.15 * stepPlusKm || centerDistKm < dMinus - 0.15 * stepMinusKm)
                continue;

            var prominence = (2.0 * centerDistKm - dPlus - dMinus) / probeSpanKm;
            if (prominence <= 0.15)
                continue;

            var normalized = TectonicNoise.SmoothStep((prominence - 0.15) / 0.70);
            if (normalized > best)
                best = normalized;
        }

        return best;
    }

    private static double[] SmoothOceanScalar(
        double[] source,
        bool[] isOcean,
        int width,
        int height,
        IGridTopology topology)
    {
        var output = new double[source.Length];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (!isOcean[idx])
                    continue;

                var sum = source[idx] * 2.0;
                var weight = 2.0;
                var point = new GridPoint(x, y);
                foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                {
                    if (!topology.TryResolve(point, dx, dy, out var neighbor))
                        continue;

                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (!isOcean[nIdx])
                        continue;

                    var w = dx != 0 && dy != 0 ? 0.7 : 1.0;
                    sum += source[nIdx] * w;
                    weight += w;
                }

                output[idx] = sum / weight;
            }
        }

        return output;
    }

    private static (int[] ComponentIds, IReadOnlyList<ContinentalComponent> Components) ExtractLandComponents(
        MapMask mask,
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        bool[] isOcean,
        double[] distanceToWaterKm)
    {
        var length = width * height;
        var ids = new int[length];
        var raw = new List<(int Id, GridPoint Rep, int CellCount, int LandCount, double AreaKm2)>();
        var queue = new Queue<int>();
        var nextId = 1;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var startIdx = rowOffset + x;
                if (isOcean[startIdx] || ids[startIdx] != 0)
                    continue;

                var id = nextId++;
                var cellCount = 0;
                var landCount = 0;
                var areaKm2 = 0.0;
                var bestRep = new GridPoint(x, y);
                var bestRepDepth = -1.0;

                ids[startIdx] = id;
                queue.Enqueue(startIdx);

                while (queue.Count > 0)
                {
                    var currentIdx = queue.Dequeue();
                    var cx = currentIdx % width;
                    var cy = currentIdx / width;
                    var currentPoint = new GridPoint(cx, cy);

                    cellCount++;
                    areaKm2 += rows[cy].AreaKm2;
                    if (mask.IsLand(currentPoint))
                    {
                        landCount++;
                        var depth = distanceToWaterKm[currentIdx];
                        if (depth > bestRepDepth ||
                            (Math.Abs(depth - bestRepDepth) <= 1e-9 && (cy < bestRep.Y || (cy == bestRep.Y && cx < bestRep.X))))
                        {
                            bestRepDepth = depth;
                            bestRep = currentPoint;
                        }
                    }

                    foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                    {
                        if (!topology.TryResolve(currentPoint, dx, dy, out var neighbor))
                            continue;

                        var nIdx = neighbor.Y * width + neighbor.X;
                        if (isOcean[nIdx] || ids[nIdx] != 0)
                            continue;

                        ids[nIdx] = id;
                        queue.Enqueue(nIdx);
                    }
                }

                raw.Add((id, bestRep, cellCount, landCount, areaKm2));
            }
        }

        var totalLandAreaKm2 = raw.Sum(c => c.AreaKm2);
        var minMajorCells = Math.Max(16, (int)Math.Round(length * 0.004));
        var minMajorAreaKm2 = Math.Min(EarthMajorContinentMinKm2, totalLandAreaKm2 * 0.04);

        var components = new List<ContinentalComponent>(raw.Count);
        foreach (var item in raw)
        {
            var areaShare = totalLandAreaKm2 <= 0.0 ? 0.0 : item.AreaKm2 / totalLandAreaKm2;
            var isMajor = item.LandCount >= minMajorCells &&
                          item.AreaKm2 >= minMajorAreaKm2 &&
                          (raw.Count == 1 || areaShare >= 0.015);

            components.Add(new ContinentalComponent(
                item.Id,
                item.Rep,
                item.CellCount,
                item.AreaKm2,
                isMajor));
        }

        return (ids, components);
    }

    private IReadOnlyList<CratonCore> BuildCratonsAndBlocks(
        MapMask mask,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double[] distanceToWaterKm,
        int[] landComponentId,
        IReadOnlyList<ContinentalComponent> landComponents,
        byte[] baseDomain,
        int[] cratonId,
        int[] continentalBlockId,
        double[] cratonShieldExposure,
        double meanCellKm,
        TectonicPlateGenerationOptions options,
        int seed)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var cratons = new List<CratonCore>();
        var componentCells = CollectComponentCells(landComponentId, landComponents.Count);
        var nextCratonId = 1;
        var marginAssignments = new List<(List<int> Cells, int[] OwnerCraton, List<int> LocalCratonIds, GridPoint PrimaryNucleus)>();

        var effectiveCoverage = options.CratonCoverageFactor <= 0.0 || options.CratonCoverageFactor >= 1.0
            ? options.CratonCoverageFactor
            : options.PlanetProfile switch
            {
                TectonicPlanetProfile.AncientCratonic => Math.Clamp(options.CratonCoverageFactor * 1.15, 0.0, 0.90),
                TectonicPlanetProfile.YoungActive => Math.Clamp(options.CratonCoverageFactor * 0.85, 0.05, 0.90),
                _ => options.CratonCoverageFactor
            };
        var effectiveShieldRatio = options.ShieldExposureRatio <= 0.0 || options.ShieldExposureRatio >= 1.0
            ? options.ShieldExposureRatio
            : options.PlanetProfile switch
            {
                TectonicPlanetProfile.AncientCratonic => Math.Clamp(options.ShieldExposureRatio * 1.18, 0.05, 0.85),
                TectonicPlanetProfile.YoungActive => Math.Clamp(options.ShieldExposureRatio * 0.85, 0.05, 0.85),
                _ => options.ShieldExposureRatio
            };

        var majorContinents = landComponents
            .Where(c => c.IsMajorContinent)
            .OrderByDescending(c => c.AreaKm2)
            .ThenBy(c => c.Id)
            .ToArray();

        // Pass 1: assign all craton cores (IDs strictly in 1..cratons.Count) across all major continents.
        if (effectiveCoverage > 0.0)
        {
            foreach (var continent in majorContinents)
            {
                var cells = componentCells[continent.Id];
                var nuclei = PlaceCratonNuclei(
                    mask,
                    spatialContext,
                    topology,
                    rows,
                    continent,
                    cells,
                    distanceToWaterKm,
                    meanCellKm,
                    options,
                    seed);

                if (nuclei.Count == 0)
                    continue;

                var continentSeeds = new List<(GridPoint Point, int OwnerId)>(nuclei.Count);
                var localCratonIds = new List<int>(nuclei.Count);
                foreach (var nucleus in nuclei)
                {
                    var id = nextCratonId++;
                    localCratonIds.Add(id);
                    continentSeeds.Add((nucleus, id));

                    var ageRange = 1700.0 * (0.40 + 0.60 * options.HistoryDepth);
                    var ageMa = Math.Clamp(1800.0 + _random.NextDouble() * ageRange, 1600.0, 3800.0);
                    var lithoKm = Math.Clamp(165.0 + ((ageMa - 1600.0) / 2200.0) * 75.0 + (_random.NextDouble() - 0.5) * 18.0, 155.0, 260.0);
                    var shieldDominant = _random.NextDouble() < options.ShieldExposureRatio;
                    cratons.Add(new CratonCore(id, continent.Id, nucleus, 0.0, 0, ageMa, lithoKm, shieldDominant));
                }

                // Grow strongly domain-warped, anisotropic geodesic regions for craton nuclei inside this continent
                // so inter-cratonic sutures form natural curved belts rather than straight Voronoi bisectors.
                var continentSpanKm = Math.Sqrt(Math.Max(1.0, continent.AreaKm2));
                var warpWavelengthKm = Math.Max(meanCellKm * 6.0, continentSpanKm * 0.28);
                var sharedWarpWavelengthKm = Math.Max(meanCellKm * 5.0, continentSpanKm * 0.19);
                var warpSeed = unchecked(seed ^ (continent.Id * 7919) ^ 0x3031);
                var sharedWarpSeed = unchecked(seed ^ (continent.Id * 4421) ^ 0x4129);
                var cratonAxisCos = new Dictionary<int, double>(localCratonIds.Count);
                var cratonAxisSin = new Dictionary<int, double>(localCratonIds.Count);
                var cratonCenterById = new Dictionary<int, GridPoint>(localCratonIds.Count);
                for (var cIdx = 0; cIdx < localCratonIds.Count; cIdx++)
                {
                    var cid = localCratonIds[cIdx];
                    var angle = TectonicNoise.Hash01(cid, continent.Id, unchecked(seed ^ 0x3197)) * Math.PI * 2.0;
                    cratonAxisCos[cid] = Math.Cos(angle);
                    cratonAxisSin[cid] = Math.Sin(angle);
                    cratonCenterById[cid] = nuclei[cIdx];
                }

                var (cratonDistKm, ownerCraton) = TectonicSpatialMath.ComputeMultiSourceDomainKm(
                    width,
                    height,
                    topology,
                    rows,
                    continentSeeds,
                    canEnter: idx => landComponentId[idx] == continent.Id,
                    stepMultiplier: (idx, owner) =>
                    {
                        var cx = idx % width;
                        var cy = idx / width;
                        var ownerNoise = TectonicNoise.SamplePhysicalField(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            cx,
                            cy,
                            warpWavelengthKm,
                            unchecked(warpSeed + owner * 131),
                            octaves: 3);
                        var sharedNoise = TectonicNoise.SamplePhysicalField(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            cx,
                            cy,
                            sharedWarpWavelengthKm,
                            sharedWarpSeed,
                            octaves: 3);

                        // Gentle per-craton directional elongation creates natural oblong Archean blocks.
                        var anisoFactor = 1.0;
                        if (cratonCenterById.TryGetValue(owner, out var centerPt))
                        {
                            var dxKm = GridTopologyMath.WrappedDeltaX(topology, cx - centerPt.X) * rows[cy].StepXKm;
                            var dyKm = (cy - centerPt.Y) * rows[cy].StepYKm;
                            var len = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                            if (len > 1e-3)
                            {
                                var align = Math.Abs((dxKm * cratonAxisCos[owner] + dyKm * cratonAxisSin[owner]) / len);
                                anisoFactor = TectonicNoise.Lerp(1.22, 0.80, align);
                            }
                        }

                        var combinedNoise = ownerNoise * 0.68 + sharedNoise * 0.32;
                        return Math.Clamp((0.40 + combinedNoise * 1.28) * anisoFactor, 0.30, 2.25);
                    });

                // Rank continent cells by proximity to craton nuclei modulated by a regional rifted-vs-accretionary
                // sector field: on rifted passive-margin sectors (~45% of the perimeter), cratons can reach directly
                // to the coastline (like Brazil, West Africa, West Australia), while accretionary sectors (~55%)
                // preserve wide Phanerozoic margins — eliminating artificial 360° concentric rings around every coast.
                var maxContinentDepthKm = 0.0;
                foreach (var idx in cells)
                {
                    if (distanceToWaterKm[idx] > maxContinentDepthKm)
                        maxContinentDepthKm = distanceToWaterKm[idx];
                }

                var sectorWavelengthKm = Math.Max(meanCellKm * 10.0, continentSpanKm * 0.92);
                var sectorSeed = unchecked(seed ^ (continent.Id * 5233) ^ 0x4891);
                var ratioNoiseSeed = unchecked(seed ^ (continent.Id * 6271) ^ 0x5117);
                var scored = new List<(int Index, double Ratio, double AreaKm2)>(cells.Count);
                foreach (var idx in cells)
                {
                    if (ownerCraton[idx] <= 0)
                        continue;

                    var cx = idx % width;
                    var cy = idx / width;
                    var dCraton = cratonDistKm[idx];
                    var dOcean = distanceToWaterKm[idx];

                    var sectorField = TectonicNoise.SamplePhysicalField(
                        spatialContext,
                        topology,
                        rows,
                        width,
                        height,
                        cx,
                        cy,
                        sectorWavelengthKm,
                        sectorSeed,
                        octaves: 2);
                    // 0 = rifted cratonic margin (craton reaches coast); 1 = broad accretionary margin.
                    var accretionBias = TectonicNoise.SmoothStep((sectorField - 0.30) / 0.36);
                    var riftedCoastOffsetKm = (1.0 - accretionBias) * Math.Max(meanCellKm * 3.0, maxContinentDepthKm * 0.58);
                    var effectiveOceanKm = dOcean + riftedCoastOffsetKm;
                    var baseRatio = dCraton / Math.Max(1e-3, dCraton + effectiveOceanKm);

                    var jitter = TectonicNoise.SamplePhysicalField(
                        spatialContext,
                        topology,
                        rows,
                        width,
                        height,
                        cx,
                        cy,
                        warpWavelengthKm * 0.85,
                        ratioNoiseSeed,
                        octaves: 3);
                    var adjustedRatio = baseRatio + (jitter - 0.5) * 0.24;
                    scored.Add((idx, adjustedRatio, rows[cy].AreaKm2));
                }

                scored.Sort((a, b) =>
                {
                    var cmp = a.Ratio.CompareTo(b.Ratio);
                    return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
                });

                var targetCratonAreaKm2 = continent.AreaKm2 * effectiveCoverage;
                var accumulatedArea = 0.0;
                foreach (var entry in scored)
                {
                    var isNucleus = cratonDistKm[entry.Index] <= 1e-6;
                    if (!isNucleus && accumulatedArea >= targetCratonAreaKm2)
                        break;

                    var cid = ownerCraton[entry.Index];
                    cratonId[entry.Index] = cid;
                    continentalBlockId[entry.Index] = cid;
                    if (mask.IsLand(new GridPoint(entry.Index % width, entry.Index / width)))
                        baseDomain[entry.Index] = (byte)BaseCrustalDomainKind.Craton;

                    accumulatedArea += entry.AreaKm2;
                }

                marginAssignments.Add((cells, ownerCraton, localCratonIds, nuclei[0]));
            }
        }

        // Pass 2: assign outer accretionary margin blocks (strictly > cratons.Count).
        var nextBlockId = cratons.Count + 1;
        foreach (var (cells, ownerCraton, localCratonIds, primaryNucleus) in marginAssignments)
        {
            AssignMarginBlocksForContinent(
                width,
                topology,
                cells,
                cratonId,
                ownerCraton,
                localCratonIds,
                primaryNucleus,
                continentalBlockId,
                ref nextBlockId);
        }

        // Recompute exact physical area and cell counts per craton.
        var cratonAreas = new double[cratons.Count + 1];
        var cratonCounts = new int[cratons.Count + 1];
        for (var i = 0; i < length; i++)
        {
            var cid = cratonId[i];
            if (cid <= 0 || cid >= cratonAreas.Length)
                continue;

            cratonCounts[cid]++;
            cratonAreas[cid] += rows[i / width].AreaKm2;
        }

        var finalizedCratons = new List<CratonCore>(cratons.Count);
        foreach (var craton in cratons)
        {
            finalizedCratons.Add(craton with
            {
                AreaKm2 = cratonAreas[craton.Id],
                CellCount = cratonCounts[craton.Id]
            });
        }

        // Compute smooth crystalline shield vs platform cover exposure inside cratons.
        if (finalizedCratons.Count > 0)
        {
            var shieldAreas = BuildCratonShieldExposure(
                width,
                height,
                spatialContext,
                topology,
                rows,
                distanceToWaterKm,
                majorContinents,
                componentCells,
                cratonId,
                finalizedCratons,
                cratonShieldExposure,
                meanCellKm,
                effectiveShieldRatio,
                seed);

            for (var i = 0; i < finalizedCratons.Count; i++)
            {
                var craton = finalizedCratons[i];
                var isShieldDominant = craton.AreaKm2 > 0.0 && shieldAreas[craton.Id] >= craton.AreaKm2 * 0.5;
                finalizedCratons[i] = craton with { IsShieldDominant = isShieldDominant };
            }
        }

        // Ensure remaining non-major land components (microcontinents / islands) get deterministic continental block IDs.
        foreach (var comp in landComponents)
        {
            var cells = componentCells[comp.Id];
            var assignedAny = false;
            foreach (var idx in cells)
            {
                if (continentalBlockId[idx] != 0)
                    continue;

                continentalBlockId[idx] = nextBlockId;
                assignedAny = true;
            }

            if (assignedAny)
                nextBlockId++;
        }

        return finalizedCratons;
    }

    private static double[] BuildCratonShieldExposure(
        int width,
        int height,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double[] distanceToWaterKm,
        ContinentalComponent[] majorContinents,
        List<int>[] componentCells,
        int[] cratonId,
        List<CratonCore> cratons,
        double[] cratonShieldExposure,
        double meanCellKm,
        double targetShieldRatio,
        int seed)
    {
        var shieldAreaByCraton = new double[cratons.Count + 1];
        var cratonById = new CratonCore[cratons.Count + 1];
        var tiltXByCraton = new double[cratons.Count + 1];
        var tiltYByCraton = new double[cratons.Count + 1];
        var radiusKmByCraton = new double[cratons.Count + 1];

        foreach (var craton in cratons)
        {
            cratonById[craton.Id] = craton;
            var angle = TectonicNoise.Hash01(craton.Id, craton.Center.X, unchecked(seed ^ 0x4519)) * Math.PI * 2.0;
            tiltXByCraton[craton.Id] = Math.Cos(angle);
            tiltYByCraton[craton.Id] = Math.Sin(angle);
            radiusKmByCraton[craton.Id] = Math.Max(meanCellKm * 2.0, Math.Sqrt(Math.Max(1.0, craton.AreaKm2) / Math.PI));
        }

        foreach (var continent in majorContinents)
        {
            var cells = componentCells[continent.Id];
            var cratonCells = new List<int>(cells.Count);
            var maxDepthKm = 0.0;
            var totalCratonAreaKm2 = 0.0;

            foreach (var idx in cells)
            {
                if (cratonId[idx] <= 0)
                    continue;

                cratonCells.Add(idx);
                totalCratonAreaKm2 += rows[idx / width].AreaKm2;
                if (distanceToWaterKm[idx] > maxDepthKm)
                    maxDepthKm = distanceToWaterKm[idx];
            }

            if (cratonCells.Count == 0)
                continue;

            if (targetShieldRatio <= 0.0)
            {
                foreach (var idx in cratonCells)
                    cratonShieldExposure[idx] = 0.0;
                continue;
            }

            if (targetShieldRatio >= 1.0)
            {
                foreach (var idx in cratonCells)
                {
                    cratonShieldExposure[idx] = 1.0;
                    shieldAreaByCraton[cratonId[idx]] += rows[idx / width].AreaKm2;
                }

                continue;
            }

            var wavelengthKm = Math.Max(meanCellKm * 8.0, Math.Sqrt(Math.Max(1.0, continent.AreaKm2)) * 0.42);
            var shieldNoiseSeed = unchecked(seed ^ (continent.Id * 9157) ^ 0x6113);
            var scored = new List<(int Index, double Raw, double AreaKm2)>(cratonCells.Count);
            var minRaw = double.PositiveInfinity;
            var maxRaw = double.NegativeInfinity;

            foreach (var idx in cratonCells)
            {
                var x = idx % width;
                var y = idx / width;
                var cid = cratonId[idx];
                var craton = cratonById[cid];

                var field = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    x,
                    y,
                    wavelengthKm,
                    shieldNoiseSeed,
                    octaves: 3);

                // Smooth regional isostatic tilt across each craton core produces coherent exposed shields on one flank
                // and sediment-covered platform basins on the opposite flank (analogous to Fennoscandia vs Russian Platform).
                var dxKm = GridTopologyMath.WrappedDeltaX(topology, x - craton.Center.X) * rows[y].StepXKm;
                var dyKm = (y - craton.Center.Y) * rows[y].StepYKm;
                var proj = (dxKm * tiltXByCraton[cid] + dyKm * tiltYByCraton[cid]) / Math.Max(1.0, radiusKmByCraton[cid] * 2.0);
                var tilt = Math.Clamp(0.5 + proj, 0.0, 1.0);
                var ageFactor = Math.Clamp((craton.FormationAgeMa - 1800.0) / 1800.0, 0.0, 1.0);
                var interiorFactor = maxDepthKm > 1e-6 ? Math.Clamp(distanceToWaterKm[idx] / maxDepthKm, 0.0, 1.0) : 0.5;

                var raw = 0.58 * field + 0.24 * tilt + 0.10 * ageFactor + 0.08 * interiorFactor;
                if (raw < minRaw)
                    minRaw = raw;
                if (raw > maxRaw)
                    maxRaw = raw;

                scored.Add((idx, raw, rows[y].AreaKm2));
            }

            scored.Sort((a, b) =>
            {
                var cmp = b.Raw.CompareTo(a.Raw);
                return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
            });

            var targetShieldAreaKm2 = totalCratonAreaKm2 * targetShieldRatio;
            var accumulated = 0.0;
            var shieldCutoffIndex = 0;
            for (var i = 0; i < scored.Count; i++)
            {
                if (accumulated >= targetShieldAreaKm2 && i > 0)
                    break;

                accumulated += scored[i].AreaKm2;
                shieldCutoffIndex = i + 1;
            }

            // Guarantee both shield and platform cells on multi-cell cratons when 0 < ratio < 1.
            if (scored.Count >= 2)
                shieldCutoffIndex = Math.Clamp(shieldCutoffIndex, 1, scored.Count - 1);

            var threshold = scored[Math.Clamp(shieldCutoffIndex - 1, 0, scored.Count - 1)].Raw;
            var upperSpan = Math.Max(1e-4, maxRaw - threshold);
            var lowerSpan = Math.Max(1e-4, threshold - minRaw);

            for (var i = 0; i < scored.Count; i++)
            {
                var entry = scored[i];
                if (i < shieldCutoffIndex)
                {
                    var norm = Math.Clamp((entry.Raw - threshold) / upperSpan, 0.0, 1.0);
                    cratonShieldExposure[entry.Index] = 0.5 + 0.5 * TectonicNoise.SmoothStep(norm);
                    shieldAreaByCraton[cratonId[entry.Index]] += entry.AreaKm2;
                }
                else
                {
                    var norm = Math.Clamp((threshold - entry.Raw) / lowerSpan, 0.0, 1.0);
                    cratonShieldExposure[entry.Index] = 0.499 * (1.0 - TectonicNoise.SmoothStep(norm));
                }
            }
        }

        return shieldAreaByCraton;
    }

    private static List<GridPoint> PlaceCratonNuclei(
        MapMask mask,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        ContinentalComponent continent,
        List<int> cells,
        double[] distanceToWaterKm,
        double meanCellKm,
        TectonicPlateGenerationOptions options,
        int seed)
    {
        var width = mask.Width;
        var height = mask.Height;
        var maxDepthKm = 0.0;
        foreach (var idx in cells)
        {
            if (mask.IsLand(new GridPoint(idx % width, idx / width)) && distanceToWaterKm[idx] > maxDepthKm)
                maxDepthKm = distanceToWaterKm[idx];
        }

        if (maxDepthKm <= 1e-6)
            return [];

        var areaTarget = 0.85 + Math.Sqrt(continent.AreaKm2 / EarthCratonAreaReferenceKm2) * 1.05 * (0.45 + options.CratonCoverageFactor * 0.85);
        var cellCap = Math.Max(1, continent.CellCount / 48);
        var targetCount = Math.Clamp((int)Math.Round(areaTarget), 1, Math.Min(6, cellCap));
        var minSpacingKm = Math.Max(
            meanCellKm * 4.0,
            Math.Sqrt(continent.AreaKm2 / (Math.PI * Math.Max(1, targetCount))) * 0.82);

        // Downsample candidate inspection on very large continents while keeping determinism.
        var stride = cells.Count > 24_000 ? Math.Max(1, (int)Math.Sqrt(cells.Count / 12_000.0)) : 1;
        var noiseWavelengthKm = Math.Max(meanCellKm * 6.0, Math.Sqrt(continent.AreaKm2) * 0.25);
        var noiseSeed = unchecked(seed ^ (continent.Id * 3571) ^ 0x2017);

        var candidates = new List<(GridPoint Point, double DepthNorm, double Weight)>(cells.Count / stride + 1);
        for (var i = 0; i < cells.Count; i += stride)
        {
            var idx = cells[i];
            var point = new GridPoint(idx % width, idx / width);
            if (!mask.IsLand(point))
                continue;

            var depthNorm = distanceToWaterKm[idx] / maxDepthKm;
            var n = TectonicNoise.SamplePhysicalField(
                spatialContext,
                topology,
                rows,
                width,
                height,
                point.X,
                point.Y,
                noiseWavelengthKm,
                noiseSeed,
                octaves: 2);
            candidates.Add((point, depthNorm, 0.85 + n * 0.30));
        }

        if (candidates.Count == 0)
            return [continent.RepresentativeCell];

        var selected = new List<GridPoint>(targetCount);
        for (var k = 0; k < targetCount; k++)
        {
            var bestScore = -1.0;
            var bestPoint = default(GridPoint);
            var found = false;

            foreach (var candidate in candidates)
            {
                if (k > 0 && candidate.DepthNorm < 0.28)
                    continue;

                var score = candidate.DepthNorm * candidate.Weight;
                if (k > 0)
                {
                    var minDist = double.PositiveInfinity;
                    foreach (var existing in selected)
                    {
                        var dist = TectonicSpatialMath.PhysicalDistanceKm(
                            spatialContext,
                            topology,
                            rows,
                            width,
                            height,
                            candidate.Point,
                            existing);
                        if (dist < minDist)
                            minDist = dist;
                    }

                    if (minDist < minSpacingKm)
                        continue;

                    score *= Math.Sqrt(minDist / Math.Max(1e-3, minSpacingKm));
                }

                if (score > bestScore ||
                    (found && Math.Abs(score - bestScore) <= 1e-12 && (candidate.Point.Y < bestPoint.Y || (candidate.Point.Y == bestPoint.Y && candidate.Point.X < bestPoint.X))))
                {
                    bestScore = score;
                    bestPoint = candidate.Point;
                    found = true;
                }
            }

            if (!found)
                break;

            selected.Add(bestPoint);
        }

        return selected;
    }

    private static void AssignMarginBlocksForContinent(
        int width,
        IGridTopology topology,
        List<int> cells,
        int[] cratonId,
        int[] ownerCraton,
        List<int> localCratonIds,
        GridPoint primaryNucleus,
        int[] continentalBlockId,
        ref int nextBlockId)
    {
        var singleCraton = localCratonIds.Count == 1;
        var marginBucket = new Dictionary<int, int>();

        foreach (var idx in cells)
        {
            if (cratonId[idx] > 0)
                continue;

            int bucketKey;
            if (singleCraton)
            {
                var x = idx % width;
                var y = idx / width;
                var dx = GridTopologyMath.WrappedDeltaX(topology, x - primaryNucleus.X);
                var dy = y - primaryNucleus.Y;
                var angle = Math.Atan2(dy, dx);
                var sector = (int)Math.Floor((angle + Math.PI) / (Math.PI * 0.5)) & 3;
                bucketKey = sector + 1;
            }
            else
            {
                bucketKey = Math.Max(1, ownerCraton[idx]);
            }

            marginBucket[idx] = bucketKey;
        }

        if (marginBucket.Count == 0)
            return;

        // Split into connected components within each margin bucket so disconnected peninsulas form distinct blocks.
        var visited = new HashSet<int>();
        var queue = new Queue<int>();
        foreach (var idx in cells)
        {
            if (!marginBucket.TryGetValue(idx, out var key) || !visited.Add(idx))
                continue;

            var blockId = nextBlockId++;
            continentalBlockId[idx] = blockId;
            queue.Enqueue(idx);

            while (queue.Count > 0)
            {
                var currentIdx = queue.Dequeue();
                var currentPoint = new GridPoint(currentIdx % width, currentIdx / width);
                foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                {
                    if (!topology.TryResolve(currentPoint, dx, dy, out var neighbor))
                        continue;

                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (!marginBucket.TryGetValue(nIdx, out var nKey) || nKey != key || !visited.Add(nIdx))
                        continue;

                    continentalBlockId[nIdx] = blockId;
                    queue.Enqueue(nIdx);
                }
            }
        }
    }

    private static IReadOnlyList<PaleoSutureCandidate> ExtractPaleoSutures(
        int width,
        int height,
        IGridTopology topology,
        bool[] isOcean,
        int[] continentalBlockId,
        int cratonCount)
    {
        if (cratonCount == 0)
            return [];

        var pairPoints = new Dictionary<(int BlockA, int BlockB), HashSet<GridPoint>>();
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                if (isOcean[idx])
                    continue;

                var blockA = continentalBlockId[idx];
                if (blockA <= 0)
                    continue;

                var point = new GridPoint(x, y);
                CheckNeighbor(point, 1, 0, blockA);
                CheckNeighbor(point, 0, 1, blockA);
            }
        }

        var result = new List<PaleoSutureCandidate>();
        var nextSutureId = 1;

        foreach (var ((blockA, blockB), points) in pairPoints.OrderBy(kv => kv.Key.BlockA).ThenBy(kv => kv.Key.BlockB))
        {
            var isInterCratonic = blockA <= cratonCount && blockB <= cratonCount;
            var remaining = new HashSet<GridPoint>(points);

            while (remaining.Count > 0)
            {
                var seed = remaining.OrderBy(p => p.Y).ThenBy(p => p.X).First();
                var component = new List<GridPoint>();
                var queue = new Queue<GridPoint>();
                remaining.Remove(seed);
                queue.Enqueue(seed);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    component.Add(current);
                    foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                    {
                        if (!topology.TryResolve(current, dx, dy, out var neighbor))
                            continue;

                        if (remaining.Remove(neighbor))
                            queue.Enqueue(neighbor);
                    }
                }

                if (component.Count < 3)
                    continue;

                var ordered = OrderPolyline(component, topology);
                result.Add(new PaleoSutureCandidate(nextSutureId++, blockA, blockB, isInterCratonic, ordered));
            }
        }

        return result;

        void CheckNeighbor(GridPoint a, int dx, int dy, int blockA)
        {
            if (!topology.TryResolve(a, dx, dy, out var b))
                return;

            var bIdx = b.Y * width + b.X;
            if (isOcean[bIdx])
                return;

            var blockB = continentalBlockId[bIdx];
            if (blockB <= 0 || blockA == blockB)
                return;

            // Keep only geologically meaningful sutures: inter-cratonic or craton-to-accretionary-margin.
            var low = Math.Min(blockA, blockB);
            var high = Math.Max(blockA, blockB);
            if (low > cratonCount)
                return;

            var key = (low, high);
            if (!pairPoints.TryGetValue(key, out var set))
            {
                set = [];
                pairPoints[key] = set;
            }

            set.Add(a);
            set.Add(b);
        }
    }

    private static IReadOnlyList<GridPoint> OrderPolyline(List<GridPoint> points, IGridTopology topology)
    {
        if (points.Count <= 2)
            return points.OrderBy(p => p.Y).ThenBy(p => p.X).ToArray();

        var remaining = new HashSet<GridPoint>(points);
        var start = points
            .OrderBy(p => CountNeighbors8(p, remaining, topology))
            .ThenBy(p => p.Y)
            .ThenBy(p => p.X)
            .First();

        var ordered = new List<GridPoint>(points.Count) { start };
        remaining.Remove(start);

        while (remaining.Count > 0)
        {
            var current = ordered[^1];
            GridPoint next = default;
            var bestDistSq = double.PositiveInfinity;
            var found = false;

            foreach (var candidate in remaining)
            {
                var dx = GridTopologyMath.WrappedDeltaX(topology, candidate.X - current.X);
                var dy = candidate.Y - current.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq ||
                    (found && Math.Abs(distSq - bestDistSq) <= 1e-12 && (candidate.Y < next.Y || (candidate.Y == next.Y && candidate.X < next.X))))
                {
                    bestDistSq = distSq;
                    next = candidate;
                    found = true;
                }
            }

            ordered.Add(next);
            remaining.Remove(next);
        }

        return ordered;
    }

    private static int CountNeighbors8(GridPoint point, HashSet<GridPoint> set, IGridTopology topology)
    {
        var count = 0;
        foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
        {
            if (topology.TryResolve(point, dx, dy, out var neighbor) && set.Contains(neighbor))
                count++;
        }

        return count;
    }

    private static List<int>[] CollectComponentCells(int[] landComponentId, int componentCount)
    {
        var lists = new List<int>[componentCount + 1];
        for (var i = 0; i <= componentCount; i++)
            lists[i] = [];

        for (var i = 0; i < landComponentId.Length; i++)
        {
            var id = landComponentId[i];
            if (id > 0 && id <= componentCount)
                lists[id].Add(i);
        }

        return lists;
    }

    private static double[] Fill(int length, double value)
    {
        var array = new double[length];
        Array.Fill(array, value);
        return array;
    }

    private static void SanitizeFinite(double[] values, double fallback)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (!double.IsFinite(values[i]))
                values[i] = fallback;
        }
    }
}
