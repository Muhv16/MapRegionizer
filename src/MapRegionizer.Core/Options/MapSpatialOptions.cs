#pragma warning disable CS0618

using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Options;

/// <summary>Generation-time spatial semantics. Output coordinate choices are separate.</summary>
public sealed record MapSpatialOptions
{
    /// <summary>Planetary surface geometry model (spherical or planar). Defaults to <see cref="WorldModelDescriptor.Spherical"/>.</summary>
    public WorldModelDescriptor WorldModel { get; init; } = WorldModelDescriptor.Spherical();
    /// <summary>Geographic extent (global or regional bounds) represented by the grid. Defaults to <see cref="MapCoverage.Global"/>.</summary>
    public MapCoverage Coverage { get; init; } = MapCoverage.Global();
    /// <summary>Mapping between raster cell indices and geographic coordinates. Defaults to <see cref="GridMappingKind.Equirectangular"/>.</summary>
    public GridMappingKind GridMapping { get; init; } = GridMappingKind.Equirectangular;
    /// <summary>Edge-wrapping topology of the raster grid. Defaults to <see cref="GridTopologyKind.CylindricalX"/>; regional coverage without legacy compatibility requires open X edges.</summary>
    public GridTopologyKind Topology { get; init; } = GridTopologyKind.CylindricalX;
    /// <summary>Canonical map units per raster cell (must be finite and &gt; 0). Defaults to <c>1.0</c>.</summary>
    public double UnitsPerCell { get; init; } = 1.0;
    /// <summary>
    /// Requires Web Mercator sampling cells to have equal projected X/Y size.
    /// The check is applied when grid dimensions are known.
    /// </summary>
    public bool PreserveProjectedCellAspectRatio { get; init; } = true;
    /// <summary>Historical behavior profile preserving pre-spatial-refactor semantics where requested. Defaults to <see cref="LegacyCompatibilityProfile.None"/>.</summary>
    public LegacyCompatibilityProfile LegacyCompatibility { get; init; } = LegacyCompatibilityProfile.None;

    /// <summary>Obsolete alias for <see cref="UnitsPerCell"/>.</summary>
    [Obsolete("Use UnitsPerCell. This alias is retained for legacy configuration compatibility.")]
    public double PixelSize
    {
        get => UnitsPerCell;
        init => UnitsPerCell = value;
    }

    /// <summary>Creates the historical default spatial configuration (<see cref="LegacyCompatibilityProfile.EquirectangularWorld"/>).</summary>
    public static MapSpatialOptions LegacyDefault() => new()
    {
        LegacyCompatibility = LegacyCompatibilityProfile.EquirectangularWorld
    };

    /// <summary>Translates an obsolete <see cref="MapProjectionMode"/> and cell scale into explicit <see cref="MapSpatialOptions"/>.</summary>
    public static MapSpatialOptions FromLegacy(MapProjectionMode projectionMode, double unitsPerCell = 1.0) =>
        projectionMode switch
        {
            MapProjectionMode.EquirectangularWorld => new MapSpatialOptions
            {
                UnitsPerCell = unitsPerCell,
                LegacyCompatibility = LegacyCompatibilityProfile.EquirectangularWorld
            },
            // Historically Flat and Regional only changed a subset of shape
            // extraction/lake edge policies. Preserve those semantics explicitly
            // instead of claiming a new projection contract for them.
            MapProjectionMode.Flat => new MapSpatialOptions
            {
                UnitsPerCell = unitsPerCell,
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-180, 360), -90, 90),
                Topology = GridTopologyKind.CylindricalX,
                LegacyCompatibility = LegacyCompatibilityProfile.Flat
            },
            MapProjectionMode.Regional => new MapSpatialOptions
            {
                UnitsPerCell = unitsPerCell,
                WorldModel = WorldModelDescriptor.Planar(),
                Coverage = MapCoverage.Regional(new LongitudeInterval(-180, 360), -90, 90),
                Topology = GridTopologyKind.CylindricalX,
                LegacyCompatibility = LegacyCompatibilityProfile.Regional
            },
            _ => throw new ArgumentOutOfRangeException(nameof(projectionMode), projectionMode, "Unknown legacy projection mode.")
        };

    /// <summary>Validates cell scale, descriptors, Web Mercator latitude bounds, and regional topology invariants.</summary>
    public void Validate()
    {
        if (!double.IsFinite(UnitsPerCell) || UnitsPerCell <= 0)
            throw new ArgumentOutOfRangeException(nameof(UnitsPerCell), "Units per cell must be finite and greater than zero.");
        if (!Enum.IsDefined(GridMapping))
            throw new ArgumentOutOfRangeException(nameof(GridMapping), "Unknown grid mapping.");
        if (!Enum.IsDefined(Topology))
            throw new ArgumentOutOfRangeException(nameof(Topology), "Unknown grid topology.");
        if (!Enum.IsDefined(LegacyCompatibility))
            throw new ArgumentOutOfRangeException(nameof(LegacyCompatibility), "Unknown legacy compatibility profile.");
        if (WorldModel is null)
            throw new ArgumentNullException(nameof(WorldModel));
        if (Coverage is null)
            throw new ArgumentNullException(nameof(Coverage));
        WorldModel.Validate();
        Coverage.Validate();

        if (GridMapping == GridMappingKind.WebMercator &&
            (Coverage.SouthLatitude < -WebMercatorGridMapping.WebMercatorLatitudeLimit ||
             Coverage.NorthLatitude > WebMercatorGridMapping.WebMercatorLatitudeLimit))
        {
            throw new ArgumentException("Web Mercator coverage must stay within the mathematical poles.", nameof(Coverage));
        }

        // The old Flat/Regional projection modes used a full-width cylindrical
        // raster despite their historical name. Keep that behavior at the
        // compatibility boundary; new regional configurations must make the
        // open-edge policy explicit.
        if (Coverage.Kind == MapCoverageKind.Regional &&
            Topology == GridTopologyKind.CylindricalX &&
            LegacyCompatibility == LegacyCompatibilityProfile.None)
            throw new ArgumentException("Regional coverage uses open X edges; cylindrical topology is reserved for full-world coverage.", nameof(Topology));
    }

    /// <summary>Creates the immutable canonical descriptor for a raster size.</summary>
    public MapSpatialReference CreateReference(int width, int height)
    {
        var reference = new MapSpatialReference
        {
            GridWidth = width,
            GridHeight = height,
            UnitsPerCell = UnitsPerCell,
            WorldModel = WorldModel,
            Coverage = Coverage,
            GridMapping = GridMapping,
            Topology = Topology,
            CanonicalCoordinates = CoordinateSpaceKind.GridMapUnits,
            LegacyCompatibility = LegacyCompatibility,
            PreserveProjectedCellAspectRatio = PreserveProjectedCellAspectRatio
        };
        reference.Validate();
        return reference;
    }
}
