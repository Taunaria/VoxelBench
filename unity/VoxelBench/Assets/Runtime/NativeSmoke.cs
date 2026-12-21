using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;

namespace VoxelBench
{
    internal static class NativeSmoke
    {
        private const int Batch = 16, Samples = 5, Warmup = 3;

        [Serializable]
        internal sealed class Row
        {
            public B01.Result Case;
            public string Variant, Path;
            public int CallsPerSample = Batch, VerifiedCalls;
            public long WarmupTicks;
            public long[] SampleTicks = new long[Samples];
            public int[] ReturnSums = new int[Samples];
            public long HeapDeltaBytes, ThreadAllocatedBytes = -1;
        }

        [Serializable]
        internal sealed class Report
        {
            public string RunId, Backend, Unity, Dataset, Revision, ManifestSha256;
            public bool Development, Burst;
            public int CellsChecked, QueriesChecked, WarmupCalls = Warmup;
            public long TimerHz = Stopwatch.Frequency, ValidationTicks, PreparationTicks, CopyTicks;
            public long HeapControlBytes, ThreadControlBytes = -1;
            public List<Row> Cases = new List<Row>();
        }

        // A heap delta is not a per-thread allocation counter. Keep both controls visible.
        private static void Calibrate(Report report)
        {
            long heap = GC.GetTotalMemory(false);
#if !ENABLE_IL2CPP
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            var probe = new byte[65536];
#if !ENABLE_IL2CPP
            report.ThreadControlBytes = GC.GetAllocatedBytesForCurrentThread() - before;
#endif
            report.HeapControlBytes = GC.GetTotalMemory(false) - heap;
            GC.KeepAlive(probe);
        }

        internal static void Check(int actual, int expected, Execution path, bool burst)
        {
            if (actual != expected) throw new InvalidDataException("Incorrect native result");
            if (path != (burst ? Execution.WithBurst : Execution.WithoutBurst))
                throw new InvalidDataException("Missing or unexpected Burst execution");
        }

        private static void Measure(Report report, NativeChunks owner, Operation op, bool packed, Row row)
        {
            var results = new int[Batch];
            var paths = new Execution[Batch];
            long Time(int calls, out int sum)
            {
                Array.Clear(paths, 0, paths.Length);
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < calls; i++)
                    results[i] = owner.Read(op, packed, out paths[i]);
                long ticks = Stopwatch.GetTimestamp() - start;
                sum = 0;
                for (int i = 0; i < calls; i++)
                {
                    Check(results[i], row.Case.Expected, paths[i], report.Burst);
                    sum += results[i];
                }
                row.VerifiedCalls += calls;
                return ticks;
            }

            row.WarmupTicks = Time(Warmup, out _);
            long heap = GC.GetTotalMemory(false);
#if !ENABLE_IL2CPP
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            for (int i = 0; i < Samples; i++)
                row.SampleTicks[i] = Time(Batch, out row.ReturnSums[i]);
#if !ENABLE_IL2CPP
            if (report.ThreadControlBytes >= 65536)
                row.ThreadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
#endif
            row.HeapDeltaBytes = GC.GetTotalMemory(false) - heap;
            report.Cases.Add(row);
        }

        internal static Report Execute(string root, string id, string backend, bool burst)
        {
            long start = Stopwatch.GetTimestamp();
            var data = B01.Verify(root, out var files);
            var report = new Report
            {
                ValidationTicks = Stopwatch.GetTimestamp() - start,
                RunId = id, Backend = backend, Unity = Application.unityVersion,
                Development = UnityEngine.Debug.isDebugBuild, Burst = burst,
                Dataset = data.Dataset, ManifestSha256 = data.ManifestSha256, Revision = data.Revision,
                CellsChecked = data.Cells, QueriesChecked = data.Queries
            };
            var owners = new List<NativeChunks>(4);
            var reads = new List<(NativeChunks owner, Operation op, bool packed, Row row)>();
            try
            {
                foreach (var group in data.Cases.GroupBy(c => (c.Edge, c.Pattern)))
                {
                    var (edge, pattern) = group.Key;
                    start = Stopwatch.GetTimestamp();
                    var state = new PlayerSmoke.State(files, edge, pattern);
                    var full = files[$"datasets/B01/{edge}-{pattern}.full.bin"];
                    report.PreparationTicks += Stopwatch.GetTimestamp() - start;
                    start = Stopwatch.GetTimestamp();
                    var owner = new NativeChunks(edge, edge, edge, full, state.Words, state.Queries);
                    owners.Add(owner);
                    report.CopyTicks += Stopwatch.GetTimestamp() - start;
                    owner.Verify(files[$"datasets/B01/{edge}-{pattern}.answers.bin"]);
                    foreach (var c in group)
                    foreach (bool packed in new[] { false, true })
                    {
                        var op = (Operation)Enum.Parse(typeof(Operation), c.Operation);
                        int actual = owner.Read(op, packed, out var path);
                        Check(actual, c.Expected, path, burst);
                        var row = new Row
                        {
                            Case = c, Variant = packed ? "NativeBinaryChunk" : "NativeFullChunk",
                            Path = path.ToString(), VerifiedCalls = 1
                        };
                        reads.Add((owner, op, packed, row));
                    }
                }
                Calibrate(report);
                foreach (var read in reads)
                    Measure(report, read.owner, read.op, read.packed, read.row);
                return report;
            }
            finally
            {
                foreach (var owner in owners) owner.Dispose();
            }
        }
    }
}
