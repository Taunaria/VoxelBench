using System.Security.Cryptography;
using VoxelBench.Spatial;
using VoxelBench.VA2;
using static VoxelBench.VA2.World;
using static VoxelBench.M7.Scenario;

namespace VoxelBench.M7;

internal sealed class Scene
{
    private static readonly OverlayRules Rules = new(Template().Where(v => v != 0).Distinct()
        .SelectMany(v => new[] { v, (ushort)(v | Damage) }).ToDictionary(v => v, v => (byte)(16 + (v & 255))));
    private readonly byte[] terrain, cuts;
    private readonly Store farm, house;
    private readonly int step, edge;

    internal int Blocks => farm.Blocks;
    internal int TerrainBytes => terrain.Length;
    internal int Payload => terrain.Length + cuts.Length + 2 * Volume + Blocks * edge * edge;

    private Scene(int edge, int step, byte[] terrain, Store farm, Store house, byte[] cuts)
    {
        this.edge = edge;
        this.step = step;
        this.terrain = terrain;
        this.farm = farm;
        this.house = house;
        this.cuts = cuts;
    }

    internal Scene(Scenario s, int edge, int step) : this(edge, step, new byte[Size / (step * step * step)],
        new(s.Farm, Layout.Active, edge), new(s.House, Layout.Field, edge), new byte[Volume])
    {
        for (int y = 0; y < Height; y += step)
        for (int z = 0; z < Depth; z += step)
        for (int x = 0; x < Width; x += step)
            terrain[Offset(x, y, z)] = Terrain(x, y, z);
    }

    // M6 Grid2m/Fine with VA2 horizontal sections and clipped height.
    private int Offset(int x, int y, int z)
    {
        int tile = z / edge * (Width / edge) + x / edge, side = edge / step;
        return x % edge / step + side * (z % edge / step + side * (y / step + Height / step * tile));
    }

    internal byte Ground(int i) => (byte)farm[i];
    internal ushort Part(int i) => house[i];
    internal byte Cut(int i) => cuts[i];
    internal byte Base(int x, int y, int z) => terrain[Offset(x, y, z)];

    internal VisibleVoxel Visible(FineCell point)
    {
        int x = (int)point.X, y = (int)point.Y, z = (int)point.Z;
        byte value = Base(x, y, z);
        if ((uint)(x - X) >= 16 || (uint)(y - Y) >= 11 || (uint)(z - Z) >= 12)
            return new(value == 0 ? Surface.Empty : Surface.Terrain, value, false);
        int i = x - X + 16 * (z - Z) + 192 * (y - Y);
        return Rules.Resolve(point, new(value, house[i], cuts[i] != 0, false, null));
    }

    internal int Read(int address)
    {
        var v = Visible(Point(address));
        return Ground(address % Area) | v.Material << 8 | (int)v.Source << 16;
    }

    internal void Apply(string name, A6.Edit edit)
    {
        foreach (var w in edit.Writes)
        {
            if (name == "Water") farm[w.Index] = (ushort)w.Value;
            else
            {
                house[w.Index] = (ushort)w.Value;
                cuts[w.Index] = (byte)(name == "Opening" ? 1 : 0);
            }
        }
    }

    internal byte[] Save()
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("M7v1"u8);
        writer.Write((byte)edge);
        writer.Write((byte)step);
        writer.Write(terrain);
        writer.Write(cuts);
        foreach (var store in new[] { farm, house })
        {
            byte[] data = store.Save();
            writer.Write(data.Length);
            writer.Write(data);
        }
        writer.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        return buffer.ToArray();
    }

    internal static Scene Load(byte[] data, int edge, int step)
    {
        int length = data.Length - 32;
        if (length < 6 || !Edges.Contains(edge) || step is not (1 or 4) ||
            !data.AsSpan(0, 4).SequenceEqual("M7v1"u8) || data[4] != edge || data[5] != step ||
            !data.AsSpan(length).SequenceEqual(SHA256.HashData(data.AsSpan(0, length))))
            throw new InvalidDataException("M7 snapshot");
        using var stream = new MemoryStream(data, 0, length, false);
        using var reader = new BinaryReader(stream);
        stream.Position = 6;
        byte[] terrain = reader.ReadBytes(Size / (step * step * step));
        byte[] cuts = reader.ReadBytes(Volume);
        if (cuts.Length != Volume || cuts.Any(c => c > 1)) throw new InvalidDataException("M7 cuts");
        Store Layer(Layout layout)
        {
            if (stream.Length - stream.Position < 4) throw new InvalidDataException("M7 layer");
            int n = reader.ReadInt32();
            if (n < 40 || n > stream.Length - stream.Position) throw new InvalidDataException("M7 length");
            var bytes = reader.ReadBytes(n);
            if (bytes[5] != (byte)layout || bytes[6] != edge || bytes[7] != (layout == Layout.Field ? 1 : 0))
                throw new InvalidDataException("M7 layout");
            return Store.Load(bytes);
        }
        var result = new Scene(edge, step, terrain, Layer(Layout.Active), Layer(Layout.Field), cuts);
        if (stream.Position != stream.Length) throw new InvalidDataException("M7 trailing data");
        return result;
    }
}
