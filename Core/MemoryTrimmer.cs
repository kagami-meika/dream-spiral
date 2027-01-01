using System.Runtime;

namespace DreamSpiral.Core;

internal static class MemoryTrimmer
{
    private static int _trimming;

    /// <summary>
    /// Triggers a single non-reentrant, non-blocking background Gen2 GC after heavy route searches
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
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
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
