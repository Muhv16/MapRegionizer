namespace MapRegionizer.Core.Generation;

/// <summary>How a stage obtains information outside its working raster.</summary>
public enum SpatialBoundaryDependency
{
    /// <summary>Stage only reads within a bounded local neighborhood of <see cref="StageBoundaryMetadata.RequiredHaloCells"/> cells.</summary>
    FiniteLocal,
    /// <summary>Stage propagates state across the domain (such as climate or hydrology) and relies on boundary contexts rather than a finite halo.</summary>
    Propagating,
    /// <summary>Stage depends on global world-scale context derived from the world seed rather than a finite halo.</summary>
    GlobalContextDependent
}

/// <summary>Explicit boundary contract exposed by spatially-sensitive stages.</summary>
public readonly record struct StageBoundaryMetadata
{
    /// <summary>
    /// Creates stage boundary metadata with the given dependency classification and optional finite halo radius.
    /// </summary>
    /// <param name="dependency">Spatial boundary dependency kind.</param>
    /// <param name="requiredHaloCells">Non-negative halo width in cells; must be <c>0</c> unless <paramref name="dependency"/> is <see cref="SpatialBoundaryDependency.FiniteLocal"/>.</param>
    public StageBoundaryMetadata(SpatialBoundaryDependency dependency, int requiredHaloCells = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requiredHaloCells);
        if (dependency != SpatialBoundaryDependency.FiniteLocal && requiredHaloCells != 0)
            throw new ArgumentException("Propagating and global-context stages cannot declare a finite halo.", nameof(requiredHaloCells));
        Dependency = dependency;
        RequiredHaloCells = requiredHaloCells;
    }

    /// <summary>Classification of how the stage depends on data outside the working domain.</summary>
    public SpatialBoundaryDependency Dependency { get; }
    /// <summary>Required finite halo width in cells around the requested domain (always <c>0</c> for non-local dependencies).</summary>
    public int RequiredHaloCells { get; }

    /// <summary>Creates a <see cref="SpatialBoundaryDependency.FiniteLocal"/> contract requiring <paramref name="radius"/> halo cells.</summary>
    public static StageBoundaryMetadata Finite(int radius) => new(SpatialBoundaryDependency.FiniteLocal, radius);
    /// <summary>Creates a <see cref="SpatialBoundaryDependency.Propagating"/> contract with zero finite halo.</summary>
    public static StageBoundaryMetadata Propagating() => new(SpatialBoundaryDependency.Propagating);
    /// <summary>Creates a <see cref="SpatialBoundaryDependency.GlobalContextDependent"/> contract with zero finite halo.</summary>
    public static StageBoundaryMetadata Global() => new(SpatialBoundaryDependency.GlobalContextDependent);
}

/// <summary>Optional interface implemented by generation stages to declare their spatial boundary contract explicitly.</summary>
public interface ISpatialBoundaryAwareStage
{
    /// <summary>Boundary dependency contract for this stage.</summary>
    StageBoundaryMetadata BoundaryMetadata { get; }
}

/// <summary>Helpers for querying spatial boundary contracts across pipeline stages.</summary>
public static class StageBoundaryContracts
{
    /// <summary>
    /// Returns the <see cref="StageBoundaryMetadata"/> for <paramref name="stage"/>, using
    /// <see cref="ISpatialBoundaryAwareStage"/> when implemented or built-in defaults by stage ID.
    /// </summary>
    public static StageBoundaryMetadata Get(IMapGenerationStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        if (stage is ISpatialBoundaryAwareStage aware)
            return aware.BoundaryMetadata;

        return stage.Id switch
        {
            MapStageIds.GenerateTectonicHistory or MapStageIds.GenerateTectonicWorldContext => StageBoundaryMetadata.Global(),
            MapStageIds.GenerateClimate => StageBoundaryMetadata.Propagating(),
            MapStageIds.GenerateHydrology => StageBoundaryMetadata.Propagating(),
            MapStageIds.GenerateTectonicFeatures => StageBoundaryMetadata.Global(),
            _ => StageBoundaryMetadata.Finite(0)
        };
    }

    /// <summary>Resolves boundary metadata for every stage in <paramref name="stages"/> in order.</summary>
    public static IReadOnlyList<StageBoundaryMetadata> For(IEnumerable<IMapGenerationStage> stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        return stages.Select(Get).ToArray();
    }

    /// <summary>Computes the maximum <see cref="StageBoundaryMetadata.RequiredHaloCells"/> across all finite-local stages in <paramref name="stages"/>.</summary>
    public static int RequiredFiniteHalo(IEnumerable<IMapGenerationStage> stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        var metadata = stages.Select(Get).ToArray();
        return metadata
            .Where(item => item.Dependency == SpatialBoundaryDependency.FiniteLocal)
            .Select(item => item.RequiredHaloCells)
            .DefaultIfEmpty(0)
            .Max();
    }
}
