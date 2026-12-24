using System.Diagnostics;
using System.Text.Json;
using VoxelBench.D3;

if (args.Length != 2 || !int.TryParse(args[0], out int series) || series is < 1 or > 24 ||
    !int.TryParse(args[1], out int repeats) || repeats is not (3 or 9)) return 2;

int[] indices = Enumerable.Range(0, 196608).Select(i => (1092 + 65537L * i) % 196608).Select(i => (int)i).ToArray();
int[] phases = [48, 12288, 98304, 196608, 98304, 12288, 48, 0];
var results = new List<object>();
var started = DateTimeOffset.UtcNow;
foreach (int edge in new[] {16, 32, 64})
{
    // One excluded warm-up per cell. Rotate across and within processes.
    for (int round = -1; round < repeats; round++)
    for (int slot = 0; slot < 3; slot++)
    {
        int variant = (slot + series + round + 2) % 3;
        var sample = Trace(edge, variant);
        if (round >= 0) results.Add(new {edge, round, slot, variant, sample});
    }
}
Console.WriteLine(JsonSerializer.Serialize(new {series, repeats, started, finished = DateTimeOffset.UtcNow,
    pid = Environment.ProcessId, frequency = Stopwatch.Frequency, results}));
return 0;

object Trace(int edge, int variant)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    var old = variant == 0 ? new LegacyAdaptive(512, 384, edge, 4096, 2048) : null;
    var modern = variant == 0 ? null : new AdaptiveStore(512, 384, edge, 4096, 2048, variant == 2);
    // Same delegate boundary in all three arms. Timestamp only the checkpoint
    // writes, including unsuccessful probes, never the bulk inner loop.
    Action<int, Change> put = old != null ? old.Put : modern!.Put;
    int Count() => old?.Count ?? modern!.Count;
    int Switches() => old?.Switches ?? modern!.Switches;
    Change Read(int i) => old != null ? old.Get(i) : modern!.Get(i);
    int count = 0, promoteAt = 0, demoteAt = 0, next = 4096;
    long up = 0, down = 0;
    foreach (int target in phases)
    {
        while (count < target)
        {
            int stop = Math.Min(next-1, target);
            while (count < stop) put(indices[count++], new(ChangeKind.Set, 1));
            if (count < target)
            {
                long t = Stopwatch.GetTimestamp();
                put(indices[count++], new(ChangeKind.Set, 1));
                up += Stopwatch.GetTimestamp()-t;
                if (Switches() == 1 && promoteAt == 0) promoteAt = count;
                next = promoteAt != 0 ? int.MaxValue : modern!.NextCheck;
            }
        }
        if (count > 2048 && target <= 2048)
        {
            while (count > 2049) put(indices[--count], default);
            long t = Stopwatch.GetTimestamp();
            put(indices[--count], default);
            down = Stopwatch.GetTimestamp()-t;
            if (Switches() == 2) demoteAt = count;
        }
        while (count > target) put(indices[--count], default);
        if (Count() != target || (count > 0 && Read(indices[count-1]) != new Change(ChangeKind.Set, 1)) ||
            (count < indices.Length && Read(indices[count]).Kind != ChangeKind.Missing))
            throw new InvalidDataException("state");
    }
    long ticks = Stopwatch.GetTimestamp()-start;
    long bytes = GC.GetAllocatedBytesForCurrentThread()-before;
    if (Switches() != 2 || promoteAt == 0 || demoteAt != 2048) throw new InvalidDataException("switches");
    return new { ticks, up, down, bytes, promoteAt, demoteAt };
}

// Frozen implementation before the optimization (issue #1171, report #4019).
internal sealed class LegacyAdaptive(int width, int height, int edge, int promote, int demote)
{
    private ChangeStore current = promote > demote && demote >= 0
        ? new ChangeStore(width, height, edge, Layout.Sparse)
        : throw new ArgumentOutOfRangeException(nameof(promote));
    internal Layout Layout { get; private set; } = Layout.Sparse;
    internal int Switches { get; private set; }
    internal int Count => current.Count;
    internal Change Get(int index) => current.Get(index);
    internal int CountRange(int x, int y, int w, int h) => current.CountRange(x, y, w, h);
    internal ChangeStore CopyTo(Layout layout) => current.ConvertTo(layout);

    internal void Put(int index, Change change)
    {
        current.Put(index, change);
        if (Layout == Layout.Sparse && Count >= promote) Switch(Layout.Blocks);
        else if (Layout == Layout.Blocks && Count <= demote) Switch(Layout.Sparse);
    }

    private void Switch(Layout target)
    {
        current = current.ConvertTo(target);
        Layout = target;
        Switches++;
    }
}
