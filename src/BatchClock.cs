using System.Diagnostics;

namespace VoxelBench;

// v2: one stopwatch interval covers an integer number of complete, repeatable units.
internal static class BatchClock
{
    internal static readonly long StepTicks = Resolution();

    private static long Resolution()
    {
        long best = long.MaxValue, last = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8192; i++)
        {
            long next = Stopwatch.GetTimestamp();
            if (next > last) best = Math.Min(best, next - last);
            last = next;
        }
        return best < long.MaxValue ? best : throw new InvalidOperationException("No clock progression");
    }

    internal static (long Ticks, long Bytes) Measure(int batch, Action action, Action? restore = null)
    {
        if (batch < 1) throw new ArgumentOutOfRangeException(nameof(batch));
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int j = 0; j < batch; j++)
        {
            action();
            // The reported unit for an edit is a full apply/restore cycle.
            restore?.Invoke();
        }
        long elapsed = Stopwatch.GetTimestamp() - start;
        return (elapsed, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
