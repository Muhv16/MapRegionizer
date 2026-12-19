namespace MapRegionizer.Core.Generation;

using System.Threading;

/// <summary>
/// Contract for a single deterministic stage in a <see cref="MapGenerationPipeline"/>.
/// </summary>
public interface IMapGenerationStage
{
    /// <summary>Unique stage identifier (typically a constant from <see cref="MapStageIds"/>).</summary>
    string Id { get; }
    /// <summary>Data keys that must be present in <see cref="MapGenerationContext"/> before this stage executes.</summary>
    IReadOnlySet<MapDataKey> Requires { get; }
    /// <summary>Data keys populated by this stage upon successful execution.</summary>
    IReadOnlySet<MapDataKey> Produces { get; }
    /// <summary>Executes the stage against <paramref name="context"/>.</summary>
    /// <param name="context">Shared pipeline state, options, and deterministic RNG source.</param>
    void Execute(MapGenerationContext context);
}

/// <summary>
/// Optional extension of <see cref="IMapGenerationStage"/> for stages that support cooperative cancellation.
/// </summary>
public interface ICancellableMapGenerationStage : IMapGenerationStage
{
    /// <summary>Executes the stage with cooperative cancellation support.</summary>
    /// <param name="context">Shared pipeline state, options, and deterministic RNG source.</param>
    /// <param name="cancellationToken">Token observed to cancel long-running stage work.</param>
    void Execute(MapGenerationContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Optional extension of <see cref="IMapGenerationStage"/> for stages whose optional upstream dependencies and
/// invalidation links depend on active <see cref="MapGenerationContext"/> options.
/// </summary>
public interface IConditionalDependencyStage : IMapGenerationStage
{
    /// <summary>
    /// Returns optional upstream keys that should be materialized before this stage runs whenever a producer is
    /// registered in the pipeline. Missing producers are ignored rather than throwing.
    /// </summary>
    IReadOnlySet<MapDataKey> GetAdditionalRequires(MapGenerationContext context);

    /// <summary>
    /// Returns optional upstream keys whose invalidation or regeneration should mark this stage's produced keys dirty.
    /// </summary>
    IReadOnlySet<MapDataKey> GetInvalidationDependencies(MapGenerationContext context);
}
