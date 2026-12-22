using System.Security.Cryptography;
using VoxelBench.Spatial;

namespace VoxelBench.M6;

internal sealed record Scenario(string Name, FineCell[] Points, Detail[] Edits)
{
    internal const int Seed = 1150;
    internal static readonly Scenario[] All = Generate();
    internal static readonly SpatialGrid FineGrid = new(8, 8, 8);
    internal static readonly CellAddress Left = new SpatialGrid(8, 8, 8, 4).Locate(new(-4, 0, 0), 1);

    private static Scenario[] Generate()
    {
        var order = Enumerable.Range(0, World.Cells).ToArray();
        new Random(Seed).Shuffle(order);
        var edits = Enumerable.Range(0, 128).Select(i =>
            new Detail((ushort)(513 + i % 2), i % 5 == 3, i % 3 == 2 ? null : i % 3 == 0,
                new(checked((byte)i), (byte)(i % 7), (ushort)(65535 - i)))).ToArray();
        return [
            new("Sequential", Enumerable.Range(0, 128).Select(World.Point).ToArray(), edits),
            new("Random", order.Take(128).Select(World.Point).ToArray(), edits),
            new("Boundary", Enumerable.Range(0, 128).Select(i =>
                new FineCell(i % 2 - 1, i / 2 % 8, i / 16)).ToArray(), edits)
        ];
    }

    internal void Apply(World world, int count)
    {
        for (int i = 0; i < count; i++) world.Write(Points[i], Edits[i]);
    }

    internal void Remove(World world)
    {
        foreach (var p in Points) world.Write(p, default);
    }

    internal void Paint(World world, bool verify = false)
    {
        byte left = 7, right = 9;
        for (int i = 0; i < Points.Length; i++)
        {
            bool positive = Points[i].X >= 0;
            byte material = (byte)(10 + i);
            world.Paint(positive, material);
            // Intermediate edits to the same cube would be invisible in the final hash.
            if (!verify) continue;
            if (positive) right = material;
            else left = material;
            var here = world.Read(Points[i]);
            if (here != Expected(Points[i], Edits[i], left, right) ||
                world.Read(new(-8, 7, 7)).Layers.Terrain != left ||
                world.Read(new(7, 7, 7)).Layers.Terrain != right)
                throw new InvalidDataException($"{Name} paint {i} mismatch at {Points[i]}.");
        }
    }

    // Independent fine oracle. No SpatialGrid, M4 resolver or variant-specific indexing.
    internal static Value Expected(FineCell p, Detail d, byte left = 7, byte right = 9)
    {
        byte terrain = p.X < 0 ? left : right;
        var source = d.Cut ? Surface.Excavated : d.Building != 0 ? Surface.Building : Surface.Terrain;
        byte material = d.Cut ? (byte)0 : d.Building switch
        {
            513 => (byte)23, 514 => (byte)24, 0 => terrain, _ => throw new InvalidDataException("Building")
        };
        return new(new(terrain, d.Building, d.Cut, false, d.Mask), d.Farm,
            new(source, material, d.Mask ?? false));
    }

    internal void Check(World world, int count, bool painted = false)
    {
        var changes = Points.Take(count).Zip(Edits).ToDictionary(x => x.First, x => x.Second);
        byte left = 7, right = 9;
        if (painted)
            for (int i = 0; i < Points.Length; i++)
                if (Points[i].X < 0) left = (byte)(10 + i);
                else right = (byte)(10 + i);

        for (int i = 0; i < World.Cells; i++)
        {
            var p = World.Point(i);
            var expected = Expected(p, changes.GetValueOrDefault(p), left, right);
            var got = world.Read(p);
            if (got != expected)
                throw new InvalidDataException($"{Name} edits={count} painted={painted} {p}: {got} != {expected}");
        }
    }

    internal void CheckFaces(FacePatch[] patches)
    {
        var changes = Points.Zip(Edits).ToDictionary(x => x.First, x => x.Second);
        if (patches.Length != 16) throw new InvalidDataException("M6 face count");
        for (int i = 0; i < 16; i++)
        {
            var a = new FineCell(-1, i % 4, i / 4);
            var b = a with { X = 0 };
            var expected = new FaceSquare(a, b, Expected(a, changes.GetValueOrDefault(a)).Visible,
                Expected(b, changes.GetValueOrDefault(b)).Visible);
            if (patches[i].AreaM2 != 0.25m || patches[i].Squares.Single() != expected)
                throw new InvalidDataException($"M6 face {i} mismatch.");
        }
    }

    // The fingerprint covers order, inputs, hidden layers and the resolved view.
    internal string Fingerprint(World world)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        foreach (var p in Points)
        {
            w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
        }
        for (int i = 0; i < World.Cells; i++)
        {
            var (l, farm, visible) = world.Read(World.Point(i));
            w.Write(l.Terrain); w.Write(l.Building); w.Write(l.Cut); w.Write(l.BaseMask);
            w.Write(l.FineMask.HasValue); w.Write(l.FineMask ?? false);
            w.Write(farm.Soil); w.Write(farm.Status); w.Write(farm.Moisture);
            w.Write((byte)visible.Source); w.Write(visible.Material); w.Write(visible.Mask);
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
    }
}
