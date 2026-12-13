namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) raster storing tectonic plate IDs and <see cref="CrustKind"/> per grid cell.
/// </summary>
public sealed class TectonicPlateRaster
{
    private readonly short[] _plates;
    private readonly byte[] _crust;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }

    /// <summary>Initializes a new <see cref="TectonicPlateRaster"/> from row-major arrays of length <c>width * height</c>.</summary>
    public TectonicPlateRaster(int width, int height, short[] plates, byte[] crust)
    {
        if (plates.Length != width * height)
            throw new ArgumentException($"Plates array length must be {width * height}", nameof(plates));
        if (crust.Length != width * height)
            throw new ArgumentException($"Crust array length must be {width * height}", nameof(crust));

        Width = width;
        Height = height;
        _plates = plates;
        _crust = crust;
    }

    /// <summary>Returns the <see cref="TectonicPlateId"/> at <c>(x, y)</c>.</summary>
    public TectonicPlateId GetPlate(int x, int y)
    {
        var index = y * Width + x;
        return new TectonicPlateId(_plates[index]);
    }

    /// <summary>Returns the <see cref="TectonicPlateId"/> at <paramref name="point"/>.</summary>
    public TectonicPlateId GetPlate(GridPoint point) => GetPlate(point.X, point.Y);

    /// <summary>Returns the <see cref="CrustKind"/> at <c>(x, y)</c>.</summary>
    public CrustKind GetCrust(int x, int y)
    {
        var index = y * Width + x;
        return (CrustKind)_crust[index];
    }

    /// <summary>Returns the <see cref="CrustKind"/> at <paramref name="point"/>.</summary>
    public CrustKind GetCrust(GridPoint point) => GetCrust(point.X, point.Y);

    /// <summary>Row-major span of raw plate ID values.</summary>
    public ReadOnlySpan<short> PlatesSpan => _plates;
    /// <summary>Row-major span of raw <see cref="CrustKind"/> byte values.</summary>
    public ReadOnlySpan<byte> CrustSpan => _crust;
}

/// <summary>Assembled tectonic model combining plates, boundaries, raster assignments, and optional sub-layers.</summary>
/// <param name="Width">Grid width in cells.</param>
/// <param name="Height">Grid height in cells.</param>
/// <param name="Plates">All generated tectonic plates.</param>
/// <param name="Boundaries">Pairwise aggregated plate boundaries.</param>
/// <param name="Raster">Per-cell plate ID and crust raster.</param>
/// <param name="History">Optional simulated geological history.</param>
/// <param name="CrustFields">Optional detailed crust and age fields.</param>
/// <param name="PlateDomains">Optional plate domain model.</param>
/// <param name="BoundaryMap">Optional segmented plate boundary map.</param>
/// <param name="Features">Optional synthesized tectonic features and scalar fields.</param>
/// <param name="OrogenProvinces">Optional orogeny mountain-belt provinces.</param>
/// <param name="RiftProvinces">Optional rift provinces.</param>
/// <param name="CrustalArchitecture">Optional macro-crustal architecture extracted from the input mask.</param>
public sealed record TectonicPlateMap(
    int Width,
    int Height,
    IReadOnlyList<TectonicPlate> Plates,
    IReadOnlyList<PlateBoundary> Boundaries,
    TectonicPlateRaster Raster,
    TectonicHistory? History = null,
    CrustFieldMap? CrustFields = null,
    PlateDomainMap? PlateDomains = null,
    TectonicBoundaryMap? BoundaryMap = null,
    TectonicFeatureMap? Features = null,
    OrogenProvinceMap? OrogenProvinces = null,
    RiftProvinceMap? RiftProvinces = null,
    CrustalArchitectureMap? CrustalArchitecture = null);

/// <summary>Summary metadata and physical properties of a single tectonic plate.</summary>
/// <param name="Id">Unique plate identifier.</param>
/// <param name="Kind">Predominant plate crust classification.</param>
/// <param name="PointCount">Number of grid cells belonging to the plate.</param>
/// <param name="Centroid">Representative grid centroid.</param>
/// <param name="Motion">2D plate velocity vector.</param>
/// <param name="Activity">Normalized tectonic activity level.</param>
/// <param name="Density">Relative lithospheric density.</param>
/// <param name="Thickness">Relative lithospheric thickness.</param>
/// <param name="MeanOceanicAge">Mean oceanic crust age in Ma, if the plate contains oceanic crust.</param>
/// <param name="EulerPole">Optional geocentric Euler pole describing rigid-body spherical rotation.</param>
public sealed record TectonicPlate(
    TectonicPlateId Id,
    TectonicPlateKind Kind,
    int PointCount,
    GridPoint Centroid,
    GridVector Motion,
    double Activity,
    double Density,
    double Thickness,
    double? MeanOceanicAge,
    EulerPole? EulerPole = null);

/// <summary>Aggregated boundary between two adjacent tectonic plates.</summary>
/// <param name="PlateA">First plate identifier.</param>
/// <param name="PlateB">Second plate identifier.</param>
/// <param name="Points">Grid cells along the plate boundary.</param>
/// <param name="Kind">Dominant boundary kind.</param>
/// <param name="BoundaryMode">Detailed kinematic boundary mode.</param>
/// <param name="Convergence">Mean convergence component.</param>
/// <param name="Divergence">Mean divergence component.</param>
/// <param name="Shear">Mean strike-slip shear component.</param>
/// <param name="Activity">Mean boundary activity intensity.</param>
/// <param name="MeanOceanicAge">Mean oceanic crust age along the boundary in Ma.</param>
/// <param name="SubductingOceanicAge">Age in Ma of the subducting oceanic slab, if subducting.</param>
/// <param name="SubductingPlate">Identifier of the subducting plate, if applicable.</param>
/// <param name="Segments">Optional constituent boundary segments.</param>
/// <param name="SegmentIds">Optional IDs of constituent boundary segments.</param>
public sealed record PlateBoundary(
    TectonicPlateId PlateA,
    TectonicPlateId PlateB,
    IReadOnlyList<GridPoint> Points,
    PlateBoundaryKind Kind,
    BoundaryMode BoundaryMode,
    double Convergence,
    double Divergence,
    double Shear,
    double Activity,
    double? MeanOceanicAge,
    double? SubductingOceanicAge,
    TectonicPlateId? SubductingPlate,
    IReadOnlyList<PlateBoundarySegment>? Segments = null,
    IReadOnlyList<int>? SegmentIds = null);

/// <summary>Simulated ancient geological lineaments, events, cratons, and mantle hotspots.</summary>
/// <param name="Width">Grid width in cells.</param>
/// <param name="Height">Grid height in cells.</param>
/// <param name="Lineaments">Ancient linear tectonic structures (sutures, paleo-orogens, rifts).</param>
/// <param name="Events">Historical geological events.</param>
/// <param name="CratonCenters">Grid centers of stable continental cratons.</param>
/// <param name="Hotspots">Grid positions of mantle hotspots.</param>
public sealed record TectonicHistory(
    int Width,
    int Height,
    IReadOnlyList<TectonicLineament> Lineaments,
    IReadOnlyList<TectonicEvent> Events,
    IReadOnlyList<GridPoint> CratonCenters,
    IReadOnlyList<GridPoint> Hotspots);

/// <summary>Linear ancient tectonic structure recorded in <see cref="TectonicHistory"/>.</summary>
/// <param name="Id">Unique lineament identifier.</param>
/// <param name="Kind">Tectonic feature kind.</param>
/// <param name="Points">Grid cells along the lineament.</param>
/// <param name="Age">Age of formation in Ma.</param>
/// <param name="Intensity">Normalized geological intensity.</param>
public sealed record TectonicLineament(
    int Id,
    TectonicFeatureKind Kind,
    IReadOnlyList<GridPoint> Points,
    double Age,
    double Intensity);

/// <summary>Point-centered historical tectonic event recorded in <see cref="TectonicHistory"/>.</summary>
/// <param name="Id">Unique event identifier.</param>
/// <param name="Kind">Event classification.</param>
/// <param name="Center">Center grid cell of the event.</param>
/// <param name="Age">Event age in Ma.</param>
/// <param name="Radius">Influence radius in grid cells.</param>
/// <param name="Intensity">Normalized event intensity.</param>
public sealed record TectonicEvent(
    int Id,
    TectonicEventKind Kind,
    GridPoint Center,
    double Age,
    double Radius,
    double Intensity);

/// <summary>Collection of classified tectonic plate boundary segments on the map grid.</summary>
/// <param name="Width">Grid width in cells.</param>
/// <param name="Height">Grid height in cells.</param>
/// <param name="Segments">All extracted plate boundary segments.</param>
public sealed record TectonicBoundaryMap(
    int Width,
    int Height,
    IReadOnlyList<PlateBoundarySegment> Segments);

/// <summary>Contiguous kinematic segment of a boundary between two tectonic plates.</summary>
/// <param name="Id">Unique segment identifier.</param>
/// <param name="PlateA">First plate identifier.</param>
/// <param name="PlateB">Second plate identifier.</param>
/// <param name="Points">Grid cells along the segment.</param>
/// <param name="Kind">Segment tectonic classification.</param>
/// <param name="BoundaryMode">Detailed kinematic mode.</param>
/// <param name="Convergence">Convergence magnitude.</param>
/// <param name="Divergence">Divergence magnitude.</param>
/// <param name="Shear">Strike-slip shear magnitude.</param>
/// <param name="Activity">Segment activity intensity.</param>
/// <param name="MeanOceanicAge">Mean oceanic crust age along the segment in Ma.</param>
/// <param name="SubductingOceanicAge">Age in Ma of the subducting slab, if any.</param>
/// <param name="SubductingPlate">Identifier of the subducting plate, if any.</param>
/// <param name="OverridingPlate">Identifier of the overriding plate in a subduction segment, if any.</param>
/// <param name="SlabDipDegrees">Estimated subduction slab dip angle in degrees (<c>15..75</c>), if subducting.</param>
/// <param name="SpreadingRate">Normalized divergence spreading rate for spreading or rifting segments, if applicable.</param>
/// <param name="VolcanicArcPoints">Ordered grid cells along the offset volcanic/magmatic arc on the overriding plate, if subducting.</param>
public sealed record PlateBoundarySegment(
    int Id,
    TectonicPlateId PlateA,
    TectonicPlateId PlateB,
    IReadOnlyList<GridPoint> Points,
    BoundarySegmentKind Kind,
    BoundaryMode BoundaryMode,
    double Convergence,
    double Divergence,
    double Shear,
    double Activity,
    double? MeanOceanicAge,
    double? SubductingOceanicAge,
    TectonicPlateId? SubductingPlate,
    TectonicPlateId? OverridingPlate = null,
    double? SlabDipDegrees = null,
    double? SpreadingRate = null,
    IReadOnlyList<GridPoint>? VolcanicArcPoints = null);

/// <summary>
/// Geocentric Euler pole describing rigid-body plate rotation on a spherical planet.
/// </summary>
/// <param name="AxisX">X component of the unit rotation axis in geocentric Cartesian space (0°E, 0°N).</param>
/// <param name="AxisY">Y component of the unit rotation axis in geocentric Cartesian space (90°E, 0°N).</param>
/// <param name="AxisZ">Z component of the unit rotation axis in geocentric Cartesian space (North Pole).</param>
/// <param name="AngularVelocity">
/// Signed angular rotation rate in normalized surface-velocity units (right-hand rule around the axis;
/// at 90° from the pole, tangential speed equals <c>|AngularVelocity|</c>, where <c>1.0</c> ≈ 5 cm/yr).
/// </param>
public readonly record struct EulerPole(
    double AxisX,
    double AxisY,
    double AxisZ,
    double AngularVelocity);

/// <summary>Strongly typed identifier for a tectonic plate.</summary>
/// <param name="Value">Numeric plate ID.</param>
public readonly record struct TectonicPlateId(int Value);

/// <summary>2D double-precision vector in grid space (for example, plate velocity or segment direction).</summary>
/// <param name="X">Horizontal component.</param>
/// <param name="Y">Vertical component.</param>
public readonly record struct GridVector(double X, double Y);

/// <summary>Predominant crust composition of a tectonic plate.</summary>
public enum TectonicPlateKind
{
    /// <summary>Predominantly continental crust.</summary>
    Continental,
    /// <summary>Predominantly oceanic crust.</summary>
    Oceanic,
    /// <summary>Significant mix of continental and oceanic crust.</summary>
    Mixed
}

/// <summary>Macro kinematic classification of a plate boundary.</summary>
public enum PlateBoundaryKind
{
    /// <summary>Plates moving toward each other (subduction or collision).</summary>
    Convergent,
    /// <summary>Plates moving apart (rifting or spreading ridge).</summary>
    Divergent,
    /// <summary>Plates sliding laterally past each other.</summary>
    Transform,
    /// <summary>Tectonically quiet passive margin.</summary>
    Passive
}

/// <summary>Geological classification of an individual plate boundary segment.</summary>
public enum BoundarySegmentKind
{
    /// <summary>Oceanic slab subducting beneath another plate.</summary>
    Subduction,
    /// <summary>Continental-continental collision orogeny.</summary>
    Collision,
    /// <summary>Divergent continental rift zone.</summary>
    ContinentalRift,
    /// <summary>Divergent oceanic mid-ocean spreading ridge.</summary>
    MidOceanRidge,
    /// <summary>Lateral transform fault boundary.</summary>
    Transform,
    /// <summary>Extensional back-arc basin behind a subduction zone.</summary>
    BackArcBasin,
    /// <summary>Tectonically quiet passive margin.</summary>
    PassiveMargin
}

/// <summary>Detailed kinematic regime of a plate boundary or segment.</summary>
public enum BoundaryMode
{
    /// <summary>Pure lateral strike-slip motion.</summary>
    PureTransform,
    /// <summary>Oblique convergent strike-slip (transpression).</summary>
    Transpression,
    /// <summary>Oblique divergent strike-slip (transtension).</summary>
    Transtension,
    /// <summary>Oblique subduction combining convergence and shear.</summary>
    ObliqueSubduction,
    /// <summary>Oceanic spreading ridge.</summary>
    MidOceanRidge,
    /// <summary>Active continental rifting.</summary>
    ContinentalRift,
    /// <summary>Oceanic-oceanic subduction producing island arcs.</summary>
    OceanOceanSubduction,
    /// <summary>Oceanic-continental subduction producing continental arcs.</summary>
    OceanContinentSubduction,
    /// <summary>Continent-continent collision producing major mountain belts.</summary>
    ContinentContinentCollision,
    /// <summary>Passive continental margin.</summary>
    PassiveMargin,
    /// <summary>Broad diffuse intraplate deformation zone.</summary>
    DiffuseIntraplateBoundary,
    /// <summary>Terrane accretionary convergent margin.</summary>
    AccretionaryBoundary,
    /// <summary>Back-arc extensional spreading zone.</summary>
    BackArcSpreading,
    /// <summary>Composite boundary combining multiple segment modes.</summary>
    MixedSegmentBoundary
}

/// <summary>Geological origin of a synthesized tectonic island.</summary>
public enum IslandKind
{
    /// <summary>Island formed along a subduction volcanic arc.</summary>
    VolcanicArc,
    /// <summary>Island formed over a mantle hotspot plume.</summary>
    Hotspot,
    /// <summary>Rifted continental fragment (microcontinent).</summary>
    Microcontinent,
    /// <summary>Uplifted oceanic ridge segment.</summary>
    UpliftedRidge,
    /// <summary>Shallow continental shelf archipelago.</summary>
    ShelfArchipelago
}

/// <summary>Classification of discrete linear or point tectonic features.</summary>
public enum TectonicFeatureKind
{
    /// <summary>Mid-ocean spreading ridge.</summary>
    Ridge,
    /// <summary>Deep oceanic subduction trench.</summary>
    Trench,
    /// <summary>Volcanic or island arc.</summary>
    Arc,
    /// <summary>Continental or oceanic rift.</summary>
    Rift,
    /// <summary>Ancient continental collision suture.</summary>
    Suture,
    /// <summary>Orogenic mountain belt.</summary>
    Orogen,
    /// <summary>Stable ancient continental craton.</summary>
    Craton,
    /// <summary>Passive continental margin.</summary>
    PassiveMargin,
    /// <summary>Mantle hotspot plume.</summary>
    Hotspot,
    /// <summary>Sedimentary basin.</summary>
    SedimentaryBasin,
    /// <summary>Tectonic microplate.</summary>
    Microplate,
    /// <summary>Back-arc extensional basin.</summary>
    BackArcBasin
}

/// <summary>Classification of simulated historical tectonic events.</summary>
public enum TectonicEventKind
{
    /// <summary>Opening of an ocean basin.</summary>
    OceanOpening,
    /// <summary>Closing of an ocean basin.</summary>
    OceanClosing,
    /// <summary>Continental rifting episode.</summary>
    ContinentalRifting,
    /// <summary>Mountain-building orogeny episode.</summary>
    Orogeny,
    /// <summary>Major volcanic episode.</summary>
    Volcanism,
    /// <summary>Craton cooling and stabilization.</summary>
    CratonStabilization,
    /// <summary>Accretion of an exotic terrane onto a continent.</summary>
    TerraneAccretion
}
