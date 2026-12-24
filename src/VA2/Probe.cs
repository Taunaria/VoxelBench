using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace VoxelBench.VA2;

internal static class Probe
{
    internal record Sample(string Operation, long[] Ticks, long[] Allocations, int Batch);
    internal record Heap(int N, long Empty, long First, long Second, long Released);
    internal record Result(string Name, int Edge, string Format, int Count, int Occupied, int Blocks,
        string Input, string TraceHash, int SaveBytes, long BuildBytes, Heap Memory, List<Sample> Samples);

    private static long Live()
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        var info = GC.GetGCMemoryInfo();
        return info.HeapSizeBytes - info.FragmentedBytes;
    }

    // A separate stack frame prevents the JIT keeping the last graph alive after Clear.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Fill(Span<Store> stores, World world, Layout format, int edge)
    {
        for (int i = 0; i < stores.Length; i++) stores[i] = new(world, format, edge);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Heap Measure(World world, Layout format, int edge)
    {
        int n = format switch
        {
            Layout.Sparse => world.Cells.Count(x => x != 0) < 1000 ? 32 : 1,
            Layout.Active => world.Cells.Count(x => x != 0) < 1000 ? 16 : 2,
            _ => world.Houses == 0 ? 2 : 8
        };
        var stores = new Store[2 * n];
        Live();
        long empty = Live();
        Fill(stores.AsSpan(0, n), world, format, edge);
        long first = Live();
        Fill(stores.AsSpan(n), world, format, edge);
        long second = Live();
        Array.Clear(stores);
        long released = Live();
        GC.KeepAlive(stores);
        return new(n, empty, first, second, released);
    }

    private static Sample Time(string name, int count, int batch, Action action, Action? reset = null)
    {
        long[] ticks = new long[count], bytes = new long[count];
        for (int i = -Math.Min(8, count); i < count; i++)
        {
            var sample = BatchClock.Measure(batch, action, reset);
            if (i >= 0) (ticks[i], bytes[i]) = sample;
        }
        return new(name, ticks, bytes, batch);
    }

    internal static Result RunCase(World world, Layout format, int edge, int repeats, int loads)
    {
        var reference = (ushort[])world.Cells.Clone();
        var reads = Trace.Create(reference.Length, "Read", false, 1139);
        var memory = Measure(world, format, edge);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var store = new Store(world, format, edge);
        long build = GC.GetAllocatedBytesForCurrentThread() - before;
        store.Verify(reference);
        var save = store.Save();
        Store? loaded = null;
        var samples = new List<Sample>();
        long sum = 0;
        samples.Add(Time("Idle", repeats, 16, () =>
        {
            long total = 0;
            foreach (var read in reads) total += store[read.Index];
            sum = total;
        }));
        if (sum != reads.Sum(r => (long)reference[r.Index])) throw new InvalidDataException("Idle");
        // Fixed by input stratum, identical for all formats, independent of the timings.
        int loadBatch = world.Houses != 0 ? 8 : world.Name.EndsWith("-0", StringComparison.Ordinal) ? 64 :
            world.Name is "Block48" or "Spread48" ? 16 : 1;
        samples.Add(Time("Load", loads, loadBatch, () => loaded = Store.Load(save)));
        loaded!.Verify(reference);

        foreach (var edit in world.Actions)
        {
            void Apply()
            {
                foreach (var write in edit.Writes) store[write.Index] = checked((ushort)write.Value);
            }
            void Restore()
            {
                foreach (var write in edit.Writes) store[write.Index] = reference[write.Index];
            }
            int batch = edit.Name switch
            {
                "Water" => 512,
                "Repair" => 1024,
                "Beam" or "Opening" => 128,
                _ => throw new InvalidDataException(edit.Name)
            };
            samples.Add(Time(edit.Name, repeats, batch, Apply, Restore));
            store.Verify(reference);
            Apply();
            foreach (var write in edit.Writes) reference[write.Index] = (ushort)write.Value;
            store.Verify(reference);
            Store.Load(store.Save()).Verify(reference);
        }
        string trace = Trace.Hash([.. reads, .. world.Actions.SelectMany(a => a.Writes)]);
        return new(world.Name, edge, format.ToString(), reference.Length, world.Cells.Count(x => x != 0),
            loaded.Blocks, world.Digest, trace, save.Length, build, memory, samples);
    }

    internal static void Run(string mode, int series, string? selected)
    {
        if (!BitConverter.IsLittleEndian) throw new InvalidDataException("Little endian required");
        bool smoke = mode == "smoke";
        bool found = false;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Profile = $"va2-{mode}-v2", ClockStepTicks = BatchClock.StepTicks, Series = series, Selected = selected, Seed = 1092, ActionSeed = 1139,
            ScaleCm = 50, Stopwatch.Frequency, Runtime = Environment.Version.ToString(),
            Process = Environment.ProcessId, Started = DateTime.UtcNow
        }));
        foreach (var world in World.Matrix())
        {
            if (smoke && world.Name is not ("Block48" or "Spread48" or "B1-1-5")) continue;
            if (selected != null && selected != world.Name) continue;
            found = true;
            var formats = world.Formats;
            foreach (int edge in World.Edges)
            for (int j = 0; j < formats.Length; j++)
            {
                var layout = formats[(j + series - 1) % formats.Length];
                var row = RunCase(world, layout, edge, smoke ? 6 : 32, smoke ? 3 : 20);
                Console.WriteLine(JsonSerializer.Serialize(row));
            }
        }
        if (!found) throw new InvalidDataException("Unbekannte VA2-Welt");
        Console.WriteLine(JsonSerializer.Serialize(new { Ended = DateTime.UtcNow, Complete = true }));
    }
}
