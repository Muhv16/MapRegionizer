using System.Globalization;

namespace MapRegionizer.Core.Domain;

/// <summary>Describes the abstract surface represented by a generated map.</summary>
public enum WorldModelKind
{
    /// <summary>A flat, bounded planar surface with no spherical curvature or implicit antimeridian seam.</summary>
    Planar,
    /// <summary>A spherical surface with optional physical planet radius scaling.</summary>
    Spherical
}

/// <summary>Unit of <see cref="WorldModelDescriptor.PlanetRadius"/>. Defaults to kilometers.</summary>
public enum PlanetRadiusUnit
{
    /// <summary>Radius is expressed in kilometers.</summary>
    Kilometers,
    /// <summary>Radius is expressed in meters.</summary>
    Meters
}

/// <summary>
/// A world model descriptor. A spherical world is not implicitly the Earth; the
/// radius is a scale for consumers and physical calculations. When specified,
/// <see cref="PlanetRadius"/> defaults to kilometers (<see cref="PlanetRadiusUnit.Kilometers"/>)
/// unless <see cref="PlanetRadiusUnit.Meters"/> is explicitly requested.
/// </summary>
public sealed record WorldModelDescriptor
{
    /// <summary>Gets the abstract surface kind of the world.</summary>
    public WorldModelKind Kind { get; init; }
    /// <summary>Gets the optional physical planet radius in <see cref="PlanetRadiusUnit"/>, or <c>null</c> for a unit-scale or planar world.</summary>
    public double? PlanetRadius { get; init; }
    /// <summary>Gets the unit of <see cref="PlanetRadius"/>. Defaults to <see cref="PlanetRadiusUnit.Kilometers"/>.</summary>
    public PlanetRadiusUnit PlanetRadiusUnit { get; init; } = PlanetRadiusUnit.Kilometers;

    /// <summary>Gets <see cref="PlanetRadius"/> converted to kilometers, or <c>null</c> if unset.</summary>
    public double? PlanetRadiusKilometers => PlanetRadius.HasValue
        ? (PlanetRadiusUnit == PlanetRadiusUnit.Meters ? PlanetRadius.Value / 1000.0 : PlanetRadius.Value)
        : null;

    /// <summary>Gets <see cref="PlanetRadius"/> converted to meters, or <c>null</c> if unset.</summary>
    public double? PlanetRadiusMeters => PlanetRadius.HasValue
        ? (PlanetRadiusUnit == PlanetRadiusUnit.Meters ? PlanetRadius.Value : PlanetRadius.Value * 1000.0)
        : null;

    /// <summary>Creates a planar world model descriptor.</summary>
    public static WorldModelDescriptor Planar() => new() { Kind = WorldModelKind.Planar };

    /// <summary>Creates a spherical world model descriptor with an optional physical radius.</summary>
    /// <param name="planetRadius">Optional positive finite planet radius in <paramref name="unit"/>, or <c>null</c> for unit radius.</param>
    /// <param name="unit">Unit of <paramref name="planetRadius"/>.</param>
    public static WorldModelDescriptor Spherical(
        double? planetRadius = null,
        PlanetRadiusUnit unit = PlanetRadiusUnit.Kilometers)
    {
        if (!Enum.IsDefined(unit))
            throw new ArgumentOutOfRangeException(nameof(unit), "Unknown planet radius unit.");
        if (planetRadius is <= 0 or double.NaN or double.PositiveInfinity or double.NegativeInfinity)
            throw new ArgumentOutOfRangeException(nameof(planetRadius), "Planet radius must be finite and greater than zero.");

        return new WorldModelDescriptor
        {
            Kind = WorldModelKind.Spherical,
            PlanetRadius = planetRadius,
            PlanetRadiusUnit = unit
        };
    }

    /// <summary>Creates a spherical world model descriptor with a radius specified in kilometers.</summary>
    /// <param name="planetRadiusKilometers">Positive finite planet radius in kilometers.</param>
    public static WorldModelDescriptor SphericalKilometers(double planetRadiusKilometers) =>
        Spherical(planetRadiusKilometers, PlanetRadiusUnit.Kilometers);

    /// <summary>Creates a spherical world model descriptor with a radius specified in meters.</summary>
    /// <param name="planetRadiusMeters">Positive finite planet radius in meters.</param>
    public static WorldModelDescriptor SphericalMeters(double planetRadiusMeters) =>
        Spherical(planetRadiusMeters, PlanetRadiusUnit.Meters);

    /// <summary>Validates that the world model kind, radius, and unit satisfy domain invariants.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Kind))
            throw new ArgumentOutOfRangeException(nameof(Kind), "Unknown world model kind.");
        if (!Enum.IsDefined(PlanetRadiusUnit))
            throw new ArgumentOutOfRangeException(nameof(PlanetRadiusUnit), "Unknown planet radius unit.");

        if (PlanetRadius is <= 0 or double.NaN or double.PositiveInfinity or double.NegativeInfinity)
            throw new ArgumentOutOfRangeException(nameof(PlanetRadius), "Planet radius must be finite and greater than zero.");

        if (Kind == WorldModelKind.Planar && PlanetRadius.HasValue)
            throw new ArgumentException("A planar world cannot define a planet radius.", nameof(PlanetRadius));
        if (Kind == WorldModelKind.Planar && PlanetRadiusUnit != PlanetRadiusUnit.Kilometers)
            throw new ArgumentException("A planar world cannot define a non-default planet radius unit.", nameof(PlanetRadiusUnit));
    }
}

/// <summary>An oriented longitude interval that may cross the antimeridian.</summary>
public readonly record struct LongitudeInterval
{
    /// <summary>Creates an oriented longitude interval from a starting west longitude and positive eastward span.</summary>
    /// <param name="startLongitudeDegrees">Starting (west) longitude in degrees; normalized into [-180, 180).</param>
    /// <param name="spanDegrees">Positive eastward span in degrees within (0, 360].</param>
    public LongitudeInterval(double startLongitudeDegrees, double spanDegrees)
    {
        if (!double.IsFinite(startLongitudeDegrees))
            throw new ArgumentOutOfRangeException(nameof(startLongitudeDegrees), "Longitude must be finite.");
        if (!double.IsFinite(spanDegrees) || spanDegrees <= 0 || spanDegrees > 360)
            throw new ArgumentOutOfRangeException(nameof(spanDegrees), "Longitude span must be greater than zero and at most 360 degrees.");

        StartLongitudeDegrees = Normalize(startLongitudeDegrees);
        SpanDegrees = spanDegrees;
    }

    /// <summary>Gets the normalized western start longitude in degrees within [-180, 180).</summary>
    public double StartLongitudeDegrees { get; }
    /// <summary>Gets the eastward angular span in degrees within (0, 360].</summary>
    public double SpanDegrees { get; }

    /// <summary>Alias for <see cref="StartLongitudeDegrees"/>.</summary>
    public double Start => StartLongitudeDegrees;
    /// <summary>Alias for <see cref="SpanDegrees"/>.</summary>
    public double Span => SpanDegrees;

    /// <summary>Gets the unwrapped eastern end longitude in degrees (<see cref="StartLongitudeDegrees"/> + <see cref="SpanDegrees"/>).</summary>
    public double EndLongitudeDegrees => StartLongitudeDegrees + SpanDegrees;

    /// <summary>Alias for <see cref="EndLongitudeDegrees"/>.</summary>
    public double End => EndLongitudeDegrees;

    /// <summary>Gets the normalized western boundary longitude in degrees.</summary>
    public double WestLongitudeDegrees => StartLongitudeDegrees;

    /// <summary>Gets the eastern boundary longitude normalized into [-180, 180) degrees.</summary>
    public double EastLongitudeDegrees => Normalize(StartLongitudeDegrees + SpanDegrees);

    /// <summary>Gets whether the unwrapped interval extends beyond the ±180° antimeridian.</summary>
    public bool CrossesAntimeridian => EndLongitudeDegrees > 180 || EndLongitudeDegrees < -180;

    /// <summary>Creates an oriented eastward interval from western and eastern boundary longitudes in degrees.</summary>
    /// <param name="westLongitudeDegrees">Western boundary longitude in degrees.</param>
    /// <param name="eastLongitudeDegrees">Eastern boundary longitude in degrees; wraps by +360° if at or west of <paramref name="westLongitudeDegrees"/>.</param>
    public static LongitudeInterval FromWestEast(double westLongitudeDegrees, double eastLongitudeDegrees)
    {
        var start = Normalize(westLongitudeDegrees);
        var east = Normalize(eastLongitudeDegrees);
        var span = east - start;
        if (span <= 0)
            span += 360;

        return new LongitudeInterval(start, span);
    }

    /// <summary>Returns whether the given longitude in degrees lies within this interval (inclusive within floating-point tolerance).</summary>
    /// <param name="longitudeDegrees">Longitude in degrees to test.</param>
    public bool Contains(double longitudeDegrees)
    {
        if (!double.IsFinite(longitudeDegrees))
            return false;

        var delta = NormalizePositive(longitudeDegrees - StartLongitudeDegrees);
        return delta <= SpanDegrees + 1e-12;
    }

    /// <summary>Normalizes a longitude in degrees into [-180, 180).</summary>
    /// <param name="longitudeDegrees">Longitude in degrees.</param>
    public double NormalizeLongitude(double longitudeDegrees) => Normalize(longitudeDegrees);

    /// <summary>Validates that <see cref="StartLongitudeDegrees"/> is in [-180, 180) and <see cref="SpanDegrees"/> is in (0, 360].</summary>
    public void Validate()
    {
        if (!double.IsFinite(StartLongitudeDegrees) || StartLongitudeDegrees < -180 || StartLongitudeDegrees >= 180)
            throw new ArgumentOutOfRangeException(nameof(StartLongitudeDegrees), "Longitude start must be in [-180, 180) degrees.");
        if (!double.IsFinite(SpanDegrees) || SpanDegrees <= 0 || SpanDegrees > 360)
            throw new ArgumentOutOfRangeException(nameof(SpanDegrees), "Longitude span must be greater than zero and at most 360 degrees.");
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"{StartLongitudeDegrees.ToString("R", CultureInfo.InvariantCulture)}° + {SpanDegrees.ToString("R", CultureInfo.InvariantCulture)}°";

    /// <summary>Normalizes a finite longitude in degrees into the canonical half-open interval [-180, 180).</summary>
    /// <param name="longitudeDegrees">Finite longitude in degrees.</param>
    public static double Normalize(double longitudeDegrees)
    {
        if (!double.IsFinite(longitudeDegrees))
            throw new ArgumentOutOfRangeException(nameof(longitudeDegrees), "Longitude must be finite.");

        var normalized = longitudeDegrees % 360.0;
        if (normalized >= 180.0)
            normalized -= 360.0;
        if (normalized < -180.0)
            normalized += 360.0;
        return normalized == -0.0 ? 0.0 : normalized;
    }

    /// <summary>
    /// Normalizes a directed longitude delta to the positive interval [0, 360).
    /// Unlike <see cref="Normalize"/>, this preserves the direction of a
    /// coverage interval wider than 180 degrees.
    /// </summary>
    public static double NormalizePositive(double longitudeDegrees)
    {
        if (!double.IsFinite(longitudeDegrees))
            throw new ArgumentOutOfRangeException(nameof(longitudeDegrees), "Longitude must be finite.");

        var normalized = longitudeDegrees % 360.0;
        if (normalized < 0)
            normalized += 360.0;
        return normalized == -0.0 ? 0.0 : normalized;
    }
}

/// <summary>Whether coverage represents the whole longitude interval or a local window.</summary>
public enum MapCoverageKind
{
    /// <summary>Covers the full 360° longitude band.</summary>
    Global,
    /// <summary>Covers a bounded regional longitude and latitude window.</summary>
    Regional
}

/// <summary>Geographic extent represented by a generation grid.</summary>
public sealed record MapCoverage
{
    /// <summary>Gets whether the coverage is global or regional.</summary>
    public MapCoverageKind Kind { get; init; }
    /// <summary>Gets the oriented longitude interval covered by the map.</summary>
    public LongitudeInterval Longitude { get; init; }
    /// <summary>Alias for <see cref="Longitude"/>.</summary>
    public LongitudeInterval LongitudeInterval => Longitude;
    /// <summary>Gets the southern boundary latitude in degrees within [-90, 90].</summary>
    public double SouthLatitude { get; init; }
    /// <summary>Gets the northern boundary latitude in degrees within [-90, 90]; strictly greater than <see cref="SouthLatitude"/>.</summary>
    public double NorthLatitude { get; init; }

    /// <summary>Gets whether <see cref="Kind"/> is <see cref="MapCoverageKind.Global"/>.</summary>
    public bool IsGlobal => Kind == MapCoverageKind.Global;
    /// <summary>Gets the latitude span in degrees (<see cref="NorthLatitude"/> - <see cref="SouthLatitude"/>).</summary>
    public double LatitudeSpan => NorthLatitude - SouthLatitude;
    /// <summary>Gets the longitude span in degrees.</summary>
    public double LongitudeSpan => Longitude.SpanDegrees;
    /// <summary>Alias for <see cref="SouthLatitude"/>.</summary>
    public double South => SouthLatitude;
    /// <summary>Alias for <see cref="NorthLatitude"/>.</summary>
    public double North => NorthLatitude;
    /// <summary>Gets the normalized western boundary longitude in degrees.</summary>
    public double West => Longitude.StartLongitudeDegrees;
    /// <summary>Gets the normalized eastern boundary longitude in degrees.</summary>
    public double East => Longitude.EastLongitudeDegrees;

    /// <summary>Creates a validated global coverage spanning 360° of longitude.</summary>
    /// <param name="southLatitude">Southern latitude bound in degrees.</param>
    /// <param name="northLatitude">Northern latitude bound in degrees.</param>
    public static MapCoverage Global(double southLatitude = -90, double northLatitude = 90) =>
        Create(MapCoverageKind.Global, new LongitudeInterval(-180, 360), southLatitude, northLatitude);

    /// <summary>Creates a validated regional coverage from an oriented longitude interval and latitude bounds.</summary>
    /// <param name="longitude">Oriented longitude interval.</param>
    /// <param name="southLatitude">Southern latitude bound in degrees.</param>
    /// <param name="northLatitude">Northern latitude bound in degrees.</param>
    public static MapCoverage Regional(
        LongitudeInterval longitude,
        double southLatitude,
        double northLatitude) =>
        Create(MapCoverageKind.Regional, longitude, southLatitude, northLatitude);

    /// <summary>Creates a validated regional coverage from west/east longitudes and south/north latitudes in degrees.</summary>
    /// <param name="westLongitude">Western boundary longitude in degrees.</param>
    /// <param name="eastLongitude">Eastern boundary longitude in degrees.</param>
    /// <param name="southLatitude">Southern latitude bound in degrees.</param>
    /// <param name="northLatitude">Northern latitude bound in degrees.</param>
    public static MapCoverage Regional(
        double westLongitude,
        double eastLongitude,
        double southLatitude,
        double northLatitude) =>
        Regional(LongitudeInterval.FromWestEast(westLongitude, eastLongitude), southLatitude, northLatitude);

    /// <summary>Creates and validates a <see cref="MapCoverage"/> instance.</summary>
    /// <param name="kind">Global or regional coverage kind.</param>
    /// <param name="longitude">Oriented longitude interval.</param>
    /// <param name="southLatitude">Southern latitude bound in degrees.</param>
    /// <param name="northLatitude">Northern latitude bound in degrees.</param>
    public static MapCoverage Create(
        MapCoverageKind kind,
        LongitudeInterval longitude,
        double southLatitude,
        double northLatitude)
    {
        var coverage = new MapCoverage
        {
            Kind = kind,
            Longitude = longitude,
            SouthLatitude = southLatitude,
            NorthLatitude = northLatitude
        };
        coverage.Validate();
        return coverage;
    }

    /// <summary>Validates coverage kind, latitude bounds, longitude interval, and global 360° span invariant.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Kind))
            throw new ArgumentOutOfRangeException(nameof(Kind), "Unknown coverage kind.");
        if (!double.IsFinite(SouthLatitude) || SouthLatitude < -90 || SouthLatitude > 90)
            throw new ArgumentOutOfRangeException(nameof(SouthLatitude), "Latitude must be within -90..90 degrees.");
        if (!double.IsFinite(NorthLatitude) || NorthLatitude < -90 || NorthLatitude > 90)
            throw new ArgumentOutOfRangeException(nameof(NorthLatitude), "Latitude must be within -90..90 degrees.");
        if (SouthLatitude >= NorthLatitude)
            throw new ArgumentException("South latitude must be less than north latitude.", nameof(NorthLatitude));
        Longitude.Validate();
        if (Kind == MapCoverageKind.Global && Longitude.SpanDegrees < 360 - 1e-12)
            throw new ArgumentException("Global coverage must span the full 360 degrees of longitude.", nameof(Longitude));
    }
}

/// <summary>Projection mapping between raster grid coordinates and geographic longitude/latitude.</summary>
public enum GridMappingKind
{
    /// <summary>Linear mapping in both longitude and latitude.</summary>
    Equirectangular,
    /// <summary>Linear mapping in longitude and projected Web Mercator Y (within ±85.0511287798066° latitude).</summary>
    WebMercator
}

/// <summary>Edge-connectivity topology of the discrete generation grid.</summary>
public enum GridTopologyKind
{
    /// <summary>Bounded rectangle with open edges on all four sides (no wrapping).</summary>
    OpenRectangular,
    /// <summary>Wraps horizontally across the east-west seam while keeping north and south edges open.</summary>
    CylindricalX,

    // Short aliases make configuration convenient while retaining the explicit
    // names used by the spatial design.
    /// <summary>Short alias for <see cref="OpenRectangular"/>.</summary>
    Open = OpenRectangular,
    /// <summary>Short alias for <see cref="CylindricalX"/>.</summary>
    Cylindrical = CylindricalX
}

/// <summary>Coordinate space in which spatial points or geometries are expressed.</summary>
public enum CoordinateSpaceKind
{
    /// <summary>Canonical map-unit space scaled from grid coordinates by <see cref="MapSpatialReference.UnitsPerCell"/>.</summary>
    GridMapUnits,
    /// <summary>Geographic longitude and latitude in degrees.</summary>
    GeographicLongitudeLatitude,
    /// <summary>Projected spherical Web Mercator (EPSG:3857) in meters.</summary>
    WebMercator
}

/// <summary>
/// Historical projection compatibility profile. It records old edge policies
/// without turning the legacy enum into the new spatial model.
/// </summary>
public enum LegacyCompatibilityProfile
{
    /// <summary>No legacy edge-compatibility profile is applied.</summary>
    None,
    /// <summary>Historical global equirectangular world profile.</summary>
    EquirectangularWorld,
    /// <summary>Historical flat bounded map profile.</summary>
    Flat,
    /// <summary>Historical regional window profile.</summary>
    Regional
}

/// <summary>Continuous raster grid coordinate where integer values lie on cell corners and <c>(x + 0.5, y + 0.5)</c> is a cell center.</summary>
/// <param name="X">Horizontal grid coordinate in cells from the western edge.</param>
/// <param name="Y">Vertical grid coordinate in cells from the northern edge.</param>
public readonly record struct GridCoordinate(double X, double Y)
{
    /// <summary>Shifts this cell-origin coordinate by (+0.5, +0.5) to the center of the cell.</summary>
    public GridCoordinate ToCellCenter() => new(X + 0.5, Y + 0.5);
}

/// <summary>Geographic coordinate in decimal degrees.</summary>
/// <param name="LongitudeDegrees">Longitude in degrees.</param>
/// <param name="LatitudeDegrees">Latitude in degrees.</param>
public readonly record struct GeoCoordinate(double LongitudeDegrees, double LatitudeDegrees)
{
    /// <summary>Alias for <see cref="LongitudeDegrees"/>.</summary>
    public double Longitude => LongitudeDegrees;
    /// <summary>Alias for <see cref="LatitudeDegrees"/>.</summary>
    public double Latitude => LatitudeDegrees;
}

/// <summary>
/// Immutable metadata describing the canonical grid and its placement on the
/// abstract world surface.
/// </summary>
public sealed record MapSpatialReference
{
    /// <summary>Gets the raster width in cells; must be greater than zero.</summary>
    public int GridWidth { get; init; }
    /// <summary>Gets the raster height in cells; must be greater than zero.</summary>
    public int GridHeight { get; init; }
    /// <summary>Gets the canonical map-unit scale per grid cell; must be finite and greater than zero.</summary>
    public double UnitsPerCell { get; init; }
    /// <summary>Gets the abstract world surface model.</summary>
    public WorldModelDescriptor WorldModel { get; init; } = WorldModelDescriptor.Spherical();
    /// <summary>Gets the geographic extent represented by the grid.</summary>
    public MapCoverage Coverage { get; init; } = MapCoverage.Global();
    /// <summary>Gets the projection mapping between grid cells and geographic coordinates.</summary>
    public GridMappingKind GridMapping { get; init; } = GridMappingKind.Equirectangular;
    /// <summary>Gets the discrete edge topology of the grid.</summary>
    public GridTopologyKind Topology { get; init; } = GridTopologyKind.CylindricalX;
    /// <summary>Gets the canonical coordinate space of generated map geometries; must be <see cref="CoordinateSpaceKind.GridMapUnits"/>.</summary>
    public CoordinateSpaceKind CanonicalCoordinates { get; init; } = CoordinateSpaceKind.GridMapUnits;
    /// <summary>Gets whether Web Mercator grids enforce square projected cells within tolerance.</summary>
    public bool PreserveProjectedCellAspectRatio { get; init; } = true;
    /// <summary>Gets the historical compatibility profile associated with the spatial reference.</summary>
    public LegacyCompatibilityProfile LegacyCompatibility { get; init; } = LegacyCompatibilityProfile.None;

    /// <summary>Gets the total map width in canonical map units (<see cref="GridWidth"/> * <see cref="UnitsPerCell"/>).</summary>
    public double WidthInMapUnits => GridWidth * UnitsPerCell;
    /// <summary>Gets the total map height in canonical map units (<see cref="GridHeight"/> * <see cref="UnitsPerCell"/>).</summary>
    public double HeightInMapUnits => GridHeight * UnitsPerCell;
    /// <summary>Alias for <see cref="GridWidth"/>.</summary>
    public int Width => GridWidth;
    /// <summary>Alias for <see cref="GridHeight"/>.</summary>
    public int Height => GridHeight;
    /// <summary>Gets the covered longitude span in degrees.</summary>
    public double LongitudeSpan => Coverage.Longitude.SpanDegrees;
    /// <summary>Gets the southern boundary latitude in degrees.</summary>
    public double SouthLatitude => Coverage.SouthLatitude;
    /// <summary>Gets the northern boundary latitude in degrees.</summary>
    public double NorthLatitude => Coverage.NorthLatitude;
    /// <summary>Gets the covered longitude interval.</summary>
    public LongitudeInterval Longitude => Coverage.Longitude;

    /// <summary>Validates all spatial reference dimensions, descriptors, coverage bounds, and canonical space invariants.</summary>
    public void Validate()
    {
        if (GridWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(GridWidth), "Grid width must be greater than zero.");
        if (GridHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(GridHeight), "Grid height must be greater than zero.");
        if (!double.IsFinite(UnitsPerCell) || UnitsPerCell <= 0)
            throw new ArgumentOutOfRangeException(nameof(UnitsPerCell), "Units per cell must be finite and greater than zero.");
        if (WorldModel is null)
            throw new ArgumentNullException(nameof(WorldModel));
        if (Coverage is null)
            throw new ArgumentNullException(nameof(Coverage));
        if (!Enum.IsDefined(GridMapping))
            throw new ArgumentOutOfRangeException(nameof(GridMapping), "Unknown grid mapping.");
        if (!Enum.IsDefined(Topology))
            throw new ArgumentOutOfRangeException(nameof(Topology), "Unknown grid topology.");
        if (!Enum.IsDefined(CanonicalCoordinates))
            throw new ArgumentOutOfRangeException(nameof(CanonicalCoordinates), "Unknown canonical coordinate space.");
        if (!Enum.IsDefined(LegacyCompatibility))
            throw new ArgumentOutOfRangeException(nameof(LegacyCompatibility), "Unknown legacy compatibility profile.");
        WorldModel.Validate();
        Coverage.Validate();
        if (GridMapping == GridMappingKind.WebMercator &&
            (Coverage.SouthLatitude < -85.0511287798066 || Coverage.NorthLatitude > 85.0511287798066))
        {
            throw new ArgumentOutOfRangeException(
                nameof(Coverage),
                $"WebMercator coverage must be within ±{85.0511287798066:R} degrees of latitude.");
        }
        if (CanonicalCoordinates != CoordinateSpaceKind.GridMapUnits)
            throw new ArgumentException("Generated maps use GridMapUnits as their canonical coordinate space.", nameof(CanonicalCoordinates));
    }
}
