using System.Runtime;

namespace DreamSpiral.Core;

internal static class MemoryTrimmer
{
    private static int _trimming;

    /// <summary>
    /// Runs a single non-reentrant background LOH/Gen2 compaction after heavy route searches
    /// without stalling subsequent searches or evicting active UI pages.
    /// </summary>
    public static void TrimBackground()
    {
        if (Interlocked.CompareExchange(ref _trimming, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: true);
            }
            catch
            {
                // Best-effort trim only
            }
            finally
            {
                Volatile.Write(ref _trimming, 0);
            }
        });
    }
}
