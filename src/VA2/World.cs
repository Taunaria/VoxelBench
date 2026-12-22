using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VoxelBench.VA2;

internal enum Layout : byte { Packed, Four, Sparse, Active, Field, Masks, Groups }

internal record World(string Name, int Houses, ushort[] Cells, A6.Edit[] Actions)
{
    internal const int Width = 512, Depth = 384, Area = Width * Depth;
    internal const int Volume = 16 * 12 * 11;
    internal const int Damage = 0x8000;
    internal static readonly int[] Edges = [16, 32, 64];
    internal Layout[] Formats => Houses == 0
        ? [Layout.Packed, Layout.Four, Layout.Sparse, Layout.Active]
        : [Layout.Field, Layout.Masks, Layout.Groups];

    internal string Digest => Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(Cells.AsSpan())));

    internal static byte Pack(int water, int soil, int crop, int tilled, int protectedFlag)
    {
        if ((uint)(water | soil | crop) > 3 || (uint)(tilled | protectedFlag) > 1)
            throw new ArgumentOutOfRangeException();
        return (byte)(water | soil << 2 | crop << 4 | tilled << 6 | protectedFlag << 7);
    }

    private static A6.Edit Edit(string name, IEnumerable<int> indices, Func<int, ushort> value) =>
        new(name, indices.Select(i => new Trace.Step(i, true, value(i))).ToArray());

    internal static World Ground(string name, IEnumerable<int> indices)
    {
        var cells = new ushort[Area];
        int rank = 0;
        foreach (int i in indices) cells[i] = (ushort)(1 + rank++ % 255);
        var water = Trace.Create(Area, "Write", false, 1139).Take(16).Select(s => s.Index).Distinct();
        return new(name, 0, cells, [Edit("Water", water, i => (ushort)(cells[i] | 3))]);
    }

    internal static IEnumerable<World> Matrix()
    {
        var random = Enumerable.Range(0, Area).ToArray();
        uint seed = 1092;
        for (int i = Area - 1; i > 0; i--)
        {
            seed = unchecked(seed * 1664525 + 1013904223);
            int j = (int)(((ulong)seed * (uint)(i + 1)) >> 32);
            (random[i], random[j]) = (random[j], random[i]);
        }
        foreach (int pct in new[] { 0, 1, 5, 10, 25, 50, 75, 90, 95, 99, 100 })
        {
            int n = (Area * pct + 50) / 100;
            var range = Enumerable.Range(0, n);
            yield return Ground($"Compact-{pct}", range);
            yield return Ground($"Scattered-{pct}", range.Select(i => (int)(i * 119837L % Area)));
            yield return Ground($"Random-{pct}", random.Take(n));
        }
        yield return Ground("Block48", Enumerable.Range(0, 48).Select(i => i % 8 + Width * (i / 8)));
        yield return Ground("Spread48", Enumerable.Range(0, 48).Select(i => 64 * (i % 8 + Width * (i / 8))));
        foreach (int count in new[] { 1, 8 })
        for (int phase = 1; phase <= 6; phase++)
            yield return Building(phase, count);
    }

    // One immutable B1 plan per world. Low byte identifies the part, high byte the build phase.
    internal static ushort[] Template()
    {
        var plan = new ushort[Volume];
        for (int i = 0; i < Volume; i++)
        {
            int x = i % 16, z = i / 16 % 12, y = i / 192;
            int part = y == 0 ? 2 :
                (x is 0 or 15 && z is 0 or 11 && y <= 6) || (y == 6 && z == 0) ? 3 :
                y == 7 + (1 + Math.Min(z, 11 - z)) / 2 ? 4 :
                y <= 5 && (z is 0 or 11 || x is 0 or 15) ? 5 :
                y == 1 && x is 4 or 5 && z is 4 or 5 ? 6 : 0;
            plan[i] = (ushort)(part * 257);
        }
        return plan;
    }

    internal static World Building(int phase, int count)
    {
        if (phase is < 1 or > 6 || count is not (1 or 8)) throw new ArgumentOutOfRangeException();
        var plan = Template();
        var cells = new ushort[count * Volume];
        for (int i = 0; i < cells.Length; i++)
            if ((plan[i % Volume] >> 8) <= phase) cells[i] = plan[i % Volume];

        // Fixed local construction site in the first house, even for early or completed phases.
        int[] beam = Enumerable.Range(1, 14).Select(x => 6 * 192 + x).ToArray();
        int[] door = (from y in Enumerable.Range(1, 4) from x in new[] { 7, 8 } select y * 192 + x).ToArray();
        int repair = 192 + 2;
        foreach (int i in beam) cells[i] = 0;
        foreach (int i in door) cells[i] = plan[i];
        cells[repair] = (ushort)(plan[repair] | Damage);
        return new($"B1-{count}-{phase}", count, cells, [
            Edit("Beam", beam, i => plan[i]), Edit("Opening", door, _ => 0),
            Edit("Repair", [repair], i => plan[i])
        ]);
    }
}
