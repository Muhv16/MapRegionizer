using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal static class ElevationSignalMath
{
    internal static double[] BuildTerrainSignal(TectonicFeatureMap features, Func<int, int, double> readValue, int passes, double threshold, double gamma, IGridTopology? topology = null)
    {
        var values = new double[features.Width * features.Height];
        for (var y = 0; y < features.Height; y++)
        {
            for (var x = 0; x < features.Width; x++)
                values[y * features.Width + x] = Math.Clamp(readValue(x, y), 0, 2);
        }

        return ShapeSignal(SmoothField(values, features.Width, features.Height, passes, topology), threshold, gamma);
    }

    internal static double[] BuildOrogenProvinceSignal(OrogenProvinceMap provinces, Func<int, int, double> readValue, int passes, double threshold, double gamma, IGridTopology? topology = null)
    {
        var values = new double[provinces.Width * provinces.Height];
        for (var y = 0; y < provinces.Height; y++)
        {
            for (var x = 0; x < provinces.Width; x++)
                values[y * provinces.Width + x] = Math.Clamp(readValue(x, y), 0, 1.5);
        }

        return ShapeSignal(SmoothField(values, provinces.Width, provinces.Height, passes, topology), threshold, gamma);
    }

    internal static double[] BuildRiftProvinceSignal(RiftProvinceMap provinces, Func<int, int, double> readValue, int passes, double threshold, double gamma, IGridTopology? topology = null)
    {
        var values = new double[provinces.Width * provinces.Height];
        for (var y = 0; y < provinces.Height; y++)
        {
            for (var x = 0; x < provinces.Width; x++)
                values[y * provinces.Width + x] = Math.Clamp(readValue(x, y), 0, 1.8);
        }

        return ShapeSignal(SmoothField(values, provinces.Width, provinces.Height, passes, topology), threshold, gamma);
    }

    internal static double[] DiffuseTectonicLineSignal(
        double[] values,
        int width,
        int height,
        int mediumPasses,
        int broadPasses,
        double threshold,
        double gamma,
        double localWeight,
        IGridTopology? topology = null)
    {
        var medium = SmoothField(values, width, height, mediumPasses, topology);
        var broad = SmoothField(medium, width, height, broadPasses, topology);
        var blended = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
            blended[i] = medium[i] * localWeight + broad[i] * (1.0 - localWeight);

        return ShapeSignal(blended, threshold, gamma);
    }

    internal static double[] ShapeSignal(double[] values, double threshold, double gamma)
    {
        var result = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var normalized = Math.Clamp((values[i] - threshold) / Math.Max(0.0001, 1.0 - threshold), 0, 1);
            result[i] = Math.Pow(normalized, gamma);
        }

        return result;
    }

    internal static double[] SmoothField(double[] values, int width, int height, int passes, IGridTopology? topology = null)
    {
        topology ??= new CylindricalXTopology(width, height);
        var current = values.ToArray();
        if (passes <= 0 || width <= 0 || height <= 0)
            return current;

        var next = new double[current.Length];

        // Fast zero-allocation path preserving the exact TopologyDirections.Eight summation order.
        if (topology is CylindricalXTopology or OpenRectangularTopology)
        {
            var wrapX = topology is CylindricalXTopology && width > 1;
            var leftX = new int[width];
            var rightX = new int[width];
            for (var x = 0; x < width; x++)
            {
                leftX[x] = x > 0 ? x - 1 : (wrapX ? width - 1 : -1);
                rightX[x] = x + 1 < width ? x + 1 : (wrapX ? 0 : -1);
            }

            for (var pass = 0; pass < passes; pass++)
            {
                for (var y = 0; y < height; y++)
                {
                    var row = y * width;
                    var upRow = y > 0 ? (y - 1) * width : -1;
                    var downRow = y + 1 < height ? (y + 1) * width : -1;

                    for (var x = 0; x < width; x++)
                    {
                        var index = row + x;
                        var sum = current[index] * 4.0;
                        var weight = 4.0;
                        var lx = leftX[x];
                        var rx = rightX[x];

                        if (upRow >= 0)
                        {
                            if (lx >= 0)
                            {
                                sum += current[upRow + lx];
                                weight += 1.0;
                            }

                            sum += current[upRow + x];
                            weight += 1.0;

                            if (rx >= 0)
                            {
                                sum += current[upRow + rx];
                                weight += 1.0;
                            }
                        }

                        if (lx >= 0)
                        {
                            sum += current[row + lx];
                            weight += 1.0;
                        }

                        if (rx >= 0)
                        {
                            sum += current[row + rx];
                            weight += 1.0;
                        }

                        if (downRow >= 0)
                        {
                            if (lx >= 0)
                            {
                                sum += current[downRow + lx];
                                weight += 1.0;
                            }

                            sum += current[downRow + x];
                            weight += 1.0;

                            if (rx >= 0)
                            {
                                sum += current[downRow + rx];
                                weight += 1.0;
                            }
                        }

                        next[index] = sum / weight;
                    }
                }

                (current, next) = (next, current);
            }

            return current;
        }

        for (var pass = 0; pass < passes; pass++)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y * width;

                for (var x = 0; x < width; x++)
                {
                    var index = row + x;
                    var sum = current[index] * 4.0;
                    var weight = 4.0;

                    foreach (var neighbor in topology.GetNeighbors8(new GridPoint(x, y)))
                    {
                        sum += current[neighbor.Y * width + neighbor.X];
                        weight += 1.0;
                    }

                    next[index] = sum / weight;
                }
            }

            (current, next) = (next, current);
        }

        return current;
    }
}
