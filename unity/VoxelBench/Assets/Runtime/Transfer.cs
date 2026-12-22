using System;
using System.IO;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using VoxelBench.Managed;

namespace VoxelBench
{
    internal enum Strategy { Managed, Fresh, Persistent, Ranges }

    internal sealed partial class ChunkBatch
    {
        // One owner per synchronous sequence. No references to the inactive layout's data.
        internal sealed class Transfer : IDisposable
        {
            private Work work;
            private int version = -1;
            private bool busy;
            internal bool Released => !work.Cells.IsCreated && !work.Words.IsCreated &&
                !work.Output.IsCreated && !work.Queries.IsCreated;

            internal int Capacity => work.Cells.Length + work.Words.Length * sizeof(ulong) +
                work.Queries.Length * UnsafeUtility.SizeOf<Query>() + work.Output.Length * UnsafeUtility.SizeOf<Result>();

            internal Transfer(int edge, Operation op, int count, bool packed, Query[] queries)
            {
                if ((edge != 8 && edge != 16) || count < 1 || count > 256 ||
                    (uint)op > (uint)Operation.CountClearBits || queries?.Length != 1024)
                    throw new ArgumentException("Invalid B01 transfer");
                int volume = edge * edge * edge;
                work = new Work { Edge = edge, Op = op, Packed = packed ? 1 : 0,
                    Volume = volume, WordCount = volume / 64 };
                try
                {
                    // Inactive job fields still need valid safety handles.
                    work.Cells = new NativeArray<byte>(packed ? 0 : count * volume, Allocator.Persistent);
                    work.Words = new NativeArray<ulong>(packed ? count * work.WordCount : 0, Allocator.Persistent);
                    work.Queries = op == Operation.IsSet ? new NativeArray<Query>(queries, Allocator.Persistent)
                        : new NativeArray<Query>(0, Allocator.Persistent);
                    work.Output = new NativeArray<Result>(count, Allocator.Persistent);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            private void CheckIdle()
            {
                if (!work.Output.IsCreated) throw new ObjectDisposedException(nameof(Transfer));
                if (busy) throw new InvalidOperationException("Chunk batch still running");
            }

            // A new owner takes a full snapshot even halfway through the sequence.
            internal int Sync(int next, bool ranges, byte[][] cells, ulong[][] words)
            {
                CheckIdle();
                if (next < 0 || next > 2 || (version >= 0 && (next < version || next > version + 1)))
                    throw new InvalidOperationException("Stale or skipped input");
                if (version == next) return 0;
                bool partial = ranges && version == 0 && next == 1;
                bool packed = work.Packed != 0;
                int stride = packed ? work.WordCount : work.Volume;
                int offset = partial && !packed ? 63 : 0;
                int length = partial ? 2 : stride;
                // A failed copy must invalidate even the old version.
                version = -1;
                for (int i = 0; i < work.Output.Length; i++)
                {
                    int destination = i * stride + offset;
                    if (packed) NativeArray<ulong>.Copy(words[i], offset, work.Words, destination, length);
                    else NativeArray<byte>.Copy(cells[i], offset, work.Cells, destination, length);
                }
                version = next;
                return work.Output.Length * length * (packed ? sizeof(ulong) : 1);
            }

            internal Sample Read(int requested, Route route, int batch, Result[] output, Action afterSchedule = null)
            {
                CheckIdle();
                if (version < 0 || requested != version) throw new InvalidOperationException("Stale read");
                int n = work.Output.Length;
                if (output?.Length != n || (uint)route > (uint)Route.Parallel ||
                    (route == Route.Parallel ? batch < 1 || batch > n : batch != 0))
                    throw new ArgumentException("Invalid result range");
                busy = true;
                try
                {
                    for (int i = 0; i < n; i++) work.Output[i] = default;
                    var sample = Launch(ref work, route, batch, afterSchedule);
                    work.Output.CopyTo(output);
                    return sample;
                }
                finally { busy = false; }
            }

            internal void Verify(byte[] reference)
            {
                CheckIdle();
                if (version < 0 || reference.Length != work.Volume) throw new InvalidDataException("Invalid snapshot");
                for (int i = 0; i < work.Output.Length; i++)
                {
                    int At(int j) => work.Packed != 0
                        ? (int)((work.Words[i * work.WordCount + j / 64] >> (j % 64)) & 1UL)
                        : work.Cells[i * work.Volume + j];
                    for (int j = 0; j < reference.Length; j++)
                        if (At(j) != reference[j]) throw new InvalidDataException($"Stale cell {i}/{j}");
                    for (int q = 0; q < work.Queries.Length; q++)
                    {
                        int j = work.Queries[q].Index(work.Edge, work.Edge);
                        if (j != q % work.Volume || At(j) != reference[j])
                            throw new InvalidDataException($"Wrong query {i}/{q}");
                    }
                }
            }

            public void Dispose()
            {
                if (busy) throw new InvalidOperationException("Cannot release a running batch");
                if (work.Output.IsCreated) work.Output.Dispose();
                if (work.Queries.IsCreated) work.Queries.Dispose();
                if (work.Words.IsCreated) work.Words.Dispose();
                if (work.Cells.IsCreated) work.Cells.Dispose();
            }
        }
    }
}
