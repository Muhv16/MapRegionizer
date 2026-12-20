using MapRegionizer.Core.Regions;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;

namespace MapRegionizer.Core.Spatial;

/// <summary>
/// Centralizes NetTopologySuite boolean overlay operations across <c>MapRegionizer.Core</c> so vector
/// stages never invoke legacy <c>OverlayOp</c> directly.
/// </summary>
/// <remarks>
/// Two explicit modes are provided:
/// <list type="bullet">
/// <item>
/// <description>
/// Canonical <c>1e-6</c> snap-rounding operations (<see cref="Intersection"/>, <see cref="Difference"/>,
/// <see cref="Union"/>, <see cref="UnaryUnion"/>) use <see cref="OverlayNG"/> / <see cref="UnaryUnionNG"/>
/// at <see cref="RegionGeometryPrecision.PrecisionModel"/> (<c>1e-6</c>), falling back to
/// <see cref="OverlayNGRobust"/> if snap-rounding throws a <see cref="TopologyException"/>. Use these
/// on already-canonicalized <c>1e-6</c> region/manual-authoring topology and contract validation.
/// </description>
/// </item>
/// <item>
/// <description>
/// Floating-first robust operations (<see cref="RobustIntersection"/>, <see cref="RobustDifference"/>,
/// <see cref="RobustUnion"/>, <see cref="RobustUnaryUnion"/>) use <see cref="OverlayNGRobust"/> without
/// forcing a <c>1e-6</c> scale, suitable for intermediate un-canonicalized generation stages (avoiding
/// mixed-precision seams before canonicalization) and projected/geographic output coordinates.
/// </description>
/// </item>
/// </list>
/// </remarks>
internal static class GeometryOverlayOps
{
    public static Geometry Overlay(Geometry first, Geometry second, SpatialFunction operation)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        try
        {
            return OverlayNG.Overlay(first, second, operation, RegionGeometryPrecision.PrecisionModel);
        }
        catch (TopologyException)
        {
            return OverlayNGRobust.Overlay(first, second, operation);
        }
    }

    public static Geometry Intersection(Geometry first, Geometry second) =>
        Overlay(first, second, SpatialFunction.Intersection);

    public static Geometry Difference(Geometry first, Geometry second) =>
        Overlay(first, second, SpatialFunction.Difference);

    public static Geometry Union(Geometry first, Geometry second) =>
        Overlay(first, second, SpatialFunction.Union);

    public static Geometry UnaryUnion(IReadOnlyCollection<Geometry> geometries, GeometryFactory? emptyFactory = null)
    {
        ArgumentNullException.ThrowIfNull(geometries);
        if (geometries.Count == 0)
            return (emptyFactory ?? new GeometryFactory()).CreateGeometryCollection([]);

        try
        {
            return UnaryUnionNG.Union(geometries, RegionGeometryPrecision.PrecisionModel);
        }
        catch (TopologyException)
        {
            return OverlayNGRobust.Union(geometries);
        }
    }

    public static Geometry RobustIntersection(Geometry first, Geometry second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return OverlayNGRobust.Overlay(first, second, SpatialFunction.Intersection);
    }

    public static Geometry RobustDifference(Geometry first, Geometry second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return OverlayNGRobust.Overlay(first, second, SpatialFunction.Difference);
    }

    public static Geometry RobustUnion(Geometry first, Geometry second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return OverlayNGRobust.Overlay(first, second, SpatialFunction.Union);
    }

    public static Geometry RobustUnaryUnion(IReadOnlyCollection<Geometry> geometries, GeometryFactory? emptyFactory = null)
    {
        ArgumentNullException.ThrowIfNull(geometries);
        if (geometries.Count == 0)
            return (emptyFactory ?? new GeometryFactory()).CreateGeometryCollection([]);

        return OverlayNGRobust.Union(geometries);
    }
}
