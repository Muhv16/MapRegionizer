using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Domain;

public readonly record struct MaritimeZoneId(int Value);

public enum MaritimeZoneKind
{
    Ocean,
    Sea,
    Gulf,
    Strait
}

public enum MaritimeBoundaryKind
{
    OpenBoundary,
    StraitPassage
}

public sealed record MaritimeZoneConnection(
    MaritimeZoneId ZoneA,
    MaritimeZoneId ZoneB,
    MaritimeBoundaryKind BoundaryKind,
    double ThroatWidthCells,
    bool WrapsCylindricalSeam);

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
    public IReadOnlyList<MaritimeZoneId> EffectiveConnectedOceanIds =>
        ConnectedOceanIds ?? (ParentOceanId.HasValue ? [ParentOceanId.Value] : []);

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

    public int Width { get; }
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
    public MaritimeZoneId? GetOceanId(int x, int y)
    {
        var value = _oceanIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    public MaritimeZoneId? GetOceanId(GridPoint point) => GetOceanId(point.X, point.Y);

    /// <summary>Returns the nested sea/gulf/strait ID at (x, y), or null on open ocean / land / inland water.</summary>
    public MaritimeZoneId? GetSubZoneId(int x, int y)
    {
        var value = _subZoneIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    public MaritimeZoneId? GetSubZoneId(GridPoint point) => GetSubZoneId(point.X, point.Y);

    /// <summary>Returns the nested sea/gulf/strait kind at (x, y), or null on open ocean / land / inland water.</summary>
    public MaritimeZoneKind? GetSubZoneKind(int x, int y)
    {
        var value = _subZoneIds[y * Width + x];
        return value <= 0 ? null : (MaritimeZoneKind)_subZoneKinds[y * Width + x];
    }

    public MaritimeZoneKind? GetSubZoneKind(GridPoint point) => GetSubZoneKind(point.X, point.Y);

    /// <summary>Returns true when (x, y) is open ocean water not covered by any nested sea, gulf, or strait.</summary>
    public bool IsOpenOcean(int x, int y)
    {
        var idx = y * Width + x;
        return _oceanIds[idx] > 0 && _subZoneIds[idx] <= 0;
    }

    public bool IsOpenOcean(GridPoint point) => IsOpenOcean(point.X, point.Y);

    /// <summary>Returns the most-specific maritime zone ID at (x, y) (sub-zone if present, otherwise ocean basin).</summary>
    public MaritimeZoneId? GetZoneId(int x, int y)
    {
        var value = _effectiveZoneIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    public MaritimeZoneId? GetZoneId(GridPoint point) => GetZoneId(point.X, point.Y);

    /// <summary>Returns the most-specific maritime zone kind at (x, y).</summary>
    public MaritimeZoneKind? GetKind(int x, int y)
    {
        var id = _effectiveZoneIds[y * Width + x];
        return id <= 0 ? null : (MaritimeZoneKind)_effectiveZoneKinds[y * Width + x];
    }

    public MaritimeZoneKind? GetKind(GridPoint point) => GetKind(point.X, point.Y);

    public MaritimeZone? GetZone(MaritimeZoneId id) =>
        _byId.TryGetValue(id.Value, out var zone) ? zone : null;

    public ReadOnlySpan<int> OceanIdsSpan => _oceanIds;
    public ReadOnlySpan<int> SubZoneIdsSpan => _subZoneIds;
    public ReadOnlySpan<byte> SubZoneKindsSpan => _subZoneKinds;
    public ReadOnlySpan<int> ZoneIdsSpan => _effectiveZoneIds;
    public ReadOnlySpan<byte> ZoneKindsSpan => _effectiveZoneKinds;
}
