using System.Diagnostics;
using System.Runtime.CompilerServices;
using VoxelBench.Spatial;
using static VoxelBench.MemoryReport;

namespace VoxelBench.M6;

internal sealed record Sample(string Pattern, string Operation, int Count, long Ticks, long Bytes, string Sha256);
internal sealed record Trial(string Variant, int Series, int Pid, DateTimeOffset Start, DateTimeOffset End,
    Model Model, Control Calibration, Storage[] Heaps, Sample[] Samples, long? PeakBytes);

internal static class Probe
{
    internal const int Roots = 8;
    internal static readonly int[] Counts = [0, 1, 128];

    private static long Live()
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        var info = GC.GetGCMemoryInfo();
        return info.HeapSizeBytes - info.FragmentedBytes;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Fill(Span<object> roots, Func<object> create)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < roots.Length; i++) roots[i] = create();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    internal static Control Calibrate()
    {
        object[] roots = new object[64];
        Func<object> create = () => new byte[4096];
        Fill(roots.AsSpan(0, 1), create);
        if (Fill(Span<object>.Empty, create) != 0) throw new InvalidDataException("M6 idle allocation");
        Array.Clear(roots);
        Live();
        long baseline = Live();
        long allocated = Fill(roots, create);
        long held = Live() - baseline;
        GC.KeepAlive(roots);
        if (held != allocated || allocated != 64 * (4096 + 24))
            throw new InvalidDataException($"M6 calibration {allocated} allocated, {held} held.");
        return new(allocated, held);
    }

    private static Storage Measure(Variant variant, Model model, int changes)
    {
        return MeasureHeap(Roots, changes, World.Cells * 10, model.Payload, () =>
        {
            var world = World.Create(variant);
            Scenario.All[2].Apply(world, changes);
            return world;
        });
    }

    internal static Storage MeasureHeap(int count, int changes, int dense, int payload, Func<object> create)
    {
        object[] roots = new object[count * 2];
        Live();
        long empty = Live();
        long first = Fill(roots.AsSpan(0, count), create);
        long single = Live();
        long second = Fill(roots.AsSpan(count), create);
        long both = Live();
        Array.Clear(roots);
        long released = Live();
        GC.KeepAlive(roots);
        return new(changes, dense, payload, 0, 0,
            empty, single, both, released, first, second);
    }

    // One warm-up replay verifies every output before the timed replay. All buffers
    // for the input and readback are outside the measured interval.
    internal static Sample[] Replay(Variant variant, Scenario s)
    {
        var world = World.Create(variant);
        var shape = world.Shape;
        int n = s.Points.Length;
        var answers = new Value[n];
        FacePatch[] faces = [];
        Func<FineCell, VisibleVoxel?> lookup = p => world.Read(p).Visible;
        s.Check(world, 0);
        s.Apply(world, 1);
        s.Check(world, 1);
        s.Remove(world);
        var samples = new List<Sample>();
        for (int iteration = 0; iteration < 2; iteration++)
        {
            s.Check(world, 0);
            Time("Write", n, () => s.Apply(world, n));
            s.Check(world, n);
            Time("Read", n, () =>
            {
                for (int i = 0; i < n; i++) answers[i] = world.Read(s.Points[i]);
            });
            for (int i = 0; i < n; i++)
                if (answers[i] != Scenario.Expected(s.Points[i], s.Edits[i]))
                    throw new InvalidDataException($"{s.Name} read {i} mismatch at {s.Points[i]}.");
            if (s.Name == "Boundary")
            {
                Time("Face", 1, () => faces = VoxelFaces.Query(Scenario.Left, Face.PlusX, Scenario.FineGrid, lookup, 2));
                s.CheckFaces(faces);
            }
            s.Check(world, n);
            Time("Paint", n, () => s.Paint(world, verify: iteration == 0));
            s.Check(world, n, painted: true);
            Time("Remove", n, () => s.Remove(world));
            s.Check(world, 0, painted: true);
            world.Paint(false, 7);
            world.Paint(true, 9);
            s.Check(world, 0);

            if (world.Shape != shape) throw new InvalidDataException("M6 storage changed during access.");

            void Time(string operation, int count, Action action)
            {
                if (iteration == 0) { action(); return; }
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                action();
                long ticks = Stopwatch.GetTimestamp() - start;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                samples.Add(new(s.Name, operation, count, ticks, bytes, s.Fingerprint(world)));
            }
        }
        return samples.ToArray();
    }

    internal static Trial Run(Variant variant, int series)
    {
        var start = DateTimeOffset.UtcNow;
        var model = World.Create(variant).Shape;
        var samples = Scenario.All.SelectMany(s => Replay(variant, s)).ToArray();
        var calibration = Calibrate();
        var heaps = Counts.Select(n => Measure(variant, model, n)).ToArray();
        using var process = Process.GetCurrentProcess();
        return new(variant.ToString(), series, Environment.ProcessId, start, DateTimeOffset.UtcNow,
            model, calibration, heaps, samples, process.PeakWorkingSet64 > 0 ? process.PeakWorkingSet64 : null);
    }
}
