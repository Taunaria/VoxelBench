using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;
using VoxelBench.Managed;

namespace VoxelBench
{
    internal static class PlayerSmoke
    {
        private const int Batch = 16, Samples = 5, Warmup = 3;

        [Serializable]
        private class Row
        {
            public B01.Result Case;
            public string Variant;
            public int CallsPerSample = Batch;
            public long WarmupTicks;
            public long[] SampleTicks = new long[Samples];
            public int[] ReturnSums = new int[Samples];
        }

        [Serializable]
        private class Report
        {
            public string RunId, Backend, Unity, Dataset, Revision, ManifestSha256;
            public bool Development, Burst;
            public int CellsChecked, QueriesChecked, WarmupCalls = Warmup;
            public long TimerHz = Stopwatch.Frequency, ValidationTicks, TransferTicks;
            public List<Row> Cases = new List<Row>();
        }

        internal sealed class State
        {
            public readonly bool[] Cells;
            public readonly ulong[] Words;
            public readonly Query[] Queries;

            public State(Dictionary<string, byte[]> files, int edge, string pattern)
            {
                string prefix = $"datasets/B01/{edge}";
                string name = $"{prefix}-{pattern}";
                var bytes = files[name + ".full.bin"];
                Cells = new bool[bytes.Length];
                Buffer.BlockCopy(bytes, 0, Cells, 0, bytes.Length);
                var packed = files[name + ".words.bin"];
                Words = new ulong[packed.Length / 8];
                Buffer.BlockCopy(packed, 0, Words, 0, packed.Length);
                Queries = new Query[1024];
                using var xyz = new BinaryReader(new MemoryStream(files[prefix + ".xyz.bin"]));
                for (int i = 0; i < Queries.Length; i++)
                    Queries[i] = new Query(xyz.ReadInt32(), xyz.ReadInt32(), xyz.ReadInt32());
            }

            public void Verify(int edge, byte[] answers)
            {
                for (int j = 0; j < Cells.Length; j++)
                    if (Cells[j] != Kernels.IsSet(Words, j))
                        throw new InvalidDataException($"Cell {j}");
                for (int i = 0; i < Queries.Length; i++)
                {
                    int j = Queries[i].Index(edge, edge);
                    if (j != i % Cells.Length || Cells[j] != (answers[i] == 1))
                        throw new InvalidDataException($"Query {i}");
                }
            }

            public Func<int> Read(B01.Result c, bool packed) => c.Operation switch
            {
                "IsSet" when packed => () => Kernels.Hits(Words, Queries, c.Edge, c.Edge),
                "IsSet" => () => Kernels.Hits(Cells, Queries, c.Edge, c.Edge),
                "CountSetBits" when packed => () => Kernels.CountSet(Words, Cells.Length),
                "CountSetBits" => () => Kernels.CountSet(Cells),
                "CountClearBits" when packed => () => Kernels.CountClear(Words, Cells.Length),
                "CountClearBits" => () => Kernels.CountClear(Cells),
                _ => throw new InvalidDataException(c.Operation)
            };
        }

        private static void Measure(Row row, Func<int> invoke)
        {
            var results = new int[Batch];
            long Time(int calls, out int sum)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < calls; i++) results[i] = invoke();
                long ticks = Stopwatch.GetTimestamp() - start;
                sum = 0;
                for (int i = 0; i < calls; i++)
                {
                    if (results[i] != row.Case.Expected)
                        throw new InvalidDataException("Incorrect kernel return");
                    sum += results[i];
                }
                return ticks;
            }

            row.WarmupTicks = Time(Warmup, out _);
            for (int i = 0; i < Samples; i++)
                row.SampleTicks[i] = Time(Batch, out row.ReturnSums[i]);
        }

        private static void Execute(Report report, string root)
        {
            long start = Stopwatch.GetTimestamp();
            var data = B01.Verify(root, out var files);
            report.ValidationTicks = Stopwatch.GetTimestamp() - start;
            report.Dataset = data.Dataset;
            report.ManifestSha256 = data.ManifestSha256;
            report.Revision = data.Revision;
            report.CellsChecked = data.Cells;
            report.QueriesChecked = data.Queries;
            var reads = new List<(Row row, Func<int> invoke)>();
            foreach (var group in data.Cases.GroupBy(c => (c.Edge, c.Pattern)))
            {
                var (edge, pattern) = group.Key;
                start = Stopwatch.GetTimestamp();
                var state = new State(files, edge, pattern);
                report.TransferTicks += Stopwatch.GetTimestamp() - start;
                state.Verify(edge, files[$"datasets/B01/{edge}-{pattern}.answers.bin"]);
                foreach (var c in group)
                foreach (bool packed in new[] { false, true })
                {
                    var invoke = state.Read(c, packed);
                    int actual = invoke();
                    if (actual != c.Expected) throw new InvalidDataException(c.Operation);
                    var row = new Row
                    {
                        Case = new B01.Result
                        {
                            Edge = edge, Pattern = pattern, Type = c.Type, Seed = c.Seed,
                            Operation = c.Operation, Unit = c.Unit, Expected = c.Expected, Actual = actual
                        },
                        Variant = packed ? "Words" : "Linear"
                    };
                    reads.Add((row, invoke));
                }
            }
            foreach (var (row, invoke) in reads)
            {
                Measure(row, invoke);
                report.Cases.Add(row);
            }
        }

#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Run()
        {
            int code = 1;
            try
            {
                string output = Environment.GetEnvironmentVariable("VB_OUTPUT");
                string id = Environment.GetEnvironmentVariable("VB_RUN_ID");
                if (!Application.isBatchMode || !Guid.TryParseExact(id, "N", out _) ||
                    !BitConverter.IsLittleEndian)
                    throw new InvalidOperationException("Use tools/run-player.py");
                File.WriteAllText(Path.Combine(output, "ready"), id);
                var report = new Report
                {
                    RunId = id, Unity = Application.unityVersion,
                    Development = UnityEngine.Debug.isDebugBuild, Burst = Unity.Burst.BurstCompiler.IsEnabled,
#if ENABLE_IL2CPP
                    Backend = "IL2CPP"
#elif ENABLE_MONO
                    Backend = "Mono"
#endif
                };
                string mode = Environment.GetEnvironmentVariable("VB_NATIVE");
                bool native = mode == "on" || mode == "off";
                if (report.Burst != (mode == "on") || report.Development || report.Backend != Environment.GetEnvironmentVariable("VB_BACKEND"))
                    throw new InvalidOperationException("Unexpected player configuration");
                string root = Environment.GetEnvironmentVariable("VB_DATA_ROOT");
                object result = report;
                string jobs = Environment.GetEnvironmentVariable("VB_JOBS");
                string lifecycle = Environment.GetEnvironmentVariable("VB_LIFECYCLE");
                if (!string.IsNullOrEmpty(lifecycle))
                {
                    if (!report.Burst || !string.IsNullOrEmpty(jobs))
                        throw new InvalidOperationException("Unexpected lifecycle configuration");
                    result = Lifecycle.Execute(root, id, report.Backend, lifecycle,
                        Environment.GetEnvironmentVariable("VB_STRATEGY"));
                }
                else if (!string.IsNullOrEmpty(jobs))
                {
                    if (!report.Burst) throw new InvalidOperationException("Jobs require Burst");
                    result = JobSmoke.Execute(root, id, report.Backend, jobs);
                }
                else if (native)
                    result = NativeSmoke.Execute(root, id, report.Backend, report.Burst);
                else
                    Execute(report, root);
                File.WriteAllText(Path.Combine(output, "player.json"), JsonUtility.ToJson(result, true));
                code = 0;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogException(ex);
            }
            Application.Quit(code);
        }
#endif
    }
}
