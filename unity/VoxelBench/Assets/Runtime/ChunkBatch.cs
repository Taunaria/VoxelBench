using System;
using System.Diagnostics;
using System.IO;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using VoxelBench.Managed;

namespace VoxelBench
{
    internal enum Route { Direct, Serial, Parallel }

    [BurstCompile]
    internal sealed partial class ChunkBatch : IDisposable
    {
        internal struct Result
        {
            public int Index, Value, Writes;
            public Execution Path;
        }

        private struct Work
        {
            [ReadOnly] public NativeArray<byte> Cells;
            [ReadOnly] public NativeArray<ulong> Words;
            [ReadOnly] public NativeArray<Query> Queries;
            public NativeArray<Result> Output;
            public int Edge, Volume, WordCount, Packed;
            public Operation Op;

            public void Run(int index)
            {
                var input = new NativeChunks.Input
                {
                    Full = Packed == 0 ? new NativeFullChunk(Cells.GetSubArray(index * Volume, Volume)) : default,
                    Binary = Packed != 0 ? new NativeBinaryChunk(Words.GetSubArray(index * WordCount, WordCount), Volume) : default,
                    Queries = Queries.AsReadOnly(), Width = Edge, Height = Edge
                };
                int value = NativeChunks.Kernel(ref input, Op, Packed, out var path);
                Output[index] = new Result
                {
                    Index = index, Value = value, Path = path, Writes = Output[index].Writes + 1
                };
            }

            public void RunAll()
            {
                for (int i = 0; i < Output.Length; i++) Run(i);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private static void Direct(ref Work work) => work.RunAll();

        [BurstCompile(CompileSynchronously = true)]
        private struct Serial : IJob
        {
            public Work Data;
            public void Execute() => Data.RunAll();
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct Parallel : IJobParallelFor
        {
            public Work Data;
            public void Execute(int index) => Data.Run(index);
        }

        private Work work;
        private readonly int[] expected;

        // Only B01 states verified by the caller. Coordinates are immutable and shared.
        internal ChunkBatch(int edge, Operation op, int count, Query[] queries,
            Func<int, (byte[] cells, ulong[] words, int expected)> source)
        {
            if (count < 1 || count > 256 || (edge != 8 && edge != 16) ||
                (uint)op > (uint)Operation.CountClearBits || queries?.Length != 1024)
                throw new ArgumentException("Invalid B01 batch");
            int volume = edge * edge * edge;
            for (int i = 0; i < queries.Length; i++)
            {
                var q = queries[i];
                if ((uint)q.X >= edge || (uint)q.Y >= edge || (uint)q.Z >= edge ||
                    q.Index(edge, edge) != i % volume) throw new InvalidDataException("Invalid B01 query");
            }
            expected = new int[count];
            work = new Work { Edge = edge, Op = op, Volume = volume, WordCount = volume / 64 };
            try
            {
                work.Cells = new NativeArray<byte>(checked(count * volume), Allocator.Persistent);
                work.Words = new NativeArray<ulong>(checked(count * work.WordCount), Allocator.Persistent);
                work.Queries = new NativeArray<Query>(queries, Allocator.Persistent);
                work.Output = new NativeArray<Result>(count, Allocator.Persistent);
                for (int i = 0; i < count; i++)
                {
                    var item = source(i);
                    if (item.cells?.Length != volume || item.words?.Length != work.WordCount)
                        throw new InvalidDataException("Wrong B01 chunk length");
                    NativeArray<byte>.Copy(item.cells, 0, work.Cells, i * volume, volume);
                    NativeArray<ulong>.Copy(item.words, 0, work.Words, i * work.WordCount, work.WordCount);
                    expected[i] = item.expected;
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        [Serializable]
        internal struct Sample
        {
            public long ScheduleTicks, CompleteTicks, TotalTicks;
            public int Verified, Sum;
        }

        internal Sample Measure(Route route, bool packed, int batch, bool burst)
        {
            if (!work.Output.IsCreated) throw new ObjectDisposedException(nameof(ChunkBatch));
            int n = expected.Length;
            if ((uint)route > (uint)Route.Parallel ||
                (route == Route.Parallel ? batch < 1 || batch > n : batch != 0))
                throw new ArgumentOutOfRangeException(nameof(batch));
            work.Packed = packed ? 1 : 0;
            // All producers are synchronous. Each invocation completes before reuse or disposal.
            for (int i = 0; i < n; i++) work.Output[i] = default;
            var sample = Launch(ref work, route, batch, null);
            for (int i = 0; i < n; i++)
            {
                var result = work.Output[i];
                if (result.Index != i || result.Writes != 1)
                    throw new InvalidDataException($"Missing or repeated chunk {i}");
                NativeSmoke.Check(result.Value, expected[i], result.Path, burst);
                sample.Verified++;
                sample.Sum += result.Value;
            }
            return sample;
        }

        private static Sample Launch(ref Work work, Route route, int batch, Action afterSchedule)
        {
            int n = work.Output.Length;
            var sample = new Sample { ScheduleTicks = -1, CompleteTicks = -1 };
            long start = Stopwatch.GetTimestamp();
            if (route == Route.Direct)
            {
                Direct(ref work);
                sample.TotalTicks = Stopwatch.GetTimestamp() - start;
            }
            else
            {
                JobHandle handle = route == Route.Serial
                    ? new Serial { Data = work }.Schedule()
                    : new Parallel { Data = work }.Schedule(n, batch);
                long scheduled = Stopwatch.GetTimestamp();
                long waiting;
                try
                {
                    afterSchedule?.Invoke();
                }
                finally
                {
                    waiting = Stopwatch.GetTimestamp();
                    handle.Complete();
                }
                long end = Stopwatch.GetTimestamp();
                sample.ScheduleTicks = scheduled - start;
                sample.CompleteTicks = end - waiting;
                sample.TotalTicks = end - start;
            }
            return sample;
        }

        public void Dispose()
        {
            if (work.Output.IsCreated) work.Output.Dispose();
            if (work.Queries.IsCreated) work.Queries.Dispose();
            if (work.Words.IsCreated) work.Words.Dispose();
            if (work.Cells.IsCreated) work.Cells.Dispose();
        }
    }
}
