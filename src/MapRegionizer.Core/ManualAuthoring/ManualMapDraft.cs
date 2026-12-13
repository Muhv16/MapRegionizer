using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.ManualAuthoring;

/// <summary>
/// Editable geography authored in map coordinates.  The draft deliberately
/// stores region faces separately from the final <see cref="MapRegionizer.Core.Regions.RegionDraft"/>
/// because it describes the coastline as well as the region subdivision.
/// </summary>
public sealed record ManualMapDraft
{
    /// <summary>Initializes an immutable manual map draft by copying the supplied vertex and region collections.</summary>
    /// <param name="gridWidth">Positive map width in grid cells.</param>
    /// <param name="gridHeight">Positive map height in grid cells.</param>
    /// <param name="vertices">Shared vertex pool in authoring map units.</param>
    /// <param name="regions">Completed manual region faces referencing vertices in <paramref name="vertices"/>.</param>
    public ManualMapDraft(
        int gridWidth,
        int gridHeight,
        IReadOnlyList<ManualMapVertex> vertices,
        IReadOnlyList<ManualRegionFace> regions)
    {
        if (gridWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(gridWidth), "Grid width must be greater than zero.");
        if (gridHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(gridHeight), "Grid height must be greater than zero.");

        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(regions);

        GridWidth = gridWidth;
        GridHeight = gridHeight;
        Vertices = vertices.ToArray();
        Regions = regions.ToArray();
    }

    /// <summary>Map width in grid cells.</summary>
    public int GridWidth { get; init; }
    /// <summary>Map height in grid cells.</summary>
    public int GridHeight { get; init; }
    /// <summary>Shared vertex pool in authoring map units.</summary>
    public IReadOnlyList<ManualMapVertex> Vertices { get; init; }
    /// <summary>Completed manual region faces referencing <see cref="Vertices"/>.</summary>
    public IReadOnlyList<ManualRegionFace> Regions { get; init; }

    /// <summary>Creates an empty manual draft with the given grid dimensions and no vertices or regions.</summary>
    /// <param name="gridWidth">Positive map width in grid cells.</param>
    /// <param name="gridHeight">Positive map height in grid cells.</param>
    /// <returns>An empty <see cref="ManualMapDraft"/>.</returns>
    public static ManualMapDraft Empty(int gridWidth, int gridHeight) =>
        new(gridWidth, gridHeight, Array.Empty<ManualMapVertex>(), Array.Empty<ManualRegionFace>());
}

/// <summary>A shared coordinate node used by one or more manual region faces.</summary>
/// <param name="Id">Positive unique vertex identifier within a <see cref="ManualMapDraft"/>.</param>
/// <param name="Position">Vertex coordinates in authoring map units.</param>
public sealed record ManualMapVertex(int Id, MapPoint Position);

/// <summary>
/// A completed manual face.  The vertex list is an open ring; a repeated first
/// vertex is accepted by the validator for convenient import compatibility.
/// </summary>
/// <param name="Id">Positive unique region identifier within a <see cref="ManualMapDraft"/>.</param>
/// <param name="VertexIds">Ordered vertex IDs forming the outer ring of the face.</param>
/// <param name="Name">Optional human-readable region name.</param>
public sealed record ManualRegionFace(
    int Id,
    IReadOnlyList<int> VertexIds,
    string? Name = null)
{
    /// <summary>Initializes a manual region face by materializing an enumerable sequence of vertex IDs.</summary>
    /// <param name="Id">Positive unique region identifier within a <see cref="ManualMapDraft"/>.</param>
    /// <param name="VertexIds">Ordered sequence of vertex IDs forming the outer ring.</param>
    /// <param name="Name">Optional human-readable region name.</param>
    public ManualRegionFace(int Id, IEnumerable<int> VertexIds, string? Name = null)
        : this(Id, VertexIds?.ToArray() ?? throw new ArgumentNullException(nameof(VertexIds)), Name)
    {
    }
}
