using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace VoxelBench.D3;

// Diagnostic probe. The exported individual samples are not a performance recommendation.
internal static class FieldProbe
{
    internal sealed record Sample(string Operation, long Ticks, long AllocatedBytes, int Batch = 1);
    internal sealed record Case(string Scenario, int Phase, int Edge, int Variant, int Count, string Hash,
        int Switches, MemoryReport.Storage Heap, double? RetainedBytes, Sample[] Samples,
        string TimedLayout, string FreshHeapLayout);
    internal sealed record TraceCase(string Scenario, int Edge, int Variant, int FinalCount, int Switches,
        MemoryReport.Storage? Heap, double? RetainedBytes, Sample[] Samples);
    internal sealed record Run(int Series, int ProcessId, string FixtureSha256, string Runtime, string Os, int ProcessorCount,
        long TimestampFrequency, DateTimeOffset Started, DateTimeOffset Finished, MemoryReport.Control Calibration, Case[] Cases, TraceCase[] Traces, int Method, long ClockStepTicks, int LayoutWarmups, long TimerOverheadP95Ticks);

    internal static StoreFacade DensityTrace(int edge, int variant, int[] indices, int[] phases)
    {
        var store = new StoreFacade(512, 384, edge, variant, 4096, 2048, considerFootprint: true);
        int count = 0;
        foreach (int target in phases)
        {
            for (int i = count; i < target; i++) store.Put(indices[i], new(ChangeKind.Set, 1));
            for (int i = count - 1; i >= target; i--) store.Put(indices[i], default);
            if (store.Count != target || (target > 0 && store.Get(indices[target - 1]) != new Change(ChangeKind.Set, 1)) ||
                (target < indices.Length && store.Get(indices[target]).Kind != ChangeKind.Missing))
                throw new InvalidDataException("D1 trace mismatch");
            count = target;
        }
        if (store.Switches != (variant == 3 ? 2 : 0)) throw new InvalidDataException("D1 switch mismatch");
        return store;
    }

    internal static InstanceChanges InstanceTrace(int variant)
    {
        var placements = new InstanceChanges(variant);
        for (byte value = 8; value <= 17; value++)
        {
            placements.Put(3, 1, 0, 0, new(ChangeKind.Set, value));
            if (placements.Count(3) != 1 || placements.Get(3, 1, 0, 0) != new Change(ChangeKind.Set, value))
                throw new InvalidDataException("Instance write mismatch");
            for (int i = 0; i < 8; i++)
                if (i != 3 && placements.Get(i, 1, 0, 0).Kind != ChangeKind.Missing)
                    throw new InvalidDataException("Instance isolation mismatch");
        }
        if (placements.WorldX(3, 1) != -7) throw new InvalidDataException("Instance origin mismatch");
        placements.MirrorX(3);
        if (placements.WorldX(3, 1) != -6 || placements.Get(3, 1, 0, 0) != new Change(ChangeKind.Set, 17))
            throw new InvalidDataException("Instance mirror mismatch");
        placements.Put(3, 1, 0, 0, default);
        if (placements.Count(3) != 0) throw new InvalidDataException("Instance reset mismatch");
        return placements;
    }

    internal static int[] VolumePositions(bool scattered) => Enumerable.Range(0, 48)
        .Select(i => scattered ? (int)((1139 + 8191L * i) % VolumeStore.Length)
            : i % 4 + 64 * (i / 4 % 4 + 64 * (i / 16))).ToArray();

    internal static VolumeFacade VolumeTrace(int edge, int variant, int[] positions)
    {
        var store = new VolumeFacade(edge, variant);
        foreach (int position in positions) store.Put(position, new(ChangeKind.Set, 1));
        if (store.Count != positions.Length) throw new InvalidDataException("Volume set count");
        for (int i = 0; i < positions.Length; i++)
            store.Put(positions[i], i % 3 == 0 ? new(ChangeKind.Set, 0) :
                i % 3 == 1 ? new(ChangeKind.Remove, 0) : new(ChangeKind.Clear, 0));
        for (int i = 0; i < positions.Length; i++)
        {
            var expected = i % 3 == 0 ? new Change(ChangeKind.Set, 0) :
                i % 3 == 1 ? new Change(ChangeKind.Remove, 0) : new Change(ChangeKind.Clear, 0);
            if (store.Get(positions[i]) != expected) throw new InvalidDataException("Volume state mismatch");
        }
        for (int i = positions.Length - 1; i >= 0; i--) store.Put(positions[i], default);
        if (store.Count != 0 || store.Switches != 0) throw new InvalidDataException("Volume reset mismatch");
        return store;
    }

    internal static Run Measure(string path, int repetitions, int series, bool singleRange = false)
    {
        if (repetitions is < 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(repetitions));
        if (series is < 1 or > 24) throw new ArgumentOutOfRangeException(nameof(series));
        byte[] fixture = File.ReadAllBytes(path);
        string hash = Convert.ToHexStringLower(SHA256.HashData(fixture));
        if (hash != "5a559e70b32f78ef0b8965559672f4effdace8dbd1a236729d5d3e236f2ef804")
            throw new InvalidDataException("D1 fixture checksum mismatch");
        using var doc = JsonDocument.Parse(fixture);
        var fixtureSeries = doc.RootElement.GetProperty("field").GetProperty("series");
        // Give every process the same cold-start path before the rotated
        // case order. Each measured cell retains its own original warm-up.
        int warmups = 0;
        if (repetitions > 0)
        {
            int[] addresses = Enumerable.Range(0, 196608).Select(i => (int)((1092 + 65537L * i) % 196608)).ToArray();
            foreach (int side in new[] {16, 32, 64})
            for (int layout = 0; layout < 4; layout++)
            {
                DensityTrace(side, layout, addresses, [48, 12288, 98304, 196608, 98304, 12288, 48, 0]);
                warmups++;
            }
        }
        var step = BatchClock.StepTicks;
        Action empty = static () => { };
        for (int i = 0; i < 32; i++) BatchClock.Measure(1, empty);
        var overhead = Enumerable.Range(0, 128).Select(_ => BatchClock.Measure(1, empty).Ticks).Order().ToArray()[121];
        var start = DateTimeOffset.UtcNow;
        var calibration = repetitions == 0 ? new MemoryReport.Control(0, 0) : M6.Probe.Calibrate();
        var cases = new List<Case>();
        var traces = new List<TraceCase>();
        foreach (string scenario in new[] { "compact", "scatter", "density" })
        foreach (int edge in new[] { 16, 32, 64 })
        foreach (int variant in Enumerable.Range(0, 4).Select(i => (i + series - 1) % 4))
        {
            var source = fixtureSeries.GetProperty(scenario);
            int[] indices = scenario == "density"
                ? Enumerable.Range(0, 196608).Select(i => (int)((1092 + 65537L * i) % 196608)).ToArray()
                : source.GetProperty("indices").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            var fixedStore = variant < 3 ? new ChangeStore(512, 384, edge, (Layout)variant) : null;
            var adaptive = variant == 3 ? new AdaptiveStore(512, 384, edge, 4096, 2048, considerFootprint: true) : null;
            void Put(int index, Change c) { if (fixedStore != null) fixedStore.Put(index, c); else adaptive!.Put(index, c); }
            Change Get(int index) => fixedStore?.Get(index) ?? adaptive!.Get(index);
            int count = 0;
            string currentHash = "";
            foreach (var phase in source.GetProperty("phases").EnumerateArray())
            {
                int target = phase.GetProperty("n").GetInt32();
                for (int i = count; i < target; i++) Put(indices[i], new(ChangeKind.Set, 1));
                for (int i = count - 1; i >= target; i--) Put(indices[i], default);
                count = target;
                var bytes = new byte[196608];
                for (int i = 0; i < bytes.Length; i++)
                {
                    var value = Get(i);
                    if (value.Kind is not (ChangeKind.Set or ChangeKind.Missing)) throw new InvalidDataException("Unexpected state");
                    bytes[i] = value.Kind == ChangeKind.Set ? value.Value : (byte)0;
                }
                currentHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                if (currentHash != phase.GetProperty("sha256").GetString()) throw new InvalidDataException("D1 field mismatch");
                if ((fixedStore?.Count ?? adaptive!.Count) != target) throw new InvalidDataException("D1 count mismatch");
            }
            // Zero repetitions is a correctness-only check, with no timing or heap sampling.
            if (repetitions == 0) continue;
            // Repeat the sequence for measurement, retaining only phases with 48 or more entries.
            int phaseNumber = 0;
            foreach (var phase in source.GetProperty("phases").EnumerateArray())
            {
            int target = phase.GetProperty("n").GetInt32();
            for (int i = count; i < target; i++) Put(indices[i], new(ChangeKind.Set, 1));
            for (int i = count - 1; i >= target; i--) Put(indices[i], default);
            count = target;
            int measuredPhase = phaseNumber++;
            if (count < 48) continue;
            var measuredState = new byte[196608];
            for (int i = 0; i < measuredState.Length; i++)
                measuredState[i] = Get(i).Kind == ChangeKind.Set ? Get(i).Value : (byte)0;
            currentHash = Convert.ToHexStringLower(SHA256.HashData(measuredState));
            if (currentHash != phase.GetProperty("sha256").GetString()) throw new InvalidDataException("Measured state mismatch");
            if ((fixedStore?.Count ?? adaptive!.Count) != count) throw new InvalidDataException("Measured count mismatch");
            int expectedRange = 0;
            for (int z = 0; z < 64; z++)
                for (int x = 0; x < 64; x++) expectedRange += measuredState[x + 512 * z];
            int actualRange = fixedStore?.CountRange(0, 0, 64, 64) ?? adaptive!.CountRange(0, 0, 64, 64);
            if (actualRange != expectedRange) throw new InvalidDataException("Range mismatch");
            var verifiedCopy = fixedStore?.ConvertTo(Layout.Full) ?? adaptive!.CopyTo(Layout.Full);
            for (int i = 0; i < measuredState.Length; i++)
                if (verifiedCopy.Get(i) != Get(i)) throw new InvalidDataException("Conversion mismatch");
            int sink = 0;
            void Read() { for (int i = 0; i < 48; i++) sink += Get(indices[i]).Value; }
            void Write() { for (int i = 0; i < 48; i++) Put(indices[i], new(ChangeKind.Set, 2)); }
            void ResetWrites() { for (int i = 0; i < 48; i++) Put(indices[i], new(ChangeKind.Set, 1)); }
            void RemoveChanges() { for (int i = 0; i < 48; i++) Put(indices[i], default); }
            void Range() { sink += fixedStore?.CountRange(0, 0, 64, 64) ?? adaptive!.CountRange(0, 0, 64, 64); }
            void ConvertState() { var copy = fixedStore?.ConvertTo(Layout.Full) ?? adaptive!.CopyTo(Layout.Full); sink += copy.Count; }
            var samples = new List<Sample>();
            void Measure(string name, int batch, Action operation, Action? reset = null)
            {
                for (int i = -8; i < repetitions; i++)
                {
                    var (ticks, bytes) = BatchClock.Measure(batch, operation, reset);
                    if (i >= 0) samples.Add(new(name, ticks, bytes, batch));
                }
            }
            Measure("read48", 256, Read);
            Measure("write48", 64, Write, ResetWrites);
            Measure("reset48", 64, RemoveChanges, ResetWrites);
            RemoveChanges();
            Measure("insert48", 64, ResetWrites, RemoveChanges);
            ResetWrites();
            Measure("range64x64", singleRange ? 1 : 2, Range);
            Measure("convert-full", 1, ConvertState);
            for (int i = 0; i < measuredState.Length; i++)
                if (Get(i) != (measuredState[i] == 0 ? default : new Change(ChangeKind.Set, measuredState[i])))
                    throw new InvalidDataException("State changed during measurement");
            GC.KeepAlive(sink);
            // Preserve v2's fresh-build heap metric. Hysteresis can leave the
            // live field in a different layout on the descending arm.
            Layout fresh = (Layout)variant;
            object Create()
            {
                var store = new StoreFacade(512, 384, edge, variant, 4096, 2048, considerFootprint: true);
                for (int i = 0; i < count; i++) store.Put(indices[i], new(ChangeKind.Set, 1));
                if (variant == 3) fresh = store.Switches == 0 ? Layout.Sparse : Layout.Blocks;
                return store;
            }
            var heap = M6.Probe.MeasureHeap(4, count, 196608, 0, Create);
            cases.Add(new(scenario, measuredPhase, edge, variant, fixedStore?.Count ?? adaptive!.Count,
                currentHash, adaptive?.Switches ?? 0, heap, MemoryReport.Retained(heap, 4), samples.ToArray(),
                (adaptive?.Layout ?? (Layout)variant).ToString(), fresh.ToString()));
            }
        }
        if (repetitions > 0)
        {
            int[] indices = Enumerable.Range(0, 196608).Select(i => (int)((1092 + 65537L * i) % 196608)).ToArray();
            int[] phases = [48, 12288, 98304, 196608, 98304, 12288, 48, 0];
            foreach (int edge in new[] { 16, 32, 64 })
            foreach (int variant in Enumerable.Range(0, 4).Select(i => (i + series - 1) % 4))
            {
                DensityTrace(edge, variant, indices, phases); // correctness and warm-up before samples
                var samples = new List<Sample>();
                StoreFacade? last = null;
                for (int i = 0; i < Math.Min(repetitions, 5); i++)
                {
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    long ticks = Stopwatch.GetTimestamp();
                    last = DensityTrace(edge, variant, indices, phases);
                    ticks = Stopwatch.GetTimestamp() - ticks;
                    bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    samples.Add(new("density-trace", ticks, bytes));
                }
                traces.Add(new("density", edge, variant, last!.Count, last.Switches, null, null, samples.ToArray()));
            }
            foreach (int variant in Enumerable.Range(0, 4).Select(i => (i + series - 1) % 4))
            {
                var samples = new List<Sample>();
                void Invoke() => GC.KeepAlive(InstanceTrace(variant));
                for (int i = -2; i < Math.Min(repetitions, 5); i++)
                {
                    var (ticks, bytes) = BatchClock.Measure(64, Invoke);
                    if (i >= 0) samples.Add(new("instance-trace", ticks, bytes, 64));
                }
                traces.Add(new("instances", 0, variant, 0, 0, null, null, samples.ToArray()));
            }
            foreach (bool scattered in new[] { false, true })
            foreach (int edge in new[] { 16, 32, 64 })
            foreach (int variant in Enumerable.Range(0, 4).Select(i => (i + series - 1) % 4))
            {
                var positions = VolumePositions(scattered);
                var samples = new List<Sample>();
                VolumeFacade? last = null;
                void Invoke() => last = VolumeTrace(edge, variant, positions);
                for (int i = -2; i < Math.Min(repetitions, 5); i++)
                {
                    var (ticks, bytes) = BatchClock.Measure(8, Invoke);
                    if (i >= 0) samples.Add(new("volume-trace", ticks, bytes, 8));
                }
                object Create()
                {
                    var store = new VolumeFacade(edge, variant);
                    foreach (int position in positions) store.Put(position, new(ChangeKind.Set, 1));
                    return store;
                }
                var heap = M6.Probe.MeasureHeap(4, positions.Length, VolumeStore.Length, 0, Create);
                traces.Add(new(scattered ? "volume-scatter" : "volume-compact", edge, variant,
                    last!.Count, last.Switches, heap, MemoryReport.Retained(heap, 4), samples.ToArray()));
            }
        }
        return new(series, Environment.ProcessId, hash, RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription,
            Environment.ProcessorCount, Stopwatch.Frequency, start, DateTimeOffset.UtcNow, calibration, cases.ToArray(), traces.ToArray(), 2, step, warmups, overhead);
    }
}
