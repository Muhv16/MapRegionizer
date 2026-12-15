using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed record HydrologyGenerationContext(
    MapMask Mask,
    ElevationMap Elevation,
    WaterBodyTopology Topology,
    GeneratedLakeMap GeneratedLakes,
    WaterSurfaceMap WaterSurfaces,
    HydrologyGenerationOptions Options,
    int Seed,
    IGridTopology GridTopology,
    IHydrologyBoundaryContext? Boundary = null,
    int WorldOriginX = 0,
    int WorldOriginY = 0,
    ClimateRunoffEstimate? Climate = null,
    MaritimeZoneMap? MaritimeZones = null,
    MapSpatialContext? SpatialContext = null,
    CrustFieldMap? CrustFields = null,
    SedimentaryBasinMap? SedimentaryBasins = null,
    OrogenProvinceMap? OrogenProvinces = null,
    RiftProvinceMap? RiftProvinces = null,
    TectonicHistory? TectonicHistory = null,
    HydrologyFastGrid? FastGrid = null)
{
    public int Width => Mask.Width;
    public int Height => Mask.Height;

    /// <summary>
    /// Returns cached flat land/ocean masks, precomputed horizontal neighbor tables, and physical-km spatial metrics.
    /// Avoids repeated <see cref="MapMask.IsLand"/> hash lookups and virtual topology calls in hot loops.
    /// </summary>
    public HydrologyFastGrid GetFastGrid() =>
        FastGrid ?? HydrologyFastGrid.Create(Mask, Topology, GeneratedLakes, SpatialContext, GridTopology);
}

internal sealed class HydrologyFastGrid
{
    public int Width { get; }
    public int Height { get; }
    public int Length { get; }
    public TerrainSpatialMetrics Metrics { get; }
    public double PlanetLengthScale { get; }
    public double PlanetAreaScale { get; }
    public int[] LeftX { get; }
    public int[] RightX { get; }
    public bool[] IsLand { get; }
    public bool[] IsOcean { get; }
    public bool[] IsSourceLand { get; }

    private HydrologyFastGrid(
        int width,
        int height,
        TerrainSpatialMetrics metrics,
        int[] leftX,
        int[] rightX,
        bool[] isLand,
        bool[] isOcean,
        bool[] isSourceLand)
    {
        Width = width;
        Height = height;
        Length = width * height;
        Metrics = metrics;
        PlanetLengthScale = Math.Clamp(metrics.PlanetRadiusKm / HydrologySpatialMetrics.DefaultPlanetRadiusKm, 0.25, 2.5);
        PlanetAreaScale = PlanetLengthScale * PlanetLengthScale;
        LeftX = leftX;
        RightX = rightX;
        IsLand = isLand;
        IsOcean = isOcean;
        IsSourceLand = isSourceLand;
    }

    public static HydrologyFastGrid Create(
        MapMask mask,
        WaterBodyTopology waterTopology,
        GeneratedLakeMap generatedLakes,
        MapSpatialContext? spatialContext,
        IGridTopology gridTopology)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var metrics = TerrainSpatialMetrics.Create(width, height, spatialContext, gridTopology);
        HydrologyGridMath.BuildHorizontalNeighbors(width, gridTopology, out var leftX, out var rightX);

        var isLand = new bool[length];
        foreach (var point in mask.LandPoints)
        {
            if ((uint)point.X < (uint)width && (uint)point.Y < (uint)height)
                isLand[point.Y * width + point.X] = true;
        }

        var isOcean = new bool[length];
        var isSourceLand = new bool[length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (isLand[idx])
                {
                    isSourceLand[idx] = !generatedLakes.Contains(new GridPoint(x, y));
                }
                else
                {
                    isOcean[idx] = waterTopology.IsOceanicWater(new GridPoint(x, y));
                }
            }
        }

        return new HydrologyFastGrid(width, height, metrics, leftX, rightX, isLand, isOcean, isSourceLand);
    }
}

internal sealed record HydrologyBasinState(int[] BasinIds, IReadOnlyList<DrainageBasin> Basins);

internal sealed record LandComponentMap(int[] ComponentIds, IReadOnlyList<LandComponent> Components);

internal sealed record LandComponent(int Id, int CellCount, double AreaKm2 = 0.0);

internal sealed record TargetRef(DrainageTargetKind Kind, int? TargetId);

internal enum EndorheicRiverPolicy
{
    Suppress,
    EphemeralSmall,
    ForceOverflow
}
