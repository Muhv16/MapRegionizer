namespace MapRegionizer.Core.Generation;

using System.Threading;

/// <summary>
/// Dependency-driven execution engine for ordered <see cref="IMapGenerationStage"/> instances.
/// </summary>
/// <remarks>
/// Each <see cref="MapDataKey"/> may be produced by at most one registered stage. The pipeline resolves prerequisites
/// recursively, skips stages whose outputs are already up to date in <see cref="MapGenerationContext"/>, and
/// transitively invalidates downstream dependents when a key is regenerated or marked dirty.
/// </remarks>
public sealed class MapGenerationPipeline
{
    private readonly IReadOnlyList<IMapGenerationStage> _stages;
    private readonly Dictionary<MapDataKey, IMapGenerationStage> _producerByDataKey;

    /// <summary>
    /// Initializes a pipeline from an ordered sequence of generation stages.
    /// </summary>
    /// <param name="stages">Stages to register; no two stages may produce the same <see cref="MapDataKey"/>.</param>
    /// <exception cref="InvalidOperationException">Thrown when multiple stages declare the same produced <see cref="MapDataKey"/>.</exception>
    public MapGenerationPipeline(IEnumerable<IMapGenerationStage> stages)
    {
        _stages = stages.ToList();
        _producerByDataKey = BuildProducerMap(_stages);
    }

    /// <summary>Gets the ordered list of registered generation stages.</summary>
    public IReadOnlyList<IMapGenerationStage> Stages => _stages;

    /// <summary>
    /// Executes all registered stages in order, skipping any stage whose outputs are already present in <paramref name="context"/>.
    /// </summary>
    /// <param name="context">Pipeline execution context.</param>
    public void RunFull(MapGenerationContext context)
    {
        if (context.Options.Debug)
        {
            var totalStages = _stages.Count;
            var stageNumber = 0;
            var prevSnapshot = MemorySnapshot.Capture();
            Console.Error.WriteLine($"[MEM] Pipeline start: managed {prevSnapshot.ManagedBytes / (1024.0 * 1024.0):F1}M, WS {prevSnapshot.WorkingSetBytes / (1024.0 * 1024.0):F1}M");

            foreach (var stage in _stages)
            {
                stageNumber++;
                var before = MemorySnapshot.Capture();
                ExecuteStageIfRequired(context, stage);
                var after = MemorySnapshot.Capture();
                var delta = after.DeltaFrom(before);
                Console.Error.WriteLine($"[MEM] Stage {stageNumber,2}/{totalStages}: {stage.Id,-30} | {delta.Format(after.ManagedBytes, after.WorkingSetBytes)}");
            }
        }
        else
        {
            foreach (var stage in _stages)
                ExecuteStageIfRequired(context, stage);
        }
    }

    /// <summary>
    /// Executes the minimal dependency closure needed to produce <paramref name="target"/> in <paramref name="context"/>.
    /// </summary>
    /// <param name="context">Pipeline execution context.</param>
    /// <param name="target">Target data key to materialize.</param>
    public void RunUntil(MapGenerationContext context, MapDataKey target) =>
        RunUntil(context, target, CancellationToken.None);

    /// <summary>
    /// Executes the minimal dependency closure needed to produce <paramref name="target"/>, observing <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="context">Pipeline execution context.</param>
    /// <param name="target">Target data key to materialize.</param>
    /// <param name="cancellationToken">Cancellation token checked between and within cancellable stages.</param>
    public void RunUntil(MapGenerationContext context, MapDataKey target, CancellationToken cancellationToken)
    {
        EnsureData(context, target, cancellationToken);
    }

    /// <summary>
    /// Forces re-execution of the stage producing <paramref name="target"/> (after ensuring its prerequisites) and
    /// marks all transitively dependent downstream keys dirty.
    /// </summary>
    /// <param name="context">Pipeline execution context.</param>
    /// <param name="target">Data key whose producing stage should be re-executed.</param>
    /// <exception cref="InvalidOperationException">Thrown when no registered stage produces <paramref name="target"/>.</exception>
    public void Regenerate(MapGenerationContext context, MapDataKey target)
    {
        if (!_producerByDataKey.TryGetValue(target, out var stage))
            throw new InvalidOperationException($"No generation stage produces '{target}'.");

        foreach (var required in stage.Requires)
            EnsureData(context, required);

        EnsureOptionalDependencies(context, stage, CancellationToken.None);

        ExecuteStage(context, stage);
        MarkDependentsDirty(context, stage.Produces);
    }

    /// <summary>
    /// Marks <paramref name="changedKeys"/> and all transitively dependent downstream keys dirty in <paramref name="context"/>.
    /// </summary>
    /// <param name="context">Pipeline execution context.</param>
    /// <param name="changedKeys">Keys whose data or upstream options changed.</param>
    public void MarkDirty(MapGenerationContext context, IEnumerable<MapDataKey> changedKeys)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(changedKeys);

        var changed = changedKeys.ToHashSet();
        foreach (var key in changed)
            context.MarkDirty(key);

        MarkDependentsDirty(context, changed);
    }

    private void EnsureData(MapGenerationContext context, MapDataKey key)
        => EnsureData(context, key, CancellationToken.None);

    private void EnsureData(MapGenerationContext context, MapDataKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Has(key))
            return;

        if (!_producerByDataKey.TryGetValue(key, out var stage))
            throw new InvalidOperationException($"No generation stage produces required data '{key}'.");

        ExecuteStageIfRequired(context, stage, cancellationToken);
    }

    private void ExecuteStageIfRequired(MapGenerationContext context, IMapGenerationStage stage)
        => ExecuteStageIfRequired(context, stage, CancellationToken.None);

    private void ExecuteStageIfRequired(
        MapGenerationContext context,
        IMapGenerationStage stage,
        CancellationToken cancellationToken)
    {
        foreach (var required in stage.Requires)
            EnsureData(context, required, cancellationToken);

        EnsureOptionalDependencies(context, stage, cancellationToken);

        if (stage.Produces.All(context.Has))
            return;

        ExecuteStage(context, stage, cancellationToken);
    }

    private static void ExecuteStage(MapGenerationContext context, IMapGenerationStage stage) =>
        ExecuteStage(context, stage, CancellationToken.None);

    private static void ExecuteStage(
        MapGenerationContext context,
        IMapGenerationStage stage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var produced in stage.Produces)
            context.ClearData(produced);

        if (stage is ICancellableMapGenerationStage cancellableStage)
            cancellableStage.Execute(context, cancellationToken);
        else
            stage.Execute(context);

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var produced in stage.Produces)
            context.MarkProduced(produced);
    }

    private void MarkDependentsDirty(MapGenerationContext context, IReadOnlySet<MapDataKey> changedKeys)
    {
        var queue = new Queue<MapDataKey>(changedKeys);
        var visited = new HashSet<MapDataKey>(changedKeys);

        while (queue.Count > 0)
        {
            var changed = queue.Dequeue();
            foreach (var dependentStage in _stages.Where(s => IsDependentOn(s, changed, context)))
            {
                foreach (var produced in dependentStage.Produces)
                {
                    if (changedKeys.Contains(produced))
                        continue;

                    context.MarkDirty(produced);
                    if (visited.Add(produced))
                        queue.Enqueue(produced);
                }
            }
        }
    }

    private void EnsureOptionalDependencies(
        MapGenerationContext context,
        IMapGenerationStage stage,
        CancellationToken cancellationToken)
    {
        if (stage is not IConditionalDependencyStage conditionalStage)
            return;

        foreach (var additional in conditionalStage.GetAdditionalRequires(context))
        {
            if (context.Has(additional) || _producerByDataKey.ContainsKey(additional))
                EnsureData(context, additional, cancellationToken);
        }
    }

    private static bool IsDependentOn(IMapGenerationStage stage, MapDataKey changed, MapGenerationContext context)
    {
        if (stage.Requires.Contains(changed))
            return true;

        return stage is IConditionalDependencyStage conditionalStage &&
               conditionalStage.GetInvalidationDependencies(context).Contains(changed);
    }

    private static Dictionary<MapDataKey, IMapGenerationStage> BuildProducerMap(IEnumerable<IMapGenerationStage> stages)
    {
        var result = new Dictionary<MapDataKey, IMapGenerationStage>();

        foreach (var stage in stages)
        {
            foreach (var produced in stage.Produces)
            {
                if (!result.TryAdd(produced, stage))
                    throw new InvalidOperationException($"Multiple generation stages produce '{produced}'.");
            }
        }

        return result;
    }
}
