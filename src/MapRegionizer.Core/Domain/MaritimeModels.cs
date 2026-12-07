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
    IReadOnlyList<MaritimeZoneId> NeighborIds)
{
    public IEnumerable<Polygon> EnumeratePolygons() => Shape switch
    {
        Polygon polygon => [polygon],
        MultiPolygon multiPolygon => multiPolygon.Geometries.OfType<Polygon>(),
        GeometryCollection collection => collection.Geometries.OfType<Polygon>(),
        _ => []
    };
}

public sealed class MaritimeZoneMap
{
    private readonly int[] _zoneIds;
    private readonly byte[] _zoneKinds;
    private readonly Dictionary<int, MaritimeZone> _byId;

    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<MaritimeZone> Zones { get; }
    public IReadOnlyList<MaritimeZoneConnection> Connections { get; }

    public MaritimeZoneMap(
        int width,
        int height,
        int[] zoneIds,
        byte[] zoneKinds,
        IReadOnlyList<MaritimeZone> zones,
        IReadOnlyList<MaritimeZoneConnection> connections)
    {
        var expectedLength = width * height;
        if (zoneIds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(zoneIds));
        if (zoneKinds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(zoneKinds));

        Width = width;
        Height = height;
        _zoneIds = zoneIds;
        _zoneKinds = zoneKinds;
        Zones = zones;
        Connections = connections;
        _byId = zones.ToDictionary(z => z.Id.Value);
    }

    public MaritimeZoneId? GetZoneId(int x, int y)
    {
        var value = _zoneIds[y * Width + x];
        return value <= 0 ? null : new MaritimeZoneId(value);
    }

    public MaritimeZoneId? GetZoneId(GridPoint point) => GetZoneId(point.X, point.Y);

    public MaritimeZoneKind? GetKind(int x, int y)
    {
        var id = _zoneIds[y * Width + x];
        return id <= 0 ? null : (MaritimeZoneKind)_zoneKinds[y * Width + x];
    }

    public MaritimeZoneKind? GetKind(GridPoint point) => GetKind(point.X, point.Y);

    public MaritimeZone? GetZone(MaritimeZoneId id) =>
        _byId.TryGetValue(id.Value, out var zone) ? zone : null;

    public ReadOnlySpan<int> ZoneIdsSpan => _zoneIds;
    public ReadOnlySpan<byte> ZoneKindsSpan => _zoneKinds;
}
