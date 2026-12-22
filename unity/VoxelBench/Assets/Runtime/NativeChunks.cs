using System;
using System.IO;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using VoxelBench.Managed;

[assembly: InternalsVisibleTo("VoxelBench.Editor.Tests")]

namespace VoxelBench
{
    internal enum Operation { IsSet, CountSetBits, CountClearBits }
    internal enum Execution { Unknown, WithoutBurst, WithBurst }

    // Borrowed only for the synchronous call. One byte per cell, restricted to 0 or 1.
    internal readonly struct NativeFullChunk
    {
        private readonly NativeArray<byte>.ReadOnly cells;
        public NativeFullChunk(NativeArray<byte> source) => cells = source.AsReadOnly();
        public int IsSet(int index) => cells[index];

        public int CountSetBits()
        {
            int count = 0;
            for (int i = 0; i < cells.Length; i++) count += cells[i];
            return count;
        }

        public int CountClearBits() => cells.Length - CountSetBits();
    }

    internal readonly struct NativeBinaryChunk
    {
        private readonly NativeArray<ulong>.ReadOnly words;
        private readonly int volume;

        public NativeBinaryChunk(NativeArray<ulong> source, int volume)
        {
            words = source.AsReadOnly();
            this.volume = volume;
        }

        public int IsSet(int index) => (int)((words[index >> 6] >> (index & 63)) & 1UL);

        public static ulong LastMask(int length)
        {
            int tail = length & 63;
            return tail == 0 ? ulong.MaxValue : (1UL << tail) - 1;
        }

        public int CountSetBits()
        {
            int last = words.Length - 1, count = 0;
            for (int i = 0; i < last; i++) count += math.countbits(words[i]);
            return count + math.countbits(words[last] & LastMask(volume));
        }

        public int CountClearBits() => volume - CountSetBits();
    }

    [BurstCompile]
    internal sealed class NativeChunks : IDisposable
    {
        private NativeArray<byte> cells;
        private NativeArray<ulong> words;
        private NativeArray<Query> queries;
        private readonly int width, height;

        public NativeChunks(int x, int y, int z, byte[] full, ulong[] packed, Query[] xyz)
        {
            if (x <= 0 || y <= 0 || z <= 0) throw new ArgumentOutOfRangeException(nameof(x));
            int volume = checked(x * y * z);
            if (full?.Length != volume || packed?.Length != 1 + (volume - 1) / 64 ||
                xyz == null || xyz.Length == 0)
                throw new InvalidDataException("Invalid buffer length");
            if ((packed[packed.Length - 1] & ~NativeBinaryChunk.LastMask(volume)) != 0)
                throw new InvalidDataException("Nonzero padding");
            foreach (byte value in full)
                if (value > 1) throw new InvalidDataException("Non-boolean cell");
            foreach (var q in xyz)
                if ((uint)q.X >= x || (uint)q.Y >= y || (uint)q.Z >= z)
                    throw new InvalidDataException("Query outside chunk");
            width = x;
            height = y;
            try
            {
                cells = new NativeArray<byte>(full, Allocator.Persistent);
                words = new NativeArray<ulong>(packed, Allocator.Persistent);
                queries = new NativeArray<Query>(xyz, Allocator.Persistent);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (queries.IsCreated) queries.Dispose();
            if (words.IsCreated) words.Dispose();
            if (cells.IsCreated) cells.Dispose();
        }

        public void Verify(byte[] answers)
        {
            if (!cells.IsCreated) throw new ObjectDisposedException(nameof(NativeChunks));
            if (answers?.Length != queries.Length) throw new InvalidDataException("Missing answers");
            var binary = new NativeBinaryChunk(words, cells.Length);
            var full = new NativeFullChunk(cells);
            for (int i = 0; i < cells.Length; i++)
                if (binary.IsSet(i) != full.IsSet(i)) throw new InvalidDataException($"Cell {i}");
            for (int i = 0; i < queries.Length; i++)
            {
                int j = queries[i].Index(width, height);
                if (j != i % cells.Length || binary.IsSet(j) != answers[i] || full.IsSet(j) != answers[i])
                    throw new InvalidDataException($"Query {i}");
            }
        }

        public int Read(Operation op, bool packed, out Execution path)
        {
            if (!cells.IsCreated) throw new ObjectDisposedException(nameof(NativeChunks));
            if ((uint)op > (uint)Operation.CountClearBits) throw new ArgumentOutOfRangeException(nameof(op));
            var input = new Input
            {
                Full = new NativeFullChunk(cells),
                Binary = new NativeBinaryChunk(words, cells.Length),
                Queries = queries.AsReadOnly(), Width = width, Height = height
            };
            return Execute(ref input, op, packed ? 1 : 0, out path);
        }

        internal struct Input
        {
            public NativeFullChunk Full;
            public NativeBinaryChunk Binary;
            public NativeArray<Query>.ReadOnly Queries;
            public int Width, Height;
        }

        [BurstDiscard]
        private static void MarkFallback(ref Execution path) => path = Execution.WithoutBurst;

        // The marker and the result come from the same entry point, including during timing.
        [BurstCompile(CompileSynchronously = true)]
        private static int Execute(ref Input input, Operation op, int packed, out Execution path) =>
            Kernel(ref input, op, packed, out path);

        // No separate direct-call trampoline inside jobs. The marker tests the actual caller.
        internal static int Kernel(ref Input input, Operation op, int packed, out Execution path)
        {
            path = Execution.WithBurst;
            MarkFallback(ref path);
            if (op == Operation.CountSetBits)
                return packed != 0 ? input.Binary.CountSetBits() : input.Full.CountSetBits();
            if (op == Operation.CountClearBits)
                return packed != 0 ? input.Binary.CountClearBits() : input.Full.CountClearBits();
            int hits = 0;
            for (int i = 0; i < input.Queries.Length; i++)
            {
                int j = input.Queries[i].Index(input.Width, input.Height);
                hits += packed != 0 ? input.Binary.IsSet(j) : input.Full.IsSet(j);
            }
            return hits;
        }
    }
}
