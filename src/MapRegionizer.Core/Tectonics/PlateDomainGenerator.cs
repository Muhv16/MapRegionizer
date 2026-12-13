using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Partitions the map into tectonic plates using spherical/physical domain-warped flood fill aligned to
/// oceanic medial axes, active continental margins, and paleo-sutures, then solves rigid-body Euler-pole
/// (or planar) plate kinematics and places post-kinematics microplates at convergent margins and triple junctions.
/// </summary>
internal sealed class PlateDomainGenerator
{
    private readonly Random _random;
    private IGridTopology? _topology;

    public PlateDomainGenerator(Random random, IGridTopology? topology = null)
    {
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _topology = topology;
    }

    public PlateDomainMap Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        _topology ??= spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);

        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var useSpherical = options.UseSphericalKinematics && TectonicSpatialMath.IsSpherical(spatialContext);
        var totalAreaKm2 = ComputeTotalAreaKm2(width, rows);
        var meanCellKm = Math.Sqrt(Math.Max(1e-4, totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Sqrt(Math.Max(1e-4, totalAreaKm2));
        var seedSalt = _random.Next(1, int.MaxValue - 10_000);

        var attractors = BuildAttractorFields(mask, architecture, spatialContext, rows, options, characteristicExtentKm, seedSalt);
        var majorSeeds = CreateMajorSeeds(mask, architecture, spatialContext, rows, attractors, options, totalAreaKm2, characteristicExtentKm, seedSalt);
        var plateArray = AssignBySphericalFloodFill(mask, architecture, spatialContext, rows, majorSeeds, attractors, options, meanCellKm, seedSalt);

        if (options.ValidateGeometry)
            ValidateAndFixPlateDomains(mask, plateArray, [], options);

        var activeMajorIds = CollectActivePlateIds(plateArray);
        var kinematics = SolvePlateKinematics(
            mask,
            architecture,
            spatialContext,
            rows,
            plateArray,
            activeMajorIds,
            attractors,
            options,
            useSpherical,
            seedSalt);

        var microplateCount = Math.Clamp((int)Math.Round(majorSeeds.Count * options.MicroplateRatio), 0, Math.Max(0, majorSeeds.Count / 2));
        var maxMajorSeedId = majorSeeds.Count > 0 ? majorSeeds[^1].Id.Value : 0;
        var maxActiveId = activeMajorIds.Count > 0 ? activeMajorIds[^1] : 0;
        var nextPlateId = Math.Max(maxMajorSeedId, maxActiveId) + 1;
        var microSeeds = PlacePostKinematicsMicroplates(
            mask,
            architecture,
            spatialContext,
            rows,
            plateArray,
            kinematics,
            options,
            totalAreaKm2,
            meanCellKm,
            nextPlateId,
            microplateCount,
            useSpherical,
            seedSalt);

        if (options.ValidateGeometry && microSeeds.Count > 0)
            ValidateAndFixPlateDomains(mask, plateArray, microSeeds, options);

        var domains = BuildDomains(
            mask,
            architecture,
            spatialContext,
            rows,
            plateArray,
            majorSeeds,
            microSeeds,
            kinematics,
            options,
            useSpherical,
            seedSalt);

        return new PlateDomainMap(width, height, plateArray, domains);
    }

    private AttractorFields BuildAttractorFields(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        TectonicPlateGenerationOptions options,
        double characteristicExtentKm,
        int seedSalt)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var oceanRidge = architecture.OceanMedialAxisScoreSpan.ToArray();
        var activeMargin = new double[length];
        var sutureBarrier = new double[length];
        var suturePrefersRift = new bool[length];

        var marginWavelengthKm = Math.Max(1.0, characteristicExtentKm * 0.36);
        var baseDomains = architecture.BaseDomainSpan;

        if (options.ActiveMarginRatio > 0.001)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var index = row + x;
                    var domain = (BaseCrustalDomainKind)baseDomains[index];
                    var isSlopeCandidate = domain == BaseCrustalDomainKind.ContinentalSlope;
                    if (!isSlopeCandidate && domain == BaseCrustalDomainKind.ContinentalShelf)
                    {
                        foreach (var neighbor in _topology!.GetNeighbors4(new GridPoint(x, y)))
                        {
                            if (architecture.GetBaseDomain(neighbor) == BaseCrustalDomainKind.DeepOcean)
                            {
                                isSlopeCandidate = true;
                                break;
                            }
                        }
                    }

                    if (!isSlopeCandidate)
                        continue;

                    var sectorValue = TectonicNoise.SamplePhysicalField(spatialContext, _topology!, rows, width, height, x, y, marginWavelengthKm, seed: seedSalt + 419, octaves: 2);
                    if (options.ActiveMarginRatio >= 0.999 || sectorValue < options.ActiveMarginRatio)
                    {
                        activeMargin[index] = 1.0;
                        foreach (var neighbor in _topology!.GetNeighbors4(new GridPoint(x, y)))
                        {
                            var nIdx = neighbor.Y * width + neighbor.X;
                            if (activeMargin[nIdx] < 0.5)
                                activeMargin[nIdx] = 0.5;
                        }
                    }
                }
            }
        }

        var sutureActivationThreshold = Math.Clamp(0.28 + options.EarthLikeFactor * 0.22, 0.15, 0.55);
        foreach (var suture in architecture.PaleoSutures)
        {
            if (suture.Points.Count < 3)
                continue;

            var activationRoll = TectonicNoise.Hash01(suture.BlockA, suture.BlockB, seedSalt + 521 + suture.Id * 13);
            var threshold = suture.IsInterCratonic ? sutureActivationThreshold : sutureActivationThreshold * 0.5;
            if (activationRoll >= threshold)
                continue;

            var riftRoll = TectonicNoise.Hash01(suture.Id, suture.BlockA ^ suture.BlockB, seedSalt + 563);
            var preferRift = riftRoll < options.RiftChance * 0.65;

            foreach (var point in suture.Points)
            {
                var index = point.Y * width + point.X;
                sutureBarrier[index] = 1.0;
                if (preferRift)
                    suturePrefersRift[index] = true;

                foreach (var neighbor in _topology!.GetNeighbors4(point))
                {
                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (sutureBarrier[nIdx] < 0.5)
                    {
                        sutureBarrier[nIdx] = 0.5;
                        if (preferRift)
                            suturePrefersRift[nIdx] = true;
                    }
                }
            }
        }

        return new AttractorFields(oceanRidge, activeMargin, sutureBarrier, suturePrefersRift);
    }

    private List<PlateSeed> CreateMajorSeeds(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        AttractorFields attractors,
        TectonicPlateGenerationOptions options,
        double totalAreaKm2,
        double characteristicExtentKm,
        int seedSalt)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var plateCount = options.PlateCount ?? EstimatePlateCount(mask, options.EarthLikeFactor);
        plateCount = Math.Clamp(plateCount, 1, Math.Max(1, length));

        var continentalCandidates = new List<(GridPoint Point, double Priority)>();
        var oceanicCandidates = new List<(GridPoint Point, double Priority)>();
        var baseDomains = architecture.BaseDomainSpan;
        var distWater = architecture.DistanceToWaterKmSpan;
        var distLand = architecture.DistanceToLandKmSpan;
        var medial = architecture.OceanMedialAxisScoreSpan;
        var deepBasinRefKm = Math.Max(1.0, characteristicExtentKm * 0.16);

        var stride = Math.Max(1, (int)Math.Round(Math.Sqrt(length / 4000.0)));
        for (var y = 0; y < height; y += stride)
        {
            var row = y * width;
            for (var x = 0; x < width; x += stride)
            {
                var idx = row + x;
                var domain = (BaseCrustalDomainKind)baseDomains[idx];
                var jitter = TectonicNoise.Hash01(x, y, seedSalt + 101) * 0.25;
                if (IsContinentalSeedDomain(domain))
                {
                    var cratonBoost = domain == BaseCrustalDomainKind.Craton ? 1.35 : 0.75;
                    var priority = cratonBoost + Math.Sqrt(Math.Max(0.0, distWater[idx])) * 0.02 + jitter;
                    continentalCandidates.Add((new GridPoint(x, y), priority));
                }
                else
                {
                    // Place oceanic plate seeds deep inside wide ocean basins away from medial ridges and
                    // passive shelves so continental plates naturally span passive margins into Mixed plates.
                    var deepBonus = domain == BaseCrustalDomainKind.DeepOcean ? 1.30 : 0.15;
                    var offRidgeBonus = Math.Max(0.0, 1.0 - medial[idx] * 1.55);
                    var distFactor = Math.Min(1.65, distLand[idx] / deepBasinRefKm);
                    var activeMarginBias = attractors.ActiveMargin[idx] > 0.1 ? 0.15 : 0.0;
                    var priority = deepBonus + offRidgeBonus * 1.15 + distFactor * 1.10 + activeMarginBias + jitter;
                    oceanicCandidates.Add((new GridPoint(x, y), priority));
                }
            }
        }

        // Always include every cell if stride skipped sparse continents or oceans.
        if (continentalCandidates.Count == 0 || oceanicCandidates.Count == 0)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var domain = (BaseCrustalDomainKind)baseDomains[idx];
                    if (IsContinentalSeedDomain(domain) && continentalCandidates.Count < plateCount * 4)
                    {
                        continentalCandidates.Add((new GridPoint(x, y), 1.0 + TectonicNoise.Hash01(x, y, seedSalt + 103)));
                    }
                    else if (!IsContinentalSeedDomain(domain) && oceanicCandidates.Count < plateCount * 4)
                    {
                        oceanicCandidates.Add((new GridPoint(x, y), 1.0 - medial[idx] + TectonicNoise.Hash01(x, y, seedSalt + 107)));
                    }
                }
            }
        }

        int targetContinental;
        int targetOceanic;
        if (continentalCandidates.Count == 0)
        {
            targetContinental = 0;
            targetOceanic = plateCount;
        }
        else if (oceanicCandidates.Count == 0)
        {
            targetContinental = plateCount;
            targetOceanic = 0;
        }
        else
        {
            targetContinental = Math.Clamp((int)Math.Round(plateCount * options.ContinentalSeedRatio), 0, plateCount);
            targetOceanic = plateCount - targetContinental;
        }

        var idealSpacingKm = Math.Sqrt(Math.Max(1e-4, totalAreaKm2 / Math.Max(1, plateCount)));
        var baseMinSepKm = idealSpacingKm * 0.52;
        var seeds = new List<PlateSeed>(plateCount);
        var usedPoints = new HashSet<GridPoint>();

        // 1. Anchor continental seeds on craton cores first, then major continents, then farthest interior land cells.
        if (targetContinental > 0)
        {
            var cratonAnchors = architecture.Cratons
                .OrderByDescending(c => c.AreaKm2 * (0.75 + TectonicNoise.Hash01(c.Center.X, c.Center.Y, seedSalt + 131) * 0.5))
                .ThenBy(c => c.Id)
                .Select(c => c.Center)
                .ToList();

            var continentAnchors = architecture.LandComponents
                .OrderByDescending(c => c.AreaKm2 * (0.75 + TectonicNoise.Hash01(c.RepresentativeCell.X, c.RepresentativeCell.Y, seedSalt + 137) * 0.5))
                .ThenBy(c => c.Id)
                .Select(c => c.RepresentativeCell)
                .ToList();

            TryAddFromPool(cratonAnchors, targetContinental, isContinental: true, baseMinSepKm);
            TryAddFromPool(continentAnchors, targetContinental, isContinental: true, baseMinSepKm);

            if (seeds.Count < targetContinental)
            {
                var orderedLand = continentalCandidates
                    .OrderByDescending(c => c.Priority)
                    .ThenBy(c => c.Point.Y)
                    .ThenBy(c => c.Point.X)
                    .Select(c => c.Point)
                    .ToList();

                AddWithRelaxedSeparation(orderedLand, targetContinental, isContinental: true, baseMinSepKm);
            }
        }

        // 2. Place oceanic seeds in deep basins away from medial axes using farthest-point priority selection.
        var targetTotalAfterOcean = Math.Min(plateCount, seeds.Count + targetOceanic);
        if (seeds.Count < targetTotalAfterOcean && oceanicCandidates.Count > 0)
        {
            var orderedOcean = oceanicCandidates
                .OrderByDescending(c => c.Priority)
                .ThenBy(c => c.Point.Y)
                .ThenBy(c => c.Point.X)
                .Select(c => c.Point)
                .ToList();

            AddWithRelaxedSeparation(orderedOcean, targetTotalAfterOcean, isContinental: false, baseMinSepKm);
        }

        // 3. Fallback if either pool was exhausted on a very small map.
        if (seeds.Count < plateCount)
        {
            var remainingPool = continentalCandidates.Concat(oceanicCandidates)
                .OrderByDescending(c => c.Priority)
                .ThenBy(c => c.Point.Y)
                .ThenBy(c => c.Point.X)
                .Select(c => c.Point)
                .ToList();
            AddWithRelaxedSeparation(remainingPool, plateCount, isContinental: false, baseMinSepKm * 0.35);
        }

        while (seeds.Count < plateCount)
        {
            var p = new GridPoint(_random.Next(width), _random.Next(height));
            if (!usedPoints.Add(p) && usedPoints.Count < length)
                continue;

            var isCont = IsContinentalSeedDomain(architecture.GetBaseDomain(p));
            seeds.Add(CreateSeed(seeds.Count + 1, p, isCont, isMicroplate: false, seedSalt));
        }

        return seeds;

        void TryAddFromPool(List<GridPoint> pool, int maxCount, bool isContinental, double minSepKm)
        {
            foreach (var pt in pool)
            {
                if (seeds.Count >= maxCount)
                    break;
                if (usedPoints.Contains(pt))
                    continue;
                if (!IsFarEnough(pt, minSepKm))
                    continue;

                usedPoints.Add(pt);
                seeds.Add(CreateSeed(seeds.Count + 1, pt, isContinental, isMicroplate: false, seedSalt));
            }
        }

        void AddWithRelaxedSeparation(List<GridPoint> pool, int maxCount, bool isContinental, double initialSepKm)
        {
            ReadOnlySpan<double> relaxFactors = [1.0, 0.72, 0.48, 0.25, 0.0];
            foreach (var factor in relaxFactors)
            {
                if (seeds.Count >= maxCount)
                    break;

                var thresholdKm = initialSepKm * factor;
                // Farthest-point sampling from top scored candidates improves global plate size balance.
                while (seeds.Count < maxCount)
                {
                    var bestPoint = default(GridPoint);
                    var bestScore = double.NegativeInfinity;
                    var found = false;
                    var sampleLimit = Math.Min(pool.Count, 384);

                    for (var i = 0; i < sampleLimit; i++)
                    {
                        var pt = pool[i];
                        if (usedPoints.Contains(pt))
                            continue;

                        var minDist = MinDistanceToSeedsKm(pt);
                        if (minDist < thresholdKm)
                            continue;

                        var score = Math.Min(minDist, idealSpacingKm * 1.6) * 0.65 + (sampleLimit - i) / (double)sampleLimit * idealSpacingKm * 0.35;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestPoint = pt;
                            found = true;
                        }
                    }

                    if (!found)
                    {
                        // Scan remainder linearly if top window was saturated.
                        for (var i = sampleLimit; i < pool.Count; i++)
                        {
                            var pt = pool[i];
                            if (usedPoints.Contains(pt))
                                continue;
                            if (MinDistanceToSeedsKm(pt) < thresholdKm)
                                continue;

                            bestPoint = pt;
                            found = true;
                            break;
                        }
                    }

                    if (!found)
                        break;

                    usedPoints.Add(bestPoint);
                    var ptIsCont = isContinental || (targetOceanic == 0 && IsContinentalSeedDomain(architecture.GetBaseDomain(bestPoint)));
                    seeds.Add(CreateSeed(seeds.Count + 1, bestPoint, ptIsCont, isMicroplate: false, seedSalt));
                }
            }
        }

        bool IsFarEnough(GridPoint candidate, double minSepKm) =>
            seeds.Count == 0 || MinDistanceToSeedsKm(candidate) >= minSepKm;

        double MinDistanceToSeedsKm(GridPoint candidate)
        {
            var minKm = double.PositiveInfinity;
            foreach (var existing in seeds)
            {
                var d = TectonicSpatialMath.PhysicalDistanceKm(spatialContext, _topology!, rows, width, height, existing.Point, candidate);
                if (d < minKm)
                    minKm = d;
            }

            return minKm;
        }
    }

    private PlateSeed CreateSeed(int id, GridPoint point, bool isContinental, bool isMicroplate, int seedSalt)
    {
        var noiseAngle = TectonicNoise.Hash01(point.X, point.Y, seedSalt + id * 97 + 19) * Math.PI * 2.0;
        var baseActivity = 0.78 + TectonicNoise.Hash01(point.Y, id, seedSalt + 211) * 0.44;
        return new PlateSeed(
            new TectonicPlateId(id),
            point,
            isContinental,
            isMicroplate,
            Math.Cos(noiseAngle),
            Math.Sin(noiseAngle),
            baseActivity);
    }

    private short[] AssignBySphericalFloodFill(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        IReadOnlyList<PlateSeed> seeds,
        AttractorFields attractors,
        TectonicPlateGenerationOptions options,
        double meanCellKm,
        int seedSalt)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var plates = new short[length];
        var costs = new double[length];
        Array.Fill(costs, double.PositiveInfinity);

        // Smooth physical domain-warping fields scaled directly by BoundaryNoiseScale.
        var warpA = new double[length];
        var warpB = new double[length];
        var hasNoise = options.BoundaryNoise > 1e-6;
        if (hasNoise)
        {
            var effectiveCells = options.BoundaryNoiseScale <= 1e-6 ? 1.25 : options.BoundaryNoiseScale;
            var wavelengthKm = Math.Max(1.0, effectiveCells * meanCellKm);
            var octaves = effectiveCells >= 4.0 ? 3 : 2;
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    warpA[idx] = TectonicNoise.SamplePhysicalField(spatialContext, _topology!, rows, width, height, x, y, wavelengthKm, seed: seedSalt + 701, octaves: octaves) * 2.0 - 1.0;
                    warpB[idx] = TectonicNoise.SamplePhysicalField(spatialContext, _topology!, rows, width, height, x, y, wavelengthKm, seed: seedSalt + 911, octaves: octaves) * 2.0 - 1.0;
                }
            }
        }

        var baseDomains = architecture.BaseDomainSpan;
        var seedById = new PlateSeed[seeds.Count + 1];
        var queue = new PriorityQueue<(int Index, short PlateId), (double Cost, short PlateId, int Index)>();

        foreach (var seed in seeds)
        {
            var plateId = (short)seed.Id.Value;
            seedById[plateId] = seed;
            var idx = seed.Point.Y * width + seed.Point.X;
            costs[idx] = 0.0;
            plates[idx] = plateId;
            queue.Enqueue((idx, plateId), (0.0, plateId, idx));
        }

        var ridgeWeight = 1.65 + options.EarthLikeFactor * 1.95;
        var activeMarginWeight = 2.05 + options.EarthLikeFactor * 2.15;
        var sutureWeight = 0.70 + options.EarthLikeFactor * 0.85;
        var transitionWeight = options.LandWaterTransitionPenalty * 1.85;
        var crustMismatchWeight = 0.14 + options.LandWaterTransitionPenalty * 0.75;

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var item, out var priority);
            var currentIndex = item.Index;
            if (priority.Cost > costs[currentIndex] + 1e-9 || plates[currentIndex] != item.PlateId)
                continue;

            var seed = seedById[item.PlateId];
            var cx = currentIndex % width;
            var cy = currentIndex / width;
            var currentPoint = new GridPoint(cx, cy);
            var currentIsCont = IsContinentalPlateDomain((BaseCrustalDomainKind)baseDomains[currentIndex]);

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!_topology!.TryResolve(currentPoint, dx, dy, out var neighbor))
                    continue;

                var neighborIndex = neighbor.Y * width + neighbor.X;
                var stepKm = TectonicSpatialMath.StepCostKm(rows, cy, neighbor.Y, dx, dy);
                var neighborIsCont = IsContinentalPlateDomain((BaseCrustalDomainKind)baseDomains[neighborIndex]);

                var ridgePenalty = Math.Max(attractors.OceanRidge[currentIndex], attractors.OceanRidge[neighborIndex]) * ridgeWeight;
                var marginPenalty = Math.Max(attractors.ActiveMargin[currentIndex], attractors.ActiveMargin[neighborIndex]) * activeMarginWeight;
                var suturePenalty = Math.Max(attractors.SutureBarrier[currentIndex], attractors.SutureBarrier[neighborIndex]) * sutureWeight;

                // Asymmetric passive-margin behavior (Earth-like composite Mixed plates):
                // Continental plates expand smoothly across their own passive margins into adjacent ocean up to
                // mid-ocean ridges (unless blocked by an ActiveMargin trench), whereas oceanic plates pay full
                // transition + mismatch penalties when attempting to invade continental crust.
                double transitionPenalty = 0.0;
                if (currentIsCont != neighborIsCont && marginPenalty <= 0.1)
                {
                    transitionPenalty = seed.IsContinental && !neighborIsCont
                        ? transitionWeight * 0.14
                        : transitionWeight * 1.35;
                }

                double mismatchPenalty = 0.0;
                if (seed.IsContinental != neighborIsCont)
                {
                    mismatchPenalty = seed.IsContinental
                        ? crustMismatchWeight * 0.22
                        : crustMismatchWeight * 1.45;
                }

                var noiseFactor = 1.0;
                if (hasNoise)
                {
                    var localNoise = warpA[neighborIndex] * seed.NoiseCos + warpB[neighborIndex] * seed.NoiseSin;
                    noiseFactor = Math.Max(0.22, 1.0 + localNoise * options.BoundaryNoise * 0.85);
                }

                var multiplier = noiseFactor * (1.0 + ridgePenalty + marginPenalty + suturePenalty + transitionPenalty + mismatchPenalty);
                var nextCost = priority.Cost + stepKm * multiplier;
                if (nextCost >= costs[neighborIndex] - 1e-9)
                    continue;

                costs[neighborIndex] = nextCost;
                plates[neighborIndex] = item.PlateId;
                queue.Enqueue((neighborIndex, item.PlateId), (nextCost, item.PlateId, neighborIndex));
            }
        }

        // Fill any unreachable cells on degenerate masks defensively.
        for (var i = 0; i < length; i++)
        {
            if (plates[i] == 0)
                plates[i] = (short)seeds[0].Id.Value;
        }

        SmoothPlateMap(mask, plates, options.EarthLikeFactor > 0.65 ? 2 : 1);
        return plates;
    }

    private Dictionary<short, PlateKinematics> SolvePlateKinematics(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        short[] plateArray,
        List<short> activePlateIds,
        AttractorFields attractors,
        TectonicPlateGenerationOptions options,
        bool useSpherical,
        int seedSalt)
    {
        var width = mask.Width;
        var height = mask.Height;
        var baseDomains = architecture.BaseDomainSpan;

        var plateArea = new Dictionary<short, double>(activePlateIds.Count);
        var plateContArea = new Dictionary<short, double>(activePlateIds.Count);
        var plateOceanArea = new Dictionary<short, double>(activePlateIds.Count);
        var centroidVecSum = new Dictionary<short, UnitVector3>(activePlateIds.Count);
        var sumSinX = new Dictionary<short, double>(activePlateIds.Count);
        var sumCosX = new Dictionary<short, double>(activePlateIds.Count);
        var sumX = new Dictionary<short, double>(activePlateIds.Count);
        var sumY = new Dictionary<short, double>(activePlateIds.Count);
        var countByPlate = new Dictionary<short, int>(activePlateIds.Count);

        foreach (var id in activePlateIds)
        {
            plateArea[id] = 0.0;
            plateContArea[id] = 0.0;
            plateOceanArea[id] = 0.0;
            centroidVecSum[id] = new UnitVector3(0, 0, 0);
            sumSinX[id] = 0.0;
            sumCosX[id] = 0.0;
            sumX[id] = 0.0;
            sumY[id] = 0.0;
            countByPlate[id] = 0;
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var area = rows[y].AreaKm2;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var id = plateArray[idx];
                plateArea[id] += area;
                countByPlate[id]++;

                var domain = (BaseCrustalDomainKind)baseDomains[idx];
                if (IsContinentalPlateDomain(domain))
                    plateContArea[id] += area;
                else
                    plateOceanArea[id] += area;

                if (useSpherical)
                    centroidVecSum[id] += TectonicSpatialMath.CellToUnitVector(spatialContext, width, height, x, y) * area;

                var angle = 2.0 * Math.PI * (x + 0.5) / width;
                sumSinX[id] += Math.Sin(angle) * area;
                sumCosX[id] += Math.Cos(angle) * area;
                sumX[id] += x * area;
                sumY[id] += y * area;
            }
        }

        var plateStats = new Dictionary<short, PlateKinematicsInit>(activePlateIds.Count);
        foreach (var id in activePlateIds)
        {
            var area = Math.Max(1e-4, plateArea[id]);
            var contRatio = plateContArea[id] / area;
            var oceanRatio = plateOceanArea[id] / area;
            var kind = contRatio >= 0.55
                ? TectonicPlateKind.Continental
                : oceanRatio >= 0.65
                    ? TectonicPlateKind.Oceanic
                    : TectonicPlateKind.Mixed;

            var (minSpeed, maxSpeed) = kind switch
            {
                TectonicPlateKind.Oceanic => (0.78, 1.45),
                TectonicPlateKind.Continental => (0.38, 0.96),
                _ => (0.55, 1.22)
            };

            var meanX = _topology is CylindricalXTopology
                ? (((Math.Atan2(sumSinX[id], sumCosX[id]) / (2.0 * Math.PI) * width) + width) % width)
                : sumX[id] / area;
            var meanY = sumY[id] / area;
            var centroidPoint = ResolveInteriorPlateCentroid(id, meanX, meanY, width, height, plateArray);
            var centroidVec = useSpherical && centroidVecSum[id].LengthSquared > 1e-12
                ? centroidVecSum[id].Normalized()
                : TectonicSpatialMath.CellToUnitVector(spatialContext, width, height, centroidPoint.X, centroidPoint.Y);

            plateStats[id] = new PlateKinematicsInit(area, kind, minSpeed, maxSpeed, centroidPoint, centroidVec);
        }

        // Collect representative boundary constraints per adjacent plate pair.
        var pairSamples = CollectBoundaryKinematicsSamples(
            mask,
            architecture,
            spatialContext,
            rows,
            plateArray,
            attractors,
            useSpherical);

        if (useSpherical)
        {
            return SolveSphericalEulerKinematics(activePlateIds, plateStats, pairSamples, spatialContext, width, height, seedSalt);
        }

        return SolvePlanarKinematics(activePlateIds, plateStats, pairSamples, seedSalt);
    }

    private List<KinematicsBoundaryConstraint> CollectBoundaryKinematicsSamples(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        short[] plateArray,
        AttractorFields attractors,
        bool useSpherical)
    {
        var width = mask.Width;
        var height = mask.Height;

        // Bucket edges by ordered pair (PlateA < PlateB) and downsample deterministically to <= 12 samples per pair.
        var edgesByPair = new Dictionary<(short A, short B), List<(int Ax, int Ay, int Bx, int By, double Nx, double Ny, double TargetSign, double Weight)>>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var plateA = plateArray[idx];
                var pt = new GridPoint(x, y);

                if (_topology!.TryResolve(pt, 1, 0, out var right))
                {
                    var rightIdx = right.Y * width + right.X;
                    var plateB = plateArray[rightIdx];
                    if (plateA != plateB)
                        RecordEdge(x, y, idx, right.X, right.Y, rightIdx, plateA, plateB, 1.0, 0.0);
                }

                if (_topology.TryResolve(pt, 0, 1, out var down))
                {
                    var downIdx = down.Y * width + down.X;
                    var plateB = plateArray[downIdx];
                    if (plateA != plateB)
                        RecordEdge(x, y, idx, down.X, down.Y, downIdx, plateA, plateB, 0.0, 1.0);
                }
            }
        }

        var constraints = new List<KinematicsBoundaryConstraint>();
        foreach (var pair in edgesByPair.Keys.OrderBy(k => k.A).ThenBy(k => k.B))
        {
            var list = edgesByPair[pair];
            var maxSamples = 12;
            var stride = Math.Max(1, list.Count / maxSamples);

            for (var i = 0; i < list.Count; i += stride)
            {
                // Average local window of adjacent edges in the list to smooth staircase normals.
                var windowEnd = Math.Min(list.Count, i + stride);
                var nxSum = 0.0;
                var nySum = 0.0;
                var targetSum = 0.0;
                var weightSum = 0.0;

                for (var j = i; j < windowEnd; j++)
                {
                    nxSum += list[j].Nx;
                    nySum += list[j].Ny;
                    targetSum += list[j].TargetSign * list[j].Weight;
                    weightSum += list[j].Weight;
                }

                var nLen = Math.Sqrt(nxSum * nxSum + nySum * nySum);
                if (nLen <= 1e-6 || weightSum <= 1e-6)
                    continue;

                var rep = list[(i + windowEnd - 1) / 2];
                var mx = rep.Ax + 0.5 * GridTopologyMath.WrappedDeltaX(_topology!, rep.Bx - rep.Ax);
                var my = 0.5 * (rep.Ay + rep.By);
                var nx = nxSum / nLen;
                var ny = nySum / nLen;
                var avgTarget = targetSum / weightSum;
                var sampleWeight = weightSum / (windowEnd - i);

                var sensitivity3D = new UnitVector3(0, 0, 0);
                if (useSpherical)
                {
                    var (lonDeg, latDeg) = TectonicSpatialMath.CellToGeographic(spatialContext, width, height, mx, my);
                    var pos3D = TectonicSpatialMath.GeoToUnitVector(lonDeg, latDeg);
                    var normal3D = TectonicSpatialMath.LocalGridVectorTo3D(lonDeg, latDeg, nx, ny).Normalized();
                    // Scalar triple product: ((wB - wA) × pos) · normal == (wB - wA) · (pos × normal).
                    sensitivity3D = pos3D.Cross(normal3D);
                }

                constraints.Add(new KinematicsBoundaryConstraint(
                    pair.A,
                    pair.B,
                    nx,
                    ny,
                    sensitivity3D,
                    avgTarget,
                    sampleWeight));
            }
        }

        return constraints;

        void RecordEdge(int ax, int ay, int aIdx, int bx, int by, int bIdx, short pA, short pB, double rawNx, double rawNy)
        {
            short low, high;
            double nx, ny;
            if (pA < pB)
            {
                low = pA;
                high = pB;
                nx = rawNx;
                ny = rawNy;
            }
            else
            {
                low = pB;
                high = pA;
                nx = -rawNx;
                ny = -rawNy;
            }

            var domA = architecture.GetBaseDomain(ax, ay);
            var domB = architecture.GetBaseDomain(bx, by);
            var contA = IsContinentalPlateDomain(domA);
            var contB = IsContinentalPlateDomain(domB);
            var ridgeScore = Math.Max(attractors.OceanRidge[aIdx], attractors.OceanRidge[bIdx]);
            var marginScore = Math.Max(attractors.ActiveMargin[aIdx], attractors.ActiveMargin[bIdx]);
            var sutureScore = Math.Max(attractors.SutureBarrier[aIdx], attractors.SutureBarrier[bIdx]);

            double targetSign;
            double weight;
            if (!contA && !contB && ridgeScore >= 0.22)
            {
                // Oceanic medial axis -> prefer Mid-Ocean Ridge divergence.
                targetSign = 1.0;
                weight = 1.6 + ridgeScore * 1.5;
            }
            else if (marginScore >= 0.35 && (contA != contB || domA == BaseCrustalDomainKind.ContinentalSlope || domB == BaseCrustalDomainKind.ContinentalSlope))
            {
                // Selected active continental margin -> prefer subduction convergence.
                targetSign = -1.0;
                weight = 1.7 + marginScore * 1.1;
            }
            else if (contA && contB && sutureScore >= 0.35)
            {
                var preferRift = attractors.SuturePrefersRift[aIdx] || attractors.SuturePrefersRift[bIdx];
                targetSign = preferRift ? 1.0 : -1.0;
                weight = 1.15;
            }
            else
            {
                targetSign = 0.0;
                weight = 0.15;
            }

            var key = (low, high);
            if (!edgesByPair.TryGetValue(key, out var list))
            {
                list = [];
                edgesByPair[key] = list;
            }

            list.Add((ax, ay, bx, by, nx, ny, targetSign, weight));
        }
    }

    private Dictionary<short, PlateKinematics> SolveSphericalEulerKinematics(
        List<short> activePlateIds,
        Dictionary<short, PlateKinematicsInit> plateStats,
        List<KinematicsBoundaryConstraint> constraints,
        MapSpatialContext? spatialContext,
        int width,
        int height,
        int seedSalt)
    {
        var omegas = new Dictionary<short, UnitVector3>(activePlateIds.Count);
        var incident = activePlateIds.ToDictionary(id => id, _ => new List<KinematicsBoundaryConstraint>());
        foreach (var c in constraints)
        {
            if (incident.TryGetValue(c.PlateA, out var listA))
                listA.Add(c);
            if (incident.TryGetValue(c.PlateB, out var listB))
                listB.Add(c);
        }

        var totalArea = Math.Max(1e-4, activePlateIds.Sum(id => plateStats[id].AreaKm2));

        // Deterministic initial Euler poles distributed uniformly on the sphere.
        foreach (var id in activePlateIds)
        {
            var stats = plateStats[id];
            var u1 = TectonicNoise.Hash01(id, seedSalt + 11, 307);
            var u2 = TectonicNoise.Hash01(id, seedSalt + 29, 311);
            var u3 = TectonicNoise.Hash01(id, seedSalt + 43, 313);
            var z = 2.0 * u1 - 1.0;
            var r = Math.Sqrt(Math.Max(0.0, 1.0 - z * z));
            var phi = 2.0 * Math.PI * u2;
            var axis = new UnitVector3(r * Math.Cos(phi), r * Math.Sin(phi), z).Normalized();

            // Avoid Euler poles sitting right on top of the plate centroid (causes pure spinning with near-zero drift).
            if (Math.Abs(axis.Dot(stats.CentroidVector)) > 0.84)
            {
                var fallback = Math.Abs(stats.CentroidVector.Z) < 0.8
                    ? new UnitVector3(0, 0, 1)
                    : new UnitVector3(1, 0, 0);
                axis = stats.CentroidVector.Cross(fallback).Normalized();
            }

            var targetSpeed = stats.MinSpeed + u3 * (stats.MaxSpeed - stats.MinSpeed);
            omegas[id] = ClampOmegaToSpeed(axis * targetSpeed, stats.CentroidVector, stats.MinSpeed, stats.MaxSpeed);
        }

        // Coordinate descent optimizing MOR divergence, active-margin convergence, and net-rotation balance.
        if (activePlateIds.Count >= 2 && constraints.Count > 0)
        {
            ReadOnlySpan<double> blendWeights = [0.30, 0.60, 0.90, 1.0];
            for (var sweep = 0; sweep < 6; sweep++)
            {
                foreach (var id in activePlateIds)
                {
                    var stats = plateStats[id];
                    var plateConstraints = incident[id];
                    if (plateConstraints.Count == 0)
                        continue;

                    var otherNetOmega = ComputeAreaWeightedNetOmega(activePlateIds, plateStats, omegas, totalArea, excludeId: id);
                    var current = omegas[id];
                    var bestOmega = current;
                    var bestScore = EvaluateSphericalPlateScore(id, current, plateConstraints, omegas, otherNetOmega, stats.AreaKm2 / totalArea);

                    // Analytical gradient from linear triple-product boundary targets minus net-rotation penalty.
                    var grad = new UnitVector3(0, 0, 0);
                    foreach (var c in plateConstraints)
                    {
                        if (Math.Abs(c.TargetSign) <= 1e-6)
                            continue;

                        var signForPlate = c.PlateB == id ? 1.0 : -1.0;
                        grad += c.Sensitivity3D * (signForPlate * c.TargetSign * c.Weight);
                    }

                    grad -= otherNetOmega * 1.4;

                    TryCandidate(-current);
                    if (grad.LengthSquared > 1e-10)
                    {
                        var gradDir = grad.Normalized();
                        var midSpeed = 0.5 * (stats.MinSpeed + stats.MaxSpeed);
                        var gradOmega = ClampOmegaToSpeed(gradDir * midSpeed, stats.CentroidVector, stats.MinSpeed, stats.MaxSpeed);
                        foreach (var alpha in blendWeights)
                        {
                            var blended = current * (1.0 - alpha) + gradOmega * alpha;
                            TryCandidate(blended);
                        }
                    }

                    omegas[id] = bestOmega;

                    void TryCandidate(UnitVector3 rawCandidate)
                    {
                        var clamped = ClampOmegaToSpeed(rawCandidate, stats.CentroidVector, stats.MinSpeed, stats.MaxSpeed);
                        var score = EvaluateSphericalPlateScore(id, clamped, plateConstraints, omegas, otherNetOmega, stats.AreaKm2 / totalArea);
                        if (score > bestScore + 1e-6)
                        {
                            bestScore = score;
                            bestOmega = clamped;
                        }
                    }
                }
            }

            // Gentle net lithosphere rotation balancing pass so there is no global super-rotation.
            var netOmega = ComputeAreaWeightedNetOmega(activePlateIds, plateStats, omegas, totalArea, excludeId: null);
            foreach (var id in activePlateIds)
            {
                var stats = plateStats[id];
                var adjusted = omegas[id] - netOmega * 0.72;
                omegas[id] = ClampOmegaToSpeed(adjusted, stats.CentroidVector, stats.MinSpeed * 0.85, stats.MaxSpeed);
            }
        }

        var result = new Dictionary<short, PlateKinematics>(activePlateIds.Count);
        foreach (var id in activePlateIds)
        {
            var stats = plateStats[id];
            var pole = TectonicSpatialMath.ToEulerPole(omegas[id]);
            var (lonDeg, latDeg) = TectonicSpatialMath.CellToGeographic(spatialContext, width, height, stats.CentroidPoint.X, stats.CentroidPoint.Y);
            var motion = TectonicSpatialMath.EvaluateEulerVelocity(pole, lonDeg, latDeg);
            result[id] = new PlateKinematics(motion, pole);
        }

        return result;
    }

    private static double EvaluateSphericalPlateScore(
        short plateId,
        UnitVector3 candidateOmega,
        List<KinematicsBoundaryConstraint> constraints,
        Dictionary<short, UnitVector3> allOmegas,
        UnitVector3 otherNetOmega,
        double areaFraction)
    {
        var score = 0.0;
        foreach (var c in constraints)
        {
            var wA = c.PlateA == plateId ? candidateOmega : allOmegas[c.PlateA];
            var wB = c.PlateB == plateId ? candidateOmega : allOmegas[c.PlateB];
            var vNormal = (wB - wA).Dot(c.Sensitivity3D);

            if (Math.Abs(c.TargetSign) > 1e-6)
            {
                score += c.Weight * Math.Tanh((vNormal * c.TargetSign) / 0.65);
            }
            else
            {
                // Mild preference for active non-stagnant relative motion on neutral boundaries.
                var relMag = (wB - wA).Length;
                score += c.Weight * 0.35 * Math.Min(1.0, relMag / 0.6);
            }
        }

        var totalNet = otherNetOmega + candidateOmega * areaFraction;
        score -= 1.8 * totalNet.LengthSquared;
        return score;
    }

    private static UnitVector3 ComputeAreaWeightedNetOmega(
        List<short> activePlateIds,
        Dictionary<short, PlateKinematicsInit> plateStats,
        Dictionary<short, UnitVector3> omegas,
        double totalArea,
        short? excludeId)
    {
        var sum = new UnitVector3(0, 0, 0);
        foreach (var id in activePlateIds)
        {
            if (excludeId.HasValue && id == excludeId.Value)
                continue;

            sum += omegas[id] * (plateStats[id].AreaKm2 / totalArea);
        }

        return sum;
    }

    private static UnitVector3 ClampOmegaToSpeed(UnitVector3 omega, UnitVector3 centroidVec, double minSpeed, double maxSpeed)
    {
        var tangent = omega.Cross(centroidVec);
        var speed = tangent.Length;
        if (speed <= 1e-6)
        {
            var fallback = Math.Abs(centroidVec.Z) < 0.8
                ? new UnitVector3(0, 0, 1)
                : new UnitVector3(1, 0, 0);
            omega = centroidVec.Cross(fallback).Normalized() * minSpeed;
            speed = omega.Cross(centroidVec).Length;
        }

        var targetSpeed = Math.Clamp(speed, minSpeed, maxSpeed);
        var scaled = omega * (targetSpeed / Math.Max(1e-6, speed));

        // Cap total angular magnitude so the Euler pole doesn't collapse right onto the centroid.
        var maxOmegaMag = maxSpeed * 2.1;
        var mag = scaled.Length;
        if (mag > maxOmegaMag)
        {
            // Project out part of the spin component parallel to centroidVec while preserving tangential translation.
            var spin = scaled.Dot(centroidVec);
            var perp = scaled - centroidVec * spin;
            var maxSpin = Math.Sqrt(Math.Max(0.0, maxOmegaMag * maxOmegaMag - perp.LengthSquared));
            scaled = perp + centroidVec * Math.Clamp(spin, -maxSpin, maxSpin);
        }

        return scaled;
    }

    private static Dictionary<short, PlateKinematics> SolvePlanarKinematics(
        List<short> activePlateIds,
        Dictionary<short, PlateKinematicsInit> plateStats,
        List<KinematicsBoundaryConstraint> constraints,
        int seedSalt)
    {
        var velocities = new Dictionary<short, GridVector>(activePlateIds.Count);
        var incident = activePlateIds.ToDictionary(id => id, _ => new List<KinematicsBoundaryConstraint>());
        foreach (var c in constraints)
        {
            if (incident.TryGetValue(c.PlateA, out var listA))
                listA.Add(c);
            if (incident.TryGetValue(c.PlateB, out var listB))
                listB.Add(c);
        }

        var totalArea = Math.Max(1e-4, activePlateIds.Sum(id => plateStats[id].AreaKm2));

        foreach (var id in activePlateIds)
        {
            var stats = plateStats[id];
            var angle = TectonicNoise.Hash01(id, seedSalt + 17, 353) * Math.PI * 2.0;
            var speed = stats.MinSpeed + TectonicNoise.Hash01(id, seedSalt + 31, 359) * (stats.MaxSpeed - stats.MinSpeed);
            velocities[id] = new GridVector(Math.Cos(angle) * speed, Math.Sin(angle) * speed);
        }

        if (activePlateIds.Count >= 2 && constraints.Count > 0)
        {
            ReadOnlySpan<double> blendWeights = [0.30, 0.60, 0.90, 1.0];
            for (var sweep = 0; sweep < 6; sweep++)
            {
                foreach (var id in activePlateIds)
                {
                    var stats = plateStats[id];
                    var plateConstraints = incident[id];
                    if (plateConstraints.Count == 0)
                        continue;

                    var otherMean = ComputeAreaWeightedPlanarVelocity(activePlateIds, plateStats, velocities, totalArea, excludeId: id);
                    var current = velocities[id];
                    var bestVel = current;
                    var bestScore = EvaluatePlanarPlateScore(id, current, plateConstraints, velocities, otherMean, stats.AreaKm2 / totalArea);

                    var gx = 0.0;
                    var gy = 0.0;
                    foreach (var c in plateConstraints)
                    {
                        if (Math.Abs(c.TargetSign) <= 1e-6)
                            continue;

                        var signForPlate = c.PlateB == id ? 1.0 : -1.0;
                        var factor = signForPlate * c.TargetSign * c.Weight;
                        gx += c.NormalX * factor;
                        gy += c.NormalY * factor;
                    }

                    gx -= otherMean.X * 1.4;
                    gy -= otherMean.Y * 1.4;

                    TryCandidate(new GridVector(-current.X, -current.Y));
                    var gLen = Math.Sqrt(gx * gx + gy * gy);
                    if (gLen > 1e-6)
                    {
                        var midSpeed = 0.5 * (stats.MinSpeed + stats.MaxSpeed);
                        var gradVel = new GridVector(gx / gLen * midSpeed, gy / gLen * midSpeed);
                        foreach (var alpha in blendWeights)
                        {
                            var blended = new GridVector(
                                current.X * (1.0 - alpha) + gradVel.X * alpha,
                                current.Y * (1.0 - alpha) + gradVel.Y * alpha);
                            TryCandidate(blended);
                        }
                    }

                    velocities[id] = bestVel;

                    void TryCandidate(GridVector raw)
                    {
                        var clamped = ClampPlanarSpeed(raw, stats.MinSpeed, stats.MaxSpeed);
                        var score = EvaluatePlanarPlateScore(id, clamped, plateConstraints, velocities, otherMean, stats.AreaKm2 / totalArea);
                        if (score > bestScore + 1e-6)
                        {
                            bestScore = score;
                            bestVel = clamped;
                        }
                    }
                }
            }

            var meanVel = ComputeAreaWeightedPlanarVelocity(activePlateIds, plateStats, velocities, totalArea, excludeId: null);
            foreach (var id in activePlateIds)
            {
                var stats = plateStats[id];
                var adjusted = new GridVector(velocities[id].X - meanVel.X * 0.72, velocities[id].Y - meanVel.Y * 0.72);
                velocities[id] = ClampPlanarSpeed(adjusted, stats.MinSpeed * 0.85, stats.MaxSpeed);
            }
        }

        return activePlateIds.ToDictionary(id => id, id => new PlateKinematics(velocities[id], null));
    }

    private static double EvaluatePlanarPlateScore(
        short plateId,
        GridVector candidateVel,
        List<KinematicsBoundaryConstraint> constraints,
        Dictionary<short, GridVector> allVelocities,
        GridVector otherMean,
        double areaFraction)
    {
        var score = 0.0;
        foreach (var c in constraints)
        {
            var vA = c.PlateA == plateId ? candidateVel : allVelocities[c.PlateA];
            var vB = c.PlateB == plateId ? candidateVel : allVelocities[c.PlateB];
            var dvx = vB.X - vA.X;
            var dvy = vB.Y - vA.Y;
            var vNormal = dvx * c.NormalX + dvy * c.NormalY;

            if (Math.Abs(c.TargetSign) > 1e-6)
            {
                score += c.Weight * Math.Tanh((vNormal * c.TargetSign) / 0.65);
            }
            else
            {
                var relMag = Math.Sqrt(dvx * dvx + dvy * dvy);
                score += c.Weight * 0.35 * Math.Min(1.0, relMag / 0.6);
            }
        }

        var meanX = otherMean.X + candidateVel.X * areaFraction;
        var meanY = otherMean.Y + candidateVel.Y * areaFraction;
        score -= 1.8 * (meanX * meanX + meanY * meanY);
        return score;
    }

    private static GridVector ComputeAreaWeightedPlanarVelocity(
        List<short> activePlateIds,
        Dictionary<short, PlateKinematicsInit> plateStats,
        Dictionary<short, GridVector> velocities,
        double totalArea,
        short? excludeId)
    {
        var sx = 0.0;
        var sy = 0.0;
        foreach (var id in activePlateIds)
        {
            if (excludeId.HasValue && id == excludeId.Value)
                continue;

            var w = plateStats[id].AreaKm2 / totalArea;
            sx += velocities[id].X * w;
            sy += velocities[id].Y * w;
        }

        return new GridVector(sx, sy);
    }

    private static GridVector ClampPlanarSpeed(GridVector vector, double minSpeed, double maxSpeed)
    {
        var len = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y);
        if (len <= 1e-6)
            return new GridVector(minSpeed, 0.0);

        var clamped = Math.Clamp(len, minSpeed, maxSpeed);
        return new GridVector(vector.X / len * clamped, vector.Y / len * clamped);
    }

    private List<PlateSeed> PlacePostKinematicsMicroplates(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        short[] plateArray,
        Dictionary<short, PlateKinematics> kinematics,
        TectonicPlateGenerationOptions options,
        double totalAreaKm2,
        double meanCellKm,
        int firstMicroId,
        int microplateCount,
        bool useSpherical,
        int seedSalt)
    {
        if (microplateCount <= 0 || options.MaxMicroplateAreaRatio <= 0 || kinematics.Count < 2)
            return [];

        var width = mask.Width;
        var height = mask.Height;
        var mapAreaCells = width * height;
        var minArea = Math.Max(12, (int)Math.Round(mapAreaCells * options.MinMicroplateAreaRatio));
        var maxArea = Math.Max(minArea, (int)Math.Round(mapAreaCells * options.MaxMicroplateAreaRatio));
        if (minArea >= mapAreaCells / 4)
            return [];

        var candidates = new List<MicroplateCandidate>();
        var distinctNeighbors = new List<short>(8);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var plateA = plateArray[idx];
                var pt = new GridPoint(x, y);

                distinctNeighbors.Clear();
                distinctNeighbors.Add(plateA);

                var bestConvergence = 0.0;
                var bestTangent = new GridVector(1, 0);
                short partnerPlate = 0;

                foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                {
                    if (!_topology!.TryResolve(pt, dx, dy, out var neighbor))
                        continue;

                    var plateB = plateArray[neighbor.Y * width + neighbor.X];
                    if (plateB == plateA)
                        continue;

                    if (!distinctNeighbors.Contains(plateB))
                        distinctNeighbors.Add(plateB);

                    if (!kinematics.TryGetValue(plateA, out var kinA) || !kinematics.TryGetValue(plateB, out var kinB))
                        continue;

                    var vA = EvaluateKinematics(kinA, spatialContext, width, height, x + 0.5 * dx, y + 0.5 * dy, useSpherical);
                    var vB = EvaluateKinematics(kinB, spatialContext, width, height, x + 0.5 * dx, y + 0.5 * dy, useSpherical);
                    var vNormal = (vB.X - vA.X) * dx + (vB.Y - vA.Y) * dy;
                    var convergence = Math.Max(0.0, -vNormal);
                    if (convergence > bestConvergence)
                    {
                        bestConvergence = convergence;
                        bestTangent = Normalize(new GridVector(-dy, dx));
                        partnerPlate = plateB;
                    }
                }

                // Also check diagonal neighbors for triple-junction detection.
                foreach (var neighbor in _topology!.GetNeighbors8(pt))
                {
                    var nPlate = plateArray[neighbor.Y * width + neighbor.X];
                    if (!distinctNeighbors.Contains(nPlate))
                        distinctNeighbors.Add(nPlate);
                }

                var isTripleJunction = distinctNeighbors.Count >= 3;
                var isStrongConvergence = bestConvergence >= 0.35;
                if (!isTripleJunction && !isStrongConvergence)
                    continue;

                var domain = architecture.GetBaseDomain(x, y);
                // Avoid placing microplates directly in the core of ancient cratons.
                if (domain == BaseCrustalDomainKind.Craton)
                    continue;

                var priority = (isTripleJunction ? 1.45 : 0.0)
                    + bestConvergence * 0.95
                    + (domain is BaseCrustalDomainKind.ContinentalSlope or BaseCrustalDomainKind.ContinentalShelf ? 0.35 : 0.0)
                    + TectonicNoise.Hash01(x, y, seedSalt + 1201) * 0.15;

                var hostPartner = partnerPlate != 0
                    ? partnerPlate
                    : distinctNeighbors.FirstOrDefault(p => p != plateA);
                candidates.Add(new MicroplateCandidate(pt, bestTangent, plateA, hostPartner, isTripleJunction, priority));
            }
        }

        if (candidates.Count == 0)
            return [];

        var orderedCandidates = candidates
            .OrderByDescending(c => c.Priority)
            .ThenBy(c => c.Center.Y)
            .ThenBy(c => c.Center.X)
            .ToArray();

        var minSpacingKm = Math.Max(meanCellKm * 10.0, Math.Sqrt(totalAreaKm2 / Math.Max(2, kinematics.Count)) * 0.42);
        var placed = new List<PlateSeed>(microplateCount);

        foreach (var candidate in orderedCandidates)
        {
            if (placed.Count >= microplateCount)
                break;

            var tooClose = false;
            foreach (var existing in placed)
            {
                if (TectonicSpatialMath.PhysicalDistanceKm(spatialContext, _topology!, rows, width, height, existing.Point, candidate.Center) < minSpacingKm)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
                continue;

            var microId = (short)(firstMicroId + placed.Count);
            var areaFraction = (candidate.IsTripleJunction ? 0.45 : 0.55) + TectonicNoise.Hash01(candidate.Center.X, candidate.Center.Y, seedSalt + microId * 17) * 0.35;
            var targetArea = Math.Clamp((int)Math.Round(maxArea * areaFraction), minArea, maxArea);
            var aspect = Math.Max(1.1, 1.55 + TectonicNoise.Hash01(candidate.Center.X, candidate.Center.Y, seedSalt + microId * 31) * 1.45);
            var carved = CarveMicroplate(mask, architecture, spatialContext, rows, plateArray, candidate.Center, candidate.Axis, targetArea, aspect, meanCellKm, seedSalt + microId * 43);

            if (carved.Count < minArea)
                continue;

            foreach (var cell in carved)
                plateArray[cell.Y * width + cell.X] = microId;

            var isCont = IsContinentalPlateDomain(architecture.GetBaseDomain(candidate.Center));
            var microSeed = CreateSeed(microId, candidate.Center, isCont, isMicroplate: true, seedSalt);
            placed.Add(microSeed);

            // Derive coherent perturbed microplate kinematics from its host junction plates.
            kinematics[microId] = BuildMicroplateKinematics(
                candidate,
                kinematics,
                spatialContext,
                width,
                height,
                useSpherical,
                microId,
                seedSalt);
        }

        return placed;
    }

    private List<GridPoint> CarveMicroplate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        short[] plateArray,
        GridPoint center,
        GridVector axis,
        int targetArea,
        double aspect,
        double meanCellKm,
        int salt)
    {
        var width = mask.Width;
        var height = mask.Height;
        var safeAspect = Math.Max(1.1, aspect);
        var targetAreaKm2 = targetArea * rows[center.Y].AreaKm2;
        var minorKm = Math.Max(meanCellKm * 1.2, Math.Sqrt(targetAreaKm2 / (Math.PI * safeAspect)));
        var majorKm = minorKm * safeAspect;
        var maxRadiusKm = majorKm * 2.1;
        var warpWavelengthKm = Math.Max(meanCellKm * 3.5, minorKm * 1.4);
        var normAxis = Normalize(axis);
        var normal = new GridVector(-normAxis.Y, normAxis.X);
        var centerIsCont = IsContinentalPlateDomain(architecture.GetBaseDomain(center));
        var centerHostPlate = plateArray[center.Y * width + center.X];

        var selected = new List<GridPoint>(targetArea);
        var selectedSet = new HashSet<GridPoint>();
        var queued = new HashSet<GridPoint> { center };
        var queue = new PriorityQueue<GridPoint, double>();
        queue.Enqueue(center, 0.0);

        while (queue.Count > 0 && selected.Count < targetArea)
        {
            var current = queue.Dequeue();
            if (!selectedSet.Add(current))
                continue;

            var score = ScoreCell(current);
            if (score > 1.55 && selected.Count >= targetArea * 0.35)
            {
                selectedSet.Remove(current);
                continue;
            }

            selected.Add(current);

            foreach (var neighbor in _topology!.GetNeighbors4(current))
            {
                if (!queued.Add(neighbor))
                    continue;
                if (architecture.GetBaseDomain(neighbor) == BaseCrustalDomainKind.Craton)
                    continue;

                var dxKm = GridTopologyMath.WrappedDeltaX(_topology, neighbor.X - center.X) * rows[neighbor.Y].StepXKm;
                var dyKm = (neighbor.Y - center.Y) * rows[neighbor.Y].StepYKm;
                if (dxKm * dxKm + dyKm * dyKm > maxRadiusKm * maxRadiusKm)
                    continue;

                queue.Enqueue(neighbor, ScoreCell(neighbor));
            }
        }

        return selected;

        double ScoreCell(GridPoint pt)
        {
            var dxKm = GridTopologyMath.WrappedDeltaX(_topology!, pt.X - center.X) * rows[pt.Y].StepXKm;
            var dyKm = (pt.Y - center.Y) * rows[pt.Y].StepYKm;
            var along = Math.Abs(dxKm * normAxis.X + dyKm * normAxis.Y) / majorKm;
            var across = Math.Abs(dxKm * normal.X + dyKm * normal.Y) / minorKm;
            var warp = (TectonicNoise.SamplePhysicalField(spatialContext, _topology!, rows, width, height, pt.X, pt.Y, warpWavelengthKm, salt, octaves: 2) - 0.5) * 0.52;
            // Respect crustal coherence and host-plate wedges so microplates follow existing trenches/margins
            // rather than punching symmetric oval blisters across coastlines.
            var ptIsCont = IsContinentalPlateDomain(architecture.GetBaseDomain(pt));
            var crustPenalty = ptIsCont != centerIsCont ? 0.90 : 0.0;
            var crossPlatePenalty = plateArray[pt.Y * width + pt.X] != centerHostPlate ? 0.42 : 0.0;
            return along * along + across * across + warp + crustPenalty + crossPlatePenalty;
        }
    }

    private static PlateKinematics BuildMicroplateKinematics(
        MicroplateCandidate candidate,
        Dictionary<short, PlateKinematics> kinematics,
        MapSpatialContext? spatialContext,
        int width,
        int height,
        bool useSpherical,
        short microId,
        int seedSalt)
    {
        var kinA = kinematics[candidate.HostPlateA];
        var kinB = kinematics.TryGetValue(candidate.HostPlateB, out var other) ? other : kinA;
        var blend = 0.35 + TectonicNoise.Hash01(candidate.Center.X, microId, seedSalt + 1409) * 0.3;
        var rotAngle = (TectonicNoise.Hash01(microId, candidate.Center.Y, seedSalt + 1423) - 0.5) * 1.1;

        if (useSpherical && kinA.EulerPole is { } poleA && kinB.EulerPole is { } poleB)
        {
            var wA = TectonicSpatialMath.ToAngularVector(poleA);
            var wB = TectonicSpatialMath.ToAngularVector(poleB);
            var wMid = wA * (1.0 - blend) + wB * blend;
            var centerVec = TectonicSpatialMath.CellToUnitVector(spatialContext, width, height, candidate.Center.X, candidate.Center.Y);
            // Add local rotational component around the microplate center (microplate spin inside shear/subduction zone).
            var wMicro = wMid + centerVec * (rotAngle * 0.65);
            wMicro = ClampOmegaToSpeed(wMicro, centerVec, 0.55, 1.55);
            var pole = TectonicSpatialMath.ToEulerPole(wMicro);
            var (lonDeg, latDeg) = TectonicSpatialMath.CellToGeographic(spatialContext, width, height, candidate.Center.X, candidate.Center.Y);
            var motion = TectonicSpatialMath.EvaluateEulerVelocity(pole, lonDeg, latDeg);
            return new PlateKinematics(motion, pole);
        }

        var vx = kinA.Motion.X * (1.0 - blend) + kinB.Motion.X * blend;
        var vy = kinA.Motion.Y * (1.0 - blend) + kinB.Motion.Y * blend;
        var cos = Math.Cos(rotAngle);
        var sin = Math.Sin(rotAngle);
        var rotated = ClampPlanarSpeed(new GridVector(vx * cos - vy * sin, vx * sin + vy * cos), 0.55, 1.55);
        return new PlateKinematics(rotated, null);
    }

    private static GridVector EvaluateKinematics(
        PlateKinematics kin,
        MapSpatialContext? spatialContext,
        int width,
        int height,
        double x,
        double y,
        bool useSpherical)
    {
        if (useSpherical && kin.EulerPole is { } pole)
        {
            var (lonDeg, latDeg) = TectonicSpatialMath.CellToGeographic(spatialContext, width, height, x, y);
            return TectonicSpatialMath.EvaluateEulerVelocity(pole, lonDeg, latDeg);
        }

        return kin.Motion;
    }

    private void ValidateAndFixPlateDomains(
        MapMask mask,
        short[] plateArray,
        IReadOnlyList<PlateSeed> microSeeds,
        TectonicPlateGenerationOptions options)
    {
        var microplateIds = microSeeds.Select(s => (short)s.Id.Value).ToHashSet();
        var mapArea = mask.Width * mask.Height;
        var minPlateSize = Math.Max(options.MinPlateSize, (int)Math.Ceiling(mapArea * options.MinPlateSizeRatio));
        var minMicroplateSize = Math.Max(12, (int)Math.Round(mapArea * options.MinMicroplateAreaRatio));
        var maxMicroplateSize = Math.Max(minMicroplateSize, (int)Math.Round(mapArea * options.MaxMicroplateAreaRatio));

        for (var cycle = 0; cycle < Math.Max(1, options.MaxValidationCycles); cycle++)
        {
            var changed = false;
            var activeIds = CollectActivePlateIds(plateArray);
            if (activeIds.Count <= 1)
                break;

            foreach (var plateId in activeIds)
            {
                var fragments = FindFragments(mask, plateArray, plateId);
                if (fragments.Count == 0)
                    continue;

                var totalSize = fragments.Sum(f => f.Count);
                var isMicro = microplateIds.Contains(plateId);
                var minimumSize = isMicro ? minMicroplateSize : minPlateSize;
                var neighborCount = CountNeighborPlates(mask, plateArray, plateId);

                if (isMicro && neighborCount <= 1)
                {
                    foreach (var fragment in fragments)
                        changed |= ReassignPixels(mask, plateArray, fragment, plateId);
                    continue;
                }

                if (!isMicro && totalSize < maxMicroplateSize && neighborCount <= 3 && activeIds.Count > 2)
                {
                    foreach (var fragment in fragments)
                        changed |= ReassignPixels(mask, plateArray, fragment, plateId);
                    continue;
                }

                if (totalSize < minimumSize && activeIds.Count > 1)
                {
                    foreach (var fragment in fragments)
                        changed |= ReassignPixels(mask, plateArray, fragment, plateId);
                    continue;
                }

                if (fragments.Count <= 1)
                    continue;

                var largest = fragments
                    .OrderByDescending(f => f.Count)
                    .ThenBy(f => f[0])
                    .First();
                foreach (var fragment in fragments)
                {
                    if (ReferenceEquals(fragment, largest))
                        continue;

                    changed |= ReassignPixels(mask, plateArray, fragment, plateId);
                }
            }

            if (!changed)
                break;
        }
    }

    private IReadOnlyList<PlateDomain> BuildDomains(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        CellMetricRow[] rows,
        short[] plateArray,
        IReadOnlyList<PlateSeed> majorSeeds,
        IReadOnlyList<PlateSeed> microSeeds,
        Dictionary<short, PlateKinematics> kinematics,
        TectonicPlateGenerationOptions options,
        bool useSpherical,
        int seedSalt)
    {
        var width = mask.Width;
        var height = mask.Height;
        var baseDomains = architecture.BaseDomainSpan;
        var distLand = architecture.DistanceToLandKmSpan;
        var medial = architecture.OceanMedialAxisScoreSpan;

        var seedById = majorSeeds.Concat(microSeeds).ToDictionary(s => (short)s.Id.Value);
        var activeIds = CollectActivePlateIds(plateArray);
        var pointCounts = activeIds.ToDictionary(id => id, _ => 0);
        var areaById = activeIds.ToDictionary(id => id, _ => 0.0);
        var continentalArea = activeIds.ToDictionary(id => id, _ => 0.0);
        var oceanicArea = activeIds.ToDictionary(id => id, _ => 0.0);
        var oceanicAgeSum = activeIds.ToDictionary(id => id, _ => 0.0);
        var oceanicAgeWeight = activeIds.ToDictionary(id => id, _ => 0.0);
        var sumSinX = activeIds.ToDictionary(id => id, _ => 0.0);
        var sumCosX = activeIds.ToDictionary(id => id, _ => 0.0);
        var sumX = activeIds.ToDictionary(id => id, _ => 0.0);
        var sumY = activeIds.ToDictionary(id => id, _ => 0.0);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var area = rows[y].AreaKm2;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var id = plateArray[idx];
                var domain = (BaseCrustalDomainKind)baseDomains[idx];
                pointCounts[id]++;
                areaById[id] += area;

                if (IsContinentalPlateDomain(domain))
                {
                    continentalArea[id] += area;
                }
                else
                {
                    oceanicArea[id] += area;
                    // Preliminary oceanic age proxy from medial-axis prominence and distance from ocean ridge.
                    var estimatedAge = Math.Clamp((1.0 - medial[idx]) * 110.0 + Math.Min(90.0, distLand[idx] * 0.02), 5.0, 200.0);
                    oceanicAgeSum[id] += estimatedAge * area;
                    oceanicAgeWeight[id] += area;
                }

                var angle = 2.0 * Math.PI * (x + 0.5) / width;
                sumSinX[id] += Math.Sin(angle) * area;
                sumCosX[id] += Math.Cos(angle) * area;
                sumX[id] += x * area;
                sumY[id] += y * area;
            }
        }

        var domains = new List<PlateDomain>(activeIds.Count);
        foreach (var id in activeIds)
        {
            var count = pointCounts[id];
            if (count == 0)
                continue;

            var totalArea = Math.Max(1e-4, areaById[id]);
            var contRatio = continentalArea[id] / totalArea;
            var oceanRatio = oceanicArea[id] / totalArea;
            var kind = contRatio >= 0.55
                ? TectonicPlateKind.Continental
                : oceanRatio >= 0.65
                    ? TectonicPlateKind.Oceanic
                    : TectonicPlateKind.Mixed;

            var meanOceanicAge = oceanicAgeWeight[id] <= 1e-6
                ? (double?)null
                : Math.Round(oceanicAgeSum[id] / oceanicAgeWeight[id], 2);

            var density = kind switch
            {
                TectonicPlateKind.Oceanic => 1.02 + TectonicNoise.Hash01(id, seedSalt + 1511, 17) * 0.18 + (meanOceanicAge ?? 80.0) / 1000.0,
                TectonicPlateKind.Continental => 0.66 + TectonicNoise.Hash01(id, seedSalt + 1511, 19) * 0.14,
                _ => 0.80 + TectonicNoise.Hash01(id, seedSalt + 1511, 23) * 0.18
            };
            var thickness = kind switch
            {
                TectonicPlateKind.Oceanic => 0.45 + TectonicNoise.Hash01(id, seedSalt + 1531, 29) * 0.25,
                TectonicPlateKind.Continental => 0.88 + TectonicNoise.Hash01(id, seedSalt + 1531, 31) * 0.32,
                _ => 0.65 + TectonicNoise.Hash01(id, seedSalt + 1531, 37) * 0.32
            };

            var meanX = _topology is CylindricalXTopology
                ? (((Math.Atan2(sumSinX[id], sumCosX[id]) / (2.0 * Math.PI) * width) + width) % width)
                : sumX[id] / totalArea;
            var meanY = sumY[id] / totalArea;
            var centroid = ResolveInteriorPlateCentroid(id, meanX, meanY, width, height, plateArray);

            var kin = kinematics.TryGetValue(id, out var foundKin)
                ? foundKin
                : new PlateKinematics(new GridVector(0.5, 0.0), null);
            var motionAtCentroid = EvaluateKinematics(kin, spatialContext, width, height, centroid.X, centroid.Y, useSpherical);
            var seed = seedById[id];

            domains.Add(new PlateDomain(
                new TectonicPlateId(id),
                kind,
                count,
                centroid,
                motionAtCentroid,
                seed.BaseActivity * options.Activity,
                density,
                thickness,
                meanOceanicAge,
                seed.IsMicroplate,
                kin.EulerPole));
        }

        return domains;
    }

    private int CountNeighborPlates(MapMask mask, short[] plateArray, short plateId)
    {
        var neighbors = new HashSet<short>();
        var width = mask.Width;
        var height = mask.Height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (plateArray[row + x] != plateId)
                    continue;

                foreach (var neighbor in _topology!.GetNeighbors4(new GridPoint(x, y)))
                {
                    var nPlate = plateArray[neighbor.Y * width + neighbor.X];
                    if (nPlate != plateId)
                        neighbors.Add(nPlate);
                }
            }
        }

        return neighbors.Count;
    }

    private List<List<int>> FindFragments(MapMask mask, short[] plateArray, short plateId)
    {
        var visited = new bool[plateArray.Length];
        var fragments = new List<List<int>>();
        var queue = new Queue<int>();
        var width = mask.Width;

        for (var index = 0; index < plateArray.Length; index++)
        {
            if (visited[index] || plateArray[index] != plateId)
                continue;

            var fragment = new List<int>();
            visited[index] = true;
            queue.Enqueue(index);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                fragment.Add(current);
                var point = new GridPoint(current % width, current / width);
                foreach (var neighbor in _topology!.GetNeighbors4(point))
                {
                    var neighborIndex = neighbor.Y * width + neighbor.X;
                    if (visited[neighborIndex] || plateArray[neighborIndex] != plateId)
                        continue;

                    visited[neighborIndex] = true;
                    queue.Enqueue(neighborIndex);
                }
            }

            fragments.Add(fragment);
        }

        return fragments;
    }

    private bool ReassignPixels(MapMask mask, short[] plateArray, IReadOnlyList<int> pixels, short excludedPlateId)
    {
        var width = mask.Width;
        var counts = new Dictionary<short, int>();
        foreach (var pixel in pixels)
        {
            var point = new GridPoint(pixel % width, pixel / width);
            foreach (var neighbor in _topology!.GetNeighbors8(point))
            {
                var neighborPlate = plateArray[neighbor.Y * width + neighbor.X];
                if (neighborPlate == excludedPlateId)
                    continue;

                counts[neighborPlate] = counts.GetValueOrDefault(neighborPlate) + 1;
            }
        }

        if (counts.Count == 0)
            return false;

        var replacement = counts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key)
            .First()
            .Key;
        foreach (var pixel in pixels)
            plateArray[pixel] = replacement;

        return true;
    }

    private void SmoothPlateMap(MapMask mask, short[] plateArray, int passes)
    {
        var width = mask.Width;
        var height = mask.Height;
        var changes = new List<(int Index, short Plate)>();
        for (var pass = 0; pass < passes; pass++)
        {
            changes.Clear();
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var counts = new Dictionary<short, int>();
                    foreach (var neighbor in _topology!.GetNeighbors8(new GridPoint(x, y)))
                    {
                        var neighborPlate = plateArray[neighbor.Y * width + neighbor.X];
                        counts[neighborPlate] = counts.GetValueOrDefault(neighborPlate) + 1;
                    }

                    var index = row + x;
                    var current = plateArray[index];
                    if (counts.GetValueOrDefault(current) >= 3)
                        continue;

                    var replacement = counts
                        .OrderByDescending(kv => kv.Value)
                        .ThenBy(kv => kv.Key)
                        .First()
                        .Key;
                    if (replacement != current)
                        changes.Add((index, replacement));
                }
            }

            foreach (var change in changes)
                plateArray[change.Index] = change.Plate;
        }
    }

    private static List<short> CollectActivePlateIds(short[] plateArray)
    {
        var set = new HashSet<short>();
        foreach (var id in plateArray)
        {
            if (id > 0)
                set.Add(id);
        }

        var list = set.ToList();
        list.Sort();
        return list;
    }

    private static double ComputeTotalAreaKm2(int width, CellMetricRow[] rows)
    {
        var total = 0.0;
        for (var y = 0; y < rows.Length; y++)
            total += rows[y].AreaKm2 * width;
        return total;
    }

    internal static GridPoint ResolveInteriorCentroid(
        short plateId,
        double meanX,
        double meanY,
        int width,
        int height,
        Func<int, int, short> getPlate,
        IGridTopology topology)
    {
        var wrapsX = topology is CylindricalXTopology;
        var rawX = wrapsX
            ? ((int)Math.Floor(meanX) % width + width) % width
            : Math.Clamp((int)Math.Round(meanX), 0, width - 1);
        var rawY = Math.Clamp((int)Math.Round(meanY), 0, height - 1);
        var rawPoint = new GridPoint(rawX, rawY);

        if (getPlate(rawX, rawY) == plateId && IsWellInsidePlate(rawPoint, plateId, getPlate, topology, radius: 2))
            return rawPoint;

        var bestPoint = rawPoint;
        var bestClearance = -1;
        var bestDistSq = double.PositiveInfinity;
        var found = false;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (getPlate(x, y) != plateId)
                    continue;

                var pt = new GridPoint(x, y);
                var clearance = IsWellInsidePlate(pt, plateId, getPlate, topology, radius: 3)
                    ? 3
                    : IsWellInsidePlate(pt, plateId, getPlate, topology, radius: 2)
                        ? 2
                        : IsWellInsidePlate(pt, plateId, getPlate, topology, radius: 1)
                            ? 1
                            : 0;

                var dx = wrapsX ? WrapDeltaDouble(x - meanX, width) : x - meanX;
                var dy = y - meanY;
                var distSq = dx * dx + dy * dy;

                if (!found ||
                    clearance > bestClearance ||
                    (clearance == bestClearance && distSq < bestDistSq))
                {
                    found = true;
                    bestClearance = clearance;
                    bestDistSq = distSq;
                    bestPoint = pt;
                }
            }
        }

        return bestPoint;
    }

    private GridPoint ResolveInteriorPlateCentroid(
        short plateId,
        double meanX,
        double meanY,
        int width,
        int height,
        short[] plateArray) =>
        ResolveInteriorCentroid(plateId, meanX, meanY, width, height, (x, y) => plateArray[y * width + x], _topology!);

    private static bool IsWellInsidePlate(GridPoint pt, short plateId, Func<int, int, short> getPlate, IGridTopology topology, int radius)
    {
        ReadOnlySpan<(int Dx, int Dy)> probes =
        [
            (radius, 0), (-radius, 0), (0, radius), (0, -radius),
            (radius, radius), (-radius, radius), (radius, -radius), (-radius, -radius)
        ];

        for (var i = 0; i < probes.Length; i++)
        {
            var (dx, dy) = probes[i];
            if (!topology.TryResolve(pt, dx, dy, out var sample))
                continue;
            if (getPlate(sample.X, sample.Y) != plateId)
                return false;
        }

        return true;
    }

    private static double WrapDeltaDouble(double delta, int width)
    {
        var half = width * 0.5;
        if (delta > half)
            return delta - width;
        if (delta < -half)
            return delta + width;
        return delta;
    }

    private static int EstimatePlateCount(MapMask mask, double earthLikeFactor)
    {
        var area = mask.Width * mask.Height;
        var areaFactor = Math.Log10(Math.Max(1.0, area / 10000.0)) * 2.2;
        var chaoticCount = (8.0 + areaFactor) * 1.2;
        var earthLikeCount = 12.5;
        return Math.Clamp((int)Math.Round(chaoticCount * (1.0 - earthLikeFactor) + earthLikeCount * earthLikeFactor), 6, 22);
    }

    private static bool IsContinentalSeedDomain(BaseCrustalDomainKind kind) =>
        kind is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin or BaseCrustalDomainKind.InlandWater;

    private static bool IsContinentalPlateDomain(BaseCrustalDomainKind kind) =>
        kind is BaseCrustalDomainKind.Craton
            or BaseCrustalDomainKind.ContinentalMargin
            or BaseCrustalDomainKind.InlandWater
            or BaseCrustalDomainKind.ContinentalShelf;

    private static GridVector Normalize(GridVector vector)
    {
        var length = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y);
        return length <= 1e-6 ? new GridVector(1.0, 0.0) : new GridVector(vector.X / length, vector.Y / length);
    }

    private sealed record AttractorFields(
        double[] OceanRidge,
        double[] ActiveMargin,
        double[] SutureBarrier,
        bool[] SuturePrefersRift);

    private sealed record PlateSeed(
        TectonicPlateId Id,
        GridPoint Point,
        bool IsContinental,
        bool IsMicroplate,
        double NoiseCos,
        double NoiseSin,
        double BaseActivity);

    private sealed record PlateKinematicsInit(
        double AreaKm2,
        TectonicPlateKind Kind,
        double MinSpeed,
        double MaxSpeed,
        GridPoint CentroidPoint,
        UnitVector3 CentroidVector);

    private sealed record PlateKinematics(
        GridVector Motion,
        EulerPole? EulerPole);

    private sealed record KinematicsBoundaryConstraint(
        short PlateA,
        short PlateB,
        double NormalX,
        double NormalY,
        UnitVector3 Sensitivity3D,
        double TargetSign,
        double Weight);

    private sealed record MicroplateCandidate(
        GridPoint Center,
        GridVector Axis,
        short HostPlateA,
        short HostPlateB,
        bool IsTripleJunction,
        double Priority);
}
