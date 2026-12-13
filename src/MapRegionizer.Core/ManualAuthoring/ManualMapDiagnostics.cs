namespace MapRegionizer.Core.ManualAuthoring;

/// <summary>Severity level of a <see cref="ManualMapDiagnostic"/>.</summary>
public enum ManualMapDiagnosticSeverity
{
    /// <summary>Informational message that does not block validation or finalization.</summary>
    Info,
    /// <summary>Non-blocking warning indicating a potential authoring issue.</summary>
    Warning,
    /// <summary>Blocking error that prevents validation or finalization from succeeding.</summary>
    Error
}

/// <summary>
/// A stable, presentation-neutral diagnostic for manual-map authoring.
/// </summary>
/// <param name="Code">Stable machine-readable diagnostic code.</param>
/// <param name="Severity">Severity level of the diagnostic.</param>
/// <param name="Message">Human-readable description of the diagnostic.</param>
/// <param name="RegionId">Optional identifier of the affected region face.</param>
/// <param name="VertexId">Optional identifier of the affected vertex.</param>
/// <param name="EdgeIndex">Optional zero-based edge index within a region ring.</param>
public sealed record ManualMapDiagnostic(
    string Code,
    ManualMapDiagnosticSeverity Severity,
    string Message,
    int? RegionId = null,
    int? VertexId = null,
    int? EdgeIndex = null)
{
    /// <summary>True when <see cref="Severity"/> is <see cref="ManualMapDiagnosticSeverity.Error"/>.</summary>
    public bool IsBlocking => Severity == ManualMapDiagnosticSeverity.Error;
}

/// <summary>Result of validating a <see cref="ManualMapDraft"/> against a spatial reference.</summary>
/// <param name="Diagnostics">All diagnostics emitted during validation.</param>
/// <param name="RegionPolygons">Valid NetTopologySuite polygons keyed by region ID for faces that passed geometry construction.</param>
public sealed record ManualMapValidationResult(
    IReadOnlyList<ManualMapDiagnostic> Diagnostics,
    IReadOnlyDictionary<int, NetTopologySuite.Geometries.Polygon> RegionPolygons)
{
    /// <summary>True when no diagnostic in <see cref="Diagnostics"/> is blocking.</summary>
    public bool IsSuccessful => Diagnostics.All(diagnostic => !diagnostic.IsBlocking);
}

/// <summary>Result of finalizing a <see cref="ManualMapDraft"/> into pipeline landmasses, regions, and a derived land mask.</summary>
/// <param name="DerivedMask">Simulation land mask rasterized from <paramref name="Landmasses"/>.</param>
/// <param name="Landmasses">Authoritative vector landmasses built from the union of validated region faces.</param>
/// <param name="RegionDraft">Canonical region draft containing the finalized manual regions.</param>
/// <param name="Diagnostics">Diagnostics collected during validation, landmass assembly, canonicalization, and rasterization.</param>
public sealed record ManualMapFinalizationResult(
    MapRegionizer.Core.Domain.MapMask DerivedMask,
    IReadOnlyList<MapRegionizer.Core.Domain.Landmass> Landmasses,
    MapRegionizer.Core.Regions.RegionDraft RegionDraft,
    IReadOnlyList<ManualMapDiagnostic> Diagnostics)
{
    /// <summary>True when no diagnostic in <see cref="Diagnostics"/> is blocking.</summary>
    public bool IsSuccessful => Diagnostics.All(diagnostic => !diagnostic.IsBlocking);

    /// <summary>Number of finalized regions in <see cref="RegionDraft"/>.</summary>
    public int RegionCount => RegionDraft.Regions.Count;
    /// <summary>Number of derived vector landmasses in <see cref="Landmasses"/>.</summary>
    public int LandmassCount => Landmasses.Count;
}
