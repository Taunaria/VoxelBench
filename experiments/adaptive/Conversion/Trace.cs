using System.Buffers.Binary;
using System.Security.Cryptography;

namespace VoxelBench;

// Shared between the isolated VoxelNexus probe and the CLI. No runtime-dependent RNG.
internal static class Trace
{
    internal const int Length = 1024;
    internal readonly record struct Step(int Index, bool Write, uint Value);

    internal static Step[] Create(int cells, string workload, bool mask, uint seed)
    {
        if (workload is not ("Read" or "Write" or "Mixed")) throw new ArgumentException(nameof(workload));
        var steps = new Step[Length];
        for (int i = 0; i < steps.Length; i++)
        {
            seed = unchecked(seed * 1664525 + 1013904223);
            int index = (int)(((ulong)seed * (uint)cells) >> 32);
            bool write = workload == "Write" || workload == "Mixed" && i % 4 == 0;
            uint value = (seed >> 8) & (mask ? 1u : 3u);
            steps[i] = new(index, write, !write ? 0 : value == 3 ? uint.MaxValue : value);
        }
        return steps;
    }

    internal static string Hash(Step[] steps)
    {
        var bytes = new byte[steps.Length * 9];
        for (int i = 0; i < steps.Length; i++)
        {
            var span = bytes.AsSpan(9 * i);
            BinaryPrimitives.WriteInt32LittleEndian(span, steps[i].Index);
            span[4] = steps[i].Write ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32LittleEndian(span[5..], steps[i].Value);
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal readonly record struct Cost(long Ticks, long Bytes);
    internal record PairedSample(bool ControlFirst, Cost Control, Cost Analysis, Cost Forward, Cost Access, Cost Back);
    internal record Heap(int Count, long Empty, long Source, long Both, long Target, long Released);
}
