namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) hydrology rasters paired with vector rivers, river mouths, lake outlets, and
/// drainage basins.
/// </summary>
public sealed class HydrologyMap
{
    private readonly double[] _hydroSurfaceMeters;
    private readonly int[] _flowDirections;
    private readonly double[] _flowAccumulation;
    private readonly int[] _drainageBasinIds;
    private readonly byte[] _riverCells;
    private readonly double[]? _alluvialDeposition;
    private readonly double[]? _preciousOrogenicPlacer;
    private readonly double[]? _graniticPlacer;
    private readonly double[]? _durableHeavyMineralPlacer;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Generated river segments ordered by river ID.</summary>
    public IReadOnlyList<RiverSegment> Rivers { get; }
    /// <summary>Classified river mouths and deltas.</summary>
    public IReadOnlyList<RiverMouth> Mouths { get; }
    /// <summary>Resolved lake outlet spillways.</summary>
    public IReadOnlyList<LakeOutlet> LakeOutlets { get; }
    /// <summary>Drainage basins draining to oceans, lakes, inland seas, or endorheic sinks.</summary>
    public IReadOnlyList<DrainageBasin> Basins { get; }
    /// <summary>Whether optional alluvial deposition and heavy-mineral placer diagnostic rasters are populated.</summary>
    public bool HasAlluvialTransportRasters =>
        _alluvialDeposition is not null ||
        _preciousOrogenicPlacer is not null ||
        _graniticPlacer is not null ||
        _durableHeavyMineralPlacer is not null;

    /// <summary>Initializes a new <see cref="HydrologyMap"/> from row-major rasters of length <c>width * height</c> and vector features.</summary>
    public HydrologyMap(
        int width,
        int height,
        double[] hydroSurfaceMeters,
        int[] flowDirections,
        double[] flowAccumulation,
        int[] drainageBasinIds,
        byte[] riverCells,
        IReadOnlyList<RiverSegment> rivers,
        IReadOnlyList<RiverMouth> mouths,
        IReadOnlyList<LakeOutlet> lakeOutlets,
        IReadOnlyList<DrainageBasin> basins,
        double[]? alluvialDeposition = null,
        double[]? preciousOrogenicPlacer = null,
        double[]? graniticPlacer = null,
        double[]? durableHeavyMineralPlacer = null)
    {
        var expectedLength = width * height;
        ValidateLength(hydroSurfaceMeters, expectedLength, nameof(hydroSurfaceMeters));
        ValidateLength(flowDirections, expectedLength, nameof(flowDirections));
        ValidateLength(flowAccumulation, expectedLength, nameof(flowAccumulation));
        ValidateLength(drainageBasinIds, expectedLength, nameof(drainageBasinIds));
        ValidateLength(riverCells, expectedLength, nameof(riverCells));
        if (alluvialDeposition is not null)
            ValidateLength(alluvialDeposition, expectedLength, nameof(alluvialDeposition));
        if (preciousOrogenicPlacer is not null)
            ValidateLength(preciousOrogenicPlacer, expectedLength, nameof(preciousOrogenicPlacer));
        if (graniticPlacer is not null)
            ValidateLength(graniticPlacer, expectedLength, nameof(graniticPlacer));
        if (durableHeavyMineralPlacer is not null)
            ValidateLength(durableHeavyMineralPlacer, expectedLength, nameof(durableHeavyMineralPlacer));

        Width = width;
        Height = height;
        _hydroSurfaceMeters = hydroSurfaceMeters;
        _flowDirections = flowDirections;
        _flowAccumulation = flowAccumulation;
        _drainageBasinIds = drainageBasinIds;
        _riverCells = riverCells;
        _alluvialDeposition = alluvialDeposition;
        _preciousOrogenicPlacer = preciousOrogenicPlacer;
        _graniticPlacer = graniticPlacer;
        _durableHeavyMineralPlacer = durableHeavyMineralPlacer;
        Rivers = rivers;
        Mouths = mouths;
        LakeOutlets = lakeOutlets;
        Basins = basins;
    }

    /// <summary>Returns the hydrologically conditioned surface elevation in meters at <c>(x, y)</c>.</summary>
    public double GetHydroSurface(int x, int y) => _hydroSurfaceMeters[y * Width + x];

    /// <summary>Returns the hydrologically conditioned surface elevation in meters at <paramref name="point"/>.</summary>
    public double GetHydroSurface(GridPoint point) => GetHydroSurface(point.X, point.Y);

    /// <summary>Returns the encoded downstream flow direction index at <c>(x, y)</c> (<c>-1</c> for sinks/outlets).</summary>
    public int GetFlowDirection(int x, int y) => _flowDirections[y * Width + x];

    /// <summary>Returns the encoded downstream flow direction index at <paramref name="point"/>.</summary>
    public int GetFlowDirection(GridPoint point) => GetFlowDirection(point.X, point.Y);

    /// <summary>Returns cumulative upstream flow accumulation at <c>(x, y)</c>.</summary>
    public double GetFlowAccumulation(int x, int y) => _flowAccumulation[y * Width + x];

    /// <summary>Returns cumulative upstream flow accumulation at <paramref name="point"/>.</summary>
    public double GetFlowAccumulation(GridPoint point) => GetFlowAccumulation(point.X, point.Y);

    /// <summary>Returns the drainage basin ID at <c>(x, y)</c> (<c>0</c> for non-basin water cells).</summary>
    public int GetDrainageBasinId(int x, int y) => _drainageBasinIds[y * Width + x];

    /// <summary>Returns the drainage basin ID at <paramref name="point"/>.</summary>
    public int GetDrainageBasinId(GridPoint point) => GetDrainageBasinId(point.X, point.Y);

    /// <summary>Returns <see langword="true"/> if <c>(x, y)</c> is occupied by a river channel.</summary>
    public bool IsRiverCell(int x, int y) => _riverCells[y * Width + x] != 0;

    /// <summary>Returns <see langword="true"/> if <paramref name="point"/> is occupied by a river channel.</summary>
    public bool IsRiverCell(GridPoint point) => IsRiverCell(point.X, point.Y);

    /// <summary>Returns normalized alluvial sediment deposition index in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetAlluvialDeposition(int x, int y) => _alluvialDeposition is null ? 0.0 : _alluvialDeposition[y * Width + x];

    /// <summary>Returns normalized alluvial sediment deposition index in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetAlluvialDeposition(GridPoint point) => GetAlluvialDeposition(point.X, point.Y);

    /// <summary>Returns normalized precious/orogenic heavy-mineral placer index (Au, Pt/PGE, Cr) in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetPreciousOrogenicPlacer(int x, int y) => _preciousOrogenicPlacer is null ? 0.0 : _preciousOrogenicPlacer[y * Width + x];

    /// <summary>Returns normalized precious/orogenic heavy-mineral placer index (Au, Pt/PGE, Cr) in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetPreciousOrogenicPlacer(GridPoint point) => GetPreciousOrogenicPlacer(point.X, point.Y);

    /// <summary>Returns normalized granitic heavy-mineral placer index (Sn, W, monazite/REE) in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetGraniticPlacer(int x, int y) => _graniticPlacer is null ? 0.0 : _graniticPlacer[y * Width + x];

    /// <summary>Returns normalized granitic heavy-mineral placer index (Sn, W, monazite/REE) in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetGraniticPlacer(GridPoint point) => GetGraniticPlacer(point.X, point.Y);

    /// <summary>Returns normalized durable heavy-mineral placer index (diamonds, Ti-Zr ilmenite/rutile/zircon) in <c>[0, 1]</c> at <c>(x, y)</c> (<c>0</c> if unavailable).</summary>
    public double GetDurableHeavyMineralPlacer(int x, int y) => _durableHeavyMineralPlacer is null ? 0.0 : _durableHeavyMineralPlacer[y * Width + x];

    /// <summary>Returns normalized durable heavy-mineral placer index (diamonds, Ti-Zr ilmenite/rutile/zircon) in <c>[0, 1]</c> at <paramref name="point"/> (<c>0</c> if unavailable).</summary>
    public double GetDurableHeavyMineralPlacer(GridPoint point) => GetDurableHeavyMineralPlacer(point.X, point.Y);

    /// <summary>Row-major span of hydrologically conditioned elevations in meters.</summary>
    public ReadOnlySpan<double> HydroSurfaceMetersSpan => _hydroSurfaceMeters;
    /// <summary>Row-major span of downstream flow direction indices.</summary>
    public ReadOnlySpan<int> FlowDirectionsSpan => _flowDirections;
    /// <summary>Row-major span of flow accumulation values.</summary>
    public ReadOnlySpan<double> FlowAccumulationSpan => _flowAccumulation;
    /// <summary>Row-major span of drainage basin IDs.</summary>
    public ReadOnlySpan<int> DrainageBasinIdsSpan => _drainageBasinIds;
    /// <summary>Row-major span of river presence flags (<c>0</c> = none, non-zero = river).</summary>
    public ReadOnlySpan<byte> RiverCellsSpan => _riverCells;
    /// <summary>Optional row-major span of normalized alluvial sediment deposition values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> AlluvialDepositionSpan => _alluvialDeposition;
    /// <summary>Optional row-major span of normalized precious/orogenic heavy-mineral placer values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> PreciousOrogenicPlacerSpan => _preciousOrogenicPlacer;
    /// <summary>Optional row-major span of normalized granitic heavy-mineral placer values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> GraniticPlacerSpan => _graniticPlacer;
    /// <summary>Optional row-major span of normalized durable heavy-mineral placer values in <c>[0, 1]</c> (empty if unavailable).</summary>
    public ReadOnlySpan<double> DurableHeavyMineralPlacerSpan => _durableHeavyMineralPlacer;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Represents a single river or tributary channel from source to mouth/confluence.</summary>
/// <param name="Id">Unique river identifier.</param>
/// <param name="Cells">Ordered discrete grid cells along the channel from source to mouth.</param>
/// <param name="Polyline">Smoothed polyline vertices in canonical map units.</param>
/// <param name="Source">Headwater grid cell.</param>
/// <param name="Mouth">Terminal mouth or confluence grid cell.</param>
/// <param name="DrainageTerminal">Final basin terminal cell.</param>
/// <param name="LandComponentId">Connected landmass component identifier, if assigned.</param>
/// <param name="TargetKind">Kind of water body or basin this river drains into.</param>
/// <param name="TargetId">Target water body or basin identifier, if applicable.</param>
/// <param name="Discharge">Estimated river discharge magnitude at the mouth.</param>
/// <param name="LengthCells">Channel length measured in grid cells.</param>
/// <param name="MeanSlope">Average channel slope along the path.</param>
/// <param name="Kind">Geomorphic river classification.</param>
/// <param name="MouthKind">Classified mouth/delta morphology, if terminal.</param>
/// <param name="Order">Strahler/hierarchy stream order (1 = headwater).</param>
/// <param name="IsMajor">Whether the river is classified as a major river.</param>
/// <param name="VisibleRank">Normalized prominence rank for cartographic filtering.</param>
/// <param name="ParentRiverId">Parent river ID if this segment is a tributary.</param>
/// <param name="TributaryIds">Child tributary river IDs feeding into this segment.</param>
/// <param name="TargetMaritimeZoneId">Target maritime zone ID when draining into an ocean/sea.</param>
/// <param name="SourceLakeId">Source lake water body ID if this river originates at a lake outlet.</param>
/// <param name="TributarySide">Bank side (<see cref="RiverTributarySide.Left"/> or <see cref="RiverTributarySide.Right"/>) where a tributary joins its parent.</param>
/// <param name="SourceElevationMeters">Source elevation in meters.</param>
/// <param name="MouthElevationMeters">Mouth elevation in meters.</param>
/// <param name="EstimatedWidthMeters">Estimated channel width in meters.</param>
/// <param name="EstimatedDepthMeters">Estimated channel depth in meters.</param>
/// <param name="CatchmentAreaKm2">Estimated catchment area in square kilometers.</param>
/// <param name="CatchmentCellCount">Number of grid cells draining into this river.</param>
public sealed record RiverSegment(
    int Id,
    IReadOnlyList<GridPoint> Cells,
    IReadOnlyList<MapPoint> Polyline,
    GridPoint Source,
    GridPoint Mouth,
    GridPoint DrainageTerminal,
    int? LandComponentId,
    DrainageTargetKind TargetKind,
    int? TargetId,
    double Discharge,
    double LengthCells,
    double MeanSlope,
    RiverKind Kind,
    RiverMouthKind? MouthKind = null,
    int Order = 1,
    bool IsMajor = false,
    double VisibleRank = 0.0,
    int? ParentRiverId = null,
    IReadOnlyList<int>? TributaryIds = null,
    MaritimeZoneId? TargetMaritimeZoneId = null,
    WaterBodyId? SourceLakeId = null,
    RiverTributarySide? TributarySide = null,
    double SourceElevationMeters = 0.0,
    double MouthElevationMeters = 0.0,
    double EstimatedWidthMeters = 0.0,
    double EstimatedDepthMeters = 0.0,
    double CatchmentAreaKm2 = 0.0,
    int CatchmentCellCount = 0);

/// <summary>Classified terminal mouth or delta of a river.</summary>
/// <param name="RiverId">Identifier of the river terminating at this mouth.</param>
/// <param name="Cell">Grid cell of the river mouth.</param>
/// <param name="TargetKind">Kind of receiving water body or closed basin.</param>
/// <param name="TargetId">Receiving water body or basin identifier.</param>
/// <param name="Kind">Morphological mouth classification.</param>
/// <param name="Discharge">Discharge entering at the mouth.</param>
/// <param name="TargetMaritimeZoneId">Receiving maritime zone ID, if draining into the ocean.</param>
public sealed record RiverMouth(
    int RiverId,
    GridPoint Cell,
    DrainageTargetKind TargetKind,
    int? TargetId,
    RiverMouthKind Kind,
    double Discharge,
    MaritimeZoneId? TargetMaritimeZoneId = null);

/// <summary>Resolved spillway outlet status for an inland lake.</summary>
/// <param name="LakeId">Lake water body identifier.</param>
/// <param name="HasOutlet">Whether an active surface outlet was found.</param>
/// <param name="OutletCell">Shoreline cell where the outlet leaves the lake, if any.</param>
/// <param name="DownstreamCell">First downstream land cell outside the lake, if any.</param>
/// <param name="SpillElevationMeters">Elevation of the lowest spillway in meters.</param>
/// <param name="BreachCost">Computed elevation barrier cost to breach the rim.</param>
/// <param name="OutletScore">Quality score used to rank candidate outlets.</param>
public sealed record LakeOutlet(
    WaterBodyId LakeId,
    bool HasOutlet,
    GridPoint? OutletCell,
    GridPoint? DownstreamCell,
    double SpillElevationMeters,
    double BreachCost,
    double OutletScore);

/// <summary>Contiguous watershed draining to a single terminal outlet or endorheic sink.</summary>
/// <param name="Id">Unique drainage basin identifier.</param>
/// <param name="TargetKind">Kind of terminal sink or water body.</param>
/// <param name="TargetId">Target water body identifier, if applicable.</param>
/// <param name="TerminalCell">Outlet or lowest sink cell of the basin.</param>
/// <param name="CellCount">Number of grid cells in the basin.</param>
/// <param name="TotalRunoff">Total accumulated runoff across the basin.</param>
/// <param name="TargetMaritimeZoneId">Receiving maritime zone ID, if draining to the ocean.</param>
/// <param name="AreaKm2">Estimated basin area in square kilometers.</param>
public sealed record DrainageBasin(
    int Id,
    DrainageTargetKind TargetKind,
    int? TargetId,
    GridPoint TerminalCell,
    int CellCount,
    double TotalRunoff,
    MaritimeZoneId? TargetMaritimeZoneId = null,
    double AreaKm2 = 0.0);

/// <summary>Bank side (looking downstream) on which a tributary joins its parent river.</summary>
public enum RiverTributarySide
{
    /// <summary>Left bank looking downstream.</summary>
    Left,
    /// <summary>Right bank looking downstream.</summary>
    Right
}

/// <summary>Geomorphic classification of a river channel.</summary>
public enum RiverKind
{
    /// <summary>Steep high-relief mountain river.</summary>
    Mountain,
    /// <summary>Low-gradient meandering lowland river.</summary>
    Plain,
    /// <summary>River following a tectonic rift valley.</summary>
    Rift,
    /// <summary>Distributary channel in a delta.</summary>
    Deltaic,
    /// <summary>River terminating in a closed endorheic basin.</summary>
    Endorheic
}

/// <summary>Morphological classification of a river mouth.</summary>
public enum RiverMouthKind
{
    /// <summary>Simple single-channel mouth.</summary>
    SimpleMouth,
    /// <summary>Widened tidal estuary.</summary>
    Estuary,
    /// <summary>Multi-channel coastal sediment delta.</summary>
    Delta,
    /// <summary>Wetland-dominated marsh delta.</summary>
    MarshDelta,
    /// <summary>Alluvial fan or inland delta terminating in a basin or lake.</summary>
    InlandDelta
}

/// <summary>Kind of terminal water body or basin receiving drainage.</summary>
public enum DrainageTargetKind
{
    /// <summary>Open ocean or ocean-connected sea.</summary>
    Ocean,
    /// <summary>Inland lake.</summary>
    Lake,
    /// <summary>Large inland sea.</summary>
    InlandSea,
    /// <summary>Closed endorheic dry basin / salt flat.</summary>
    EndorheicDryBasin
}
