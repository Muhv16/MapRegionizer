#pragma warning disable CS0618

using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Regions;

/// <summary>
/// An editable, not necessarily valid, proposal for a region coverage.
/// It is deliberately separate from <see cref="MapRegion"/>: only the
/// canonicalizer may turn a draft into pipeline <c>RawRegions</c>.
/// </summary>
/// <param name="Regions">Draft region faces making up the proposed coverage.</param>
public sealed record RegionDraft(IReadOnlyList<RegionDraftRegion> Regions)
{
    /// <summary>Creates a mutable-workflow draft by deep-copying existing canonical regions.</summary>
    /// <param name="regions">Canonical regions to copy into the draft.</param>
    /// <param name="origin">Provenance assigned to each copied draft region.</param>
    /// <returns>A new <see cref="RegionDraft"/> containing copied region geometries.</returns>
    public static RegionDraft FromRegions(IEnumerable<MapRegion> regions, RegionDraftOrigin origin = RegionDraftOrigin.Manual) => new(
        regions.Select(region => new RegionDraftRegion(region.Id, region.LandmassId, region.Shape.Copy(), origin)).ToList());
}

/// <summary>
/// A draft face may be incomplete or geometrically invalid while it is being edited.
/// A missing identifier is assigned deterministically during canonicalization.
/// </summary>
/// <param name="Id">Optional region identifier; when <see langword="null"/>, a positive unique ID is assigned during canonicalization.</param>
/// <param name="LandmassId">Identifier of the owning landmass, or <see langword="null"/> if not yet assigned.</param>
/// <param name="Shape">Draft geometry in canonical map units; must resolve to a valid non-empty polygon to finalize.</param>
/// <param name="Origin">Provenance of this draft face.</param>
/// <param name="Name">Optional human-readable region name.</param>
/// <param name="Metadata">Optional string key-value metadata carried with the draft face.</param>
public sealed record RegionDraftRegion(
    RegionId? Id,
    LandmassId? LandmassId,
    Geometry Shape,
    RegionDraftOrigin Origin = RegionDraftOrigin.Manual,
    string? Name = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>Indicates how a <see cref="RegionDraftRegion"/> was created or modified.</summary>
public enum RegionDraftOrigin
{
    /// <summary>Authored manually from scratch.</summary>
    Manual,
    /// <summary>Produced directly by procedural region generation.</summary>
    Generated,
    /// <summary>Produced procedurally and subsequently modified by an edit operation.</summary>
    GeneratedAndEdited
}

/// <summary>
/// Format-neutral metadata for a portable region-draft document. Serialization is
/// owned by an adapter; Core owns compatibility and topology meaning.
/// </summary>
/// <param name="SchemaVersion">Document schema version (for example, <see cref="CurrentSchemaVersion"/> or legacy <c>"1.0"</c>).</param>
/// <param name="ProjectionMode">Legacy projection mode recorded for compatibility.</param>
/// <param name="Bounds">Canonical map bounds and units-per-cell matching the source mask.</param>
/// <param name="MaskFingerprint">SHA-256 hex digest of the land mask cells.</param>
/// <param name="LandmassFingerprint">SHA-256 hex digest of the landmass polygon coordinates.</param>
/// <param name="ApplyBoundaryDistortion">Whether boundary distortion should be applied after canonicalizing the draft.</param>
/// <param name="Draft">The editable region draft payload.</param>
/// <param name="SpatialReference">Canonical spatial reference for schema v2.0 documents; <see langword="null"/> on unmigrated v1.0 payloads.</param>
public sealed record RegionDraftDocument(
    string SchemaVersion,
    MapProjectionMode ProjectionMode,
    MapBounds Bounds,
    string MaskFingerprint,
    string LandmassFingerprint,
    bool ApplyBoundaryDistortion,
    RegionDraft Draft,
    MapSpatialReference? SpatialReference = null)
{
    /// <summary>
    /// The current portable authoring format.  Version 1.0 remains readable
    /// through the adapter migration path, but every newly written document
    /// carries the complete canonical spatial descriptor.
    /// </summary>
    public const string CurrentSchemaVersion = "2.0";

    /// <summary>
    /// True when the document was read from the historical v1 shape.  Keeping
    /// this bit separate from the compatibility profile lets consumers show a
    /// migration notice without changing the historical enum semantics.
    /// </summary>
    public bool IsMigratedFromV1 { get; init; }

    /// <summary>
    /// Canonical grid identity used by draft compatibility checks.  Output
    /// coordinates deliberately do not belong here: a draft can be exported
    /// as grid, geographic, or Web Mercator without becoming a different
    /// authoring document.
    /// </summary>
    public MapSpatialReference CanonicalSpatialReference => SpatialReference
        ?? throw new InvalidOperationException("The region draft does not contain a canonical spatial reference.");
}

/// <summary>Severity level of a <see cref="RegionDiagnostic"/>.</summary>
public enum RegionDiagnosticSeverity
{
    /// <summary>Informational notice (for example, deterministic ID assignment).</summary>
    Info,
    /// <summary>Non-fatal repair or adjustment applied during canonicalization.</summary>
    Warning,
    /// <summary>Validation failure that prevents finalizing the draft.</summary>
    Error
}

/// <summary>
/// Machine-readable result of validating or repairing a region draft.
/// Error diagnostics prevent finalization.
/// </summary>
/// <param name="Code">Stable machine-readable diagnostic code.</param>
/// <param name="Severity">Severity level indicating whether finalization is blocked.</param>
/// <param name="Message">Human-readable description of the diagnostic.</param>
/// <param name="RegionId">Optional identifier of the affected region.</param>
/// <param name="LandmassId">Optional identifier of the affected landmass.</param>
public sealed record RegionDiagnostic(
    string Code,
    RegionDiagnosticSeverity Severity,
    string Message,
    RegionId? RegionId = null,
    LandmassId? LandmassId = null);

/// <summary>Result of canonicalizing a <see cref="RegionDraft"/> against a landmass coverage.</summary>
/// <param name="Regions">Canonicalized region polygons produced before or up to validation.</param>
/// <param name="Diagnostics">Informational notices, repair warnings, and validation errors.</param>
public sealed record RegionCanonicalizationResult(
    IReadOnlyList<MapRegion> Regions,
    IReadOnlyList<RegionDiagnostic> Diagnostics)
{
    /// <summary>Gets a value indicating whether canonicalization succeeded with no <see cref="RegionDiagnosticSeverity.Error"/> diagnostics.</summary>
    public bool IsSuccessful => Diagnostics.All(diagnostic => diagnostic.Severity != RegionDiagnosticSeverity.Error);
}

/// <summary>Exception thrown when a <see cref="RegionDraft"/> fails canonicalization and cannot be finalized.</summary>
/// <param name="diagnostics">Diagnostics reported during canonicalization.</param>
public sealed class RegionCanonicalizationException(IReadOnlyList<RegionDiagnostic> diagnostics)
    : InvalidOperationException("The region draft cannot be finalized.")
{
    /// <summary>Gets the diagnostics that prevented the draft from being finalized.</summary>
    public IReadOnlyList<RegionDiagnostic> Diagnostics { get; } = diagnostics;
}
