using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;
using VoxelBench.Managed;

namespace VoxelBench
{
    internal static class Lifecycle
    {
        [Serializable]
        internal struct Step
        {
            public int Version, Changed, Occupied, CopiedBytes, ReservedBytes, HeldBytes, Sum;
            public long UpdateTicks, TransferTicks, ScheduleTicks, CompleteTicks, ComputeTicks, TotalTicks;
        }

        [Serializable]
        internal sealed class Sequence
        {
            public Step[] Steps = new Step[4];
            public long TotalTicks, ThreadBytes = -1, HeapDelta;
        }

        [Serializable]
        internal sealed class Row
        {
            public B01.Result Case;
            public string Layout, Route;
            public int Chunks, Batch, PayloadBytes;
            public Sequence Precheck, Warmup;
            public Sequence[] Samples = new Sequence[3];
        }

        [Serializable]
        internal sealed class Report
        {
            public string RunId, Backend, Unity, Dataset, Revision, ManifestSha256, LifecycleProfile, Strategy;
            public bool Development, Burst;
            public int CellsChecked, QueriesChecked, Workers;
            public long TimerHz = Stopwatch.Frequency, ThreadControlBytes = -1;
            public List<Row> Cases = new List<Row>();
        }

        private static long Allocated()
        {
#if ENABLE_IL2CPP
            return -1;
#else
            return GC.GetAllocatedBytesForCurrentThread();
#endif
        }

        // Derive expectations from the original B01 bytes, independently of the incremental writes.
        internal static byte[] Snapshot(byte[] original, int version)
        {
            byte[] result = (byte[])original.Clone();
            for (int j = 0; j < result.Length; j++)
                if ((version >= 1 && (j == 63 || j == 64)) != (version == 2)) result[j] ^= 1;
            return result;
        }

        internal static Sequence Run(B01.Result c, PlayerSmoke.State state, byte[] original, bool packed,
            Strategy strategy, Route route, int n, int batch, bool precheck, bool calibrated, bool burst)
        {
            var op = (Operation)Enum.Parse(typeof(Operation), c.Operation);
            var sequence = new Sequence();
            int volume = original.Length;
            bool managed = strategy == Strategy.Managed;
            // Each participant starts with independent, already resident P10 input.
            var words = packed ? new ulong[n][] : null;
            var cells = !packed && !managed ? new byte[n][] : null;
            var flags = !packed && managed ? new bool[n][] : null;
            for (int i = 0; i < n; i++)
            {
                if (packed) words[i] = (ulong[])state.Words.Clone();
                else if (managed) flags[i] = (bool[])state.Cells.Clone();
                else cells[i] = (byte[])original.Clone();
            }
            var output = new ChunkBatch.Result[4][];
            for (int i = 0; i < output.Length; i++) output[i] = new ChunkBatch.Result[n];
            ChunkBatch.Transfer owner = null;
            long heap = GC.GetTotalMemory(false);
            long allocated = Allocated();
            long begin = Stopwatch.GetTimestamp();
            try
            {
                for (int k = 0; k < 4; k++)
                {
                    long start = Stopwatch.GetTimestamp();
                    ref Step step = ref sequence.Steps[k];
                    step.Version = Math.Max(0, k - 1);
                    step.Changed = k == 2 ? 2 : k == 3 ? volume : 0;
                    if (k >= 2)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            if (packed)
                            {
                                if (k == 2)
                                {
                                    words[i][0] ^= 1UL << 63;
                                    words[i][1] ^= 1UL;
                                }
                                else for (int j = 0; j < words[i].Length; j++) words[i][j] = ~words[i][j];
                            }
                            else
                            {
                                int first = k == 2 ? 63 : 0;
                                for (int j = first; j < first + step.Changed; j++)
                                    if (managed) flags[i][j] = !flags[i][j];
                                    else cells[i][j] ^= 1;
                            }
                        }
                    }
                    long updated = Stopwatch.GetTimestamp();
                    step.UpdateTicks = updated - start;
                    if (managed)
                    {
                        step.ScheduleTicks = step.CompleteTicks = -1;
                        for (int i = 0; i < n; i++)
                        {
                            int value = op switch
                            {
                                Operation.IsSet when packed => Kernels.Hits(words[i], state.Queries, c.Edge, c.Edge),
                                Operation.IsSet => Kernels.Hits(flags[i], state.Queries, c.Edge, c.Edge),
                                Operation.CountSetBits when packed => Kernels.CountSet(words[i], volume),
                                Operation.CountSetBits => Kernels.CountSet(flags[i]),
                                _ when packed => Kernels.CountClear(words[i], volume),
                                _ => Kernels.CountClear(flags[i])
                            };
                            output[k][i] = new ChunkBatch.Result
                                { Index = i, Writes = 1, Value = value, Path = Execution.WithoutBurst };
                        }
                        step.ComputeTicks = Stopwatch.GetTimestamp() - updated;
                    }
                    else
                    {
                        owner ??= new ChunkBatch.Transfer(c.Edge, op, n, packed, state.Queries);
                        step.CopiedBytes = owner.Sync(step.Version, strategy == Strategy.Ranges, cells, words);
                        step.ReservedBytes = owner.Capacity;
                        step.TransferTicks = Stopwatch.GetTimestamp() - updated;
                        var timing = owner.Read(step.Version, route, batch, output[k]);
                        step.ScheduleTicks = timing.ScheduleTicks;
                        step.CompleteTicks = timing.CompleteTicks;
                        step.ComputeTicks = timing.TotalTicks;
                    }
                    foreach (var item in output[k]) step.Sum += item.Value;
                    step.TotalTicks = Stopwatch.GetTimestamp() - start;
                    if (precheck)
                    {
                        var reference = Snapshot(original, step.Version);
                        if (!managed) owner.Verify(reference);
                        else for (int i = 0; i < n; i++)
                        for (int j = 0; j < volume; j++)
                            if ((packed ? Kernels.IsSet(words[i], j) : flags[i][j]) != (reference[j] == 1))
                                throw new InvalidDataException("Stale reference input");
                    }
                    if (owner != null && (strategy == Strategy.Fresh || k == 3))
                    {
                        owner.Dispose();
                        if (!owner.Released) throw new InvalidDataException("Unreleased buffers");
                        owner = null;
                    }
                    step.HeldBytes = owner?.Capacity ?? 0;
                }
            }
            finally { owner?.Dispose(); }
            sequence.TotalTicks = Stopwatch.GetTimestamp() - begin;
            if (calibrated) sequence.ThreadBytes = Allocated() - allocated;
            sequence.HeapDelta = GC.GetTotalMemory(false) - heap;

            for (int k = 0; k < 4; k++)
            {
                ref Step step = ref sequence.Steps[k];
                var reference = Snapshot(original, step.Version);
                step.Occupied = reference.Count(b => b == 1);
                int expected = op == Operation.IsSet ? Enumerable.Range(0, 1024).Sum(j => reference[j % volume])
                    : op == Operation.CountSetBits ? step.Occupied : volume - step.Occupied;
                for (int i = 0; i < n; i++)
                {
                    var item = output[k][i];
                    if (item.Writes != 1 || item.Index != i) throw new InvalidDataException("Missing result");
                    NativeSmoke.Check(item.Value, expected, item.Path, !managed && burst);
                }
            }
            return sequence;
        }

        internal static Report Execute(string root, string id, string backend, string profile, string strategyName)
        {
            if (profile != "smoke" && profile != "development") throw new ArgumentException("Unknown profile");
            var strategy = (Strategy)Enum.Parse(typeof(Strategy), strategyName);
            var data = B01.Verify(root, out var files);
            var report = new Report
            {
                RunId = id, Backend = backend, Unity = Application.unityVersion, Strategy = strategyName,
                Development = UnityEngine.Debug.isDebugBuild, Burst = Unity.Burst.BurstCompiler.IsEnabled,
                Dataset = data.Dataset, ManifestSha256 = data.ManifestSha256, Revision = data.Revision,
                CellsChecked = data.Cells, QueriesChecked = data.Queries, LifecycleProfile = profile,
                Workers = JobsUtility.JobWorkerCount
            };
            long before = Allocated();
            var probe = new byte[65536];
            report.ThreadControlBytes = before < 0 ? -1 : Allocated() - before;
            GC.KeepAlive(probe);
            bool smoke = profile == "smoke";
            foreach (var c in data.Cases)
            {
                if (smoke && (c.Edge != 8 || c.Pattern != "Sparse" || c.Operation != "CountSetBits")) continue;
                var state = new PlayerSmoke.State(files, c.Edge, c.Pattern);
                string name = $"datasets/B01/{c.Edge}-{c.Pattern}";
                var original = files[name + ".full.bin"];
                state.Verify(c.Edge, files[name + ".answers.bin"]);
                foreach (int n in smoke ? new[] { 16 } : new[] { 1, 16, 256 })
                foreach (bool packed in new[] { false, true })
                foreach (Route route in Enum.GetValues(typeof(Route)))
                {
                    if (strategy == Strategy.Managed && route != Route.Direct) continue;
                    int batch = route == Route.Parallel ? Math.Min(n, 3) : 0;
                    Sequence Measure(bool check) => Run(c, state, original, packed, strategy, route, n, batch,
                        check, report.ThreadControlBytes >= 65536, true);
                    var row = new Row
                    {
                        Case = c, Layout = packed ? "Words" : "Linear", Route = route.ToString(),
                        Chunks = n, Batch = batch, PayloadBytes = n * (packed ? original.Length / 8 : original.Length),
                        Precheck = Measure(true), Warmup = Measure(false)
                    };
                    for (int j = 0; j < row.Samples.Length; j++) row.Samples[j] = Measure(false);
                    report.Cases.Add(row);
                }
            }
            if (JobsUtility.JobWorkerCount != report.Workers) throw new InvalidDataException("Worker count changed");
            return report;
        }
    }
}
