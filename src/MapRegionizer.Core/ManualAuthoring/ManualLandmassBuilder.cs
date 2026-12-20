using System.Globalization;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.ManualAuthoring;

/// <summary>Builds authoritative vector landmasses from validated manual faces.</summary>
public sealed class ManualLandmassBuilder
{
    /// <summary>Unions non-empty region polygons into valid, canonically ordered vector <see cref="Landmass"/> components with deterministic 1-based IDs.</summary>
    /// <param name="regionPolygons">Validated region polygons in map units.</param>
    /// <param name="geometryFactory">Optional geometry factory parameter retained for caller compatibility.</param>
    /// <returns>Deterministically ordered landmasses built from the union of <paramref name="regionPolygons"/>.</returns>
    public IReadOnlyList<Landmass> Build(
        IEnumerable<Polygon> regionPolygons,
        GeometryFactory? geometryFactory = null)
    {
        ArgumentNullException.ThrowIfNull(regionPolygons);
        var polygons = regionPolygons.Where(polygon => !polygon.IsEmpty).Cast<Geometry>().ToArray();
        if (polygons.Length == 0)
            return [];

        var union = GeometryOverlayOps.UnaryUnion(polygons);
        if (union.IsEmpty)
            return [];
        if (!union.IsValid)
            union = union.Buffer(0);

        var components = ExtractPolygons(union)
            .Where(polygon => !polygon.IsEmpty && polygon.Area > 0)
            .OrderBy(polygon => CanonicalSortKey(polygon), StringComparer.Ordinal)
            .ToArray();

        return components
            .Select((polygon, index) => new Landmass(new LandmassId(index + 1), (Polygon)polygon.Copy()))
            .ToArray();
    }

    private static IEnumerable<Polygon> ExtractPolygons(Geometry geometry)
    {
        if (geometry is Polygon polygon)
        {
            yield return polygon;
            yield break;
        }

        for (var index = 0; index < geometry.NumGeometries; index++)
        {
            foreach (var child in ExtractPolygons(geometry.GetGeometryN(index)))
                yield return child;
        }
    }

    private static string CanonicalSortKey(Polygon polygon)
    {
        var envelope = polygon.EnvelopeInternal;
        var coordinates = polygon.Coordinates
            .Select(coordinate => string.Join(
                ",",
                RegionGeometryPrecision.Canonicalize(coordinate.X).ToString("R", CultureInfo.InvariantCulture),
                RegionGeometryPrecision.Canonicalize(coordinate.Y).ToString("R", CultureInfo.InvariantCulture)))
            .ToArray();
        return string.Join(
            "|",
            RegionGeometryPrecision.Canonicalize(envelope.MinX).ToString("R", CultureInfo.InvariantCulture),
            RegionGeometryPrecision.Canonicalize(envelope.MinY).ToString("R", CultureInfo.InvariantCulture),
            polygon.Area.ToString("R", CultureInfo.InvariantCulture),
            string.Join(";", coordinates));
    }
}
