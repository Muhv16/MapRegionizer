using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed class ErosionPass
{
    public ElevationRasterSet Apply(
        ElevationRasterSet rasters,
        ElevationInput context,
        TectonicFields tectonicFields,
        OrogenReliefFields? orogenRelief = null,
        ExtensionalAndIntraplateFields? extensionalFields = null)
    {
        SmoothElevation(
            context.Mask,
            rasters.Elevation,
            tectonicFields.RidgeMask,
            tectonicFields.CollisionMask,
            orogenRelief?.RidgeProtection,
            extensionalFields?.EscarpmentProtection,
            context.Options,
            rasters.ErosionMask,
            context.GridTopology);
        LiftInteriorLowlands(
            context.Mask,
            rasters.Elevation,
            context.DistanceToWater,
            context.ShelfWidth,
            extensionalFields?.RiftGrabenIntensity,
            context.SedimentaryBasins);
        EnforceConstraints(context.Mask, context.WaterBodyTopology, rasters.Elevation, context.Options);
        return rasters;
    }

    internal static void SmoothElevation(
        MapMask mask,
        double[] elevation,
        double[] ridgeMask,
        double[] collisionMask,
        double[]? ridgeProtection,
        double[]? escarpmentProtection,
        ElevationGenerationOptions options,
        double[] erosionMask,
        IGridTopology? topology = null)
    {
        if (options.Erosion <= 0)
            return;

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var passes = 5;

        var source = elevation.ToArray();
        var target = new double[length];
        topology ??= new CylindricalXTopology(width, height);

        for (var pass = 0; pass < passes; pass++)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y * width;

                for (var x = 0; x < width; x++)
                {
                    var point = new GridPoint(x, y);
                    var index = row + x;
                    var isLand = mask.IsLand(point);

                    var sameSurfaceSum = 0.0;
                    var sameSurfaceWeight = 0.0;

                    foreach (var neighbor in topology.GetNeighbors8(point))
                    {
                        if (mask.IsLand(neighbor) != isLand)
                            continue;

                        sameSurfaceSum += source[neighbor.Y * width + neighbor.X];
                        sameSurfaceWeight += 1.0;
                    }

                    if (sameSurfaceWeight <= 0)
                    {
                        target[index] = source[index];
                        continue;
                    }

                    var average = sameSurfaceSum / sameSurfaceWeight;
                    var orogenProtect = isLand && ridgeProtection is not null ? ridgeProtection[index] * 0.88 : 0.0;
                    var scarpProtect = isLand && escarpmentProtection is not null ? escarpmentProtection[index] * 0.85 : 0.0;
                    var structuralProtect = Math.Max(orogenProtect, scarpProtect);
                    var protectedRelief = Math.Clamp(
                        Math.Max(collisionMask[index] * 0.70, structuralProtect) + ridgeMask[index] * (isLand ? 0.08 : 0.20),
                        0.0,
                        0.90);

                    var waterBoost = isLand ? 0.58 : 1.65;
                    var erosion = options.Erosion * waterBoost * (1.0 - protectedRelief);

                    erosionMask[index] = Math.Max(erosionMask[index], erosion);
                    target[index] = source[index] * (1.0 - erosion) + average * erosion;
                }
            }

            (source, target) = (target, source);
        }

        Array.Copy(source, elevation, length);
    }

    internal static void EnforceConstraints(MapMask mask, WaterBodyTopology? waterBodyTopology, double[] elevation, ElevationGenerationOptions options)
    {
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                var index = y * mask.Width + x;
                var value = Math.Clamp(elevation[index], options.MinOceanDepthMeters, options.MaxElevationMeters);

                var preserveOcean = options.PreserveOceanCoastline;
                var preserveInlandWater = options.PreserveInlandWaterMask;
                var isLand = mask.IsLand(point);
                var isOceanicWater = !isLand && (waterBodyTopology?.IsOceanicWater(point) ?? true);
                var isInlandWater = !isLand && waterBodyTopology?.IsInlandWater(point) == true;

                if (preserveOcean && isLand)
                    value = Math.Max(value, options.MinLandElevationMeters);
                else if (preserveOcean && isOceanicWater)
                    value = Math.Min(value, options.MaxSeaElevationMeters);
                else if (preserveInlandWater && isInlandWater)
                {
                    value = Math.Min(value, options.MaxElevationMeters);
                }

                elevation[index] = Math.Clamp(value, options.MinOceanDepthMeters, options.MaxElevationMeters);
            }
        }
    }

    internal static void LiftInteriorLowlands(
        MapMask mask,
        double[] elevation,
        double[] distanceToWater,
        double shelfWidth,
        double[]? riftGrabenIntensity = null,
        SedimentaryBasinMap? sedimentaryBasins = null)
    {
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                if (!mask.IsLand(point))
                    continue;

                var index = y * mask.Width + x;
                // Do not artificially lift deep rift grabens, aulacogen corridors, or thick interior sedimentary basins.
                if (riftGrabenIntensity is not null && riftGrabenIntensity[index] > 0.14)
                    continue;
                if (sedimentaryBasins is not null)
                {
                    var kind = sedimentaryBasins.GetBasinKind(x, y);
                    if (kind is SedimentaryBasinKind.RiftGraben or SedimentaryBasinKind.Aulacogen or SedimentaryBasinKind.IntracratonicSag)
                        continue;
                }

                var inland = Math.Clamp((distanceToWater[index] - shelfWidth * 1.25) / Math.Max(1.0, shelfWidth * 4.0), 0, 1);
                if (inland <= 0)
                    continue;

                var floor = 95.0 + inland * 165.0;
                if (elevation[index] >= floor)
                    continue;

                elevation[index] = elevation[index] * 0.35 + floor * 0.65;
            }
        }
    }
}
