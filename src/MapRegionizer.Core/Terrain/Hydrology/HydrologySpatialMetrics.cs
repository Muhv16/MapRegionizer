using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Computes spherical cell surface areas (in square kilometers) and exact topological
/// upstream catchment / physical-discharge rasters from <see cref="MapSpatialContext"/>.
/// Respects <see cref="WorldModelDescriptor.PlanetRadiusKilometers"/> (defaulting to 6371 km)
/// so callers working in either kilometers or explicit meters obtain identical physical results.
/// </summary>
internal static class HydrologySpatialMetrics
{
    internal const double DefaultPlanetRadiusKm = 6371.0;

    // Specific runoff calibration: 1.0 unit of dimensionless cell runoff corresponds to
    // ~0.014 m^3/(s*km^2) (~440 mm/yr). At typical temperate localRunoff ~0.65, this yields
    // ~0.0091 m^3/(s*km^2) (~287 mm/yr), matching Earth's mean continental runoff.
    internal const double SpecificRunoffM3PerSecPerKm2 = 0.014;

    internal static double ResolvePlanetRadiusKm(MapSpatialContext? spatialContext)
    {
        if (spatialContext is null)
            return DefaultPlanetRadiusKm;

        var world = spatialContext.SpatialReference.WorldModel;
        return world.Kind == WorldModelKind.Spherical
            ? (world.PlanetRadiusKilometers ?? DefaultPlanetRadiusKm)
            : DefaultPlanetRadiusKm;
    }

    /// <summary>
    /// Computes the exact spherical zone-segment area (km^2) for a single cell in each grid row:
    /// <c>A(y) = R_km^2 * dLonRad * |sin(latNorth) - sin(latSouth)|</c>.
    /// Works accurately for both Equirectangular and WebMercator grids, including polar rows.
    /// </summary>
    internal static double[] BuildRowCellAreaKm2(
        MapSpatialContext? spatialContext,
        int gridWidth,
        int gridHeight)
    {
        var safeWidth = Math.Max(1, gridWidth);
        var safeHeight = Math.Max(1, gridHeight);
        var areas = new double[safeHeight];

        var useContext = spatialContext is not null &&
                         spatialContext.SpatialReference.GridWidth == safeWidth &&
                         spatialContext.SpatialReference.GridHeight == safeHeight;

        var radiusKm = useContext ? ResolvePlanetRadiusKm(spatialContext) : DefaultPlanetRadiusKm;
        var radiusSq = radiusKm * radiusKm;
        var dLonRad = useContext
            ? (spatialContext!.SpatialReference.Longitude.SpanDegrees / safeWidth) * Math.PI / 180.0
            : (360.0 / safeWidth) * Math.PI / 180.0;

        for (var y = 0; y < safeHeight; y++)
        {
            double northLatDeg;
            double southLatDeg;
            if (useContext)
            {
                northLatDeg = spatialContext!.GridToGeographic(new GridCoordinate(0.5, y)).LatitudeDegrees;
                southLatDeg = spatialContext.GridToGeographic(new GridCoordinate(0.5, y + 1.0)).LatitudeDegrees;
            }
            else
            {
                northLatDeg = 90.0 - (y / (double)safeHeight) * 180.0;
                southLatDeg = 90.0 - ((y + 1.0) / safeHeight) * 180.0;
            }

            var northRad = Math.Clamp(northLatDeg, -90.0, 90.0) * Math.PI / 180.0;
            var southRad = Math.Clamp(southLatDeg, -90.0, 90.0) * Math.PI / 180.0;
            var sinDelta = Math.Abs(Math.Sin(northRad) - Math.Sin(southRad));
            areas[y] = Math.Max(1e-4, radiusSq * dLonRad * sinDelta);
        }

        return areas;
    }

    internal static (double CellAreaKm2, double CellLengthMeters) ComputeCellMetrics(
        GridPoint cell,
        MapSpatialContext? spatialContext,
        int gridWidth,
        int gridHeight)
    {
        var safeWidth = Math.Max(1, gridWidth);
        var safeHeight = Math.Max(1, gridHeight);
        var clampedY = Math.Clamp(cell.Y, 0, safeHeight - 1);

        var useContext = spatialContext is not null &&
                         spatialContext.SpatialReference.GridWidth == safeWidth &&
                         spatialContext.SpatialReference.GridHeight == safeHeight;

        var radiusKm = useContext ? ResolvePlanetRadiusKm(spatialContext) : DefaultPlanetRadiusKm;
        var dLonRad = useContext
            ? (spatialContext!.SpatialReference.Longitude.SpanDegrees / safeWidth) * Math.PI / 180.0
            : (360.0 / safeWidth) * Math.PI / 180.0;

        double northLatDeg;
        double southLatDeg;
        if (useContext)
        {
            var clampedX = Math.Clamp(cell.X, 0, safeWidth - 1);
            northLatDeg = spatialContext!.GridToGeographic(new GridCoordinate(clampedX + 0.5, clampedY)).LatitudeDegrees;
            southLatDeg = spatialContext.GridToGeographic(new GridCoordinate(clampedX + 0.5, clampedY + 1.0)).LatitudeDegrees;
        }
        else
        {
            northLatDeg = 90.0 - (clampedY / (double)safeHeight) * 180.0;
            southLatDeg = 90.0 - ((clampedY + 1.0) / safeHeight) * 180.0;
        }

        var northRad = Math.Clamp(northLatDeg, -90.0, 90.0) * Math.PI / 180.0;
        var southRad = Math.Clamp(southLatDeg, -90.0, 90.0) * Math.PI / 180.0;
        var areaKm2 = Math.Max(1e-4, radiusKm * radiusKm * dLonRad * Math.Abs(Math.Sin(northRad) - Math.Sin(southRad)));
        return (areaKm2, Math.Sqrt(areaKm2) * 1000.0);
    }

    /// <summary>
    /// Computes exact O(N) upstream geometric catchment (cells and km^2) and spherically
    /// area-weighted physical discharge (m^3/s) across the drainage graph.
    /// Includes land cells and inland lake/inland-sea surface cells so rivers flowing out of
    /// open lakes automatically receive the complete upstream basin including the lake.
    /// </summary>
    internal static HydrologyCatchmentRasters ComputeCatchmentRasters(
        HydrologyGenerationContext context,
        int[] flowDirections,
        RiverTopologyGraph? riverTopology,
        double[] localRunoff,
        double[] transmissionRetention,
        int[] lakeIds,
        double[]? incomingBoundaryRunoff = null)
    {
        var fastGrid = context.GetFastGrid();
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isOceanMask = fastGrid.IsOcean;
        var rowAreaKm2 = BuildRowCellAreaKm2(context.SpatialContext, width, height);

        // Build effective downstream index per cell, incorporating any cycle-free planarity
        // redirections from RiverTopologyGraph so tributaries always drain into their parent.
        var downstream = new int[length];
        for (var i = 0; i < length; i++)
            downstream[i] = DownstreamIndexFast(i, flowDirections[i], width, height, leftX, rightX);

        if (riverTopology is not null)
        {
            for (var i = 0; i < length; i++)
            {
                if (!riverTopology.Contains(i))
                    continue;

                var topoNext = riverTopology.GetDownstream(i);
                if (topoNext >= 0 && topoNext != downstream[i] && !WouldCreateCycle(downstream, i, topoNext))
                    downstream[i] = topoNext;
            }
        }

        var catchmentCells = new int[length];
        var catchmentAreaKm2 = new double[length];
        var physicalDischargeM3PerSec = new double[length];
        var indegree = new int[length];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var cellArea = rowAreaKm2[y];
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isOceanMask[idx])
                {
                    catchmentCells[idx] = 1;
                    catchmentAreaKm2[idx] = cellArea;
                    var runoff = localRunoff[idx];
                    if (incomingBoundaryRunoff is not null && incomingBoundaryRunoff[idx] > 0.0)
                        runoff += incomingBoundaryRunoff[idx];
                    physicalDischargeM3PerSec[idx] = Math.Max(0.0, runoff) * cellArea * SpecificRunoffM3PerSecPerKm2;
                }

                var next = downstream[idx];
                if (next >= 0 && next < length)
                    indegree[next]++;
            }
        }

        var queue = new Queue<int>();
        for (var i = 0; i < length; i++)
        {
            if (indegree[i] == 0)
                queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            var v = downstream[u];
            if (v < 0 || v >= length)
                continue;

            catchmentCells[v] += catchmentCells[u];
            catchmentAreaKm2[v] += catchmentAreaKm2[u];
            physicalDischargeM3PerSec[v] += physicalDischargeM3PerSec[u] * transmissionRetention[u];

            indegree[v]--;
            if (indegree[v] == 0)
                queue.Enqueue(v);
        }

        return new HydrologyCatchmentRasters(
            rowAreaKm2,
            downstream,
            catchmentCells,
            catchmentAreaKm2,
            physicalDischargeM3PerSec);
    }

    private static bool WouldCreateCycle(int[] downstream, int from, int candidateTo)
    {
        var current = candidateTo;
        var guard = 0;
        while (current >= 0 && guard++ < downstream.Length)
        {
            if (current == from)
                return true;
            current = downstream[current];
        }

        return false;
    }
}

internal sealed record HydrologyCatchmentRasters(
    double[] RowCellAreaKm2,
    int[] EffectiveDownstream,
    int[] CatchmentCellCounts,
    double[] CatchmentAreaKm2,
    double[] PhysicalDischargeM3PerSec);
