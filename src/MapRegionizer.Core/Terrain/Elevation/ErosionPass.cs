using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed class ErosionPass
{
    private const double DiagonalLaplacianShare = 0.35;
    private const double MaxExplicitStabilityNumber = 0.48;
    private const int MaxDiffusionPasses = 32;

    public ElevationRasterSet Apply(
        ElevationRasterSet rasters,
        ElevationInput context,
        TectonicFields tectonicFields,
        IsostaticBaseFields? isostaticFields = null,
        OrogenReliefFields? orogenRelief = null,
        ExtensionalAndIntraplateFields? extensionalFields = null)
    {
        SmoothElevationPhysical(
            context.Mask,
            context.CrustFields,
            rasters.Elevation,
            context.Metrics,
            tectonicFields.RidgeMask,
            tectonicFields.CollisionMask,
            isostaticFields?.TrenchDepthFactor,
            isostaticFields?.OceanicPlateauFactor,
            orogenRelief?.RidgeProtection,
            extensionalFields?.EscarpmentProtection,
            context.Options,
            rasters.ErosionMask);
        EnforceConstraints(context.Mask, context.WaterBodyTopology, rasters.Elevation, context.Options);
        return rasters;
    }

    internal static void SmoothElevationPhysical(
        MapMask mask,
        CrustFieldMap crustFields,
        double[] elevation,
        TerrainSpatialMetrics metrics,
        double[] ridgeMask,
        double[] collisionMask,
        double[]? trenchDepthFactor,
        double[]? oceanicPlateauFactor,
        double[]? ridgeProtection,
        double[]? escarpmentProtection,
        ElevationGenerationOptions options,
        double[] erosionMask)
    {
        if (options.Erosion <= 0.0)
            return;

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var rows = metrics.Rows;
        var extentKm = Math.Max(metrics.MeanCellKm * 2.0, metrics.CharacteristicExtentKm);

        // Resolution-independent physical diffusion lengths (in km):
        // sigma^2 = 2 * D, keeping smoothing length scale constant across 400x200, 1024x512, and 2048x1024.
        var erosionScale = options.Erosion / 0.35;
        var landSigmaKm = Math.Clamp(48.0 * Math.Sqrt(erosionScale), 0.0, extentKm * 0.024);
        var oceanSigmaKm = Math.Clamp(58.0 * Math.Sqrt(erosionScale), 0.0, extentKm * 0.030);
        var landDiffKm2 = 0.5 * landSigmaKm * landSigmaKm;
        var oceanDiffKm2 = 0.5 * oceanSigmaKm * oceanSigmaKm;
        var maxDiffKm2 = Math.Max(landDiffKm2, oceanDiffKm2);
        if (maxDiffKm2 <= 1e-6)
            return;

        var cardXC = new double[height];
        var cardYC = new double[height];
        var diagC = new double[height];
        var rowStepCapKm2 = new double[height];

        for (var y = 0; y < height; y++)
        {
            var stepY = Math.Max(1e-3, rows[y].StepYKm);
            // Clamp extreme polar StepXKm so explicit diffusion remains well-conditioned near the poles.
            var stepX = Math.Max(rows[y].StepXKm, stepY * 0.45);
            var stepX2 = stepX * stepX;
            var stepY2 = stepY * stepY;

            // Isotropic 9-point physical Laplacian weights (km^-2):
            // (cX + 2*cD) * dx^2 = 1 and (cY + 2*cD) * dy^2 = 1 with strictly positive weights.
            var cD = DiagonalLaplacianShare / (2.0 * Math.Max(stepX2, stepY2));
            var cX = (1.0 / stepX2) - 2.0 * cD;
            var cY = (1.0 / stepY2) - 2.0 * cD;
            var weightSum = 2.0 * cX + 2.0 * cY + 4.0 * cD;

            cardXC[y] = cX;
            cardYC[y] = cY;
            diagC[y] = cD;
            rowStepCapKm2[y] = MaxExplicitStabilityNumber / Math.Max(1e-12, weightSum);
        }

        var midRow = height / 2;
        var midWeightSum = 2.0 * cardXC[midRow] + 2.0 * cardYC[midRow] + 4.0 * diagC[midRow];
        var idealPasses = (int)Math.Ceiling((maxDiffKm2 * midWeightSum) / (MaxExplicitStabilityNumber * 0.94));
        var passes = Math.Clamp(idealPasses, 1, MaxDiffusionPasses);

        var isLand = new bool[length];
        var cellDtKm2 = new double[length];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            var rowCap = rowStepCapKm2[y];

            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var land = mask.IsLand(new GridPoint(x, y));
                isLand[idx] = land;

                double protectedRelief;
                if (land)
                {
                    var orogenProtect = ridgeProtection is not null
                        ? ridgeProtection[idx] * 0.88
                        : collisionMask[idx] * 0.70;
                    var scarpProtect = escarpmentProtection is not null
                        ? escarpmentProtection[idx] * 0.85
                        : 0.0;
                    protectedRelief = Math.Clamp(Math.Max(orogenProtect, scarpProtect), 0.0, 0.90);
                }
                else
                {
                    var province = crustFields.GetProvinceKind(x, y);
                    var morProtect = province == TectonicProvinceKind.MidOceanRidge ? 0.64 : 0.0;
                    var arcProtect = province == TectonicProvinceKind.OceanicArc ? 0.70 : 0.0;
                    var trenchProtect = trenchDepthFactor is not null ? trenchDepthFactor[idx] * 0.76 : 0.0;
                    var plateauFactor = oceanicPlateauFactor is not null ? oceanicPlateauFactor[idx] : 0.0;
                    var plateauRimProtect = plateauFactor is > 0.15 and < 0.85 ? 0.45 : 0.0;
                    var fallbackRidge = province == TectonicProvinceKind.OceanicAbyssal ? ridgeMask[idx] * 0.25 : 0.0;
                    protectedRelief = Math.Clamp(
                        Math.Max(
                            Math.Max(morProtect, arcProtect),
                            Math.Max(trenchProtect, Math.Max(plateauRimProtect, fallbackRidge))),
                        0.0,
                        0.82);
                }

                var targetDiff = (land ? landDiffKm2 : oceanDiffKm2) * (1.0 - protectedRelief);
                cellDtKm2[idx] = Math.Min(targetDiff / passes, rowCap);
                erosionMask[idx] = Math.Clamp(options.Erosion * (land ? 0.88 : 1.15) * (1.0 - protectedRelief), 0.0, 1.0);
            }
        }

        var wrapX = width > 1 &&
            metrics.Topology.TryResolve(new GridPoint(0, 0), -1, 0, out var wrappedLeft) &&
            wrappedLeft.X == width - 1;
        var leftX = new int[width];
        var rightX = new int[width];
        for (var x = 0; x < width; x++)
        {
            leftX[x] = x > 0 ? x - 1 : (wrapX ? width - 1 : -1);
            rightX[x] = x + 1 < width ? x + 1 : (wrapX ? 0 : -1);
        }

        var source = elevation.ToArray();
        var target = new double[length];

        for (var pass = 0; pass < passes; pass++)
        {
            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                var upOffset = y > 0 ? (y - 1) * width : -1;
                var downOffset = y + 1 < height ? (y + 1) * width : -1;
                var cX = cardXC[y];
                var cY = cardYC[y];
                var cD = diagC[y];

                for (var x = 0; x < width; x++)
                {
                    var idx = rowOffset + x;
                    var dt = cellDtKm2[idx];
                    var centerVal = source[idx];
                    if (dt <= 0.0)
                    {
                        target[idx] = centerVal;
                        continue;
                    }

                    var centerLand = isLand[idx];
                    var lx = leftX[x];
                    var rx = rightX[x];
                    var flux = 0.0;

                    if (lx >= 0)
                    {
                        var nIdx = rowOffset + lx;
                        if (isLand[nIdx] == centerLand)
                            flux += cX * (source[nIdx] - centerVal);
                    }

                    if (rx >= 0)
                    {
                        var nIdx = rowOffset + rx;
                        if (isLand[nIdx] == centerLand)
                            flux += cX * (source[nIdx] - centerVal);
                    }

                    if (upOffset >= 0)
                    {
                        var uIdx = upOffset + x;
                        if (isLand[uIdx] == centerLand)
                            flux += cY * (source[uIdx] - centerVal);

                        if (lx >= 0)
                        {
                            var ulIdx = upOffset + lx;
                            if (isLand[ulIdx] == centerLand)
                                flux += cD * (source[ulIdx] - centerVal);
                        }

                        if (rx >= 0)
                        {
                            var urIdx = upOffset + rx;
                            if (isLand[urIdx] == centerLand)
                                flux += cD * (source[urIdx] - centerVal);
                        }
                    }

                    if (downOffset >= 0)
                    {
                        var dIdx = downOffset + x;
                        if (isLand[dIdx] == centerLand)
                            flux += cY * (source[dIdx] - centerVal);

                        if (lx >= 0)
                        {
                            var dlIdx = downOffset + lx;
                            if (isLand[dlIdx] == centerLand)
                                flux += cD * (source[dlIdx] - centerVal);
                        }

                        if (rx >= 0)
                        {
                            var drIdx = downOffset + rx;
                            if (isLand[drIdx] == centerLand)
                                flux += cD * (source[drIdx] - centerVal);
                        }
                    }

                    target[idx] = centerVal + dt * flux;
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
}
