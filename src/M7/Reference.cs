using System.Buffers.Binary;
using System.Security.Cryptography;
using VoxelBench.Spatial;
using static VoxelBench.VA2.World;
using static VoxelBench.M7.Scenario;

namespace VoxelBench.M7;

internal sealed record Checkpoint(string Step, string Terrain, string Farm, string Building, string Cut,
    string Visible, int Squares, int SeamErrors);

// Independent dense state. Neither VA2 section addressing nor the overlay resolver
// is used to calculate expected answers.
internal sealed class Reference(Scenario s)
{
    private readonly byte[] farm = s.Farm.Cells.Select(v => (byte)v).ToArray();
    private readonly ushort[] house = [.. s.House.Cells];
    private readonly byte[] cuts = new byte[Volume];
    private readonly byte[] dense = new byte[Size];
    private string? terrainHash;
    private readonly byte[] view = new byte[Size + Volume];

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal void Advance(string name)
    {
        if (name == "Water")
            foreach (var w in s.Farm.Actions[0].Writes) farm[w.Index] |= 3;
        if (name == "Beam")
            for (int x = 1; x <= 14; x++) house[6 * 192 + x] = 3 * 257;
        if (name is "Opening" or "Remove")
            for (int y = 1; y <= 4; y++)
            for (int x = 7; x <= 8; x++)
            {
                house[y * 192 + x] = 0;
                cuts[y * 192 + x] = (byte)(name == "Opening" ? 1 : 0);
            }
        if (name == "Repair") house[194] &= 0x7fff;
    }

    private VisibleVoxel Resolve(int address)
    {
        int x = address % Width - X, y = address / Area - Y, z = address / Width % Depth - Z;
        if (x is >= 0 and < 16 && y is >= 0 and < 11 && z is >= 0 and < 12)
        {
            int i = x + 16 * (z + 12 * y);
            if (cuts[i] == 1) return new(Surface.Excavated, 0, false);
            if (house[i] != 0) return new(Surface.Building, (byte)(16 + house[i] % 256), false);
        }
        byte b = dense[address];
        return new(b == 0 ? Surface.Empty : Surface.Terrain, b, false);
    }

    internal int Read(int address)
    {
        var v = Resolve(address);
        return farm[address % Area] + 256 * v.Material + 65536 * (int)v.Source;
    }

    private int CheckSeam(Scene scene, int edge, string name)
    {
        var coarse = new SpatialGrid(edge, edge, edge, 4);
        var fine = new SpatialGrid(edge, edge, edge);
        var seen = new HashSet<FineCell>();
        foreach (int y in new[] { 4, 8 })
        {
            var left = coarse.Locate(new(63, y, Z));
            var face = VoxelFaces.Query(left, Face.PlusX, fine, p => scene.Visible(p));
            if (face.Length != 16 || face.Sum(p => p.AreaM2) != 4) throw new InvalidDataException("M7 face area");
            foreach (var patch in face)
            {
                var square = patch.Squares.Single();
                var a = square.Inside;
                var b = square.Outside;
                int index = Index(63, (int)a.Y, (int)a.Z);
                if (a.X != 63 || a.Y < y || a.Y >= y + 4 || a.Z < 56 || a.Z >= 60 ||
                    b != new FineCell(64, a.Y, a.Z) || !seen.Add(a) ||
                    square.Source != Resolve(index) || square.Neighbour != Resolve(index + 1))
                    throw new InvalidDataException($"M7 {name} Nahtfehler {a} / {b}");
            }
        }
        return seen.Count;
    }

    internal Checkpoint Check(Scene scene, int edge, string name)
    {
        // Terrain is immutable between creation and deserialization. Expand both
        // new instances completely, including the rock hidden under the building.
        if (terrainHash == null || name == "Load")
        {
            for (int y = 0, i = 0; y < Height; y++)
            for (int z = 0; z < Depth; z++)
            for (int x = 0; x < Width; x++, i++)
            {
                byte actual = scene.Base(x, y, z);
                if (actual != Terrain(x, y, z)) throw new InvalidDataException($"M7 {name} terrain {x},{y},{z}");
                dense[i] = actual;
            }
            terrainHash = Hash(dense);
            dense.CopyTo(view, 0);
        }
        for (int i = 0; i < Area; i++)
            if (scene.Ground(i) != farm[i]) throw new InvalidDataException($"M7 {name} farm {i}");
        var parts = new byte[2 * Volume];
        // Outside the building, the visible material equals the terrain. Append
        // source codes inside the house to distinguish empty from excavated.
        for (int i = 0; i < Volume; i++)
        {
            int address = Address(i);
            var actual = scene.Visible(Point(address));
            if (scene.Part(i) != house[i] || scene.Cut(i) != cuts[i] || actual != Resolve(address))
                throw new InvalidDataException($"M7 {name} {Point(address)} expected {house[i]}/{cuts[i]}/{Resolve(address)}, got {scene.Part(i)}/{scene.Cut(i)}/{actual}");
            BinaryPrimitives.WriteUInt16LittleEndian(parts.AsSpan(2 * i), house[i]);
            view[Size + i] = (byte)actual.Source;
            view[address] = actual.Material;
        }
        return new(name, terrainHash, Hash(farm), Hash(parts), Hash(cuts), Hash(view), CheckSeam(scene, edge, name), 0);
    }
}
