using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Regions;

namespace MapRegionizer.Core.Generation;

/// <summary>
/// Explicit vector geometry supplied to a generation session. The mask remains
/// the raster input for simulation stages, while these landmasses remain the
/// authoritative coastline and region source.
/// </summary>
public sealed record MapGeometrySeed
{
    /// <summary>
    /// Creates an immutable geometry seed by defensively copying each landmass polygon.
    /// </summary>
    /// <param name="Landmasses">Authoritative landmass polygons in working-domain map units.</param>
    /// <param name="RegionDraft">Authoritative region draft aligned to <paramref name="Landmasses"/>.</param>
    public MapGeometrySeed(
        IReadOnlyList<Landmass> Landmasses,
        RegionDraft RegionDraft)
    {
        ArgumentNullException.ThrowIfNull(Landmasses);
        ArgumentNullException.ThrowIfNull(RegionDraft);
        this.Landmasses = Landmasses
            .Select(landmass => landmass with
            {
                Shape = (NetTopologySuite.Geometries.Polygon)landmass.Shape.Copy()
            })
            .ToArray();
        this.RegionDraft = RegionDraft;
    }

    /// <summary>Defensively copied authoritative landmass polygons.</summary>
    public IReadOnlyList<Landmass> Landmasses { get; }
    /// <summary>Authoritative region draft used in place of automatic drafting.</summary>
    public RegionDraft RegionDraft { get; }
}
