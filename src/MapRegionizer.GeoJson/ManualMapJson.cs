using System.Text.Json;
using System.Text.Json.Serialization;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.ManualAuthoring;
using MapRegionizer.Core.ManualAuthoring.Georeferencing;

namespace MapRegionizer.GeoJson;

/// <summary>
/// Versioned persistence adapter for incomplete manual-map projects. It is
/// intentionally separate from the RegionDraft GeoJSON lifecycle.
/// </summary>
public static class ManualMapJson
{
    /// <summary>Latest manual-map schema version (<c>"3.0"</c>), including spatial reference and georeferencing calibration data.</summary>
    public const string CurrentSchemaVersion = "3.0";
    /// <summary>Schema version (<c>"2.0"</c>) that introduced the canonical spatial reference descriptor.</summary>
    public const string SpatialReferenceSchemaVersion = "2.0";
    /// <summary>Legacy schema version (<c>"1.0"</c>) without a spatial reference descriptor.</summary>
    public const string LegacySchemaVersion = "1.0";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(), new MapSpatialReferenceJsonConverter() }
    };

    /// <summary>Serializes a <see cref="ManualMapDraft"/> using the legacy <see cref="LegacySchemaVersion"/> format without a spatial reference.</summary>
    public static string Write(ManualMapDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        // Preserve the original overload as an explicit legacy export. New
        // editor projects must use the overload that stores their geography.
        return JsonSerializer.Serialize(CreateDocument(draft, LegacySchemaVersion, null), SerializerOptions);
    }

    /// <summary>Serializes a <see cref="ManualMapDraft"/> and its <see cref="MapSpatialReference"/> using <see cref="CurrentSchemaVersion"/>.</summary>
    public static string Write(ManualMapDraft draft, MapSpatialReference spatialReference)
        => Write(draft, spatialReference, [], null);

    /// <summary>
    /// Serializes a <see cref="ManualMapDraft"/>, its <see cref="MapSpatialReference"/>, and optional georeferencing
    /// control points and calibration data using <see cref="CurrentSchemaVersion"/>.
    /// </summary>
    /// <param name="draft">The manual-map draft geometry.</param>
    /// <param name="spatialReference">Canonical spatial reference whose grid dimensions must match <paramref name="draft"/>.</param>
    /// <param name="controlPoints">Geographic control points used for georeferencing calibration.</param>
    /// <param name="calibrationParameters">Optional calibration solver parameters.</param>
    /// <param name="calibrationReport">Optional last calibration result report.</param>
    /// <returns>The indented JSON project payload.</returns>
    public static string Write(
        ManualMapDraft draft,
        MapSpatialReference spatialReference,
        IReadOnlyList<GeographicControlPoint> controlPoints,
        GeographicCalibrationParameters? calibrationParameters,
        GeographicCalibrationResult? calibrationReport = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(spatialReference);
        ArgumentNullException.ThrowIfNull(controlPoints);
        spatialReference.Validate();
        if (spatialReference.GridWidth != draft.GridWidth || spatialReference.GridHeight != draft.GridHeight)
            throw new ArgumentException("Draft and spatial reference grid dimensions must match.", nameof(spatialReference));

        return JsonSerializer.Serialize(
            CreateDocument(draft, CurrentSchemaVersion, SpatialReferenceDocument.From(spatialReference), controlPoints, calibrationParameters, calibrationReport),
            SerializerOptions);
    }

    /// <summary>Deserializes a manual-map JSON document and returns only its <see cref="ManualMapDraft"/>.</summary>
    public static ManualMapDraft Read(string json) => ReadProject(json).Draft;

    /// <summary>
    /// Deserializes a versioned manual-map JSON document (<c>1.0</c>, <c>2.0</c>, or <c>3.0</c>) into a
    /// <see cref="ManualMapProject"/>.
    /// </summary>
    /// <param name="json">JSON document contents.</param>
    /// <returns>The parsed <see cref="ManualMapProject"/>.</returns>
    /// <exception cref="ArgumentException">Thrown when the JSON is empty, uses an unsupported schema version, or has invalid grid/spatial metadata.</exception>
    public static ManualMapProject ReadProject(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var document = JsonSerializer.Deserialize<ManualMapDocument>(json, SerializerOptions)
            ?? throw new ArgumentException("The manual-map document is empty.", nameof(json));
        if (!string.Equals(document.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
            !string.Equals(document.SchemaVersion, SpatialReferenceSchemaVersion, StringComparison.Ordinal) &&
            !string.Equals(document.SchemaVersion, LegacySchemaVersion, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Unsupported manual-map schema version '{document.SchemaVersion}'. Expected '{LegacySchemaVersion}', '{SpatialReferenceSchemaVersion}' or '{CurrentSchemaVersion}'.",
                nameof(json));
        }

        if (document.Grid is null || document.Grid.Width <= 0 || document.Grid.Height <= 0)
            throw new ArgumentException("The manual-map document must contain a positive grid size.", nameof(json));

        var vertices = document.Vertices?.Select(vertex => new ManualMapVertex(
            vertex.Id,
            new MapPoint(vertex.X, vertex.Y))).ToArray() ?? [];
        var regions = document.Regions?.Select(region => new ManualRegionFace(
            region.Id,
            region.Vertices ?? [],
            region.Name)).ToArray() ?? [];
        var draft = new ManualMapDraft(document.Grid.Width, document.Grid.Height, vertices, regions);
        MapSpatialReference? spatialReference = null;
        if (string.Equals(document.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) ||
            string.Equals(document.SchemaVersion, SpatialReferenceSchemaVersion, StringComparison.Ordinal))
        {
            if (document.SpatialReference is null)
                throw new ArgumentException("A version 2.0 manual-map document must contain a spatial reference.", nameof(json));
            spatialReference = document.SpatialReference.ToSpatialReference();
            if (spatialReference.GridWidth != draft.GridWidth || spatialReference.GridHeight != draft.GridHeight)
                throw new ArgumentException("The spatial reference dimensions do not match the manual-map grid.", nameof(json));
            spatialReference.Validate();
        }

        return new ManualMapProject(
            draft,
            spatialReference,
            document.SchemaVersion,
            document.ControlPoints ?? [],
            document.CalibrationParameters,
            document.CalibrationReport);
    }

    /// <summary>Saves a <see cref="ManualMapDraft"/> to <paramref name="path"/> using the legacy <see cref="LegacySchemaVersion"/> format.</summary>
    public static void Save(string path, ManualMapDraft draft)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        File.WriteAllText(path, Write(draft));
    }

    /// <summary>Saves a <see cref="ManualMapDraft"/> and its <see cref="MapSpatialReference"/> to <paramref name="path"/>.</summary>
    public static void Save(string path, ManualMapDraft draft, MapSpatialReference spatialReference)
        => Save(path, draft, spatialReference, [], null);

    /// <summary>Saves a <see cref="ManualMapDraft"/>, its <see cref="MapSpatialReference"/>, and georeferencing calibration data to <paramref name="path"/>.</summary>
    public static void Save(
        string path,
        ManualMapDraft draft,
        MapSpatialReference spatialReference,
        IReadOnlyList<GeographicControlPoint> controlPoints,
        GeographicCalibrationParameters? calibrationParameters,
        GeographicCalibrationResult? calibrationReport = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        File.WriteAllText(path, Write(draft, spatialReference, controlPoints, calibrationParameters, calibrationReport));
    }

    /// <summary>Loads a manual-map JSON file from <paramref name="path"/> and returns its <see cref="ManualMapDraft"/>.</summary>
    public static ManualMapDraft Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Read(File.ReadAllText(path));
    }

    /// <summary>Loads a versioned manual-map JSON file from <paramref name="path"/> into a <see cref="ManualMapProject"/>.</summary>
    public static ManualMapProject LoadProject(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ReadProject(File.ReadAllText(path));
    }

    private static ManualMapDocument CreateDocument(
        ManualMapDraft draft,
        string schemaVersion,
        SpatialReferenceDocument? spatialReference,
        IReadOnlyList<GeographicControlPoint>? controlPoints = null,
        GeographicCalibrationParameters? calibrationParameters = null,
        GeographicCalibrationResult? calibrationReport = null) => new()
        {
            SchemaVersion = schemaVersion,
            Grid = new ManualMapGrid { Width = draft.GridWidth, Height = draft.GridHeight },
            SpatialReference = spatialReference,
            Vertices = draft.Vertices
            .OrderBy(vertex => vertex.Id)
            .Select(vertex => new ManualMapVertexDocument
            {
                Id = vertex.Id,
                X = vertex.Position.X,
                Y = vertex.Position.Y
            })
            .ToArray(),
            Regions = draft.Regions
            .OrderBy(region => region.Id)
            .Select(region => new ManualMapRegionDocument
            {
                Id = region.Id,
                Name = region.Name,
                Vertices = region.VertexIds.ToArray()
            })
            .ToArray(),
            ControlPoints = controlPoints?.OrderBy(point => point.Id).ToArray(),
            CalibrationParameters = calibrationParameters,
            CalibrationReport = calibrationReport
        };

    private sealed class ManualMapDocument
    {
        public string SchemaVersion { get; set; } = LegacySchemaVersion;
        public ManualMapGrid? Grid { get; set; }
        public SpatialReferenceDocument? SpatialReference { get; set; }
        public ManualMapVertexDocument[]? Vertices { get; set; }
        public ManualMapRegionDocument[]? Regions { get; set; }
        public GeographicControlPoint[]? ControlPoints { get; set; }
        public GeographicCalibrationParameters? CalibrationParameters { get; set; }
        public GeographicCalibrationResult? CalibrationReport { get; set; }
    }

    private sealed class SpatialReferenceDocument
    {
        public int GridWidth { get; set; }
        public int GridHeight { get; set; }
        public double UnitsPerCell { get; set; }
        public WorldModelKind WorldModelKind { get; set; }
        public double? PlanetRadius { get; set; }
        public PlanetRadiusUnit PlanetRadiusUnit { get; set; } = PlanetRadiusUnit.Kilometers;
        public MapCoverageKind CoverageKind { get; set; }
        public double LongitudeStartDegrees { get; set; }
        public double LongitudeSpanDegrees { get; set; }
        public double SouthLatitude { get; set; }
        public double NorthLatitude { get; set; }
        public GridMappingKind GridMapping { get; set; }
        public GridTopologyKind Topology { get; set; }
        public CoordinateSpaceKind CanonicalCoordinates { get; set; }
        public bool PreserveProjectedCellAspectRatio { get; set; }
        public LegacyCompatibilityProfile LegacyCompatibility { get; set; }

        public static SpatialReferenceDocument From(MapSpatialReference reference) => new()
        {
            GridWidth = reference.GridWidth,
            GridHeight = reference.GridHeight,
            UnitsPerCell = reference.UnitsPerCell,
            WorldModelKind = reference.WorldModel.Kind,
            PlanetRadius = reference.WorldModel.PlanetRadius,
            PlanetRadiusUnit = reference.WorldModel.PlanetRadiusUnit,
            CoverageKind = reference.Coverage.Kind,
            LongitudeStartDegrees = reference.Longitude.StartLongitudeDegrees,
            LongitudeSpanDegrees = reference.Longitude.SpanDegrees,
            SouthLatitude = reference.SouthLatitude,
            NorthLatitude = reference.NorthLatitude,
            GridMapping = reference.GridMapping,
            Topology = reference.Topology,
            CanonicalCoordinates = reference.CanonicalCoordinates,
            PreserveProjectedCellAspectRatio = reference.PreserveProjectedCellAspectRatio,
            LegacyCompatibility = reference.LegacyCompatibility
        };

        public MapSpatialReference ToSpatialReference()
        {
            var longitude = new LongitudeInterval(LongitudeStartDegrees, LongitudeSpanDegrees);
            var coverage = MapCoverage.Create(CoverageKind, longitude, SouthLatitude, NorthLatitude);
            var world = WorldModelKind switch
            {
                global::MapRegionizer.Core.Domain.WorldModelKind.Planar => WorldModelDescriptor.Planar(),
                global::MapRegionizer.Core.Domain.WorldModelKind.Spherical => WorldModelDescriptor.Spherical(PlanetRadius, PlanetRadiusUnit),
                _ => throw new ArgumentException($"Unknown world model '{WorldModelKind}'.")
            };
            return new MapSpatialReference
            {
                GridWidth = GridWidth,
                GridHeight = GridHeight,
                UnitsPerCell = UnitsPerCell,
                WorldModel = world,
                Coverage = coverage,
                GridMapping = GridMapping,
                Topology = Topology,
                CanonicalCoordinates = CanonicalCoordinates,
                PreserveProjectedCellAspectRatio = PreserveProjectedCellAspectRatio,
                LegacyCompatibility = LegacyCompatibility
            };
        }
    }

    private sealed class ManualMapGrid
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private sealed class ManualMapVertexDocument
    {
        public int Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
    }

    private sealed class ManualMapRegionDocument
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int[]? Vertices { get; set; }
    }
}

/// <summary>
/// Deserialized manual-map project containing draft geometry, optional spatial reference, schema version, and
/// georeferencing calibration data.
/// </summary>
/// <param name="Draft">Editable vertex/face manual-map draft.</param>
/// <param name="SpatialReference">Canonical spatial reference, or <see langword="null"/> for schema <c>1.0</c> files.</param>
/// <param name="SchemaVersion">Schema version string read from the document.</param>
/// <param name="ControlPoints">Optional geographic control points for calibration.</param>
/// <param name="CalibrationParameters">Optional calibration solver parameters.</param>
/// <param name="CalibrationReport">Optional last calibration solver result.</param>
public sealed record ManualMapProject(
    ManualMapDraft Draft,
    MapSpatialReference? SpatialReference,
    string SchemaVersion,
    IReadOnlyList<GeographicControlPoint>? ControlPoints = null,
    GeographicCalibrationParameters? CalibrationParameters = null,
    GeographicCalibrationResult? CalibrationReport = null)
{
    /// <summary>Gets whether the project includes a <see cref="SpatialReference"/>.</summary>
    public bool HasSpatialReference => SpatialReference is not null;
}
