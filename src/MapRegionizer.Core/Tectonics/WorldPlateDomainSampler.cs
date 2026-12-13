using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

internal static class WorldPlateDomainSampler
{
    public static PlateDomainMap Sample(
        MapMask mask,
        CrustalArchitectureMap architecture,
        TectonicWorldContext world,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options)
    {
        var width = mask.Width;
        var height = mask.Height;
        var plates = new short[width * height];
        var counts = new Dictionary<int, int>();
        var sumX = new Dictionary<int, long>();
        var sumY = new Dictionary<int, long>();
        var oceanicAgeSums = new Dictionary<int, double>();
        var oceanicAgeCounts = new Dictionary<int, int>();
        var baseDomains = architecture.BaseDomainSpan;
        var medial = architecture.OceanMedialAxisScoreSpan;
        var distLand = architecture.DistanceToLandKmSpan;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var id = world.SamplePlateId(mask.OriginX + x, mask.OriginY + y).Value;
                var index = row + x;
                plates[index] = checked((short)id);
                counts[id] = counts.GetValueOrDefault(id) + 1;
                sumX[id] = sumX.GetValueOrDefault(id) + x;
                sumY[id] = sumY.GetValueOrDefault(id) + y;

                var dom = (BaseCrustalDomainKind)baseDomains[index];
                if (dom is BaseCrustalDomainKind.DeepOcean or BaseCrustalDomainKind.ContinentalSlope)
                {
                    var estimatedAge = Math.Clamp((1.0 - medial[index]) * 110.0 + Math.Min(90.0, distLand[index] * 0.02), 5.0, 200.0);
                    oceanicAgeSums[id] = oceanicAgeSums.GetValueOrDefault(id) + estimatedAge;
                    oceanicAgeCounts[id] = oceanicAgeCounts.GetValueOrDefault(id) + 1;
                }
            }
        }

        var useSpherical = options.UseSphericalKinematics && TectonicSpatialMath.IsSpherical(spatialContext);
        var domains = new List<PlateDomain>();
        foreach (var worldPlate in world.Plates)
        {
            if (!counts.TryGetValue(worldPlate.Id.Value, out var count))
                continue;

            var centroid = new GridPoint(
                Math.Clamp((int)Math.Round(sumX[worldPlate.Id.Value] / (double)count), 0, width - 1),
                Math.Clamp((int)Math.Round(sumY[worldPlate.Id.Value] / (double)count), 0, height - 1));
            var meanAge = oceanicAgeCounts.GetValueOrDefault(worldPlate.Id.Value) == 0
                ? worldPlate.MeanOceanicAge
                : Math.Round(oceanicAgeSums[worldPlate.Id.Value] / oceanicAgeCounts[worldPlate.Id.Value], 2);

            var pole = useSpherical ? worldPlate.EulerPole : null;
            var motion = worldPlate.Motion;
            if (pole is { } activePole)
            {
                var (lonDeg, latDeg) = TectonicSpatialMath.CellToGeographic(spatialContext, width, height, centroid.X, centroid.Y);
                motion = TectonicSpatialMath.EvaluateEulerVelocity(activePole, lonDeg, latDeg);
            }

            domains.Add(new PlateDomain(
                worldPlate.Id,
                worldPlate.Kind,
                count,
                centroid,
                motion,
                worldPlate.Activity * options.Activity,
                worldPlate.Density,
                worldPlate.Thickness,
                meanAge,
                worldPlate.IsMicroplate,
                pole));
        }

        return new PlateDomainMap(width, height, plates, domains);
    }
}
