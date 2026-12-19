using MapRegionizer.Core.Domain;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Spatial;

/// <summary>Precomputed physical dimensions (in kilometers and km²) for one row of a generation raster.</summary>
/// <param name="LatitudeRadians">Cell-center latitude in radians.</param>
/// <param name="CosLatitude">Clamped cosine of latitude used for zonal step length.</param>
/// <param name="StepXKm">Physical width of one cell in kilometers.</param>
/// <param name="StepYKm">Physical height of one cell in kilometers.</param>
/// <param name="DiagonalKm">Physical diagonal step length across one cell in kilometers.</param>
/// <param name="AreaKm2">Physical surface area of one cell in square kilometers.</param>
public readonly record struct PhysicalRowMetric(
    double LatitudeRadians,
    double CosLatitude,
    double StepXKm,
    double StepYKm,
    double DiagonalKm,
    double AreaKm2);

/// <summary>
/// Resolution-independent physical kilometer metrics for a map grid, honoring spherical latitude scaling,
/// <see cref="GridMappingKind.Equirectangular"/> and <see cref="GridMappingKind.WebMercator"/> row geometry,
/// and conventional planar kilometer scaling.
/// </summary>
public sealed class PhysicalGridMetrics
{
    /// <summary>Default Earth-like planet radius in kilometers when a spherical world omits an explicit radius.</summary>
    public const double DefaultPlanetRadiusKm = 6371.0;

    private const double MinCosLatitude = 0.035;
    private const double DegreesToRadians = Math.PI / 180.0;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Canonical map units per grid cell.</summary>
    public double UnitsPerCell { get; }
    /// <summary>Whether the underlying world model is spherical.</summary>
    public bool IsSpherical { get; }
    /// <summary>Effective planet radius in kilometers.</summary>
    public double PlanetRadiusKm { get; }
    /// <summary>Per-row physical step lengths and cell areas.</summary>
    public IReadOnlyList<PhysicalRowMetric> Rows { get; }
    /// <summary>Total physical area of the full grid in square kilometers.</summary>
    public double TotalAreaKm2 { get; }
    /// <summary>Average physical side length of a grid cell in kilometers.</summary>
    public double MeanCellKm { get; }

    private readonly PhysicalRowMetric[] _rows;

    private PhysicalGridMetrics(
        int width,
        int height,
        double unitsPerCell,
        bool isSpherical,
        double planetRadiusKm,
        PhysicalRowMetric[] rows,
        double totalAreaKm2)
    {
        Width = width;
        Height = height;
        UnitsPerCell = unitsPerCell;
        IsSpherical = isSpherical;
        PlanetRadiusKm = planetRadiusKm;
        _rows = rows;
        Rows = rows;
        TotalAreaKm2 = totalAreaKm2;
        MeanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1.0, (double)width * height)));
    }

    /// <summary>Creates physical metrics for the given <see cref="MapSpatialContext"/>.</summary>
    public static PhysicalGridMetrics Create(MapSpatialContext spatialContext)
    {
        ArgumentNullException.ThrowIfNull(spatialContext);
        return Create(spatialContext, spatialContext.SpatialReference.GridWidth, spatialContext.SpatialReference.GridHeight);
    }

    /// <summary>Creates physical metrics for the given <see cref="MapSpatialReference"/>.</summary>
    public static PhysicalGridMetrics Create(MapSpatialReference spatialReference)
    {
        ArgumentNullException.ThrowIfNull(spatialReference);
        return Create(MapSpatialContext.Create(spatialReference));
    }

    /// <summary>Creates physical metrics for an explicit grid size and optional <see cref="MapSpatialContext"/>.</summary>
    public static PhysicalGridMetrics Create(MapSpatialContext? spatialContext, int width, int height)
    {
        var safeWidth = Math.Max(1, width);
        var safeHeight = Math.Max(1, height);
        var useContext = spatialContext is not null &&
                         spatialContext.SpatialReference.GridWidth == safeWidth &&
                         spatialContext.SpatialReference.GridHeight == safeHeight;

        var unitsPerCell = useContext ? spatialContext!.SpatialReference.UnitsPerCell : 1.0;
        var isSpherical = !useContext || spatialContext!.SpatialReference.WorldModel.Kind == WorldModelKind.Spherical;
        var radiusKm = useContext && isSpherical
            ? (spatialContext!.SpatialReference.WorldModel.PlanetRadiusKilometers ?? DefaultPlanetRadiusKm)
            : DefaultPlanetRadiusKm;
        var lonSpanDeg = useContext ? spatialContext!.SpatialReference.Longitude.SpanDegrees : 360.0;
        var latSpanDeg = useContext ? spatialContext!.SpatialReference.Coverage.LatitudeSpan : 180.0;
        var dLonRad = (lonSpanDeg / safeWidth) * DegreesToRadians;
        var rows = new PhysicalRowMetric[safeHeight];
        var totalAreaKm2 = 0.0;

        if (!isSpherical)
        {
            var stepXKm = Math.Max(1e-3, radiusKm * dLonRad);
            var stepYKm = Math.Max(1e-3, radiusKm * (latSpanDeg / safeHeight) * DegreesToRadians);
            var diagKm = Math.Sqrt(stepXKm * stepXKm + stepYKm * stepYKm);
            var areaKm2 = Math.Max(1e-4, stepXKm * stepYKm);

            for (var y = 0; y < safeHeight; y++)
            {
                var latDeg = useContext
                    ? spatialContext!.GridToGeographic(new GridCoordinate(0.5, y + 0.5)).LatitudeDegrees
                    : 90.0 - ((y + 0.5) / safeHeight) * 180.0;
                rows[y] = new PhysicalRowMetric(latDeg * DegreesToRadians, 1.0, stepXKm, stepYKm, diagKm, areaKm2);
                totalAreaKm2 += areaKm2 * safeWidth;
            }

            return new PhysicalGridMetrics(safeWidth, safeHeight, unitsPerCell, false, radiusKm, rows, totalAreaKm2);
        }

        var radiusSq = radiusKm * radiusKm;
        for (var y = 0; y < safeHeight; y++)
        {
            double northLatDeg;
            double southLatDeg;
            if (useContext)
            {
                northLatDeg = spatialContext!.GridToGeographic(new GridCoordinate(0.5, y)).LatitudeDegrees;
                southLatDeg = spatialContext.GridToGeographic(new GridCoordinate(0.5, y + 1.0)).LatitudeDegrees;
            }
            else
            {
                northLatDeg = 90.0 - (y / (double)safeHeight) * 180.0;
                southLatDeg = 90.0 - ((y + 1.0) / safeHeight) * 180.0;
            }

            var northRad = Math.Clamp(northLatDeg, -90.0, 90.0) * DegreesToRadians;
            var southRad = Math.Clamp(southLatDeg, -90.0, 90.0) * DegreesToRadians;
            var centerRad = 0.5 * (northRad + southRad);
            var cosLat = Math.Max(MinCosLatitude, Math.Cos(centerRad));
            var dLatRad = Math.Abs(northRad - southRad);

            var stepYKm = Math.Max(1e-3, radiusKm * dLatRad);
            var stepXKm = Math.Max(1e-3, radiusKm * cosLat * dLonRad);
            var diagKm = Math.Sqrt(stepXKm * stepXKm + stepYKm * stepYKm);
            var areaKm2 = Math.Max(1e-4, radiusSq * dLonRad * Math.Abs(Math.Sin(northRad) - Math.Sin(southRad)));

            rows[y] = new PhysicalRowMetric(centerRad, cosLat, stepXKm, stepYKm, diagKm, areaKm2);
            totalAreaKm2 += areaKm2 * safeWidth;
        }

        return new PhysicalGridMetrics(safeWidth, safeHeight, unitsPerCell, true, radiusKm, rows, totalAreaKm2);
    }

    /// <summary>Returns the physical metrics for row <paramref name="y"/> (clamped to valid grid rows).</summary>
    public PhysicalRowMetric GetRow(int y) => _rows[Math.Clamp(y, 0, Height - 1)];

    /// <summary>Returns the physical metrics at canonical map-unit coordinate <paramref name="mapY"/>.</summary>
    public PhysicalRowMetric GetRowAtMapY(double mapY)
    {
        var cellY = (int)Math.Floor(mapY / Math.Max(1e-9, UnitsPerCell));
        return GetRow(cellY);
    }

    /// <summary>Computes the symmetric physical step length in kilometers between adjacent cells.</summary>
    public double StepCostKm(int fromY, int toY, int dx, int dy)
    {
        var r0 = _rows[Math.Clamp(fromY, 0, Height - 1)];
        if (dy == 0)
            return r0.StepXKm;

        var r1 = _rows[Math.Clamp(toY, 0, Height - 1)];
        var dyKm = 0.5 * (r0.StepYKm + r1.StepYKm);
        if (dx == 0)
            return dyKm;

        var dxKm = 0.5 * (r0.StepXKm + r1.StepXKm);
        return Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
    }

    /// <summary>Converts a physical target diameter in kilometers to equal-area circle area in km².</summary>
    public static double DiameterKmToAreaKm2(double diameterKm) => Math.PI * 0.25 * diameterKm * diameterKm;

    /// <summary>Converts a physical area in km² to its equal-area circle diameter in kilometers.</summary>
    public static double AreaKm2ToEquivalentDiameterKm(double areaKm2) =>
        areaKm2 <= 0 ? 0.0 : 2.0 * Math.Sqrt(areaKm2 / Math.PI);

    /// <summary>
    /// Converts a physical distance in kilometers at canonical map-unit Y coordinate <paramref name="mapY"/>
    /// into canonical map units using the local geometric-mean cell scale.
    /// </summary>
    public double KmToMapUnitsAtMapY(double distanceKm, double mapY)
    {
        var row = GetRowAtMapY(mapY);
        var localCellKm = Math.Max(1e-3, Math.Sqrt(row.AreaKm2));
        return (distanceKm / localCellKm) * UnitsPerCell;
    }

    /// <summary>
    /// Estimates the physical surface area in km² of a polygon in canonical <c>GridMapUnits</c>
    /// by integrating its planar area across latitude rows (using Green's theorem with per-row spherical area density).
    /// </summary>
    public double EstimatePolygonAreaKm2(Polygon polygon)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        if (polygon.IsEmpty)
            return 0.0;

        var invCellArea = 1.0 / Math.Max(1e-12, UnitsPerCell * UnitsPerCell);
        if (!IsSpherical)
            return polygon.Area * invCellArea * _rows[0].AreaKm2;

        // Fast exact-at-midpoint Green's theorem integration: sum signed trapezoid areas weighted by local row AreaKm2.
        // For polygons spanning multiple latitude rows this accurately reflects cos(lat) variation without allocating clips.
        var areaKm2 = Math.Abs(ComputeWeightedRingAreaKm2(polygon.ExteriorRing, invCellArea));
        for (var i = 0; i < polygon.NumInteriorRings; i++)
            areaKm2 -= Math.Abs(ComputeWeightedRingAreaKm2(polygon.GetInteriorRingN(i), invCellArea));

        return Math.Max(0.0, areaKm2);
    }

    private double ComputeWeightedRingAreaKm2(LineString ring, double invCellArea)
    {
        var coords = ring.Coordinates;
        if (coords.Length < 4)
            return 0.0;

        // Use vertical-strip Green's theorem: Area = 0.5 * sum (x0 - x1) * (y0 + y1) -> better:
        // Shift y by ring midpoint to maximize numerical accuracy while weighting each trapezoid by row AreaKm2.
        var invUnits = 1.0 / Math.Max(1e-9, UnitsPerCell);
        var refY = 0.5 * (ring.EnvelopeInternal.MinY + ring.EnvelopeInternal.MaxY);
        var sum = 0.0;

        for (var i = 0; i < coords.Length - 1; i++)
        {
            var x0 = coords[i].X;
            var y0 = coords[i].Y;
            var x1 = coords[i + 1].X;
            var y1 = coords[i + 1].Y;
            var dx = x1 - x0;
            if (Math.Abs(dx) <= 1e-15)
                continue;

            var midY = 0.5 * (y0 + y1);
            var cellY0 = (int)Math.Floor(Math.Min(y0, y1) * invUnits);
            var cellY1 = (int)Math.Floor(Math.Max(y0, y1) * invUnits);
            var rowAreaKm2 = cellY0 == cellY1
                ? _rows[Math.Clamp(cellY0, 0, Height - 1)].AreaKm2
                : AverageRowAreaKm2(cellY0, cellY1);

            // Signed trapezoid against refY: integral of (y - refY) dx * areaDensity.
            // Because areaDensity varies smoothly with y, sampling at the segment midpoint (between midY and refY)
            // is second-order accurate across latitude bands.
            var sampleRow = (int)Math.Floor(0.5 * (midY + refY) * invUnits);
            var weight = 0.5 * (rowAreaKm2 + _rows[Math.Clamp(sampleRow, 0, Height - 1)].AreaKm2);
            sum += dx * (midY - refY) * invCellArea * weight;
        }

        return sum;
    }

    private double AverageRowAreaKm2(int yMin, int yMax)
    {
        var start = Math.Clamp(yMin, 0, Height - 1);
        var end = Math.Clamp(yMax, 0, Height - 1);
        if (end <= start)
            return _rows[start].AreaKm2;

        // Sample up to 8 evenly spaced rows across the segment span.
        var count = end - start + 1;
        var step = Math.Max(1, count / 8);
        var sum = 0.0;
        var samples = 0;
        for (var y = start; y <= end; y += step)
        {
            sum += _rows[y].AreaKm2;
            samples++;
        }

        return samples > 0 ? sum / samples : _rows[start].AreaKm2;
    }
}
