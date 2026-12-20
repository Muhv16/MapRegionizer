using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Overlay;

namespace MapRegionizer.Core.Regions;

/// <summary>
/// Defines the topology-comparison precision shared by landmass and region geometry.
/// </summary>
public static class RegionGeometryPrecision
{
    /// <summary>Number of fractional decimal places retained for canonical coordinate rounding.</summary>
    public const int DecimalPlaces = 6;
    /// <summary>Fixed-precision scale factor (<c>10^DecimalPlaces</c>) used for snap-rounding.</summary>
    public const double Scale = 1_000_000d;
    /// <summary>Maximum distance in canonical map units within which two coordinates are treated as equivalent.</summary>
    public const double LengthTolerance = 1d / Scale;

    internal static PrecisionModel PrecisionModel { get; } = new(Scale);

    /// <summary>Rounds a finite coordinate value to <see cref="DecimalPlaces"/> decimal places and normalizes <c>-0.0</c> to <c>0.0</c>.</summary>
    /// <param name="value">Coordinate value in canonical map units.</param>
    /// <returns>The canonicalized value, or <paramref name="value"/> unchanged if non-finite.</returns>
    public static double Canonicalize(double value)
    {
        if (!double.IsFinite(value))
            return value;

        var rounded = Math.Round(value * Scale, MidpointRounding.AwayFromZero) / Scale;
        return rounded == -0.0 ? 0.0 : rounded;
    }

    internal static Coordinate Canonicalize(Coordinate coordinate) =>
        new(Canonicalize(coordinate.X), Canonicalize(coordinate.Y));

    /// <summary>Formats a coordinate as a fixed-precision key suitable for deterministic topology lookups.</summary>
    /// <param name="coordinate">Coordinate to format.</param>
    /// <returns>A string key formatted to six decimal places.</returns>
    public static string GetCoordinateKey(Coordinate coordinate) => $"{coordinate.X:F6},{coordinate.Y:F6}";

    /// <summary>Builds an orientation-independent key for the line segment connecting two coordinates.</summary>
    /// <param name="first">First segment endpoint.</param>
    /// <param name="second">Second segment endpoint.</param>
    /// <returns>A canonical undirected segment key ordered lexicographically by endpoint key.</returns>
    public static string GetUndirectedSegmentKey(Coordinate first, Coordinate second)
    {
        var firstKey = GetCoordinateKey(first);
        var secondKey = GetCoordinateKey(second);
        return string.CompareOrdinal(firstKey, secondKey) <= 0 ? $"{firstKey}|{secondKey}" : $"{secondKey}|{firstKey}";
    }

    /// <summary>Determines whether two coordinates are within <see cref="LengthTolerance"/> along both axes.</summary>
    /// <param name="first">First coordinate.</param>
    /// <param name="second">Second coordinate.</param>
    /// <returns><see langword="true"/> if both X and Y differences are within <see cref="LengthTolerance"/>.</returns>
    public static bool IsEquivalent(Coordinate first, Coordinate second) =>
        Math.Abs(first.X - second.X) <= LengthTolerance
        && Math.Abs(first.Y - second.Y) <= LengthTolerance;

    /// <summary>Computes the area tolerance scaled by a geometry's perimeter length for overlap, gap, and sliver checks.</summary>
    /// <param name="geometry">Geometry whose perimeter determines the tolerance band.</param>
    /// <returns>Area tolerance in squared canonical map units.</returns>
    public static double GetAreaTolerance(Geometry geometry) => Math.Max(1, geometry.Length) * LengthTolerance;

    /// <summary>
    /// Evaluates a binary overlay in canonical <c>GridMapUnits</c> via <see cref="GeometryOverlayOps"/> at the shared
    /// <see cref="PrecisionModel"/>.
    /// </summary>
    internal static Geometry Overlay(Geometry first, Geometry second, SpatialFunction operation) =>
        GeometryOverlayOps.Overlay(first, second, operation);

    internal static Geometry Intersection(Geometry first, Geometry second) =>
        GeometryOverlayOps.Intersection(first, second);

    internal static Geometry Difference(Geometry first, Geometry second) =>
        GeometryOverlayOps.Difference(first, second);

    internal static Geometry Union(Geometry first, Geometry second) =>
        GeometryOverlayOps.Union(first, second);

    internal static Geometry UnaryUnion(IReadOnlyCollection<Geometry> geometries) =>
        GeometryOverlayOps.UnaryUnion(geometries);
}
