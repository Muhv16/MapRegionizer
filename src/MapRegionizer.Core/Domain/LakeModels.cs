namespace MapRegionizer.Core.Domain;

/// <summary>Procedurally synthesized small inland lake produced by <see cref="Generation.Stages.GenerateSmallLakesStage"/>.</summary>
/// <param name="Id">Unique water body identifier assigned beyond mask-extracted water bodies.</param>
/// <param name="Cells">Grid cells belonging to this lake.</param>
/// <param name="Centroid">Representative grid centroid.</param>
/// <param name="IsCluster">Whether the lake was generated as part of a glacial/kettle lake cluster.</param>
/// <param name="LocalReliefMeters">Local terrain relief around the lake in meters.</param>
/// <param name="MaxDepthMeters">Target maximum depth of the lake in meters.</param>
public sealed record GeneratedLakeBody(
    WaterBodyId Id,
    IReadOnlyList<GridPoint> Cells,
    GridPoint Centroid,
    bool IsCluster,
    double LocalReliefMeters,
    double MaxDepthMeters);

/// <summary>
/// Row-major (<c>y * Width + x</c>) lookup grid for procedurally synthesized small inland lakes.
/// </summary>
public sealed class GeneratedLakeMap
{
    private readonly int[] _lakeIds;
    private readonly Dictionary<int, GeneratedLakeBody> _byId;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>All synthesized lake bodies on the grid.</summary>
    public IReadOnlyList<GeneratedLakeBody> Bodies { get; }

    /// <summary>Initializes a new <see cref="GeneratedLakeMap"/> and indexes all lake cells onto a <c>width * height</c> grid.</summary>
    public GeneratedLakeMap(int width, int height, IReadOnlyList<GeneratedLakeBody> bodies)
    {
        Width = width;
        Height = height;
        Bodies = bodies;
        _lakeIds = new int[width * height];
        _byId = bodies.ToDictionary(b => b.Id.Value);

        foreach (var body in bodies)
        {
            foreach (var cell in body.Cells)
            {
                if (cell.X < 0 || cell.X >= width || cell.Y < 0 || cell.Y >= height)
                    throw new ArgumentOutOfRangeException(nameof(bodies), "Generated lake cell is outside the map.");

                _lakeIds[cell.Y * width + cell.X] = body.Id.Value;
            }
        }
    }

    /// <summary>Creates an empty <see cref="GeneratedLakeMap"/> with no generated lakes.</summary>
    public static GeneratedLakeMap Empty(int width, int height) => new(width, height, []);

    /// <summary>Returns the generated lake ID at <c>(x, y)</c>, or <see langword="null"/> if none.</summary>
    public WaterBodyId? GetLakeId(int x, int y)
    {
        var value = _lakeIds[y * Width + x];
        return value <= 0 ? null : new WaterBodyId(value);
    }

    /// <summary>Returns the generated lake ID at <paramref name="point"/>, or <see langword="null"/> if none.</summary>
    public WaterBodyId? GetLakeId(GridPoint point) => GetLakeId(point.X, point.Y);

    /// <summary>Looks up a <see cref="GeneratedLakeBody"/> by <paramref name="id"/>.</summary>
    public GeneratedLakeBody? GetLake(WaterBodyId id) =>
        _byId.TryGetValue(id.Value, out var lake) ? lake : null;

    /// <summary>Returns <see langword="true"/> if <c>(x, y)</c> belongs to a generated small lake.</summary>
    public bool Contains(int x, int y) => _lakeIds[y * Width + x] > 0;

    /// <summary>Returns <see langword="true"/> if <paramref name="point"/> belongs to a generated small lake.</summary>
    public bool Contains(GridPoint point) => Contains(point.X, point.Y);
}
