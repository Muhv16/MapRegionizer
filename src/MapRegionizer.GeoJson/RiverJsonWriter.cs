using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using NetTopologySuite.Geometries;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Serializes <see cref="HydrologyMap"/> rivers, tributaries, basins, river mouths/deltas, and optional diagnostic
/// rasters to JSON.
/// </summary>
public static class RiverJsonWriter
{
    private const double GeometryEpsilon = 0.000001;
    private const double TouchTolerance = 0.15;

    /// <summary>Serializes a <see cref="HydrologyMap"/> in canonical map coordinates to JSON.</summary>
    public static string Write(HydrologyMap hydrology, RiverJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(hydrology);
        options ??= new RiverJsonExportOptions();
        return JsonSerializer.Serialize(ToDto(hydrology, options), CreateSerializerOptions(options));
    }

    /// <summary>Serializes <see cref="GeneratedMap.Hydrology"/> in canonical map coordinates to JSON.</summary>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="GeneratedMap.Hydrology"/> is <see langword="null"/>.</exception>
    public static string Write(GeneratedMap map, RiverJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Hydrology is null)
            throw new InvalidOperationException("The map does not contain hydrology data.");

        return Write(map.Hydrology, options);
    }

    /// <summary>Writes river geometry in an explicit output coordinate system.</summary>
    public static string Write(GeneratedMap map, MapOutputOptions outputOptions, RiverJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(outputOptions);
        if (map.Hydrology is null)
            throw new InvalidOperationException("The map does not contain hydrology data.");

        outputOptions.Validate();
        var reference = map.SpatialReference ?? CreateLegacyReference(map);
        var transformer = new MapCoordinateTransformer(reference, outputOptions);
        var exportOptions = options ?? new RiverJsonExportOptions();
        var root = JsonNode.Parse(JsonSerializer.Serialize(ToDto(map.Hydrology, exportOptions, transformer), CreateSerializerOptions(exportOptions)))?.AsObject()
            ?? throw new InvalidOperationException("Unable to build river output document.");
        root["spatialReference"] = JsonSerializer.SerializeToNode(new
        {
            gridWidth = reference.GridWidth,
            gridHeight = reference.GridHeight,
            unitsPerCell = reference.UnitsPerCell,
            worldModel = new
            {
                kind = reference.WorldModel.Kind.ToString(),
                planetRadius = reference.WorldModel.PlanetRadius,
                planetRadiusUnit = reference.WorldModel.PlanetRadiusUnit.ToString()
            },
            coverage = new
            {
                kind = reference.Coverage.Kind.ToString(),
                southLatitude = reference.Coverage.SouthLatitude,
                northLatitude = reference.Coverage.NorthLatitude,
                longitudeStart = reference.Longitude.StartLongitudeDegrees,
                longitudeSpan = reference.Longitude.SpanDegrees,
                longitudeEnd = reference.Longitude.EndLongitudeDegrees,
                crossesAntimeridian = reference.Longitude.CrossesAntimeridian
            },
            gridMapping = reference.GridMapping.ToString(),
            topology = reference.Topology.ToString(),
            canonicalCoordinates = reference.CanonicalCoordinates.ToString(),
            preserveProjectedCellAspectRatio = reference.PreserveProjectedCellAspectRatio,
            legacyCompatibility = reference.LegacyCompatibility.ToString(),
            outputCoordinates = outputOptions.CoordinateSystem.ToString(),
            projection = ProjectionName(outputOptions),
            latitudeOverflowPolicy = outputOptions.LatitudeOverflowPolicy.ToString(),
            antimeridianPolicy = outputOptions.AntimeridianPolicy.ToString(),
            effectiveAntimeridianPolicy = EffectiveAntimeridianPolicy(outputOptions).ToString(),
            adaptiveDensification = outputOptions.EnableAdaptiveDensification,
            projectionErrorTolerance = outputOptions.ProjectionErrorTolerance,
            maxDensificationDepth = outputOptions.MaxDensificationDepth,
            minDensificationSegmentLength = outputOptions.MinDensificationSegmentLength
        });
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = exportOptions.WriteIndented });
    }

    /// <summary>Writes a serialized <see cref="HydrologyMap"/> JSON payload to <paramref name="filePath"/>.</summary>
    public static void WriteToFile(HydrologyMap hydrology, string filePath, RiverJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(hydrology, options));

    /// <summary>Writes the serialized <see cref="GeneratedMap.Hydrology"/> JSON payload to <paramref name="filePath"/>.</summary>
    public static void WriteToFile(GeneratedMap map, string filePath, RiverJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(map, options));

    /// <summary>Writes <see cref="GeneratedMap.Hydrology"/> transformed into <paramref name="outputOptions"/> coordinates to <paramref name="filePath"/>.</summary>
    public static void WriteToFile(GeneratedMap map, string filePath, MapOutputOptions outputOptions, RiverJsonExportOptions? options = null) =>
        File.WriteAllText(filePath, Write(map, outputOptions, options));

    private static JsonSerializerOptions CreateSerializerOptions(RiverJsonExportOptions options) =>
        new()
        {
            WriteIndented = options.WriteIndented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

    private static RiverMapDto ToDto(HydrologyMap hydrology, RiverJsonExportOptions options, MapCoordinateTransformer? transformer = null)
    {
        var rivers = hydrology.Rivers
            .OrderBy(r => r.Id)
            .Select(r => ToRiverDto(r, options, transformer))
            .ToList();
        var mouths = hydrology.Mouths
            .OrderBy(m => m.RiverId)
            .Select(m => new RiverMouthDto(
                m.RiverId,
                ToPoint(m.Cell),
                m.TargetKind,
                m.TargetId,
                m.TargetMaritimeZoneId?.Value,
                m.Kind,
                Math.Round(m.Discharge, 3)))
            .ToList();
        var outlets = hydrology.LakeOutlets
            .OrderBy(o => o.LakeId.Value)
            .Select(o => new LakeOutletDto(
                o.LakeId.Value,
                o.HasOutlet,
                o.OutletCell.HasValue ? ToPoint(o.OutletCell.Value) : null,
                o.DownstreamCell.HasValue ? ToPoint(o.DownstreamCell.Value) : null,
                Math.Round(o.SpillElevationMeters, 2),
                Math.Round(o.BreachCost, 3),
                Math.Round(o.OutletScore, 6)))
            .ToList();
        var basins = hydrology.Basins
            .OrderBy(b => b.Id)
            .Select(b => new DrainageBasinDto(
                b.Id,
                b.TargetKind,
                b.TargetId,
                b.TargetMaritimeZoneId?.Value,
                ToPoint(b.TerminalCell),
                b.CellCount,
                Math.Round(b.AreaKm2, 2),
                Math.Round(b.TotalRunoff, 3)))
            .ToList();

        var quality = BuildQuality(hydrology, options);
        var outletLakeIds = hydrology.LakeOutlets.Where(o => o.HasOutlet).Select(o => o.LakeId.Value).ToHashSet();
        var alluvialSummary = BuildAlluvialSummary(hydrology);
        var includeAlluvialRows = options.IncludeDiagnosticRasters && hydrology.HasAlluvialTransportRasters;

        return new RiverMapDto(
            hydrology.Width,
            hydrology.Height,
            new RiverSummaryDto(
                rivers.Count,
                hydrology.Rivers.Count(r => r.IsMajor || IsMajorRiver(r, options, DynamicShortRiverLimit(hydrology))),
                basins.Count(b => b.TargetKind == DrainageTargetKind.EndorheicDryBasin),
                rivers.Count(r => r.TargetKind == DrainageTargetKind.Ocean),
                rivers.Count(r => r.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea),
                rivers.Count(r => r.Kind == RiverKind.Endorheic),
                rivers.Count(r => r.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea),
                rivers.Count(r => r.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea &&
                                  (!r.TargetId.HasValue || !outletLakeIds.Contains(r.TargetId.Value))),
                rivers.Count(r => r.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea &&
                                  r.TargetId.HasValue && outletLakeIds.Contains(r.TargetId.Value)),
                rivers.Count(r => r.TargetKind == DrainageTargetKind.EndorheicDryBasin),
                mouths.Count(m => m.Kind is RiverMouthKind.Delta or RiverMouthKind.MarshDelta or RiverMouthKind.InlandDelta),
                Math.Round(rivers.Count == 0 ? 0 : rivers.Average(r => r.LengthCells), 2),
                Math.Round(rivers.Count == 0 ? 0 : rivers.Max(r => r.LengthCells), 2),
                outlets.Count(o => o.HasOutlet),
                outlets.Count(o => !o.HasOutlet),
                alluvialSummary.MaxAlluvialDeposition,
                alluvialSummary.ActiveAlluvialCellCount,
                alluvialSummary.MaxPreciousOrogenicPlacer,
                alluvialSummary.MaxGraniticPlacer,
                alluvialSummary.MaxDurableHeavyMineralPlacer,
                alluvialSummary.HighPlacerCellCount),
            quality,
            rivers,
            mouths,
            outlets,
            basins,
            options.IncludeDiagnosticRasters ? EncodeRows(hydrology, hydrology.GetHydroSurface, 1) : null,
            options.IncludeDiagnosticRasters ? EncodeRows(hydrology, hydrology.GetFlowAccumulation, 1) : null,
            options.IncludeDiagnosticRasters ? EncodeIntRows(hydrology, hydrology.GetDrainageBasinId) : null,
            includeAlluvialRows ? EncodeUnitRows(hydrology, hydrology.GetAlluvialDeposition, 1000) : null,
            includeAlluvialRows ? EncodeUnitRows(hydrology, hydrology.GetPreciousOrogenicPlacer, 1000) : null,
            includeAlluvialRows ? EncodeUnitRows(hydrology, hydrology.GetGraniticPlacer, 1000) : null,
            includeAlluvialRows ? EncodeUnitRows(hydrology, hydrology.GetDurableHeavyMineralPlacer, 1000) : null);
    }

    private static RiverDto ToRiverDto(RiverSegment river, RiverJsonExportOptions options, MapCoordinateTransformer? transformer = null)
    {
        var outputPolyline = ToOutputPolyline(river, transformer);
        return new RiverDto(
            river.Id,
            river.Kind,
            river.MouthKind,
            river.LandComponentId,
            river.TargetKind,
            river.TargetId,
            river.TargetMaritimeZoneId?.Value,
            river.SourceLakeId?.Value,
            ToPoint(river.Source),
            ToPoint(river.Mouth),
            ToPoint(river.DrainageTerminal),
            Math.Round(river.SourceElevationMeters, 2),
            Math.Round(river.MouthElevationMeters, 2),
            Math.Round(river.EstimatedWidthMeters, 2),
            Math.Round(river.EstimatedDepthMeters, 2),
            Math.Round(river.CatchmentAreaKm2, 2),
            river.CatchmentCellCount,
            Math.Round(river.Discharge, 3),
            Math.Round(river.LengthCells, 2),
            Math.Round(river.MeanSlope, 5),
            river.Order,
            river.IsMajor,
            Math.Round(river.VisibleRank, 4),
            river.ParentRiverId,
            river.TributarySide,
            river.TributaryIds is { Count: > 0 } ? river.TributaryIds : null,
            river.Cells.Count,
            options.IncludeCellPaths ? river.Cells.Select(ToPoint).ToList() : null,
            outputPolyline.Points,
            outputPolyline.Parts);
    }

    private static (IReadOnlyList<MapPointDto> Points, IReadOnlyList<IReadOnlyList<MapPointDto>>? Parts) ToOutputPolyline(
        RiverSegment river,
        MapCoordinateTransformer? transformer)
    {
        if (transformer is null)
            return (river.Polyline.Select(ToPoint).ToList(), null);

        var unitsPerCell = transformer.Reference.UnitsPerCell;
        var source = new GeometryFactory().CreateLineString(
            river.Polyline.Select(point => new Coordinate(point.X * unitsPerCell, point.Y * unitsPerCell)).ToArray());
        var transformed = transformer.Transform(source);
        var lines = new List<LineString>();
        AddOutputLines(transformed, lines);
        var parts = lines
            .Where(line => line.NumPoints >= 2)
            .Select(line => (IReadOnlyList<MapPointDto>)line.Coordinates.Select(coordinate => ToPoint(new MapPoint(coordinate.X, coordinate.Y))).ToList())
            .ToList();
        if (parts.Count == 0)
            return ([], null);
        return (parts[0], parts.Count == 1 ? null : parts);
    }

    private static void AddOutputLines(Geometry geometry, ICollection<LineString> destination)
    {
        switch (geometry)
        {
            case LineString line:
                destination.Add(line);
                break;
            case GeometryCollection collection:
                foreach (var child in collection.Geometries)
                    AddOutputLines(child, destination);
                break;
        }
    }

    private static IReadOnlyList<string> EncodeRows(HydrologyMap hydrology, Func<int, int, double> readValue, int binSize)
    {
        var rows = new string[hydrology.Height];
        var sb = new StringBuilder();
        for (var y = 0; y < hydrology.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = Code(readValue(0, y), binSize);
            for (var x = 1; x < hydrology.Width; x++)
            {
                var value = Code(readValue(x, y), binSize);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, hydrology.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static IReadOnlyList<string> EncodeIntRows(HydrologyMap hydrology, Func<int, int, int> readValue)
    {
        var rows = new string[hydrology.Height];
        var sb = new StringBuilder();
        for (var y = 0; y < hydrology.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = readValue(0, y).ToString(CultureInfo.InvariantCulture);
            for (var x = 1; x < hydrology.Width; x++)
            {
                var value = readValue(x, y).ToString(CultureInfo.InvariantCulture);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, hydrology.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static void AppendRun(StringBuilder sb, string value, int length)
    {
        if (sb.Length > 0)
            sb.Append(',');

        sb.Append(value).Append('x').Append(length);
    }

    private static IReadOnlyList<string> EncodeUnitRows(HydrologyMap hydrology, Func<int, int, double> readValue, int multiplier)
    {
        var rows = new string[hydrology.Height];
        var sb = new StringBuilder();
        for (var y = 0; y < hydrology.Height; y++)
        {
            sb.Clear();
            var runStart = 0;
            var current = UnitCode(readValue(0, y), multiplier);
            for (var x = 1; x < hydrology.Width; x++)
            {
                var value = UnitCode(readValue(x, y), multiplier);
                if (value == current)
                    continue;

                AppendRun(sb, current, x - runStart);
                current = value;
                runStart = x;
            }

            AppendRun(sb, current, hydrology.Width - runStart);
            rows[y] = sb.ToString();
        }

        return rows;
    }

    private static AlluvialSummary BuildAlluvialSummary(HydrologyMap hydrology)
    {
        if (!hydrology.HasAlluvialTransportRasters)
            return default;

        var alluvialSpan = hydrology.AlluvialDepositionSpan;
        var preciousSpan = hydrology.PreciousOrogenicPlacerSpan;
        var graniticSpan = hydrology.GraniticPlacerSpan;
        var durableSpan = hydrology.DurableHeavyMineralPlacerSpan;
        var length = hydrology.Width * hydrology.Height;

        var maxAlluvial = 0.0;
        var activeAlluvialCells = 0;
        var maxPrecious = 0.0;
        var maxGranitic = 0.0;
        var maxDurable = 0.0;
        var highPlacerCells = 0;

        for (var i = 0; i < length; i++)
        {
            var a = i < alluvialSpan.Length ? alluvialSpan[i] : 0.0;
            var p = i < preciousSpan.Length ? preciousSpan[i] : 0.0;
            var g = i < graniticSpan.Length ? graniticSpan[i] : 0.0;
            var d = i < durableSpan.Length ? durableSpan[i] : 0.0;

            if (a > maxAlluvial) maxAlluvial = a;
            if (a >= 0.15) activeAlluvialCells++;
            if (p > maxPrecious) maxPrecious = p;
            if (g > maxGranitic) maxGranitic = g;
            if (d > maxDurable) maxDurable = d;
            if (p >= 0.25 || g >= 0.25 || d >= 0.25)
                highPlacerCells++;
        }

        return new AlluvialSummary(
            Math.Round(maxAlluvial, 3),
            activeAlluvialCells,
            Math.Round(maxPrecious, 3),
            Math.Round(maxGranitic, 3),
            Math.Round(maxDurable, 3),
            highPlacerCells);
    }

    private static string UnitCode(double value, int multiplier)
    {
        var bin = (int)Math.Round(Math.Clamp(value, 0.0, 1.0) * multiplier);
        return bin.ToString(CultureInfo.InvariantCulture);
    }

    private static string Code(double value, int binSize)
    {
        var bin = (int)Math.Round(value / Math.Max(1, binSize));
        return bin.ToString(CultureInfo.InvariantCulture);
    }

    private static PointDto ToPoint(GridPoint point) => new(point.X, point.Y);

    private static MapPointDto ToPoint(MapPoint point) => new(Math.Round(point.X, 3), Math.Round(point.Y, 3));

    private static string ProjectionName(MapOutputOptions options) =>
        options.CoordinateSystem is OutputCoordinateSystem.WebMercator or OutputCoordinateSystem.WebMercator3857
            ? nameof(OutputCoordinateSystem.WebMercator3857)
            : options.CoordinateSystem.ToString();

    private static AntimeridianOutputPolicy EffectiveAntimeridianPolicy(MapOutputOptions options) =>
        options.AntimeridianPolicy == AntimeridianOutputPolicy.Auto
            ? options.CoordinateSystem is OutputCoordinateSystem.WebMercator or OutputCoordinateSystem.WebMercator3857
                ? AntimeridianOutputPolicy.Split
                : AntimeridianOutputPolicy.Unwrap
            : options.AntimeridianPolicy;

    private static MapSpatialReference CreateLegacyReference(GeneratedMap map)
    {
        var width = map.Hydrology?.Width ?? map.Elevation?.Width ??
            (int)Math.Round(map.Bounds.Width / map.Bounds.UnitsPerCell);
        var height = map.Hydrology?.Height ?? map.Elevation?.Height ??
            (int)Math.Round(map.Bounds.Height / map.Bounds.UnitsPerCell);
        return new MapSpatialReference
        {
            GridWidth = Math.Max(1, width),
            GridHeight = Math.Max(1, height),
            UnitsPerCell = map.Bounds.UnitsPerCell,
            WorldModel = WorldModelDescriptor.Spherical(),
            Coverage = MapCoverage.Global(),
            GridMapping = GridMappingKind.Equirectangular,
            Topology = GridTopologyKind.CylindricalX
        };
    }

    private sealed record RiverMapDto(
        int Width,
        int Height,
        RiverSummaryDto Summary,
        RiverQualityDto Quality,
        IReadOnlyList<RiverDto> Rivers,
        IReadOnlyList<RiverMouthDto> Mouths,
        IReadOnlyList<LakeOutletDto> LakeOutlets,
        IReadOnlyList<DrainageBasinDto> Basins,
        IReadOnlyList<string>? HydroSurfaceRows,
        IReadOnlyList<string>? FlowAccumulationRows,
        IReadOnlyList<string>? DrainageBasinRows,
        IReadOnlyList<string>? AlluvialDepositionRows = null,
        IReadOnlyList<string>? PreciousOrogenicPlacerRows = null,
        IReadOnlyList<string>? GraniticPlacerRows = null,
        IReadOnlyList<string>? DurableHeavyMineralPlacerRows = null);

    private sealed record RiverSummaryDto(
        int RiverCount,
        int MajorRiverCount,
        int EndorheicBasinCount,
        int OceanRiverCount,
        int LakeRiverCount,
        int EndorheicRiverCount,
        int LakeInflowRiverCount,
        int ClosedLakeRiverCount,
        int OpenLakeRiverCount,
        int DryBasinRiverCount,
        int DeltaCount,
        double MeanLengthCells,
        double MaxLengthCells,
        int LakeOutletCount,
        int EndorheicLakeCount,
        double? MaxAlluvialDeposition = null,
        int? ActiveAlluvialCellCount = null,
        double? MaxPreciousOrogenicPlacer = null,
        double? MaxGraniticPlacer = null,
        double? MaxDurableHeavyMineralPlacer = null,
        int? HighPlacerCellCount = null);

    private readonly record struct AlluvialSummary(
        double? MaxAlluvialDeposition,
        int? ActiveAlluvialCellCount,
        double? MaxPreciousOrogenicPlacer,
        double? MaxGraniticPlacer,
        double? MaxDurableHeavyMineralPlacer,
        int? HighPlacerCellCount);

    private static RiverQualityDto BuildQuality(HydrologyMap hydrology, RiverJsonExportOptions options)
    {
        var shortLimit = DynamicShortRiverLimit(hydrology);
        var confluenceCount = hydrology.Rivers.Count(r => r.ParentRiverId.HasValue);
        var (parentCycles, invalidParentLinks, asymmetricTributaryLinks) = InspectHierarchyIntegrity(hydrology.Rivers);
        var majorCount = hydrology.Rivers.Count(r => r.IsMajor || IsMajorRiver(r, options, shortLimit));
        var straightRuns = hydrology.Rivers.SelectMany(r => DetectStraightRuns(r.Cells, 6)).ToList();
        var zigZagRuns = hydrology.Rivers.Select(r => MaxAlternatingZigZagRun(r.Cells)).ToList();
        var curvature = hydrology.Rivers.Select(r => MeanCurvature(r.Cells)).ToList();
        var sharpTurns = hydrology.Rivers.Sum(r => CountTurns(r.Cells, minimumDelta: 3));
        var backtrackTurns = hydrology.Rivers.Sum(r => CountTurns(r.Cells, minimumDelta: 4));
        var expectedEndorheic = hydrology.Rivers.Count(r => r.Kind == RiverKind.Endorheic);
        var crossingRiverEdges = CountCrossingRiverEdges(hydrology);
        var polylineCrossings = CountPolylineCrossings(hydrology.Rivers, hydrology.Width);
        var duplicateRiverCells = hydrology.Rivers.Sum(r => CountDuplicateCells(r.Cells));
        var selfCrossingRivers = hydrology.Rivers.Count(r => CountDuplicateCells(r.Cells) > 0 || HasCellSelfCrossing(r.Cells, hydrology.Width));
        var selfCrossingPolylines = hydrology.Rivers.Count(r => HasPolylineSelfCrossing(r.Polyline, hydrology.Width));
        var detached = hydrology.Rivers.Count(r =>
            r.TargetKind != DrainageTargetKind.Ocean &&
            r.TargetKind != DrainageTargetKind.Lake &&
            r.TargetKind != DrainageTargetKind.InlandSea &&
            r.TargetKind != DrainageTargetKind.EndorheicDryBasin);

        return new RiverQualityDto(
            straightRuns.Count,
            straightRuns.Count == 0 ? 0 : straightRuns.Max(),
            hydrology.Rivers.Count(r => r.Cells.Count <= shortLimit),
            detached,
            confluenceCount,
            Math.Round(majorCount == 0 ? 0.0 : confluenceCount / (double)majorCount, 3),
            expectedEndorheic,
            zigZagRuns.Count == 0 ? 0 : zigZagRuns.Max(),
            Math.Round(curvature.Count == 0 ? 0.0 : curvature.Average(), 4),
            sharpTurns,
            backtrackTurns,
            crossingRiverEdges,
            polylineCrossings,
            selfCrossingRivers,
            selfCrossingPolylines,
            duplicateRiverCells,
            parentCycles,
            invalidParentLinks,
            asymmetricTributaryLinks);
    }

    private static (int CycleCount, int InvalidParentLinks, int AsymmetricLinks) InspectHierarchyIntegrity(IReadOnlyList<RiverSegment> rivers)
    {
        var byId = rivers.ToDictionary(r => r.Id);
        var invalidLinks = 0;
        var asymmetricLinks = 0;
        var cycleNodes = new HashSet<int>();

        foreach (var river in rivers)
        {
            if (river.ParentRiverId.HasValue)
            {
                var parentId = river.ParentRiverId.Value;
                if (parentId == river.Id || !byId.TryGetValue(parentId, out var parent))
                {
                    invalidLinks++;
                }
                else
                {
                    if (parent.TributaryIds is null || !parent.TributaryIds.Contains(river.Id))
                        asymmetricLinks++;
                    if (river.MouthKind.HasValue || !river.TributarySide.HasValue)
                        invalidLinks++;
                }
            }

            if (river.TributaryIds is not null)
            {
                foreach (var childId in river.TributaryIds)
                {
                    if (!byId.TryGetValue(childId, out var child) || child.ParentRiverId != river.Id)
                        asymmetricLinks++;
                }
            }

            var seen = new HashSet<int> { river.Id };
            var current = river.ParentRiverId;
            while (current.HasValue && byId.TryGetValue(current.Value, out var ancestor))
            {
                if (!seen.Add(current.Value))
                {
                    cycleNodes.Add(river.Id);
                    break;
                }

                current = ancestor.ParentRiverId;
            }
        }

        return (cycleNodes.Count, invalidLinks, asymmetricLinks);
    }

    private static bool IsMajorRiver(RiverSegment river, RiverJsonExportOptions options, int shortLimit) =>
        river.Discharge >= options.MajorRiverDischargeThreshold &&
        river.Cells.Count > shortLimit &&
        !(river.MeanSlope > 16.0 && river.Discharge < options.MajorRiverDischargeThreshold * 1.35);

    private static int CountCrossingRiverEdges(HydrologyMap hydrology)
    {
        var edges = BuildCanonicalRiverEdges(hydrology.Rivers, hydrology.Width);
        var count = 0;
        for (var y = 0; y < hydrology.Height - 1; y++)
        {
            for (var x = 0; x < hydrology.Width; x++)
            {
                var eastX = WrapX(x + 1, hydrology.Width);
                var a = y * hydrology.Width + x;
                var b = y * hydrology.Width + eastX;
                var c = (y + 1) * hydrology.Width + x;
                var d = (y + 1) * hydrology.Width + eastX;
                if (edges.Contains(EdgeKey(a, d)) && edges.Contains(EdgeKey(b, c)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static HashSet<long> BuildCanonicalRiverEdges(IReadOnlyList<RiverSegment> rivers, int width)
    {
        var edges = new HashSet<long>();
        foreach (var river in rivers)
        {
            for (var i = 0; i < river.Cells.Count - 1; i++)
            {
                var first = river.Cells[i].Y * width + WrapX(river.Cells[i].X, width);
                var second = river.Cells[i + 1].Y * width + WrapX(river.Cells[i + 1].X, width);
                edges.Add(EdgeKey(first, second));
            }
        }

        return edges;
    }

    private static long EdgeKey(int first, int second)
    {
        if (first > second)
            (first, second) = (second, first);

        return ((long)first << 32) | (uint)second;
    }

    private static int CountPolylineCrossings(IReadOnlyList<RiverSegment> rivers, int width)
    {
        var segments = rivers.SelectMany(r => BuildPolylineSegments(r, width)).ToList();
        var count = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var first = segments[i];
            for (var j = i + 1; j < segments.Count; j++)
            {
                var second = segments[j];
                if (first.River.Id == second.River.Id)
                    continue;
                if (!BoundingBoxesOverlap(first, second) || !TryFindContact(first, second, out var point))
                    continue;
                if (IsAllowedConfluenceTouch(point, first.River, second.River, width))
                    continue;
                if (CrossingAngleDegrees(first, second) < 35.0 && !IsParentChild(first.River, second.River))
                    continue;

                count++;
            }
        }

        return count;
    }

    private static int CountDuplicateCells(IReadOnlyList<GridPoint> cells) =>
        cells.GroupBy(c => c).Sum(g => Math.Max(0, g.Count() - 1));

    private static bool HasCellSelfCrossing(IReadOnlyList<GridPoint> cells, int width)
    {
        for (var i = 0; i < cells.Count - 1; i++)
        {
            var first = CellCenterSegment(cells[i], cells[i + 1], width);
            if (!first.HasValue)
                continue;

            for (var j = i + 2; j < cells.Count - 1; j++)
            {
                var second = CellCenterSegment(cells[j], cells[j + 1], width);
                if (!second.HasValue)
                    continue;
                if (SegmentsIntersect(first.Value.A, first.Value.B, second.Value.A, second.Value.B, 0.000001))
                    return true;
            }
        }

        return false;
    }

    private static bool HasPolylineSelfCrossing(IReadOnlyList<MapPoint> polyline, int width)
    {
        for (var i = 0; i < polyline.Count - 1; i++)
        {
            if (Math.Abs(polyline[i + 1].X - polyline[i].X) > width / 2.0)
                continue;

            for (var j = i + 2; j < polyline.Count - 1; j++)
            {
                if (Math.Abs(polyline[j + 1].X - polyline[j].X) > width / 2.0)
                    continue;
                if (SegmentsIntersect(polyline[i], polyline[i + 1], polyline[j], polyline[j + 1], 0.000001))
                    return true;
            }
        }

        return false;
    }

    private static (MapPoint A, MapPoint B)? CellCenterSegment(GridPoint a, GridPoint b, int width)
    {
        if (Math.Abs(WrappedDeltaX(b.X - a.X, width)) > 1)
            return null;

        return (new MapPoint(a.X + 0.5, a.Y + 0.5), new MapPoint(b.X + 0.5, b.Y + 0.5));
    }

    private static IEnumerable<RiverPolylineSegment> BuildPolylineSegments(RiverSegment river, int width)
    {
        for (var i = 0; i < river.Polyline.Count - 1; i++)
        {
            var a = river.Polyline[i];
            var b = river.Polyline[i + 1];
            if (Math.Abs(b.X - a.X) > width / 2.0)
                continue;
            var length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            if (length > 0.001)
                yield return new RiverPolylineSegment(river, a, b, length);
        }
    }

    private static bool BoundingBoxesOverlap(RiverPolylineSegment first, RiverPolylineSegment second) =>
        Math.Max(Math.Min(first.A.X, first.B.X), Math.Min(second.A.X, second.B.X)) <= Math.Min(Math.Max(first.A.X, first.B.X), Math.Max(second.A.X, second.B.X)) + TouchTolerance &&
        Math.Max(Math.Min(first.A.Y, first.B.Y), Math.Min(second.A.Y, second.B.Y)) <= Math.Min(Math.Max(first.A.Y, first.B.Y), Math.Max(second.A.Y, second.B.Y)) + TouchTolerance;

    private static bool TryFindContact(RiverPolylineSegment first, RiverPolylineSegment second, out MapPoint point)
    {
        var x1 = first.A.X;
        var y1 = first.A.Y;
        var x2 = first.B.X;
        var y2 = first.B.Y;
        var x3 = second.A.X;
        var y3 = second.A.Y;
        var x4 = second.B.X;
        var y4 = second.B.Y;
        var denominator = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        if (Math.Abs(denominator) > GeometryEpsilon)
        {
            var px = ((x1 * y2 - y1 * x2) * (x3 - x4) - (x1 - x2) * (x3 * y4 - y3 * x4)) / denominator;
            var py = ((x1 * y2 - y1 * x2) * (y3 - y4) - (y1 - y2) * (x3 * y4 - y3 * x4)) / denominator;
            var firstT = SegmentParameter(first.A, first.B, px, py);
            var secondT = SegmentParameter(second.A, second.B, px, py);
            if (firstT < -GeometryEpsilon || firstT > 1.0 + GeometryEpsilon ||
                secondT < -GeometryEpsilon || secondT > 1.0 + GeometryEpsilon)
            {
                point = default;
                return false;
            }

            point = new MapPoint(px, py);
            return true;
        }

        foreach (var candidate in new[] { first.A, first.B })
        {
            if (DistanceToSegment(candidate, second.A, second.B) <= TouchTolerance)
            {
                point = candidate;
                return true;
            }
        }

        foreach (var candidate in new[] { second.A, second.B })
        {
            if (DistanceToSegment(candidate, first.A, first.B) <= TouchTolerance)
            {
                point = candidate;
                return true;
            }
        }

        point = default;
        return false;
    }

    private static bool SegmentsIntersect(MapPoint a, MapPoint b, MapPoint c, MapPoint d, double tolerance)
    {
        if (Math.Max(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) > Math.Min(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) + tolerance ||
            Math.Max(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) > Math.Min(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) + tolerance)
        {
            return false;
        }

        var denominator = (a.X - b.X) * (c.Y - d.Y) - (a.Y - b.Y) * (c.X - d.X);
        if (Math.Abs(denominator) > GeometryEpsilon)
        {
            var px = ((a.X * b.Y - a.Y * b.X) * (c.X - d.X) - (a.X - b.X) * (c.X * d.Y - c.Y * d.X)) / denominator;
            var py = ((a.X * b.Y - a.Y * b.X) * (c.Y - d.Y) - (a.Y - b.Y) * (c.X * d.Y - c.Y * d.X)) / denominator;
            return SegmentParameter(a, b, px, py) >= -GeometryEpsilon &&
                   SegmentParameter(a, b, px, py) <= 1.0 + GeometryEpsilon &&
                   SegmentParameter(c, d, px, py) >= -GeometryEpsilon &&
                   SegmentParameter(c, d, px, py) <= 1.0 + GeometryEpsilon;
        }

        return DistanceToSegment(a, c, d) <= tolerance ||
               DistanceToSegment(b, c, d) <= tolerance ||
               DistanceToSegment(c, a, b) <= tolerance ||
               DistanceToSegment(d, a, b) <= tolerance;
    }

    private static double SegmentParameter(MapPoint a, MapPoint b, double x, double y) =>
        Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y)
            ? (x - a.X) / (b.X - a.X)
            : (y - a.Y) / (b.Y - a.Y);

    private static double CrossingAngleDegrees(RiverPolylineSegment first, RiverPolylineSegment second)
    {
        var ax = first.B.X - first.A.X;
        var ay = first.B.Y - first.A.Y;
        var bx = second.B.X - second.A.X;
        var by = second.B.Y - second.A.Y;
        var cosine = Math.Abs(ax * bx + ay * by) / Math.Max(0.000001, first.Length * second.Length);
        return Math.Acos(Math.Clamp(cosine, -1.0, 1.0)) * 180.0 / Math.PI;
    }

    private static bool IsAllowedConfluenceTouch(MapPoint point, RiverSegment first, RiverSegment second, int width)
    {
        var firstIsChild = first.ParentRiverId == second.Id;
        var secondIsChild = second.ParentRiverId == first.Id;
        if (firstIsChild || secondIsChild)
        {
            var child = firstIsChild ? first : second;
            return Distance(child.Polyline[^1], point) <= TouchTolerance;
        }

        return Distance(first.Polyline[^1], point) <= TouchTolerance && second.Cells.Any(c => DistanceToPoint(c, point, width) <= 1.05) ||
               Distance(second.Polyline[^1], point) <= TouchTolerance && first.Cells.Any(c => DistanceToPoint(c, point, width) <= 1.05);
    }

    private static bool IsParentChild(RiverSegment first, RiverSegment second) =>
        first.ParentRiverId == second.Id || second.ParentRiverId == first.Id;

    private static double DistanceToSegment(MapPoint point, MapPoint start, MapPoint end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared <= GeometryEpsilon)
            return Distance(point, start);

        var t = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared, 0.0, 1.0);
        var projected = new MapPoint(start.X + dx * t, start.Y + dy * t);
        return Distance(point, projected);
    }

    private static double Distance(MapPoint first, MapPoint second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistanceToPoint(GridPoint cell, MapPoint point, int width)
    {
        var dx = WrappedDeltaX((cell.X + 0.5) - point.X, width);
        var dy = cell.Y + 0.5 - point.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static int DownstreamIndex(int index, int direction, int width, int height)
    {
        if (direction < 0 || direction >= 8 || width <= 0)
            return -1;

        var x = index % width;
        var y = index / width;
        var (dx, dy) = DirectionOffset(direction);
        var nextY = y + dy;
        if (nextY < 0 || nextY >= height)
            return -1;

        return nextY * width + WrapX(x + dx, width);
    }

    private static (int Dx, int Dy) DirectionOffset(int direction) => direction switch
    {
        0 => (1, 0),
        1 => (1, 1),
        2 => (0, 1),
        3 => (-1, 1),
        4 => (-1, 0),
        5 => (-1, -1),
        6 => (0, -1),
        7 => (1, -1),
        _ => (0, 0)
    };

    // Quality diagnostics retain the legacy cylindrical edge policy as an
    // export-only rule; generation routing uses MapSpatialContext topology.
    private static int WrapX(int x, int width) => (x % width + width) % width;

    private static double WrappedDeltaX(double dx, int width)
    {
        if (Math.Abs(dx) <= width / 2.0)
            return dx;

        return dx > 0 ? dx - width : dx + width;
    }

    private static int DynamicShortRiverLimit(HydrologyMap hydrology) =>
        Math.Clamp((int)Math.Round(Math.Sqrt(hydrology.Width * hydrology.Height) / 34.0), 5, 8);

    private static IEnumerable<int> DetectStraightRuns(IReadOnlyList<GridPoint> cells, int minRun)
    {
        if (cells.Count < minRun + 1)
            yield break;

        var direction = Direction(cells[0], cells[1], int.MaxValue / 4);
        var length = 1;
        for (var i = 1; i < cells.Count - 1; i++)
        {
            var nextDirection = Direction(cells[i], cells[i + 1], int.MaxValue / 4);
            if (nextDirection == direction)
            {
                length++;
                continue;
            }

            if (direction >= 0 && length >= minRun)
                yield return length;
            direction = nextDirection;
            length = 1;
        }

        if (direction >= 0 && length >= minRun)
            yield return length;
    }

    private static int MaxAlternatingZigZagRun(IReadOnlyList<GridPoint> cells)
    {
        if (cells.Count < 5)
            return 0;

        var best = 0;
        var run = 0;
        var previousA = -1;
        var previousB = -1;
        for (var i = 0; i < cells.Count - 1; i++)
        {
            var direction = Direction(cells[i], cells[i + 1], int.MaxValue / 4);
            if (i >= 2 && direction == previousA && previousA != previousB)
                run++;
            else
                run = 0;

            best = Math.Max(best, run + 2);
            previousA = previousB;
            previousB = direction;
        }

        return best < 4 ? 0 : best;
    }

    private static double MeanCurvature(IReadOnlyList<GridPoint> cells)
    {
        if (cells.Count < 3)
            return 0.0;

        var total = 0.0;
        var count = 0;
        for (var i = 1; i < cells.Count - 1; i++)
        {
            var a = Direction(cells[i - 1], cells[i], int.MaxValue / 4);
            var b = Direction(cells[i], cells[i + 1], int.MaxValue / 4);
            if (a < 0 || b < 0)
                continue;

            var delta = Math.Abs(a - b);
            total += Math.Min(delta, 8 - delta) / 4.0;
            count++;
        }

        return count == 0 ? 0.0 : total / count;
    }

    private static int CountTurns(IReadOnlyList<GridPoint> cells, int minimumDelta)
    {
        var count = 0;
        for (var i = 1; i < cells.Count - 1; i++)
        {
            var a = Direction(cells[i - 1], cells[i], int.MaxValue / 4);
            var b = Direction(cells[i], cells[i + 1], int.MaxValue / 4);
            if (a < 0 || b < 0)
                continue;

            var delta = Math.Abs(a - b);
            if (Math.Min(delta, 8 - delta) >= minimumDelta)
                count++;
        }

        return count;
    }

    private static int Direction(GridPoint from, GridPoint to, int width)
    {
        var dx = to.X - from.X;
        if (Math.Abs(dx) > width / 2.0)
            dx = dx > 0 ? dx - width : dx + width;
        var dy = to.Y - from.Y;
        if (dx == 0 && dy == 0)
            return -1;
        return (Math.Sign(dx), Math.Sign(dy)) switch
        {
            (1, 0) => 0,
            (1, 1) => 1,
            (0, 1) => 2,
            (-1, 1) => 3,
            (-1, 0) => 4,
            (-1, -1) => 5,
            (0, -1) => 6,
            (1, -1) => 7,
            _ => -1
        };
    }

    private sealed record RiverQualityDto(
        int StraightRunCount,
        int MaxStraightRunCells,
        int ShortRiverCount,
        int DetachedRiverCount,
        int ConfluenceCount,
        double MeanTributariesPerMajorRiver,
        int EndorheicRiverCountExpected,
        int MaxAlternatingZigZagRunCells,
        double MeanCurvature,
        int SharpTurnCount,
        int BacktrackLikeTurnCount,
        int CrossingRiverEdgeCount,
        int PolylineCrossingCount,
        int SelfCrossingRiverCount,
        int SelfCrossingPolylineCount,
        int DuplicateRiverCellCount,
        int ParentRiverCycleCount,
        int InvalidParentLinkCount,
        int AsymmetricTributaryLinkCount);

    private sealed record RiverDto(
        int Id,
        RiverKind Kind,
        RiverMouthKind? MouthKind,
        int? LandComponentId,
        DrainageTargetKind TargetKind,
        int? TargetId,
        int? TargetMaritimeZoneId,
        int? SourceLakeId,
        PointDto Source,
        PointDto Mouth,
        PointDto DrainageTerminal,
        double SourceElevationMeters,
        double MouthElevationMeters,
        double EstimatedWidthMeters,
        double EstimatedDepthMeters,
        double CatchmentAreaKm2,
        int CatchmentCellCount,
        double Discharge,
        double LengthCells,
        double MeanSlope,
        int Order,
        bool IsMajor,
        double VisibleRank,
        int? ParentRiverId,
        RiverTributarySide? TributarySide,
        IReadOnlyList<int>? TributaryIds,
        int CellCount,
        IReadOnlyList<PointDto>? Cells,
        IReadOnlyList<MapPointDto> Polyline,
        IReadOnlyList<IReadOnlyList<MapPointDto>>? PolylineParts);

    private sealed record RiverMouthDto(
        int RiverId,
        PointDto Cell,
        DrainageTargetKind TargetKind,
        int? TargetId,
        int? TargetMaritimeZoneId,
        RiverMouthKind Kind,
        double Discharge);

    private sealed record LakeOutletDto(
        int LakeId,
        bool HasOutlet,
        PointDto? OutletCell,
        PointDto? DownstreamCell,
        double SpillElevationMeters,
        double BreachCost,
        double OutletScore);

    private sealed record DrainageBasinDto(
        int Id,
        DrainageTargetKind TargetKind,
        int? TargetId,
        int? TargetMaritimeZoneId,
        PointDto TerminalCell,
        int CellCount,
        double AreaKm2,
        double TotalRunoff);

    private sealed record PointDto(int X, int Y);

    private sealed record MapPointDto(double X, double Y);

    private sealed record RiverPolylineSegment(RiverSegment River, MapPoint A, MapPoint B, double Length);
}

/// <summary>
/// Options controlling <see cref="RiverJsonWriter"/> detail level and formatting.
/// </summary>
public sealed class RiverJsonExportOptions
{
    /// <summary>Whether to format the JSON output with indentation (default: <see langword="true"/>).</summary>
    public bool WriteIndented { get; init; } = true;
    /// <summary>Whether to include discrete grid-cell paths alongside smooth polylines (default: <see langword="true"/>).</summary>
    public bool IncludeCellPaths { get; init; } = true;
    /// <summary>Whether to include run-length-encoded diagnostic hydrology rasters (default: <see langword="false"/>).</summary>
    public bool IncludeDiagnosticRasters { get; init; }
    /// <summary>Discharge threshold used when summarizing major rivers (default: <c>220.0</c>).</summary>
    public double MajorRiverDischargeThreshold { get; init; } = 220.0;
}
