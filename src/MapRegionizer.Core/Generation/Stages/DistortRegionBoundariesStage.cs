using MapRegionizer.Core.Boundaries;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Regions;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>
/// Applies organic boundary distortion to shared interior borders of <see cref="MapDataKeys.RawRegions"/> when
/// <see cref="Options.BoundaryDistortionOptions.Enabled"/> is <see langword="true"/>, producing
/// <see cref="MapDataKeys.Regions"/> while preserving landmass coverage and topology.
/// </summary>
public sealed class DistortRegionBoundariesStage : IMapGenerationStage
{
    private static readonly IReadOnlyList<DistortionAttempt> DistortionAttempts =
    [
        new(1, 1),
        new(.5, .75),
        new(.25, .5),
        new(.125, .35),
        new(.0625, .25)
    ];

    /// <inheritdoc />
    public string Id => MapStageIds.DistortRegionBoundaries;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey> { MapDataKeys.Landmasses, MapDataKeys.RawRegions };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.Regions };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        RegionGeometryContract.EnsureSatisfied(context.Landmasses, context.RawRegions, "RawRegions before boundary distortion");
        context.RegionDiagnostics = context.RegionDiagnostics
            .Where(diagnostic => diagnostic.Code is not ("distortion-reduced" or "distortion-reverted"))
            .ToList();

        var boundaryOptions = context.Options.Boundaries;
        var skipForTerrainAligned = context.RegionDraftUsesTerrainGuidance && boundaryOptions.PreserveTerrainAlignedBorders;
        if (!boundaryOptions.Enabled || context.RawRegions.Count <= 1 || skipForTerrainAligned)
        {
            context.Regions.AddRange(context.RawRegions);
            return;
        }

        var physicalMetrics = boundaryOptions.MaxOffsetKm.HasValue
            ? PhysicalGridMetrics.Create(context.SpatialContext)
            : null;
        var updatedRegions = new List<MapRegion>(context.RawRegions.Count);

        foreach (var landmass in context.Landmasses)
        {
            var landmassRegions = context.RawRegions.Where(r => r.LandmassId == landmass.Id).ToList();
            if (landmassRegions.Count <= 1)
            {
                updatedRegions.AddRange(landmassRegions);
                continue;
            }

            if (boundaryOptions.Algorithm == BoundaryDistortionAlgorithm.Organic)
            {
                if (!TryDistortLandmassOrganic(context, landmass, landmassRegions, physicalMetrics, out var organicCandidate, out var organicReduced, out var organicViolations))
                {
                    updatedRegions.AddRange(landmassRegions);
                    context.RegionDiagnostics = context.RegionDiagnostics.Concat([
                        new RegionDiagnostic(
                            "distortion-reverted",
                            RegionDiagnosticSeverity.Warning,
                            $"Boundary distortion was reverted for landmass {landmass.Id.Value}: {string.Join(" ", organicViolations)}",
                            LandmassId: landmass.Id)
                    ]).ToList();
                    continue;
                }

                updatedRegions.AddRange(organicCandidate);
                if (organicReduced)
                {
                    context.RegionDiagnostics = context.RegionDiagnostics.Concat([
                        new RegionDiagnostic(
                            "distortion-reduced",
                            RegionDiagnosticSeverity.Info,
                            $"Boundary distortion was reduced for landmass {landmass.Id.Value} to preserve valid topology.",
                            LandmassId: landmass.Id)
                    ]).ToList();
                }

                continue;
            }

            if (!TryDistortLandmassLegacy(context, landmass, landmassRegions, physicalMetrics, out var candidate, out var appliedAttempt, out var violations))
            {
                updatedRegions.AddRange(landmassRegions);
                context.RegionDiagnostics = context.RegionDiagnostics.Concat([
                    new RegionDiagnostic(
                        "distortion-reverted",
                        RegionDiagnosticSeverity.Warning,
                        $"Boundary distortion was reverted for landmass {landmass.Id.Value}: {string.Join(" ", violations)}",
                        LandmassId: landmass.Id)
                ]).ToList();
                continue;
            }

            updatedRegions.AddRange(candidate);
            if (appliedAttempt != DistortionAttempts[0])
            {
                context.RegionDiagnostics = context.RegionDiagnostics.Concat([
                    new RegionDiagnostic(
                        "distortion-reduced",
                        RegionDiagnosticSeverity.Info,
                        $"Boundary distortion was reduced for landmass {landmass.Id.Value} to preserve valid topology.",
                        LandmassId: landmass.Id)
                ]).ToList();
            }
        }

        context.Regions.AddRange(updatedRegions);
        RegionGeometryContract.EnsureSatisfied(context.Landmasses, context.Regions, "Regions after boundary distortion");
    }

    private static bool TryDistortLandmassOrganic(
        MapGenerationContext context,
        Landmass landmass,
        IReadOnlyList<MapRegion> landmassRegions,
        PhysicalGridMetrics? physicalMetrics,
        out IReadOnlyList<MapRegion> candidate,
        out bool anyReduced,
        out IReadOnlyList<string> violations)
    {
        candidate = [];
        anyReduced = false;
        violations = [];

        var distorter = new OrganicBoundaryDistorter(
            context.GeometryFactory,
            context.CreateStageRandom($"{MapStageIds.DistortRegionBoundaries}:{landmass.Id.Value}"));
        var distorted = distorter.Distort(
            landmassRegions.Select(region => region.Shape).ToList(),
            landmass.Shape,
            context.Options.Boundaries,
            physicalMetrics,
            out anyReduced);
        candidate = landmassRegions.Zip(distorted, (region, shape) => region with { Shape = shape }).ToList();
        violations = ValidateCandidate(landmass, candidate);
        return violations.Count == 0;
    }

    private static bool TryDistortLandmassLegacy(
        MapGenerationContext context,
        Landmass landmass,
        IReadOnlyList<MapRegion> landmassRegions,
        PhysicalGridMetrics? physicalMetrics,
        out IReadOnlyList<MapRegion> candidate,
        out DistortionAttempt appliedAttempt,
        out IReadOnlyList<string> violations)
    {
        candidate = [];
        appliedAttempt = DistortionAttempts[0];
        violations = [];

        var resolvedBase = ResolveLegacyOptionsForLandmass(context.Options.Boundaries, landmass, physicalMetrics);
        foreach (var attempt in DistortionAttempts)
        {
            var options = ScaleOptions(resolvedBase, attempt);
            var distorter = new BoundaryDistorter(
                context.GeometryFactory,
                context.CreateStageRandom($"{MapStageIds.DistortRegionBoundaries}:{landmass.Id.Value}"));
            var distorted = distorter.Distort(landmassRegions.Select(region => region.Shape).ToList(), landmass.Shape, options);
            candidate = landmassRegions.Zip(distorted, (region, shape) => region with { Shape = shape }).ToList();
            violations = ValidateCandidate(landmass, candidate);
            if (violations.Count == 0)
            {
                appliedAttempt = attempt;
                return true;
            }
        }

        return false;
    }

    private static BoundaryDistortionOptions ResolveLegacyOptionsForLandmass(
        BoundaryDistortionOptions options,
        Landmass landmass,
        PhysicalGridMetrics? physicalMetrics)
    {
        if (!options.MaxOffsetKm.HasValue || physicalMetrics is null)
            return options;

        var midY = 0.5 * (landmass.Shape.EnvelopeInternal.MinY + landmass.Shape.EnvelopeInternal.MaxY);
        var maxOffsetUnits = physicalMetrics.KmToMapUnitsAtMapY(options.MaxOffsetKm.Value, midY);
        return new BoundaryDistortionOptions
        {
            Enabled = options.Enabled,
            Algorithm = options.Algorithm,
            Detail = options.Detail,
            MaxOffset = maxOffsetUnits,
            MaxOffsetKm = options.MaxOffsetKm,
            MinLineLengthToCurve = options.MinLineLengthToCurve,
            PreserveTerrainAlignedBorders = options.PreserveTerrainAlignedBorders
        };
    }

    private static BoundaryDistortionOptions ScaleOptions(BoundaryDistortionOptions options, DistortionAttempt attempt)
    {
        return new BoundaryDistortionOptions
        {
            Enabled = options.Enabled,
            Algorithm = options.Algorithm,
            Detail = Math.Max(.01, options.Detail * attempt.DetailScale),
            MaxOffset = options.MaxOffset * attempt.OffsetScale,
            MaxOffsetKm = options.MaxOffsetKm.HasValue ? options.MaxOffsetKm.Value * attempt.OffsetScale : null,
            MinLineLengthToCurve = options.MinLineLengthToCurve,
            PreserveTerrainAlignedBorders = options.PreserveTerrainAlignedBorders
        };
    }

    private static IReadOnlyList<string> ValidateCandidate(Landmass landmass, IReadOnlyList<MapRegion> candidate)
    {
        try
        {
            return RegionGeometryContract.Validate([landmass], candidate);
        }
        catch (Exception exception) when (exception is NetTopologySuite.Geometries.TopologyException or ArgumentException)
        {
            return [$"Distortion produced non-noded or otherwise invalid topology: {exception.Message}"];
        }
    }

    private readonly record struct DistortionAttempt(double OffsetScale, double DetailScale);
}
