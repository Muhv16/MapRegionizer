using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

internal sealed class HydrologyMapAssembler
{
    internal static double[] BuildHydroSurface(MapMask mask, ElevationMap elevation, WaterBodyTopology topology, GeneratedLakeMap generatedLakes)
    {
        var width = mask.Width;
        var height = mask.Height;
        var hydro = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var point = new GridPoint(x, y);
                var index = row + x;
                if (mask.IsLand(point) && !generatedLakes.Contains(point))
                {
                    hydro[index] = elevation.GetBedElevation(point);
                    continue;
                }

                if (!mask.IsLand(point) && topology.IsOceanicWater(point))
                {
                    hydro[index] = 0.0;
                    continue;
                }

                hydro[index] = elevation.HasWaterSurface(point)
                    ? elevation.GetWaterSurface(point)
                    : Math.Max(0.0, elevation.GetElevation(point));
            }
        }

        return hydro;
    }

    internal static int[] BuildLakeIdRaster(MapMask mask, WaterBodyTopology topology, GeneratedLakeMap generatedLakes)
    {
        var width = mask.Width;
        var height = mask.Height;
        var lakeIds = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var point = new GridPoint(x, y);
                var index = row + x;
                if (generatedLakes.GetLakeId(point) is { } generatedId)
                {
                    lakeIds[index] = generatedId.Value;
                    continue;
                }

                var id = topology.GetWaterBodyId(point);
                if (!id.HasValue)
                    continue;

                var kind = topology.GetKind(point);
                if (kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea)
                    lakeIds[index] = id.Value.Value;
            }
        }

        return lakeIds;
    }

    internal static LandComponentMap BuildLandComponents(
        MapMask mask,
        GeneratedLakeMap generatedLakes,
        IGridTopology? gridTopology = null,
        HydrologyFastGrid? fastGrid = null)
    {
        var width = mask.Width;
        var height = mask.Height;
        gridTopology ??= new CylindricalXTopology(width, height);
        var length = width * height;
        var componentIds = new int[length];
        var components = new List<LandComponent>();
        var nextId = 1;

        var rows = fastGrid?.Metrics.Rows;
        var leftX = fastGrid?.LeftX;
        var rightX = fastGrid?.RightX;
        if (leftX is null || rightX is null)
            BuildHorizontalNeighbors(width, gridTopology, out leftX, out rightX);

        var isSourceLand = fastGrid?.IsSourceLand;
        var queue = new Queue<int>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var startIndex = row + x;
                if (componentIds[startIndex] != 0)
                    continue;

                var startOk = isSourceLand is not null
                    ? isSourceLand[startIndex]
                    : IsRiverSourceLand(mask, generatedLakes, new GridPoint(x, y));
                if (!startOk)
                    continue;

                var id = nextId++;
                var cellCount = 0;
                var areaKm2 = 0.0;
                componentIds[startIndex] = id;
                queue.Enqueue(startIndex);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    var cy = current / width;
                    var cx = current - cy * width;
                    cellCount++;
                    if (rows is not null)
                        areaKm2 += rows[cy].AreaKm2;

                    for (var dir = 0; dir < 8; dir++)
                    {
                        if (!TryStepFast(cx, cy, dir, width, height, leftX, rightX, out var nx, out var ny))
                            continue;

                        var nIdx = ny * width + nx;
                        if (componentIds[nIdx] != 0)
                            continue;

                        var neighborOk = isSourceLand is not null
                            ? isSourceLand[nIdx]
                            : IsRiverSourceLand(mask, generatedLakes, new GridPoint(nx, ny));
                        if (!neighborOk)
                            continue;

                        componentIds[nIdx] = id;
                        queue.Enqueue(nIdx);
                    }
                }

                components.Add(new LandComponent(id, cellCount, areaKm2));
            }
        }

        return new LandComponentMap(componentIds, components);
    }

    internal static byte[] BuildRiverCellRaster(int width, int height, IReadOnlyList<RiverSegment> rivers, IGridTopology? gridTopology = null)
    {
        gridTopology ??= new CylindricalXTopology(width, height);
        var riverCells = new byte[width * height];
        foreach (var river in rivers)
        {
            foreach (var cell in river.Cells)
            {
                if (!gridTopology.TryResolve(new GridPoint(0, cell.Y), cell.X, 0, out var resolved))
                    continue;

                riverCells[resolved.Y * width + resolved.X] = 1;
            }
        }

        return riverCells;
    }

    internal static HydrologyMap Create(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        byte[] riverCells,
        IReadOnlyList<RiverSegment> rivers,
        IReadOnlyList<RiverMouth> mouths,
        IReadOnlyList<LakeOutlet> outlets,
        IReadOnlyList<DrainageBasin> basins,
        AlluvialTransportResult? alluvialTransport = null) =>
        new(
            context.Width,
            context.Height,
            hydroSurface,
            flowDirections,
            accumulation,
            basinIds,
            riverCells,
            rivers,
            mouths,
            outlets,
            basins,
            alluvialTransport?.AlluvialDepositionIndex,
            alluvialTransport?.PreciousOrogenicPlacerIndex,
            alluvialTransport?.GraniticPlacerIndex,
            alluvialTransport?.DurableHeavyMineralPlacerIndex);
}
