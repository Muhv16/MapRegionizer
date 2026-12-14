using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Resolution-independent physical spatial metrics (in kilometers), precomputed spherical unit-vector lookup tables,
/// and latitude-aware separable Gaussian smoothing for elevation and lake-level generation stages.
/// </summary>
internal sealed class TerrainSpatialMetrics
{
    private const double DegreesToRadians = Math.PI / 180.0;

    private readonly double[] _rowCosLat;
    private readonly double[] _rowSinLat;
    private readonly double[] _colCosLon;
    private readonly double[] _colSinLon;

    public int Width { get; }
    public int Height { get; }
    public int Length { get; }
    public MapSpatialContext? SpatialContext { get; }
    public IGridTopology Topology { get; }
    public bool IsSpherical { get; }
    public double PlanetRadiusKm { get; }
    public CellMetricRow[] Rows { get; }
    public double TotalAreaKm2 { get; }
    public double MeanCellKm { get; }
    public double CharacteristicExtentKm { get; }

    private TerrainSpatialMetrics(
        int width,
        int height,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        bool isSpherical,
        double planetRadiusKm,
        CellMetricRow[] rows,
        double totalAreaKm2,
        double meanCellKm,
        double characteristicExtentKm,
        double[] rowCosLat,
        double[] rowSinLat,
        double[] colCosLon,
        double[] colSinLon)
    {
        Width = width;
        Height = height;
        Length = width * height;
        SpatialContext = spatialContext;
        Topology = topology;
        IsSpherical = isSpherical;
        PlanetRadiusKm = planetRadiusKm;
        Rows = rows;
        TotalAreaKm2 = totalAreaKm2;
        MeanCellKm = meanCellKm;
        CharacteristicExtentKm = characteristicExtentKm;
        _rowCosLat = rowCosLat;
        _rowSinLat = rowSinLat;
        _colCosLon = colCosLon;
        _colSinLon = colSinLon;
    }

    public static TerrainSpatialMetrics Create(
        int width,
        int height,
        MapSpatialContext? spatialContext,
        IGridTopology? topology = null)
    {
        var safeWidth = Math.Max(1, width);
        var safeHeight = Math.Max(1, height);
        var effectiveTopology = topology ?? spatialContext?.GridTopology ?? new CylindricalXTopology(safeWidth, safeHeight);
        var useContext = spatialContext is not null &&
                         spatialContext.SpatialReference.GridWidth == safeWidth &&
                         spatialContext.SpatialReference.GridHeight == safeHeight;
        var effectiveContext = useContext ? spatialContext : null;

        var rows = TectonicSpatialMath.BuildRowMetrics(effectiveContext, safeWidth, safeHeight);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, safeWidth);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, safeWidth * safeHeight)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, safeWidth));
        var isSpherical = TectonicSpatialMath.IsSpherical(effectiveContext);
        var planetRadiusKm = TectonicSpatialMath.ResolvePlanetRadiusKm(effectiveContext);

        var rowCosLat = new double[safeHeight];
        var rowSinLat = new double[safeHeight];
        var colCosLon = new double[safeWidth];
        var colSinLon = new double[safeWidth];

        for (var y = 0; y < safeHeight; y++)
        {
            var latRad = effectiveContext is not null
                ? Math.Clamp(effectiveContext.GridToGeographic(new GridCoordinate(0.5, y + 0.5)).LatitudeDegrees, -90.0, 90.0) * DegreesToRadians
                : (90.0 - ((y + 0.5) / safeHeight) * 180.0) * DegreesToRadians;
            rowCosLat[y] = Math.Cos(latRad);
            rowSinLat[y] = Math.Sin(latRad);
        }

        for (var x = 0; x < safeWidth; x++)
        {
            var lonRad = effectiveContext is not null
                ? effectiveContext.GridToGeographic(new GridCoordinate(x + 0.5, 0.5)).LongitudeDegrees * DegreesToRadians
                : (-180.0 + ((x + 0.5) / safeWidth) * 360.0) * DegreesToRadians;
            colCosLon[x] = Math.Cos(lonRad);
            colSinLon[x] = Math.Sin(lonRad);
        }

        return new TerrainSpatialMetrics(
            safeWidth,
            safeHeight,
            effectiveContext,
            effectiveTopology,
            isSpherical,
            planetRadiusKm,
            rows,
            totalAreaKm2,
            meanCellKm,
            characteristicExtentKm,
            rowCosLat,
            rowSinLat,
            colCosLon,
            colSinLon);
    }

    /// <summary>Returns the precomputed geocentric 3D unit vector at cell <c>(x, y)</c> in O(1) without trig calls.</summary>
    public UnitVector3 GetUnitVector(int x, int y)
    {
        var cosLat = _rowCosLat[y];
        return new UnitVector3(cosLat * _colCosLon[x], cosLat * _colSinLon[x], _rowSinLat[y]);
    }

    /// <summary>Computes wrap-aware physical distance in kilometers between two grid cells.</summary>
    public double DistanceKm(GridPoint a, GridPoint b)
    {
        var dx = GridTopologyMath.WrappedDeltaX(Topology, b.X - a.X);
        var dy = b.Y - a.Y;
        var midY = Math.Clamp((a.Y + b.Y) / 2, 0, Height - 1);
        var dxKm = dx * Rows[midY].StepXKm;
        var dyKm = dy * Rows[midY].StepYKm;
        return Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
    }

    /// <summary>Converts a physical horizontal span in km at row <paramref name="y"/> to cell count.</summary>
    public int KmToCellsX(int y, double km)
    {
        if (km <= 0.0)
            return 0;

        var stepX = Math.Max(1e-3, Rows[Math.Clamp(y, 0, Height - 1)].StepXKm);
        return Math.Clamp((int)Math.Ceiling(km / stepX), 1, Math.Max(1, Width / 2));
    }

    /// <summary>Converts a physical meridional span in km to cell count.</summary>
    public int KmToCellsY(double km, int referenceRow = -1)
    {
        if (km <= 0.0)
            return 0;

        var row = referenceRow >= 0 ? Math.Clamp(referenceRow, 0, Height - 1) : Height / 2;
        var stepY = Math.Max(1e-3, Rows[row].StepYKm);
        return Math.Clamp((int)Math.Ceiling(km / stepY), 1, Math.Max(1, Height - 1));
    }

    /// <summary>Converts a physical distance in km to approximate average cell count.</summary>
    public double KmToMeanCells(double km) => km / MeanCellKm;

    /// <summary>
    /// Computes physical-kilometer distances across the grid using symmetric Dijkstra when a precomputed
    /// <see cref="CrustalArchitectureMap"/> is unavailable.
    /// </summary>
    public double[] ComputeDistanceKm(MapMask mask, bool sourceIsLand) =>
        TectonicSpatialMath.ComputeWeightedDistanceKm(
            Width,
            Height,
            Topology,
            Rows,
            idx => mask.IsLand(new GridPoint(idx % Width, idx / Width)) == sourceIsLand);

    /// <summary>
    /// Computes a resolution-independent land enclosure field in <c>[0, 1]</c> via physical-km Gaussian smoothing.
    /// </summary>
    public double[] BuildLandEnclosureFieldKm(MapMask mask, double sigmaKm = 360.0)
    {
        var land = new double[Length];
        for (var y = 0; y < Height; y++)
        {
            var rowOffset = y * Width;
            for (var x = 0; x < Width; x++)
                land[rowOffset + x] = mask.IsLand(new GridPoint(x, y)) ? 1.0 : 0.0;
        }

        return SmoothFieldPhysicalKm(land, sigmaKm);
    }

    /// <summary>
    /// Applies a fast O(W*H), resolution-independent, latitude-aware separable Gaussian approximation
    /// (3-pass box + residual fractional 3-tap filter) with physical standard deviation <paramref name="sigmaKm"/>.
    /// Wraps seamlessly across X when <see cref="Topology"/> is cylindrical and clamps cleanly on open topologies.
    /// </summary>
    public double[] SmoothFieldPhysicalKm(double[] values, double sigmaKm, int passes = 3)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != Length)
            throw new ArgumentException($"Field length must be {Length}.", nameof(values));

        var result = values.ToArray();
        if (sigmaKm <= 0.0 || passes <= 0)
            return result;

        var clampedPasses = Math.Clamp(passes, 1, 4);
        var isCylindricalX = Topology is CylindricalXTopology;
        var temp = new double[Length];

        // Distribute total variance sigma^2 across separable box passes:
        // variance of box(2r + 1) is ((2r + 1)^2 - 1) / 12 = r(r + 1) / 3.
        for (var pass = 0; pass < clampedPasses; pass++)
        {
            // Horizontal pass (per row, respecting local cos(lat) StepXKm).
            for (var y = 0; y < Height; y++)
            {
                var rowOffset = y * Width;
                var stepX = Math.Max(1e-3, Rows[y].StepXKm);
                var sigmaCells = sigmaKm / stepX;
                ComputeBoxAndFractionalParameters(sigmaCells, clampedPasses, Math.Max(1, Width / 2), out var radius, out var fracAlpha);

                if (radius == 0 && fracAlpha <= 1e-6)
                {
                    Array.Copy(result, rowOffset, temp, rowOffset, Width);
                    continue;
                }

                if (radius > 0)
                {
                    BoxBlurRow(result, temp, rowOffset, Width, radius, isCylindricalX);
                    if (fracAlpha > 1e-6)
                        ApplyThreeTapRowInPlace(temp, rowOffset, Width, fracAlpha, isCylindricalX);
                }
                else
                {
                    ThreeTapRow(result, temp, rowOffset, Width, fracAlpha, isCylindricalX);
                }
            }

            // Vertical pass (per column, using local/mean meridional StepYKm).
            var stepY = Math.Max(1e-3, Rows[Height / 2].StepYKm);
            var sigmaCellsY = sigmaKm / stepY;
            ComputeBoxAndFractionalParameters(sigmaCellsY, clampedPasses, Math.Max(1, Height - 1), out var radiusY, out var fracAlphaY);

            if (radiusY == 0 && fracAlphaY <= 1e-6)
            {
                Array.Copy(temp, result, Length);
            }
            else if (radiusY > 0)
            {
                BoxBlurColumns(temp, result, Width, Height, radiusY);
                if (fracAlphaY > 1e-6)
                    ApplyThreeTapColumnsInPlace(result, Width, Height, fracAlphaY);
            }
            else
            {
                ThreeTapColumns(temp, result, Width, Height, fracAlphaY);
            }
        }

        return result;
    }

    private static void ComputeBoxAndFractionalParameters(
        double totalSigmaCells,
        int passes,
        int maxRadius,
        out int radius,
        out double fractionalAlpha)
    {
        var targetVarPerPass = (totalSigmaCells * totalSigmaCells) / Math.Max(1, passes);
        if (targetVarPerPass <= 1e-6)
        {
            radius = 0;
            fractionalAlpha = 0.0;
            return;
        }

        // Solve r * (r + 1) / 3 <= targetVarPerPass for largest integer r >= 0.
        var rawR = (int)Math.Floor(0.5 * (-1.0 + Math.Sqrt(1.0 + 12.0 * targetVarPerPass)));
        radius = Math.Clamp(rawR, 0, maxRadius);
        var boxVar = radius * (radius + 1.0) / 3.0;
        var residualVar = Math.Max(0.0, targetVarPerPass - boxVar);

        // 3-tap kernel [alpha, 1 - 2*alpha, alpha] has variance 2 * alpha (valid for alpha in [0, 0.25]).
        fractionalAlpha = Math.Clamp(residualVar * 0.5, 0.0, 0.25);
    }

    private static void BoxBlurRow(
        double[] source,
        double[] destination,
        int rowOffset,
        int width,
        int radius,
        bool wrapX)
    {
        var windowSize = 2 * radius + 1;
        var invWindow = 1.0 / windowSize;

        if (wrapX)
        {
            var sum = 0.0;
            for (var k = -radius; k <= radius; k++)
            {
                var sx = PositiveMod(k, width);
                sum += source[rowOffset + sx];
            }

            destination[rowOffset] = sum * invWindow;
            for (var x = 1; x < width; x++)
            {
                var removeX = PositiveMod(x - radius - 1, width);
                var addX = PositiveMod(x + radius, width);
                sum += source[rowOffset + addX] - source[rowOffset + removeX];
                destination[rowOffset + x] = sum * invWindow;
            }
        }
        else
        {
            var sum = 0.0;
            for (var k = -radius; k <= radius; k++)
            {
                var sx = Math.Clamp(k, 0, width - 1);
                sum += source[rowOffset + sx];
            }

            destination[rowOffset] = sum * invWindow;
            for (var x = 1; x < width; x++)
            {
                var removeX = Math.Clamp(x - radius - 1, 0, width - 1);
                var addX = Math.Clamp(x + radius, 0, width - 1);
                sum += source[rowOffset + addX] - source[rowOffset + removeX];
                destination[rowOffset + x] = sum * invWindow;
            }
        }
    }

    private static void ThreeTapRow(
        double[] source,
        double[] destination,
        int rowOffset,
        int width,
        double alpha,
        bool wrapX)
    {
        var centerWeight = 1.0 - 2.0 * alpha;
        for (var x = 0; x < width; x++)
        {
            var left = wrapX ? PositiveMod(x - 1, width) : Math.Max(0, x - 1);
            var right = wrapX ? PositiveMod(x + 1, width) : Math.Min(width - 1, x + 1);
            destination[rowOffset + x] =
                source[rowOffset + left] * alpha +
                source[rowOffset + x] * centerWeight +
                source[rowOffset + right] * alpha;
        }
    }

    private static void ApplyThreeTapRowInPlace(
        double[] buffer,
        int rowOffset,
        int width,
        double alpha,
        bool wrapX)
    {
        var centerWeight = 1.0 - 2.0 * alpha;
        var first = buffer[rowOffset];
        var last = buffer[rowOffset + width - 1];
        var prev = wrapX ? last : first;

        for (var x = 0; x < width; x++)
        {
            var curr = buffer[rowOffset + x];
            var next = x + 1 < width
                ? buffer[rowOffset + x + 1]
                : (wrapX ? first : curr);
            buffer[rowOffset + x] = prev * alpha + curr * centerWeight + next * alpha;
            prev = curr;
        }
    }

    private static void BoxBlurColumns(
        double[] source,
        double[] destination,
        int width,
        int height,
        int radius)
    {
        var windowSize = 2 * radius + 1;
        var invWindow = 1.0 / windowSize;

        for (var x = 0; x < width; x++)
        {
            var sum = 0.0;
            for (var k = -radius; k <= radius; k++)
            {
                var sy = Math.Clamp(k, 0, height - 1);
                sum += source[sy * width + x];
            }

            destination[x] = sum * invWindow;
            for (var y = 1; y < height; y++)
            {
                var removeY = Math.Clamp(y - radius - 1, 0, height - 1);
                var addY = Math.Clamp(y + radius, 0, height - 1);
                sum += source[addY * width + x] - source[removeY * width + x];
                destination[y * width + x] = sum * invWindow;
            }
        }
    }

    private static void ThreeTapColumns(
        double[] source,
        double[] destination,
        int width,
        int height,
        double alpha)
    {
        var centerWeight = 1.0 - 2.0 * alpha;
        for (var y = 0; y < height; y++)
        {
            var upRow = Math.Max(0, y - 1) * width;
            var row = y * width;
            var downRow = Math.Min(height - 1, y + 1) * width;

            for (var x = 0; x < width; x++)
            {
                destination[row + x] =
                    source[upRow + x] * alpha +
                    source[row + x] * centerWeight +
                    source[downRow + x] * alpha;
            }
        }
    }

    private static void ApplyThreeTapColumnsInPlace(
        double[] buffer,
        int width,
        int height,
        double alpha)
    {
        var centerWeight = 1.0 - 2.0 * alpha;
        for (var x = 0; x < width; x++)
        {
            var prev = buffer[x];
            for (var y = 0; y < height; y++)
            {
                var idx = y * width + x;
                var curr = buffer[idx];
                var next = y + 1 < height ? buffer[idx + width] : curr;
                buffer[idx] = prev * alpha + curr * centerWeight + next * alpha;
                prev = curr;
            }
        }
    }

    private static int PositiveMod(int value, int period)
    {
        var remainder = value % period;
        return remainder < 0 ? remainder + period : remainder;
    }
}
