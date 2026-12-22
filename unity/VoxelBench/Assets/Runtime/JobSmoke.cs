using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;

namespace VoxelBench
{
    internal static class JobSmoke
    {
        [Serializable]
        internal sealed class Row
        {
            public B01.Result Case;
            public string Variant, Route;
            public int Chunks, BatchSize;
            public ChunkBatch.Sample Precheck, Warmup;
            public ChunkBatch.Sample[] Samples = new ChunkBatch.Sample[3];
        }

        [Serializable]
        internal sealed class Report
        {
            public string RunId, Backend, Unity, Dataset, Revision, ManifestSha256, JobsProfile;
            public bool Development, Burst;
            public int CellsChecked, QueriesChecked, Workers, WarmupCalls = 1;
            public long TimerHz = Stopwatch.Frequency, ValidationTicks, PreparationTicks;
            public List<Row> Cases = new List<Row>();
        }

        private static void Compare(Report report, ChunkBatch owner, B01.Result c, bool packed, int n)
        {
            var rows = new List<(Route route, Row row)>();
            void Add(Route route, int batch)
            {
                var row = new Row
                {
                    Case = c, Chunks = n, BatchSize = batch, Route = route.ToString(),
                    Variant = packed ? "NativeBinaryChunk" : "NativeFullChunk",
                    Precheck = owner.Measure(route, packed, batch, true)
                };
                rows.Add((route, row));
                report.Cases.Add(row);
            }
            Add(Route.Direct, 0);
            Add(Route.Serial, 0);
            if (report.JobsProfile == "smoke") Add(Route.Parallel, 3);
            else foreach (int batch in new[] { 1, 3, 8 })
                if (batch <= n) Add(Route.Parallel, batch);

            foreach (var (route, row) in rows)
                row.Warmup = owner.Measure(route, packed, row.BatchSize, true);
            for (int repeat = 0; repeat < rows[0].row.Samples.Length; repeat++)
            for (int j = 0; j < rows.Count; j++)
            {
                var (route, row) = rows[(j + repeat) % rows.Count];
                row.Samples[repeat] = owner.Measure(route, packed, row.BatchSize, true);
            }
        }

        internal static Report Execute(string root, string id, string backend, string profile)
        {
            if (profile != "smoke" && profile != "development")
                throw new ArgumentException("Unknown jobs profile");
            long start = Stopwatch.GetTimestamp();
            var data = B01.Verify(root, out var files);
            var report = new Report
            {
                ValidationTicks = Stopwatch.GetTimestamp() - start,
                RunId = id, Backend = backend, Unity = Application.unityVersion,
                Development = UnityEngine.Debug.isDebugBuild, Burst = Unity.Burst.BurstCompiler.IsEnabled,
                Dataset = data.Dataset, ManifestSha256 = data.ManifestSha256, Revision = data.Revision,
                CellsChecked = data.Cells, QueriesChecked = data.Queries, JobsProfile = profile,
                Workers = JobsUtility.JobWorkerCount
            };
            bool smoke = profile == "smoke";
            foreach (var c in data.Cases)
            {
                if (smoke && (c.Edge != 8 || c.Pattern != "Sparse" || c.Operation != "CountSetBits")) continue;
                start = Stopwatch.GetTimestamp();
                var state = new PlayerSmoke.State(files, c.Edge, c.Pattern);
                string name = $"datasets/B01/{c.Edge}-{c.Pattern}";
                var full = files[name + ".full.bin"];
                state.Verify(c.Edge, files[name + ".answers.bin"]);
                var op = (Operation)Enum.Parse(typeof(Operation), c.Operation);
                report.PreparationTicks += Stopwatch.GetTimestamp() - start;
                foreach (int n in smoke ? new[] { 16 } : new[] { 1, 16, 256 })
                {
                    start = Stopwatch.GetTimestamp();
                    using var owner = new ChunkBatch(c.Edge, op, n, state.Queries,
                        _ => (full, state.Words, c.Expected));
                    report.PreparationTicks += Stopwatch.GetTimestamp() - start;
                    Compare(report, owner, c, false, n);
                    Compare(report, owner, c, true, n);
                }
            }
            if (JobsUtility.JobWorkerCount != report.Workers)
                throw new InvalidDataException("Worker count changed during comparison");
            return report;
        }
    }
}
