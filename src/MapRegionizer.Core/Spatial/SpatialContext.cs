using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;

namespace MapRegionizer.Core.Spatial;

/// <summary>Bidirectional mapping between continuous raster grid coordinates and geographic longitude/latitude degrees.</summary>
public interface IGridMapping
{
    /// <summary>Maps a continuous raster grid coordinate to a geographic coordinate in degrees.</summary>
    /// <param name="point">Continuous grid coordinate where (0, 0) is the northwest corner.</param>
    GeoCoordinate GridToGeographic(GridCoordinate point);
    /// <summary>Maps a geographic coordinate in degrees to a continuous raster grid coordinate.</summary>
    /// <param name="point">Geographic longitude/latitude coordinate in degrees.</param>
    GridCoordinate GeographicToGrid(GeoCoordinate point);
}

/// <summary>Discrete cell-connectivity topology defining how grid displacements and neighbor queries behave at map edges.</summary>
public interface IGridTopology
{
    /// <summary>
    /// Resolves a displacement according to world edge semantics. A false
    /// result means that the requested direction is an open boundary; callers
    /// must not implement wrapping or pole handling themselves.
    /// </summary>
    /// <param name="origin">Starting discrete grid cell.</param>
    /// <param name="dx">Horizontal cell displacement.</param>
    /// <param name="dy">Vertical cell displacement.</param>
    /// <param name="result">Resolved destination cell when the method returns <c>true</c>; otherwise <c>default</c>.</param>
    bool TryResolve(GridPoint origin, int dx, int dy, out GridPoint result);
    /// <summary>Enumerates valid 4-connected (cardinal) neighbors of <paramref name="point"/> in deterministic order.</summary>
    /// <param name="point">Origin grid cell.</param>
    IEnumerable<GridPoint> GetNeighbors4(GridPoint point);
    /// <summary>Enumerates valid 8-connected (cardinal and diagonal) neighbors of <paramref name="point"/> in deterministic order.</summary>
    /// <param name="point">Origin grid cell.</param>
    IEnumerable<GridPoint> GetNeighbors8(GridPoint point);
}

/// <summary>Distance metric operating in continuous raster grid coordinates.</summary>
public interface IGridMetric
{
    /// <summary>Computes the distance between two continuous grid coordinates in grid-cell units.</summary>
    /// <param name="a">First grid coordinate.</param>
    /// <param name="b">Second grid coordinate.</param>
    double Distance(GridCoordinate a, GridCoordinate b);
}

/// <summary>Distance metric operating on the abstract world surface in geographic coordinates.</summary>
public interface ISurfaceMetric
{
    /// <summary>Computes the surface distance between two geographic coordinates.</summary>
    /// <param name="a">First geographic coordinate in degrees.</param>
    /// <param name="b">Second geographic coordinate in degrees.</param>
    double Distance(GeoCoordinate a, GeoCoordinate b);
}

/// <summary>Bounded rectangular grid topology where all four edges are open boundaries (no wrapping).</summary>
public sealed class OpenRectangularTopology : IGridTopology
{
    /// <summary>Creates an open rectangular topology with positive grid dimensions.</summary>
    /// <param name="width">Grid width in cells.</param>
    /// <param name="height">Grid height in cells.</param>
    public OpenRectangularTopology(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
    }

    /// <summary>Gets the grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Gets the grid height in cells.</summary>
    public int Height { get; }

    /// <inheritdoc />
    public bool TryResolve(GridPoint origin, int dx, int dy, out GridPoint result)
    {
        var x = origin.X + dx;
        var y = origin.Y + dy;
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            result = default;
            return false;
        }

        result = new GridPoint(x, y);
        return true;
    }

    /// <inheritdoc />
    public IEnumerable<GridPoint> GetNeighbors4(GridPoint point)
    {
        foreach (var (dx, dy) in TopologyDirections.Cardinal)
        {
            if (TryResolve(point, dx, dy, out var neighbor))
                yield return neighbor;
        }
    }

    /// <inheritdoc />
    public IEnumerable<GridPoint> GetNeighbors8(GridPoint point)
    {
        foreach (var (dx, dy) in TopologyDirections.Eight)
        {
            if (TryResolve(point, dx, dy, out var neighbor))
                yield return neighbor;
        }
    }
}

/// <summary>Cylindrical grid topology that wraps horizontally along X while keeping north and south edges open.</summary>
public sealed class CylindricalXTopology : IGridTopology
{
    /// <summary>Creates a horizontally wrapping cylindrical topology with positive grid dimensions.</summary>
    /// <param name="width">Grid width in cells.</param>
    /// <param name="height">Grid height in cells.</param>
    public CylindricalXTopology(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
    }

    /// <summary>Gets the grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Gets the grid height in cells.</summary>
    public int Height { get; }

    /// <inheritdoc />
    public bool TryResolve(GridPoint origin, int dx, int dy, out GridPoint result)
    {
        var y = origin.Y + dy;
        if ((uint)y >= (uint)Height)
        {
            result = default;
            return false;
        }

        result = new GridPoint(NormalizeX(origin.X + dx, Width), y);
        return true;
    }

    /// <inheritdoc />
    public IEnumerable<GridPoint> GetNeighbors4(GridPoint point)
    {
        foreach (var (dx, dy) in TopologyDirections.Cardinal)
        {
            if (TryResolve(point, dx, dy, out var neighbor))
                yield return neighbor;
        }
    }

    /// <inheritdoc />
    public IEnumerable<GridPoint> GetNeighbors8(GridPoint point)
    {
        foreach (var (dx, dy) in TopologyDirections.Eight)
        {
            if (TryResolve(point, dx, dy, out var neighbor))
                yield return neighbor;
        }
    }

    /// <summary>Wraps an integer column index into <c>[0, width)</c>.</summary>
    /// <param name="x">Signed horizontal column index.</param>
    /// <param name="width">Grid width in cells.</param>
    public static int NormalizeX(int x, int width) => (x % width + width) % width;

    /// <summary>Returns the shortest signed horizontal displacement across a cylindrical seam of width <paramref name="width"/>.</summary>
    /// <param name="dx">Raw horizontal difference in cells.</param>
    /// <param name="width">Grid width in cells.</param>
    public static double WrappedDeltaX(double dx, int width)
    {
        if (Math.Abs(dx) <= width / 2.0)
            return dx;
        return dx > 0 ? dx - width : dx + width;
    }

    /// <summary>Returns the shortest signed horizontal displacement across this topology's cylindrical seam.</summary>
    /// <param name="dx">Raw horizontal difference in cells.</param>
    public double WrappedDeltaX(double dx)
    {
        return WrappedDeltaX(dx, Width);
    }
}

/// <summary>Equirectangular grid mapping where grid X is linear in longitude and grid Y is linear in latitude from north to south.</summary>
public sealed class EquirectangularGridMapping : IGridMapping
{
    private readonly MapSpatialReference _reference;

    /// <summary>Creates an equirectangular grid mapping for the validated spatial reference.</summary>
    /// <param name="reference">Validated map spatial reference.</param>
    public EquirectangularGridMapping(MapSpatialReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Validate();
        _reference = reference;
    }

    /// <inheritdoc />
    public GeoCoordinate GridToGeographic(GridCoordinate point)
    {
        var u = point.X / _reference.GridWidth;
        var v = point.Y / _reference.GridHeight;
        return new GeoCoordinate(
            _reference.Longitude.StartLongitudeDegrees + u * _reference.Longitude.SpanDegrees,
            _reference.NorthLatitude - v * _reference.Coverage.LatitudeSpan);
    }

    /// <inheritdoc />
    public GridCoordinate GeographicToGrid(GeoCoordinate point)
    {
        var longitudeDelta = LongitudeInterval.NormalizePositive(point.LongitudeDegrees - _reference.Longitude.StartLongitudeDegrees);
        if (Math.Abs(point.LongitudeDegrees - _reference.Longitude.EndLongitudeDegrees) <= 1e-10 ||
            Math.Abs(longitudeDelta - _reference.Longitude.SpanDegrees) <= 1e-10)
            longitudeDelta = _reference.Longitude.SpanDegrees;

        return new GridCoordinate(
            longitudeDelta / _reference.Longitude.SpanDegrees * _reference.GridWidth,
            (_reference.NorthLatitude - point.LatitudeDegrees) / _reference.Coverage.LatitudeSpan * _reference.GridHeight);
    }
}

/// <summary>Mapping for projected Mercator grids; also useful to output geographic coordinates.</summary>
public sealed class WebMercatorGridMapping : IGridMapping
{
    /// <summary>Maximum supported Web Mercator latitude magnitude in degrees (approximately 85.051129°).</summary>
    public const double WebMercatorLatitudeLimit = 85.0511287798066;
    /// <summary>Relative tolerance allowed between projected cell width and height when enforcing square Web Mercator cells.</summary>
    public const double ProjectedCellAspectTolerance = 1e-6;

    private readonly MapSpatialReference _reference;
    private readonly double _northMercator;
    private readonly double _southMercator;

    /// <summary>Creates a Web Mercator grid mapping for the validated spatial reference.</summary>
    /// <param name="reference">Validated spatial reference with coverage within ±<see cref="WebMercatorLatitudeLimit"/> degrees.</param>
    public WebMercatorGridMapping(MapSpatialReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Validate();
        _reference = reference;
        _northMercator = MercatorY(reference.NorthLatitude);
        _southMercator = MercatorY(reference.SouthLatitude);

        if (reference.PreserveProjectedCellAspectRatio)
            ValidateProjectedCellAspectRatio(reference);
    }

    /// <inheritdoc />
    public GeoCoordinate GridToGeographic(GridCoordinate point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentOutOfRangeException(nameof(point), "Grid coordinates must be finite.");

        var u = point.X / _reference.GridWidth;
        var v = point.Y / _reference.GridHeight;
        var longitude = _reference.Longitude.StartLongitudeDegrees + u * _reference.Longitude.SpanDegrees;
        var mercatorY = _northMercator + v * (_southMercator - _northMercator);
        return new GeoCoordinate(longitude, InverseMercatorY(mercatorY));
    }

    /// <inheritdoc />
    public GridCoordinate GeographicToGrid(GeoCoordinate point)
    {
        var longitudeDelta = LongitudeInterval.NormalizePositive(point.LongitudeDegrees - _reference.Longitude.StartLongitudeDegrees);
        if (Math.Abs(point.LongitudeDegrees - _reference.Longitude.EndLongitudeDegrees) <= 1e-10 ||
            Math.Abs(longitudeDelta - _reference.Longitude.SpanDegrees) <= 1e-10)
            longitudeDelta = _reference.Longitude.SpanDegrees;

        var mercator = MercatorY(point.LatitudeDegrees);
        var result = new GridCoordinate(
            longitudeDelta / _reference.Longitude.SpanDegrees * _reference.GridWidth,
            (mercator - _northMercator) / (_southMercator - _northMercator) * _reference.GridHeight);
        if (!double.IsFinite(result.X) || !double.IsFinite(result.Y))
            throw new InvalidOperationException("Geographic coordinates could not be mapped to a finite grid coordinate.");
        return result;
    }

    /// <summary>Projects a latitude in degrees within ±<see cref="WebMercatorLatitudeLimit"/> to dimensionless Mercator Y.</summary>
    /// <param name="latitudeDegrees">Latitude in degrees.</param>
    public static double MercatorY(double latitudeDegrees)
    {
        if (!double.IsFinite(latitudeDegrees) || latitudeDegrees < -WebMercatorLatitudeLimit || latitudeDegrees > WebMercatorLatitudeLimit)
            throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), $"Mercator latitude must be within ±{WebMercatorLatitudeLimit:R} degrees.");

        var radians = latitudeDegrees * Math.PI / 180.0;
        return Math.Log(Math.Tan(Math.PI / 4 + radians / 2));
    }

    /// <summary>Inverts a dimensionless Mercator Y value to latitude in degrees.</summary>
    /// <param name="value">Finite dimensionless Mercator Y coordinate.</param>
    public static double InverseMercatorY(double value)
    {
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), "Mercator Y must be finite.");

        var latitude = Math.Atan(Math.Sinh(value)) * 180.0 / Math.PI;
        if (!double.IsFinite(latitude))
            throw new InvalidOperationException("Inverse Mercator produced a non-finite latitude.");
        return latitude;
    }

    /// <summary>Computes the projected width of a single Web Mercator grid cell in EPSG:3857 meters.</summary>
    /// <param name="reference">Validated spatial reference using <see cref="GridMappingKind.WebMercator"/>.</param>
    public static double ProjectedCellWidth(MapSpatialReference reference)
    {
        ValidateProjectedMetricReference(reference);
        var projectedWidth = WebMercator3857.EarthRadiusMeters * reference.Longitude.SpanDegrees * Math.PI / 180.0;
        return projectedWidth / reference.GridWidth;
    }

    /// <summary>Computes the projected height of a single Web Mercator grid cell in EPSG:3857 meters.</summary>
    /// <param name="reference">Validated spatial reference using <see cref="GridMappingKind.WebMercator"/>.</param>
    public static double ProjectedCellHeight(MapSpatialReference reference)
    {
        ValidateProjectedMetricReference(reference);
        var projectedHeight = WebMercator3857.EarthRadiusMeters *
                              Math.Abs(MercatorY(reference.NorthLatitude) - MercatorY(reference.SouthLatitude));
        return projectedHeight / reference.GridHeight;
    }

    /// <summary>Computes the ratio of <see cref="ProjectedCellWidth"/> to <see cref="ProjectedCellHeight"/> for a Web Mercator grid.</summary>
    /// <param name="reference">Validated spatial reference using <see cref="GridMappingKind.WebMercator"/>.</param>
    public static double ProjectedCellAspectRatio(MapSpatialReference reference) =>
        ProjectedCellWidth(reference) / ProjectedCellHeight(reference);

    private static void ValidateProjectedMetricReference(MapSpatialReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Validate();
        if (reference.GridMapping != GridMappingKind.WebMercator)
            throw new ArgumentException("Projected cell metrics require Web Mercator grid mapping.", nameof(reference));
    }

    private static void ValidateProjectedCellAspectRatio(MapSpatialReference reference)
    {
        var projectedCellWidth = ProjectedCellWidth(reference);
        var projectedCellHeight = ProjectedCellHeight(reference);
        var scale = Math.Max(projectedCellWidth, projectedCellHeight);
        if (!double.IsFinite(projectedCellWidth) || !double.IsFinite(projectedCellHeight) ||
            Math.Abs(projectedCellWidth - projectedCellHeight) > scale * ProjectedCellAspectTolerance)
        {
            throw new ArgumentException(
                $"Web Mercator projected cell dimensions must match when {nameof(MapSpatialReference.PreserveProjectedCellAspectRatio)} is enabled. " +
                $"Got {projectedCellWidth:R} m by {projectedCellHeight:R} m.",
                nameof(reference));
        }
    }
}

/// <summary>Euclidean distance metric in continuous raster grid coordinates.</summary>
public sealed class GridSamplingMetric : IGridMetric
{
    /// <inheritdoc />
    public double Distance(GridCoordinate a, GridCoordinate b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

/// <summary>Great-circle (haversine) surface distance metric on a sphere of configurable radius.</summary>
public sealed class SphericalSurfaceMetric : ISurfaceMetric
{
    private readonly double _radius;

    /// <summary>Creates a spherical surface metric with the given positive finite radius (in caller-defined units, defaulting to 1.0).</summary>
    /// <param name="radius">Positive finite sphere radius.</param>
    public SphericalSurfaceMetric(double radius = 1.0)
    {
        if (!double.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        _radius = radius;
    }

    /// <inheritdoc />
    public double Distance(GeoCoordinate a, GeoCoordinate b)
    {
        var lat1 = a.LatitudeDegrees * Math.PI / 180.0;
        var lat2 = b.LatitudeDegrees * Math.PI / 180.0;
        var dLat = lat2 - lat1;
        var dLon = LongitudeInterval.Normalize(b.LongitudeDegrees - a.LongitudeDegrees) * Math.PI / 180.0;
        var h = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return _radius * 2 * Math.Asin(Math.Sqrt(Math.Clamp(h, 0, 1)));
    }
}

/// <summary>Euclidean surface distance metric on a flat planar coordinate domain with no antimeridian wrapping.</summary>
public sealed class PlanarSurfaceMetric : ISurfaceMetric
{
    /// <inheritdoc />
    public double Distance(GeoCoordinate a, GeoCoordinate b)
    {
        // A planar world has no implicit antimeridian seam. Consumers that
        // want a periodic surface use SphericalSurfaceMetric instead.
        var dx = a.LongitudeDegrees - b.LongitudeDegrees;
        var dy = a.LatitudeDegrees - b.LatitudeDegrees;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

/// <summary>Resolved bundle of spatial reference metadata, grid mapping, edge topology, and distance metrics for a map.</summary>
public sealed class MapSpatialContext
{
    private MapSpatialContext(
        MapSpatialReference spatialReference,
        IGridMapping gridMapping,
        IGridTopology gridTopology,
        IGridMetric gridMetric,
        ISurfaceMetric surfaceMetric)
    {
        SpatialReference = spatialReference;
        GridMapping = gridMapping;
        GridTopology = gridTopology;
        GridMetric = gridMetric;
        SurfaceMetric = surfaceMetric;
    }

    /// <summary>Gets the validated spatial reference describing the grid and world surface.</summary>
    public MapSpatialReference SpatialReference { get; }
    /// <summary>Alias for <see cref="SpatialReference"/>.</summary>
    public MapSpatialReference Reference => SpatialReference;
    /// <summary>Gets the bidirectional mapping between grid coordinates and geographic degrees.</summary>
    public IGridMapping GridMapping { get; }
    /// <summary>Gets the discrete edge topology used for neighbor and boundary resolution.</summary>
    public IGridTopology GridTopology { get; }
    /// <summary>Gets the distance metric in continuous grid coordinates.</summary>
    public IGridMetric GridMetric { get; }
    /// <summary>Gets the distance metric on the abstract world surface.</summary>
    public ISurfaceMetric SurfaceMetric { get; }

    /// <summary>Maps a continuous grid coordinate to geographic degrees using <see cref="GridMapping"/>.</summary>
    /// <param name="point">Continuous grid coordinate.</param>
    public GeoCoordinate GridToGeographic(GridCoordinate point) => GridMapping.GridToGeographic(point);
    /// <summary>Maps a geographic coordinate in degrees to a continuous grid coordinate using <see cref="GridMapping"/>.</summary>
    /// <param name="point">Geographic coordinate in degrees.</param>
    public GridCoordinate GeographicToGrid(GeoCoordinate point) => GridMapping.GeographicToGrid(point);

    /// <summary>Validates <paramref name="reference"/> and constructs the matching <see cref="MapSpatialContext"/>.</summary>
    /// <param name="reference">Map spatial reference.</param>
    public static MapSpatialContext Create(MapSpatialReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Validate();

        IGridMapping mapping = reference.GridMapping switch
        {
            GridMappingKind.Equirectangular => new EquirectangularGridMapping(reference),
            GridMappingKind.WebMercator => new WebMercatorGridMapping(reference),
            _ => throw new InvalidOperationException($"Unknown grid mapping: {reference.GridMapping}.")
        };
        IGridTopology topology = reference.Topology switch
        {
            GridTopologyKind.OpenRectangular => new OpenRectangularTopology(reference.GridWidth, reference.GridHeight),
            GridTopologyKind.CylindricalX => new CylindricalXTopology(reference.GridWidth, reference.GridHeight),
            _ => throw new InvalidOperationException($"Unknown grid topology: {reference.Topology}.")
        };
        var surfaceMetric = reference.WorldModel.Kind == WorldModelKind.Spherical
            ? new SphericalSurfaceMetric(reference.WorldModel.PlanetRadius ?? 1.0) as ISurfaceMetric
            : new PlanarSurfaceMetric();
        return new MapSpatialContext(reference, mapping, topology, new GridSamplingMetric(), surfaceMetric);
    }

    /// <summary>Validates <paramref name="options"/> and builds a <see cref="MapSpatialContext"/> for the given grid dimensions.</summary>
    /// <param name="width">Grid width in cells.</param>
    /// <param name="height">Grid height in cells.</param>
    /// <param name="options">Spatial configuration options.</param>
    public static MapSpatialContext Create(int width, int height, MapSpatialOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return Create(options.CreateReference(width, height));
    }
}

/// <summary>Helper operations that dispatch topology-aware neighbor, wrapping, and open-boundary queries.</summary>
public static class GridTopologyMath
{
    /// <summary>Enumerates valid 4-connected neighbors of <paramref name="point"/> under <paramref name="topology"/>.</summary>
    /// <param name="topology">Grid topology.</param>
    /// <param name="point">Origin grid cell.</param>
    public static IEnumerable<GridPoint> GetNeighbors4(IGridTopology topology, GridPoint point) => topology.GetNeighbors4(point);
    /// <summary>Enumerates valid 8-connected neighbors of <paramref name="point"/> under <paramref name="topology"/>.</summary>
    /// <param name="topology">Grid topology.</param>
    /// <param name="point">Origin grid cell.</param>
    public static IEnumerable<GridPoint> GetNeighbors8(IGridTopology topology, GridPoint point) => topology.GetNeighbors8(point);

    /// <summary>Wraps <paramref name="x"/> into <c>[0, width)</c> when <paramref name="topology"/> is cylindrical; otherwise returns <paramref name="x"/> unchanged.</summary>
    /// <param name="topology">Grid topology.</param>
    /// <param name="x">Signed horizontal column index.</param>
    public static int NormalizeX(IGridTopology topology, int x)
    {
        return topology is CylindricalXTopology cylindrical
            ? CylindricalXTopology.NormalizeX(x, cylindrical.Width)
            : x;
    }

    /// <summary>Returns the shortest signed horizontal delta across the seam when <paramref name="topology"/> is cylindrical; otherwise returns <paramref name="dx"/> unchanged.</summary>
    /// <param name="topology">Grid topology.</param>
    /// <param name="dx">Raw horizontal difference in cells.</param>
    public static double WrappedDeltaX(IGridTopology topology, double dx)
    {
        return topology is CylindricalXTopology cylindrical ? cylindrical.WrappedDeltaX(dx) : dx;
    }

    /// <summary>Resolves a horizontal index <paramref name="x"/> from row 0 according to <paramref name="topology"/>.</summary>
    /// <param name="topology">Grid topology.</param>
    /// <param name="x">Horizontal cell displacement from column 0.</param>
    /// <param name="result">Resolved grid point if valid; otherwise <c>default</c>.</param>
    public static bool TryResolveX(IGridTopology topology, int x, out GridPoint result) =>
        topology.TryResolve(new GridPoint(0, 0), x, 0, out result);

    /// <summary>
    /// Returns whether any cardinal direction is an open world boundary at
    /// the cell. This is intentionally derived from <see cref="IGridTopology.TryResolve"/>
    /// so a future pole topology can change edge semantics without changing
    /// generators that classify boundary-connected components.
    /// </summary>
    /// <param name="topology">Grid topology.</param>
    /// <param name="point">Grid cell to test.</param>
    public static bool IsOpenBoundary(IGridTopology topology, GridPoint point)
    {
        ArgumentNullException.ThrowIfNull(topology);
        foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
        {
            if (!topology.TryResolve(point, dx, dy, out _))
                return true;
        }

        return false;
    }
}

internal static class TopologyDirections
{
    // Preserve the traversal order used by the legacy raster helpers. This is
    // observable in deterministic priority-queue tie breaks.
    public static readonly (int Dx, int Dy)[] Cardinal = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    public static readonly (int Dx, int Dy)[] Eight =
    [
        (-1, -1), (0, -1), (1, -1),
        (-1, 0), (1, 0),
        (-1, 1), (0, 1), (1, 1)
    ];
}
