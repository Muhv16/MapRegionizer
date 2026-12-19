using MapRegionizer.Core.Regions;

namespace MapRegionizer.Core.Generation.Stages;

/// <summary>Converts the sole selected draft source into the canonical RawRegions branch.</summary>
public sealed class CanonicalizeRegionDraftStage : IMapGenerationStage
{
    /// <inheritdoc />
    public string Id => MapStageIds.CanonicalizeRegionDraft;
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Requires { get; } = new HashSet<MapDataKey>
    {
        MapDataKeys.Landmasses,
        MapDataKeys.RegionDraft
    };
    /// <inheritdoc />
    public IReadOnlySet<MapDataKey> Produces { get; } = new HashSet<MapDataKey> { MapDataKeys.RawRegions };

    /// <inheritdoc />
    public void Execute(MapGenerationContext context)
    {
        if (context.RegionDraft is null)
            throw new InvalidOperationException("The region draft source did not provide a draft.");

        var result = new RegionCoverageCanonicalizer().Canonicalize(context.Landmasses, context.RegionDraft);
        context.RegionDiagnostics = context.RegionDraftDiagnostics.Count == 0
            ? result.Diagnostics
            : context.RegionDraftDiagnostics.Concat(result.Diagnostics).ToList();
        if (!result.IsSuccessful)
            throw new RegionCanonicalizationException(result.Diagnostics);

        context.RawRegions.AddRange(result.Regions);
    }
}
