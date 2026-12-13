using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Domain;

/// <summary>Strongly typed positive identifier for a <see cref="MaritimeZone"/>.</summary>
/// <param name="Value">Underlying integer identifier.</param>
public readonly record struct MaritimeZoneId(int Value);

/// <summary>Classification of a segmented maritime zone.</summary>
public enum MaritimeZoneKind
{
    /// <summary>Macro-scale ocean basin.</summary>
    Ocean,
    /// <summary>Marginal or semi-enclosed sea nested within an ocean basin.</summary>
    Sea,
    /// <summary>Deeply indented coastal gulf or bay.</summary>
    Gulf,
    /// <summary>Narrow navigable passage connecting two larger maritime zones.</summary>
    Strait
}

/// <summary>Nature of the boundary between two adjacent maritime zones.</summary>
public enum MaritimeBoundaryKind
{
    /// <summary>Direct open-water boundary between two adjacent zones.</summary>
    OpenBoundary,
    /// <summary>Connection mediated by a narrow strait passage.</summary>
    StraitPassage
}

/// <summary>Undirected adjacency edge between two maritime zones.</summary>
/// <param name="ZoneA">First connected maritime zone identifier.</param>
/// <param name="ZoneB">Second connected maritime zone identifier.</param>
/// <param name="BoundaryKind">Classification of the shared boundary.</param>
/// <param name="ThroatWidthCells">Minimum passage width across the boundary in grid cells.</param>
/// <param name="WrapsCylindricalSeam">Whether the adjacency crosses the cylindrical east-west seam.</param>
public sealed record MaritimeZoneConnection(
    MaritimeZoneId ZoneA,
    MaritimeZoneId ZoneB,
    MaritimeBoundaryKind BoundaryKind,
    double ThroatWidthCells,
    bool WrapsCylindricalSeam);

/// <summary>A segmented oceanic zone (ocean basin, sea, gulf, or strait) with geometry in canonical map units.</summary>
/// <param name="Id">Unique maritime zone identifier.</param>
/// <param name="Kind">Maritime classification of the zone.</param>
/// <param name="WaterBodyId">Owning water body identifier, if available.</param>
/// <param name="Shape">Zone geometry in canonical map units (typically <see cref="Polygon"/> or <see cref="MultiPolygon"/>).</param>
/// <param name="CellCount">Number of raster cells belonging to this zone.</param>
/// <param name="AreaRatio">Fraction of total oceanic cells covered by this zone.</param>
/// <param name="MaxClearanceCells">Maximum interior distance from land within the zone, in grid cells.</param>
/// <param name="MeanEnclosure">Mean coastal enclosure metric across cells in the zone.</param>
/// <param name="LabelPoint">Representative interior label placement point in canonical map units.</param>
/// <param name="WrapsCylindricalSeam">Whether the zone spans across the cylindrical east-west seam.</param>
/// <param name="NeighborIds">Identifiers of adjacent maritime zones.</param>
/// <param name="ParentOceanId">Optional macro ocean basin containing this sub-zone.</param>
/// <param name="ParentSeaId">Optional parent sea containing this sub-zone (for nested gulfs or straits).</param>
/// <param name="ConnectedOceanIds">Optional list of ocean basins connected by this zone (e.g., for inter-ocean straits).</param>
public sealed record MaritimeZone(
    MaritimeZoneId Id,
    MaritimeZoneKind Kind,
    WaterBodyId? WaterBodyId,
    Geometry Shape,
    int CellCount,
    double AreaRatio,
    double MaxClearanceCells,
    double MeanEnclosure,
    MapPoint LabelPoint,
    bool WrapsCylindricalSeam,
    IReadOnlyList<MaritimeZoneId> NeighborIds,
    MaritimeZoneId? ParentOceanId = null,
    MaritimeZoneId? ParentSeaId = null,
    IReadOnlyList<MaritimeZoneId>? ConnectedOceanIds = null)
{
    /// <summary>Gets <see cref="ConnectedOceanIds"/> when populated, otherwise a single-element list containing <see cref="ParentOceanId"/> if present, or empty.</summary>
    public IReadOnlyList<MaritimeZoneId> EffectiveConnectedOceanIds =>
        ConnectedOceanIds ?? (ParentOceanId.HasValue ? [ParentOceanId.Value] : []);

    /// <summary>Enumerates all component <see cref="Polygon"/> geometries within <see cref="Shape"/>.</summary>
    public IEnumerable<Polygon> EnumeratePolygons() => Shape switch
    {
        Polygon polygon => [polygon],
        MultiPolygon multiPolygon => multiPolygon.Geometries.OfType<Polygon>(),
        GeometryCollection collection => collection.Geometries.OfType<Polygon>(),
        _ => []
    };
}

/// <summary>
/// Two-level hierarchical segmentation of oceanic water:
/// <list type="bullet">
///   <item><description><see cref="Oceans"/> partition 100% of oceanic water into macro-scale ocean basins.</description></item>
///   <item><description><see cref="SubZones"/> (<see cref="MaritimeZoneKind.Sea"/>, <see cref="MaritimeZoneKind.Gulf"/>, <see cref="MaritimeZoneKind.Strait"/>) form a nested overlay inside ocean basins, leaving open pelagic water uncovered as open ocean.</description></item>
/// </list>
/// </summary>
public sealed class MaritimeZoneMap
{
    private readonly int[] _oceanIds;
    private readonly int[] _subZoneIds;
    private readonly byte[] _subZoneKinds;
    private readonly int[] _effectiveZoneIds;
    private readonly byte[] _effectiveZoneKinds;
    private readonly Dictionary<int, MaritimeZone> _byId;

    /// <summary>Gets the raster width in cells.</summary>
    public int Width { get; }
    /// <summary>Gets the raster height in cells.</summary>
    public int Height { get; }

    /// <summary>Macro-scale ocean basins forming a complete partition of oceanic water.</summary>
    public IReadOnlyList<MaritimeZone> Oceans { get; }

    /// <summary>Nested seas, gulfs, and straits contained within ocean basins.</summary>
    public IReadOnlyList<MaritimeZone> SubZones { get; }

    /// <summary>All maritime zones (<see cref="Oceans"/> followed by <see cref="SubZones"/>).</summary>
    public IReadOnlyList<MaritimeZone> Zones { get; }

    /// <summary>Adjacency connections between macro ocean basins.</summary>
    public IReadOnlyList<MaritimeZoneConnection> OceanConnections { get; }

    /// <summary>Navigation adjacency connections between most-specific maritime zones (sub-zones and open ocean basins).</summary>
    public IReadOnlyList<MaritimeZoneConnection> Connections { get; }

    /// <summary>Creates a hierarchical maritime zone map from row-major zone rasters and vector zone metadata.</summary>
    /// <param name="width">Raster width in cells.</param>
    /// <param name="height">Raster height in cells.</param>
    /// <param name="oceanIds">Row-major array of macro ocean basin IDs (length <c>width * height</c>; non-positive on non-oceanic cells).</param>
    /// <param name="subZoneIds">Row-major array of nested sub-zone IDs (length <c>width * height</c>; non-positive where uncovered).</param>
    /// <param name="subZoneKinds">Row-major array of <see cref="MaritimeZoneKind"/> byte values matching <paramref name="subZoneIds"/>.</param>
    /// <param name="oceans">Macro ocean basin zone records.</param>
    /// <param name="subZones">Nested sea, gulf, and strait zone records.</param>
    /// <param name="oceanConnections">Adjacency connections between macro ocean basins.</param>
    /// <param name="connections">Navigation adjacency connections between most-specific maritime zones.</param>
    public MaritimeZoneMap(
        int width,
        int height,
        int[] oceanIds,
        int[] subZoneIds,
        byte[] subZoneKinds,
        IReadOnlyList<MaritimeZone> oceans,
        IReadOnlyList<MaritimeZone> subZones,
        IReadOnlyList<MaritimeZoneConnection> oceanConnections,
        IReadOnlyList<MaritimeZoneConnection> connections)
    {
        var expectedLength = width * height;
        if (oceanIds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(oceanIds));
        if (subZoneIds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(subZoneIds));
        if (subZoneKinds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(subZoneKinds));

        Width = width;
        Height = height;
        _oceanIds = oceanIds;
        _subZoneIds = subZoneIds;
        _subZoneKinds = subZoneKinds;
        Oceans = oceans;
        SubZones = subZones;

        var allZones = new List<MaritimeZone>(oceans.Count + subZones.Count);
        allZones.AddRange(oceans);
        allZones.AddRange(subZones);
        Zones = allZones;
        OceanConnections = oceanConnections;
        Connections = connections;
        _byId = allZones.ToDictionary(z => z.Id.Value);

        _effectiveZoneIds = new int[expectedLength];
        _effectiveZoneKinds = new byte[expectedLength];
        for (var i = 0; i < expectedLength; i++)
        {
            if (subZoneIds[i] > 0)
            {
                _effectiveZoneIds[i] = subZoneIds[i];
                _effectiveZoneKinds[i] = subZoneKinds[i];
            }
            else if (oceanIds[i] > 0)
            {
                _effectiveZoneIds[i] = oceanIds[i];
                _effectiveZoneKinds[i] = (byte)MaritimeZoneKind.Ocean;
            }
        }
    }

    /// <summary>Returns the macro ocean basin ID at (x, y), or null on land / inland water.</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public MaritimeZoneId? GetOceanId(int x, int y)
    {
        var value = _oceanIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    /// <summary>Returns the macro ocean basin ID at <paramref name="point"/>, or <c>null</c> on land or inland water.</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public MaritimeZoneId? GetOceanId(GridPoint point) => GetOceanId(point.X, point.Y);

    /// <summary>Returns the nested sea/gulf/strait ID at (x, y), or null on open ocean / land / inland water.</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public MaritimeZoneId? GetSubZoneId(int x, int y)
    {
        var value = _subZoneIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    /// <summary>Returns the nested sea, gulf, or strait ID at <paramref name="point"/>, or <c>null</c> on open ocean, land, or inland water.</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public MaritimeZoneId? GetSubZoneId(GridPoint point) => GetSubZoneId(point.X, point.Y);

    /// <summary>Returns the nested sea/gulf/strait kind at (x, y), or null on open ocean / land / inland water.</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public MaritimeZoneKind? GetSubZoneKind(int x, int y)
    {
        var value = _subZoneIds[y * Width + x];
        return value <= 0 ? null : (MaritimeZoneKind)_subZoneKinds[y * Width + x];
    }

    /// <summary>Returns the nested sea, gulf, or strait kind at <paramref name="point"/>, or <c>null</c> on open ocean, land, or inland water.</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public MaritimeZoneKind? GetSubZoneKind(GridPoint point) => GetSubZoneKind(point.X, point.Y);

    /// <summary>Returns true when (x, y) is open ocean water not covered by any nested sea, gulf, or strait.</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public bool IsOpenOcean(int x, int y)
    {
        var idx = y * Width + x;
        return _oceanIds[idx] > 0 && _subZoneIds[idx] <= 0;
    }

    /// <summary>Returns <c>true</c> when <paramref name="point"/> is open ocean water not covered by any nested sub-zone.</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public bool IsOpenOcean(GridPoint point) => IsOpenOcean(point.X, point.Y);

    /// <summary>Returns the most-specific maritime zone ID at (x, y) (sub-zone if present, otherwise ocean basin).</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public MaritimeZoneId? GetZoneId(int x, int y)
    {
        var value = _effectiveZoneIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    /// <summary>Returns the most-specific maritime zone ID at <paramref name="point"/> (sub-zone if present, otherwise ocean basin).</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public MaritimeZoneId? GetZoneId(GridPoint point) => GetZoneId(point.X, point.Y);

    /// <summary>Returns the most-specific maritime zone kind at (x, y).</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public MaritimeZoneKind? GetKind(int x, int y)
    {
        var id = _effectiveZoneIds[y * Width + x];
        return id <= 0 ? null : (MaritimeZoneKind)_effectiveZoneKinds[y * Width + x];
    }

    /// <summary>Returns the most-specific maritime zone kind at <paramref name="point"/>, or <c>null</c> on non-oceanic cells.</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public MaritimeZoneKind? GetKind(GridPoint point) => GetKind(point.X, point.Y);

    /// <summary>Looks up a maritime zone (ocean or sub-zone) by its identifier, or returns <c>null</c> if not found.</summary>
    /// <param name="id">Maritime zone identifier.</param>
    public MaritimeZone? GetZone(MaritimeZoneId id) =>
        _byId.TryGetValue(id.Value, out var zone) ? zone : null;

    /// <summary>Gets a read-only row-major span of macro ocean basin IDs.</summary>
    public ReadOnlySpan<int> OceanIdsSpan => _oceanIds;
    /// <summary>Gets a read-only row-major span of nested sub-zone IDs.</summary>
    public ReadOnlySpan<int> SubZoneIdsSpan => _subZoneIds;
    /// <summary>Gets a read-only row-major span of nested sub-zone <see cref="MaritimeZoneKind"/> byte values.</summary>
    public ReadOnlySpan<byte> SubZoneKindsSpan => _subZoneKinds;
    /// <summary>Gets a read-only row-major span of most-specific effective maritime zone IDs.</summary>
    public ReadOnlySpan<int> ZoneIdsSpan => _effectiveZoneIds;
    /// <summary>Gets a read-only row-major span of most-specific effective <see cref="MaritimeZoneKind"/> byte values.</summary>
    public ReadOnlySpan<byte> ZoneKindsSpan => _effectiveZoneKinds;
}
