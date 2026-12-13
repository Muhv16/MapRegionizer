namespace MapRegionizer.Core.Generation;

/// <summary>
/// Diagnostic point-in-time capture of managed heap and process working-set memory usage used when
/// <see cref="Options.MapGenerationOptions.Debug"/> is enabled.
/// </summary>
public readonly struct MemorySnapshot
{
    /// <summary>Gets the managed heap size in bytes at capture time.</summary>
    public long ManagedBytes { get; }
    /// <summary>Gets the process working-set size in bytes at capture time.</summary>
    public long WorkingSetBytes { get; }

    private MemorySnapshot(long managedBytes, long workingSetBytes)
    {
        ManagedBytes = managedBytes;
        WorkingSetBytes = workingSetBytes;
    }

    /// <summary>Forces a GC collection and captures current managed and working-set memory sizes.</summary>
    public static MemorySnapshot Capture()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return new MemorySnapshot(
            GC.GetTotalMemory(forceFullCollection: false),
            Environment.WorkingSet);
    }

    /// <summary>Computes the memory delta relative to an earlier <paramref name="previous"/> snapshot.</summary>
    public MemoryDelta DeltaFrom(MemorySnapshot previous)
    {
        return new MemoryDelta(
            ManagedBytes - previous.ManagedBytes,
            WorkingSetBytes - previous.WorkingSetBytes);
    }
}

/// <summary>
/// Signed difference in managed heap and working-set memory between two <see cref="MemorySnapshot"/> instances.
/// </summary>
public readonly struct MemoryDelta
{
    /// <summary>Gets the change in managed heap bytes.</summary>
    public long ManagedDelta { get; }
    /// <summary>Gets the change in process working-set bytes.</summary>
    public long WorkingSetDelta { get; }

    /// <summary>Initializes a new <see cref="MemoryDelta"/>.</summary>
    public MemoryDelta(long managedDelta, long workingSetDelta)
    {
        ManagedDelta = managedDelta;
        WorkingSetDelta = workingSetDelta;
    }

    /// <summary>Formats the memory delta alongside total managed and working-set sizes in megabytes.</summary>
    public string Format(long totalManaged, long totalWorkingSet)
    {
        static string Sig(long bytes) => bytes switch
        {
            >= 0 => $"+{bytes / (1024.0 * 1024.0):F1}M",
            < 0 => $"{bytes / (1024.0 * 1024.0):F1}M"
        };

        static string Total(long bytes) => $"{bytes / (1024.0 * 1024.0):F1}M";

        return $"{Sig(ManagedDelta),10} managed, {Sig(WorkingSetDelta),9} WS  | total: {Total(totalManaged),7} / {Total(totalWorkingSet),7}";
    }
}
