#pragma warning disable CS0618

using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Domain;

/// <summary>Binary land/water raster mask over a world-aligned <see cref="GridWindow"/> using local cell coordinates.</summary>
public sealed record MapMask
{
    /// <summary>Creates a mask over the origin window <c>[0,0 .. Width,Height)</c>.</summary>
    /// <param name="Width">Mask width in cells.</param>
    /// <param name="Height">Mask height in cells.</param>
    /// <param name="LandPoints">Set of local land cell coordinates within <c>[0, Width) x [0, Height)</c>.</param>
    public MapMask(int Width, int Height, IReadOnlySet<GridPoint> LandPoints)
        : this(GridWindow.FromSize(Width, Height), LandPoints)
    {
    }

    /// <summary>
    /// Creates a mask for a world-aligned window.  Land points are local cell
    /// coordinates in the window (the same convention as the legacy mask).
    /// </summary>
    /// <param name="Window">World-aligned integer grid window covered by this mask.</param>
    /// <param name="LandPoints">Set of local land cell coordinates within <c>[0, Window.Width) x [0, Window.Height)</c>.</param>
    public MapMask(GridWindow Window, IReadOnlySet<GridPoint> LandPoints)
    {
        ArgumentNullException.ThrowIfNull(LandPoints);

        this.Window = Window;
        Width = Window.Width;
        Height = Window.Height;
        this.LandPoints = LandPoints;
        if (LandPoints.Any(point => point.X < 0 || point.X >= Width || point.Y < 0 || point.Y >= Height))
            throw new ArgumentException("Land points must use local coordinates inside the mask window.", nameof(LandPoints));
    }

    /// <summary>Gets the mask width in cells.</summary>
    public int Width { get; init; }
    /// <summary>Gets the mask height in cells.</summary>
    public int Height { get; init; }
    /// <summary>Gets the world-aligned integer window represented by this mask.</summary>
    public GridWindow Window { get; }
    /// <summary>Gets the world-grid X origin of <see cref="Window"/>.</summary>
    public int OriginX => Window.X;
    /// <summary>Gets the world-grid Y origin of <see cref="Window"/>.</summary>
    public int OriginY => Window.Y;
    /// <summary>Gets the set of land cells in window-local coordinates.</summary>
    public IReadOnlySet<GridPoint> LandPoints { get; init; }

    /// <summary>Returns whether the given window-local cell coordinate is land.</summary>
    /// <param name="point">Window-local cell coordinate.</param>
    public bool IsLand(GridPoint point) => LandPoints.Contains(point);

    /// <summary>Deconstructs the mask into its width, height, and local land-point set.</summary>
    /// <param name="width">Mask width in cells.</param>
    /// <param name="height">Mask height in cells.</param>
    /// <param name="landPoints">Window-local land cell coordinates.</param>
    public void Deconstruct(out int width, out int height, out IReadOnlySet<GridPoint> landPoints)
    {
        width = Width;
        height = Height;
        landPoints = LandPoints;
    }

    /// <summary>Crops this mask to a sub-window contained within <see cref="Window"/>, re-indexing land points locally.</summary>
    /// <param name="requestedWindow">Target world-aligned sub-window contained by <see cref="Window"/>.</param>
    public MapMask Crop(GridWindow requestedWindow)
    {
        if (!Window.Contains(requestedWindow))
            throw new ArgumentException("Requested window must be contained by the mask window.", nameof(requestedWindow));

        var offsetX = requestedWindow.X - Window.X;
        var offsetY = requestedWindow.Y - Window.Y;
        var points = LandPoints
            .Where(point => point.X >= offsetX && point.X < offsetX + requestedWindow.Width &&
                            point.Y >= offsetY && point.Y < offsetY + requestedWindow.Height)
            .Select(point => new GridPoint(point.X - offsetX, point.Y - offsetY))
            .ToHashSet();
        return new MapMask(requestedWindow, points);
    }
}

/// <summary>Discrete integer cell coordinate in a raster grid.</summary>
/// <param name="X">Zero-based horizontal cell index.</param>
/// <param name="Y">Zero-based vertical cell index.</param>
public readonly record struct GridPoint(int X, int Y);

/// <summary>Immutable aggregate output of the procedural map generation pipeline in canonical <see cref="CoordinateSpaceKind.GridMapUnits"/>.</summary>
public sealed record GeneratedMap
{
    /// <summary>Creates a generated map result with the specified vector layers, optional raster/stage layers, and world context mode.</summary>
    /// <param name="Bounds">Map extents in canonical map units.</param>
    /// <param name="Landmasses">Generated landmass polygons and metadata.</param>
    /// <param name="WaterBodies">Generated water body polygons and metadata.</param>
    /// <param name="Regions">Generated strategic regions.</param>
    /// <param name="WorldContextMode">World-context mode used during generation.</param>
    /// <param name="TectonicPlates">Optional tectonic plate stage output.</param>
    /// <param name="Elevation">Optional elevation and terrain stage output.</param>
    /// <param name="WaterBodyTopology">Optional water body topology stage output.</param>
    /// <param name="WaterSurfaces">Optional water surface elevation/classification stage output.</param>
    /// <param name="Hydrology">Optional hydrology (rivers/basins) stage output.</param>
    /// <param name="Climate">Optional climate stage output.</param>
    /// <param name="RegionRaster">Optional per-cell region ID raster.</param>
    /// <param name="SpatialReference">Optional canonical spatial reference metadata.</param>
    /// <param name="RequestedDomain">Optional requested output grid domain.</param>
    /// <param name="WorkingDomain">Optional working grid domain used during generation.</param>
    /// <param name="MaritimeZones">Optional hierarchical maritime zone segmentation.</param>
    public GeneratedMap(
        MapBounds Bounds,
        IReadOnlyList<Landmass> Landmasses,
        IReadOnlyList<WaterBody> WaterBodies,
        IReadOnlyList<MapRegion> Regions,
        WorldContextMode WorldContextMode,
        TectonicPlateMap? TectonicPlates = null,
        ElevationMap? Elevation = null,
        WaterBodyTopology? WaterBodyTopology = null,
        WaterSurfaceMap? WaterSurfaces = null,
        HydrologyMap? Hydrology = null,
        ClimateMap? Climate = null,
        RegionRaster? RegionRaster = null,
        MapSpatialReference? SpatialReference = null,
        RequestedDomain? RequestedDomain = null,
        WorkingDomain? WorkingDomain = null,
        MaritimeZoneMap? MaritimeZones = null)
        : this(
            Bounds,
            Landmasses,
            WaterBodies,
            Regions,
            WorldContextMode,
            TectonicPlates,
            Elevation,
            WaterBodyTopology,
            WaterSurfaces,
            Hydrology,
            Climate,
            RegionRaster,
            SpatialReference,
            RequestedDomain,
            WorkingDomain,
            MaritimeZones,
            isLegacyCompatibilityRequest: false,
            initializeCanonical: true)
    {
    }

    internal GeneratedMap(
        MapBounds Bounds,
        IReadOnlyList<Landmass> Landmasses,
        IReadOnlyList<WaterBody> WaterBodies,
        IReadOnlyList<MapRegion> Regions,
        WorldContextMode WorldContextMode,
        TectonicPlateMap? TectonicPlates,
        ElevationMap? Elevation,
        WaterBodyTopology? WaterBodyTopology,
        WaterSurfaceMap? WaterSurfaces,
        HydrologyMap? Hydrology,
        ClimateMap? Climate,
        RegionRaster? RegionRaster,
        MapSpatialReference? SpatialReference,
        RequestedDomain? RequestedDomain,
        WorkingDomain? WorkingDomain,
        MaritimeZoneMap? MaritimeZones,
        bool isLegacyCompatibilityRequest)
        : this(
            Bounds,
            Landmasses,
            WaterBodies,
            Regions,
            WorldContextMode,
            TectonicPlates,
            Elevation,
            WaterBodyTopology,
            WaterSurfaces,
            Hydrology,
            Climate,
            RegionRaster,
            SpatialReference,
            RequestedDomain,
            WorkingDomain,
            MaritimeZones,
            isLegacyCompatibilityRequest,
            initializeCanonical: true)
    {
    }

    private GeneratedMap(
        MapBounds Bounds,
        IReadOnlyList<Landmass> Landmasses,
        IReadOnlyList<WaterBody> WaterBodies,
        IReadOnlyList<MapRegion> Regions,
        WorldContextMode WorldContextMode,
        TectonicPlateMap? TectonicPlates,
        ElevationMap? Elevation,
        WaterBodyTopology? WaterBodyTopology,
        WaterSurfaceMap? WaterSurfaces,
        HydrologyMap? Hydrology,
        ClimateMap? Climate,
        RegionRaster? RegionRaster,
        MapSpatialReference? SpatialReference,
        RequestedDomain? RequestedDomain,
        WorkingDomain? WorkingDomain,
        MaritimeZoneMap? MaritimeZones,
        bool isLegacyCompatibilityRequest,
        bool initializeCanonical)
    {
        this.Bounds = Bounds;
        this.Landmasses = Landmasses;
        this.WaterBodies = WaterBodies;
        this.Regions = Regions;
        this.TectonicPlates = TectonicPlates;
        this.Elevation = Elevation;
        this.WaterBodyTopology = WaterBodyTopology;
        this.WaterSurfaces = WaterSurfaces;
        this.Hydrology = Hydrology;
        this.Climate = Climate;
        this.RegionRaster = RegionRaster;
        this.SpatialReference = SpatialReference;
        this.RequestedDomain = RequestedDomain;
        this.WorkingDomain = WorkingDomain;
        this.MaritimeZones = MaritimeZones;
        if (!Enum.IsDefined(WorldContextMode))
            throw new ArgumentOutOfRangeException(nameof(WorldContextMode));
        this.WorldContextMode = WorldContextMode;
        this.IsLegacyCompatibilityRequest = isLegacyCompatibilityRequest;
    }

    /// <summary>Compatibility constructor for callers passing the old mode enum.</summary>
    [Obsolete("Use the WorldContextMode constructor. Legacy maps to Isolated plus legacy compatibility semantics.")]
    public GeneratedMap(
        MapBounds Bounds,
        IReadOnlyList<Landmass> Landmasses,
        IReadOnlyList<WaterBody> WaterBodies,
        IReadOnlyList<MapRegion> Regions,
        TectonicPlateMap? TectonicPlates = null,
        ElevationMap? Elevation = null,
        WaterBodyTopology? WaterBodyTopology = null,
        WaterSurfaceMap? WaterSurfaces = null,
        HydrologyMap? Hydrology = null,
        ClimateMap? Climate = null,
        RegionRaster? RegionRaster = null,
        MapSpatialReference? SpatialReference = null,
        RequestedDomain? RequestedDomain = null,
        WorkingDomain? WorkingDomain = null,
        RegionalGenerationMode GenerationMode = RegionalGenerationMode.Legacy)
        : this(
            Bounds,
            Landmasses,
            WaterBodies,
            Regions,
            GenerationMode.ToWorldContextMode(),
            TectonicPlates,
            Elevation,
            WaterBodyTopology,
            WaterSurfaces,
            Hydrology,
            Climate,
            RegionRaster,
            SpatialReference,
            RequestedDomain,
            WorkingDomain,
            MaritimeZones: null,
            GenerationMode == RegionalGenerationMode.Legacy,
            initializeCanonical: true)
    {
    }

    /// <summary>Gets the map extents in canonical map units.</summary>
    public MapBounds Bounds { get; init; }
    /// <summary>Gets the generated landmass features.</summary>
    public IReadOnlyList<Landmass> Landmasses { get; init; }
    /// <summary>Gets the generated water body features.</summary>
    public IReadOnlyList<WaterBody> WaterBodies { get; init; }
    /// <summary>Gets the generated strategic map regions.</summary>
    public IReadOnlyList<MapRegion> Regions { get; init; }
    /// <summary>Gets the optional tectonic plate map layer.</summary>
    public TectonicPlateMap? TectonicPlates { get; init; }
    /// <summary>Gets the optional elevation map layer.</summary>
    public ElevationMap? Elevation { get; init; }
    /// <summary>Gets the optional water body topology layer.</summary>
    public WaterBodyTopology? WaterBodyTopology { get; init; }
    /// <summary>Gets the optional hierarchical maritime zone map layer.</summary>
    public MaritimeZoneMap? MaritimeZones { get; init; }
    /// <summary>Gets the optional water surface map layer.</summary>
    public WaterSurfaceMap? WaterSurfaces { get; init; }
    /// <summary>Gets the optional hydrology map layer.</summary>
    public HydrologyMap? Hydrology { get; init; }
    /// <summary>Gets the optional climate map layer.</summary>
    public ClimateMap? Climate { get; init; }
    /// <summary>Gets the optional per-cell region ID raster.</summary>
    public RegionRaster? RegionRaster { get; init; }
    /// <summary>Gets the optional spatial reference describing the canonical grid and world surface.</summary>
    public MapSpatialReference? SpatialReference { get; init; }
    /// <summary>Gets the optional requested output domain.</summary>
    public RequestedDomain? RequestedDomain { get; init; }
    /// <summary>Gets the optional working domain on which spatial stages executed.</summary>
    public WorkingDomain? WorkingDomain { get; init; }
    /// <summary>Gets the canonical world-context mode used to generate the map.</summary>
    public WorldContextMode WorldContextMode { get; init; }
    internal bool IsLegacyCompatibilityRequest { get; init; }

    /// <summary>
    /// Obsolete compatibility projection of the canonical state. Legacy is
    /// represented by the separate compatibility marker and never enters the
    /// canonical world-context model.
    /// </summary>
    [Obsolete("Use WorldContextMode. Legacy maps to Isolated plus legacy compatibility semantics.")]
    public RegionalGenerationMode GenerationMode => IsLegacyCompatibilityRequest
        ? RegionalGenerationMode.Legacy
        : WorldContextMode.ToRegionalGenerationMode();
    /// <summary>Alias for <see cref="WorldContextMode"/>.</summary>
    public WorldContextMode ContextMode => WorldContextMode;

    /// <summary>Compatibility deconstruction retaining the former mode value.</summary>
    [Obsolete("Use the named properties and WorldContextMode.")]
    public void Deconstruct(
        out MapBounds bounds,
        out IReadOnlyList<Landmass> landmasses,
        out IReadOnlyList<WaterBody> waterBodies,
        out IReadOnlyList<MapRegion> regions,
        out TectonicPlateMap? tectonicPlates,
        out ElevationMap? elevation,
        out WaterBodyTopology? waterBodyTopology,
        out WaterSurfaceMap? waterSurfaces,
        out HydrologyMap? hydrology,
        out ClimateMap? climate,
        out RegionRaster? regionRaster,
        out MapSpatialReference? spatialReference,
        out RequestedDomain? requestedDomain,
        out WorkingDomain? workingDomain,
        out RegionalGenerationMode generationMode)
    {
        bounds = Bounds;
        landmasses = Landmasses;
        waterBodies = WaterBodies;
        regions = Regions;
        tectonicPlates = TectonicPlates;
        elevation = Elevation;
        waterBodyTopology = WaterBodyTopology;
        waterSurfaces = WaterSurfaces;
        hydrology = Hydrology;
        climate = Climate;
        regionRaster = RegionRaster;
        spatialReference = SpatialReference;
        requestedDomain = RequestedDomain;
        workingDomain = WorkingDomain;
        generationMode = GenerationMode;
    }
}

/// <summary>
/// Map extents in canonical map units. The constructor keeps the historical
/// <c>PixelSize</c> parameter name so named-argument callers remain source
/// compatible; the canonical property is <see cref="UnitsPerCell"/>.
/// </summary>
public sealed record MapBounds
{
    /// <summary>Creates map bounds in canonical map units.</summary>
    /// <param name="Width">Total map width in canonical map units.</param>
    /// <param name="Height">Total map height in canonical map units.</param>
    /// <param name="PixelSize">Map units per raster cell (stored in <see cref="UnitsPerCell"/>).</param>
    public MapBounds(double Width, double Height, double PixelSize)
    {
        this.Width = Width;
        this.Height = Height;
        UnitsPerCell = PixelSize;
    }

    /// <summary>Gets the total map width in canonical map units.</summary>
    public double Width { get; init; }
    /// <summary>Gets the total map height in canonical map units.</summary>
    public double Height { get; init; }
    /// <summary>Gets the canonical map-unit size of a single raster cell.</summary>
    public double UnitsPerCell { get; init; }

    /// <summary>Obsolete alias for <see cref="UnitsPerCell"/>.</summary>
    [Obsolete("Use UnitsPerCell. This alias is retained for compatibility.")]
    public double PixelSize
    {
        get => UnitsPerCell;
        init => UnitsPerCell = value;
    }

    /// <summary>Deconstructs the bounds into width, height, and units per cell.</summary>
    /// <param name="width">Total map width in canonical map units.</param>
    /// <param name="height">Total map height in canonical map units.</param>
    /// <param name="unitsPerCell">Map units per raster cell.</param>
    public void Deconstruct(out double width, out double height, out double unitsPerCell)
    {
        width = Width;
        height = Height;
        unitsPerCell = UnitsPerCell;
    }
}

/// <summary>Continuous 2D point in canonical map units or a transformed output coordinate space.</summary>
/// <param name="X">Horizontal coordinate.</param>
/// <param name="Y">Vertical coordinate.</param>
public readonly record struct MapPoint(double X, double Y);

/// <summary>A strategic land region belonging to a landmass, with its polygon geometry in canonical map units.</summary>
/// <param name="Id">Unique region identifier.</param>
/// <param name="LandmassId">Identifier of the owning landmass.</param>
/// <param name="Shape">Region polygon geometry in canonical map units.</param>
public sealed record MapRegion(RegionId Id, LandmassId LandmassId, Polygon Shape);

/// <summary>Row-major raster storing per-cell region IDs (non-positive values indicate non-region cells).</summary>
public sealed class RegionRaster
{
    private readonly int[] _regionIds;

    /// <summary>Creates a region raster backed by a row-major array of length <c>width * height</c>.</summary>
    /// <param name="width">Raster width in cells.</param>
    /// <param name="height">Raster height in cells.</param>
    /// <param name="regionIds">Row-major array of region IDs with length <c>width * height</c>.</param>
    public RegionRaster(int width, int height, int[] regionIds)
    {
        var expectedLength = width * height;
        if (regionIds.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", nameof(regionIds));

        Width = width;
        Height = height;
        _regionIds = regionIds;
    }

    /// <summary>Gets the raster width in cells.</summary>
    public int Width { get; }
    /// <summary>Gets the raster height in cells.</summary>
    public int Height { get; }

    /// <summary>Returns the raw region ID at cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    /// <param name="x">Zero-based column index.</param>
    /// <param name="y">Zero-based row index.</param>
    public int GetRegionId(int x, int y) => _regionIds[y * Width + x];

    /// <summary>Returns the raw region ID at the specified grid cell.</summary>
    /// <param name="point">Zero-based grid cell coordinate.</param>
    public int GetRegionId(GridPoint point) => GetRegionId(point.X, point.Y);

    /// <summary>Gets a read-only row-major span over all region IDs.</summary>
    public ReadOnlySpan<int> RegionIdsSpan => _regionIds;
}

/// <summary>Strongly typed identifier for a <see cref="Landmass"/>.</summary>
/// <param name="Value">Underlying integer identifier.</param>
public readonly record struct LandmassId(int Value);

/// <summary>Strongly typed identifier for a <see cref="WaterBody"/>.</summary>
/// <param name="Value">Underlying integer identifier.</param>
public readonly record struct WaterBodyId(int Value);

/// <summary>Strongly typed identifier for a <see cref="MapRegion"/>.</summary>
/// <param name="Value">Underlying integer identifier.</param>
public readonly record struct RegionId(int Value);
