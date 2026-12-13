using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Domain;

/// <summary>Extracted contiguous landmass polygon in canonical map units.</summary>
/// <param name="Id">Unique landmass identifier.</param>
/// <param name="Shape">Valid non-empty polygon (may contain interior holes for inland water bodies).</param>
public sealed record Landmass(LandmassId Id, Polygon Shape);

/// <summary>Extracted water body polygon in canonical map units.</summary>
/// <param name="Id">Unique water body identifier.</param>
/// <param name="Shape">Valid non-empty water polygon.</param>
public sealed record WaterBody(WaterBodyId Id, Polygon Shape);

/// <summary>Classification metadata for a single water body in <see cref="WaterBodyTopology"/>.</summary>
/// <param name="Id">Water body identifier.</param>
/// <param name="Kind">Assigned classification (ocean, ocean-adjacent sea, inland sea, or inland lake).</param>
/// <param name="CellCount">Number of grid cells covered by this water body.</param>
/// <param name="TouchesMapEdge">Whether any cell touches an open map boundary.</param>
/// <param name="AreaRatio">Fraction of total map water cells occupied by this body in <c>[0, 1]</c>.</param>
public sealed record WaterBodyClassification(
    WaterBodyId Id,
    WaterBodyKind Kind,
    int CellCount,
    bool TouchesMapEdge,
    double AreaRatio);

/// <summary>High-level hydrological classification of a water body.</summary>
public enum WaterBodyKind
{
    /// <summary>Primary open ocean body.</summary>
    Ocean,
    /// <summary>Sea connected to or near the open ocean.</summary>
    OceanSea,
    /// <summary>Enclosed inland lake.</summary>
    InlandLake,
    /// <summary>Large enclosed inland sea.</summary>
    InlandSea
}

/// <summary>
/// Row-major (<c>y * Width + x</c>) raster lookup and classification table for all water bodies on the map grid.
/// Land cells hold water-body ID <c>0</c>.
/// </summary>
public sealed class WaterBodyTopology
{
    private readonly int[] _waterBodyIds;
    private readonly byte[] _waterBodyKinds;
    private readonly Dictionary<int, WaterBodyClassification> _byId;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Classification entries for all water bodies.</summary>
    public IReadOnlyList<WaterBodyClassification> Bodies { get; }

    /// <summary>Initializes a new <see cref="WaterBodyTopology"/> from row-major ID and kind grids of length <c>width * height</c>.</summary>
    public WaterBodyTopology(
        int width,
        int height,
        int[] waterBodyIds,
        byte[] waterBodyKinds,
        IReadOnlyList<WaterBodyClassification> bodies)
    {
        var expectedLength = width * height;
        if (waterBodyIds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(waterBodyIds));
        if (waterBodyKinds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(waterBodyKinds));

        Width = width;
        Height = height;
        _waterBodyIds = waterBodyIds;
        _waterBodyKinds = waterBodyKinds;
        Bodies = bodies;
        _byId = bodies.ToDictionary(b => b.Id.Value);
    }

    /// <summary>Returns the water body ID at <c>(x, y)</c>, or <see langword="null"/> for land cells.</summary>
    public WaterBodyId? GetWaterBodyId(int x, int y)
    {
        var value = _waterBodyIds[y * Width + x];
        return value <= 0 ? null : new WaterBodyId(value);
    }

    /// <summary>Returns the water body ID at <paramref name="point"/>, or <see langword="null"/> for land cells.</summary>
    public WaterBodyId? GetWaterBodyId(GridPoint point) => GetWaterBodyId(point.X, point.Y);

    /// <summary>Returns the <see cref="WaterBodyKind"/> at <c>(x, y)</c>, or <see langword="null"/> for land cells.</summary>
    public WaterBodyKind? GetKind(int x, int y)
    {
        var id = _waterBodyIds[y * Width + x];
        return id <= 0 ? null : (WaterBodyKind)_waterBodyKinds[y * Width + x];
    }

    /// <summary>Returns the <see cref="WaterBodyKind"/> at <paramref name="point"/>, or <see langword="null"/> for land cells.</summary>
    public WaterBodyKind? GetKind(GridPoint point) => GetKind(point.X, point.Y);

    /// <summary>Looks up classification metadata by <paramref name="id"/>, or <see langword="null"/> if not found.</summary>
    public WaterBodyClassification? GetClassification(WaterBodyId id) =>
        _byId.TryGetValue(id.Value, out var classification) ? classification : null;

    /// <summary>Returns <see langword="true"/> if <c>(x, y)</c> belongs to an <see cref="WaterBodyKind.Ocean"/> or <see cref="WaterBodyKind.OceanSea"/>.</summary>
    public bool IsOceanicWater(int x, int y)
    {
        var kind = GetKind(x, y);
        return kind is WaterBodyKind.Ocean or WaterBodyKind.OceanSea;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="point"/> is oceanic water.</summary>
    public bool IsOceanicWater(GridPoint point) => IsOceanicWater(point.X, point.Y);

    /// <summary>Returns <see langword="true"/> if <c>(x, y)</c> belongs to an <see cref="WaterBodyKind.InlandLake"/> or <see cref="WaterBodyKind.InlandSea"/>.</summary>
    public bool IsInlandWater(int x, int y)
    {
        var kind = GetKind(x, y);
        return kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="point"/> is inland water.</summary>
    public bool IsInlandWater(GridPoint point) => IsInlandWater(point.X, point.Y);

    /// <summary>Row-major span of raw water body IDs (<c>0</c> for land).</summary>
    public ReadOnlySpan<int> WaterBodyIdsSpan => _waterBodyIds;
    /// <summary>Row-major span of raw <see cref="WaterBodyKind"/> byte values.</summary>
    public ReadOnlySpan<byte> WaterBodyKindsSpan => _waterBodyKinds;
}

/// <summary>Computed surface elevation, bathymetry, and geomorphic classification of a single water body.</summary>
/// <param name="Id">Water body identifier.</param>
/// <param name="Kind">Water body kind.</param>
/// <param name="SurfaceElevationMeters">Water surface elevation in meters above sea level.</param>
/// <param name="SpillElevationMeters">Lowest shoreline spill elevation in meters.</param>
/// <param name="MarginMeters">Elevation margin below spill level in meters.</param>
/// <param name="MaxDepthMeters">Maximum bathymetric depth in meters.</param>
/// <param name="ShorelineCellCount">Number of shoreline cells bordering the body.</param>
/// <param name="CellCount">Total grid cell count of the body.</param>
/// <param name="Centroid">Representative grid centroid, if computed.</param>
/// <param name="LakeLocation">Topographic setting (mountain, plain, plateau) for inland lakes.</param>
/// <param name="LakeOrigin">Geological origin classification for inland lakes.</param>
/// <param name="LakeProfile">Bathymetric depth profile shape for inland lakes.</param>
/// <param name="MeanShorelineElevationMeters">Mean elevation of shoreline cells in meters.</param>
/// <param name="ShorelineReliefMeters">Local relief along the shoreline in meters.</param>
/// <param name="TectonicInfluence">Normalized tectonic influence score in <c>[0, 1]</c>.</param>
/// <param name="VolcanicInfluence">Normalized volcanic influence score in <c>[0, 1]</c>.</param>
public sealed record WaterBodySurface(
    WaterBodyId Id,
    WaterBodyKind Kind,
    double SurfaceElevationMeters,
    double SpillElevationMeters,
    double MarginMeters,
    double MaxDepthMeters,
    int ShorelineCellCount,
    int CellCount = 0,
    GridPoint? Centroid = null,
    LakeLocationKind? LakeLocation = null,
    LakeOriginKind? LakeOrigin = null,
    LakeProfileKind? LakeProfile = null,
    double MeanShorelineElevationMeters = 0,
    double ShorelineReliefMeters = 0,
    double TectonicInfluence = 0,
    double VolcanicInfluence = 0);

/// <summary>Topographic setting of an inland lake.</summary>
public enum LakeLocationKind
{
    /// <summary>High-relief mountain lake.</summary>
    Mountain,
    /// <summary>Lowland plain lake.</summary>
    Plain,
    /// <summary>Elevated plateau lake.</summary>
    Plateau
}

/// <summary>Geological origin of an inland lake.</summary>
public enum LakeOriginKind
{
    /// <summary>Formed in a tectonic fault or rift graben.</summary>
    Tectonic,
    /// <summary>Formed by glacial scouring or moraine damming.</summary>
    Glacial,
    /// <summary>Formed by fluvial or surface erosion.</summary>
    Erosional,
    /// <summary>Formed in a volcanic crater/caldera or karst sinkhole.</summary>
    VolcanicKarst
}

/// <summary>Bathymetric basin profile shape used to model lake bed depth.</summary>
public enum LakeProfileKind
{
    /// <summary>Steep bowl-shaped mountain basin.</summary>
    MountainBowl,
    /// <summary>Shallow Gaussian-like plain depression.</summary>
    PlainGaussian,
    /// <summary>Deep elongated tectonic rift trough.</summary>
    TectonicTrough,
    /// <summary>Conical volcanic caldera or crater basin.</summary>
    VolcanicCone
}

/// <summary>
/// Row-major (<c>y * Width + x</c>) raster of water surface elevations in meters (<see cref="double.NaN"/> for dry land)
/// paired with per-body <see cref="WaterBodySurface"/> metadata.
/// </summary>
public sealed class WaterSurfaceMap
{
    private readonly double[] _waterSurfaceMeters;
    private readonly Dictionary<int, WaterBodySurface> _byId;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Per-body water surface metadata entries.</summary>
    public IReadOnlyList<WaterBodySurface> Bodies { get; }

    /// <summary>Initializes a new <see cref="WaterSurfaceMap"/> from a row-major surface array of length <c>width * height</c>.</summary>
    public WaterSurfaceMap(int width, int height, double[] waterSurfaceMeters, IReadOnlyList<WaterBodySurface> bodies)
    {
        var expectedLength = width * height;
        if (waterSurfaceMeters.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(waterSurfaceMeters));

        Width = width;
        Height = height;
        _waterSurfaceMeters = waterSurfaceMeters;
        Bodies = bodies;
        _byId = bodies.ToDictionary(b => b.Id.Value);
    }

    /// <summary>Returns the water surface elevation in meters at <c>(x, y)</c>, or <see cref="double.NaN"/> for land.</summary>
    public double GetWaterSurface(int x, int y) => _waterSurfaceMeters[y * Width + x];

    /// <summary>Returns the water surface elevation in meters at <paramref name="point"/>, or <see cref="double.NaN"/> for land.</summary>
    public double GetWaterSurface(GridPoint point) => GetWaterSurface(point.X, point.Y);

    /// <summary>Looks up <see cref="WaterBodySurface"/> metadata by water body <paramref name="id"/>.</summary>
    public WaterBodySurface? GetBodySurface(WaterBodyId id) =>
        _byId.TryGetValue(id.Value, out var surface) ? surface : null;

    /// <summary>Row-major span of water surface elevations in meters (<see cref="double.NaN"/> for land).</summary>
    public ReadOnlySpan<double> WaterSurfaceMetersSpan => _waterSurfaceMeters;
}
