using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VoxelBench.VA2;

// A synthetic snapshot, independent of production formats. Both indices and storage
// belong to the instance so that retained heap measurements include them.
internal sealed class Store
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly record struct Four(byte Water, byte Soil, byte Crop, byte Flags)
    {
        internal Four(int v) : this((byte)(v & 3), (byte)(v >> 2 & 3), (byte)(v >> 4 & 3), (byte)(v >> 6)) { }
        internal ushort Value => World.Pack(Water, Soil, Crop, Flags & 1, Flags >> 1);
    }

    private readonly Layout layout;
    private readonly int edge, houses, length;
    private readonly byte[]? packed;
    private readonly Four[]? wide;
    private readonly Dictionary<int, byte>? sparse;
    private readonly Dictionary<int, Tile>? tiles;
    private sealed record Tile(byte[] Bytes) { internal int Used; }

    private readonly ushort[]? template;
    private readonly Dictionary<int, Section>? sections;

    // Each clipped B1 section stores only the intersection of one house and one chunk.
    private sealed class Section(int cells, Layout layout)
    {
        internal readonly ushort[]? Field = layout == Layout.Field ? new ushort[cells] : null;
        internal readonly ulong[]? Masks = layout == Layout.Masks ? new ulong[2 * ((cells + 63) / 64)] : null;
        internal readonly byte[]? Groups = layout == Layout.Groups ? new byte[7] : null;
        internal readonly Dictionary<int, byte>? Exceptions = layout == Layout.Groups ? new() : null;

        internal byte State(int index, int group)
        {
            if (Masks == null) return Exceptions!.GetValueOrDefault(index, Groups![group]);
            int word = 2 * (index >> 6);
            ulong bit = 1UL << (index & 63);
            return (byte)(((Masks[word] & bit) != 0 ? 1 : 0) | ((Masks[word + 1] & bit) != 0 ? 2 : 0));
        }

        internal void Set(int index, int group, byte state)
        {
            if (Masks != null)
            {
                int word = 2 * (index >> 6);
                ulong bit = 1UL << (index & 63);
                for (int k = 0; k < 2; k++)
                    Masks[word + k] = (Masks[word + k] & ~bit) | ((state & (1 << k)) != 0 ? bit : 0);
            }
            else if (Groups![group] == state) Exceptions!.Remove(index);
            else Exceptions![index] = state;
        }
    }

    private Store(Layout format, int edge, int houses)
    {
        if (!World.Edges.Contains(edge) || houses is not (0 or 1 or 8) ||
            !Enum.IsDefined(format) || (houses == 0) != (format < Layout.Field))
            throw new InvalidDataException("VA2 profile");
        (layout, this.edge, this.houses) = (format, edge, houses);
        length = houses == 0 ? World.Area : houses * World.Volume;
        switch (layout)
        {
            case Layout.Packed: packed = new byte[length]; break;
            case Layout.Four: wide = new Four[length]; break;
            case Layout.Sparse: sparse = new(); break;
            case Layout.Active: tiles = new(); break;
            default:
                if (layout != Layout.Field) template = World.Template();
                sections = new();
                for (int i = 0; i < length; i += World.Volume)
                for (int z = 0; z < 12; z++)
                for (int x = 0; x < 16; x++)
                {
                    var p = Locate(i + z * 16 + x);
                    if (p.Index == 0) sections.Add(p.Key, new(p.Count, layout));
                }
                break;
        }
    }

    internal Store(World world, Layout format, int edge) : this(format, edge, world.Houses)
    {
        if (world.Cells.Length != length) throw new InvalidDataException();
        // A common state per part and section, retaining all individual deviations.
        if (format == Layout.Groups)
            for (int i = 0; i < length; i++)
                if (world.Cells[i] != 0) sections![Locate(i).Key].Groups![template![i % World.Volume] & 255] = 1;
        for (int i = 0; i < length; i++)
            if (format == Layout.Groups || world.Cells[i] != 0) this[i] = world.Cells[i];
    }

    // First house straddles the intersection at (64,64), others vary their offset.
    private (int Key, int Index, int Count) Locate(int i)
    {
        int h = i / World.Volume, local = i % World.Volume;
        int x = local % 16, z = local / 16 % 12, y = local / 192;
        int offset = 8 + 16 * (h % 3);
        int ox = h == 0 ? 56 : h * 64 + offset, oz = h == 0 ? 58 : 128 + offset;
        int cx = (ox + x) / edge, cz = (oz + z) / edge;
        int left = Math.Max(0, cx * edge - ox), top = Math.Max(0, cz * edge - oz);
        int width = Math.Min(16, (cx + 1) * edge - ox) - left;
        int depth = Math.Min(12, (cz + 1) * edge - oz) - top;
        return (cx + cz * (World.Width / edge), x - left + width * (z - top + y * depth), width * depth * 11);
    }

    private int Address(int i)
    {
        int x = i % World.Width, z = i / World.Width;
        return ((z / edge * (World.Width / edge) + x / edge) * edge + z % edge) * edge + x % edge;
    }

    internal int Blocks => sections?.Count ?? tiles?.Count ?? World.Area / (edge * edge);

    internal ushort this[int i]
    {
        get
        {
            if ((uint)i >= length) throw new ArgumentOutOfRangeException(nameof(i));
            if (houses != 0)
            {
                var p = Locate(i);
                var s = sections![p.Key];
                if (s.Field != null) return s.Field[p.Index];
                ushort part = template![i % World.Volume];
                return s.State(p.Index, part & 255) switch
                {
                    0 => 0, 1 => part, 3 => (ushort)(part | World.Damage),
                    _ => throw new InvalidDataException("Damage without part")
                };
            }
            int a = Address(i);
            if (packed != null) return packed[a];
            if (wide != null) return wide[a].Value;
            if (sparse != null) return sparse.GetValueOrDefault(a);
            return tiles!.TryGetValue(a / (edge * edge), out var tile) ? tile.Bytes[a % (edge * edge)] : (ushort)0;
        }
        set
        {
            if ((uint)i >= length) throw new ArgumentOutOfRangeException(nameof(i));
            if (houses != 0)
            {
                var p = Locate(i);
                var s = sections![p.Key];
                if (s.Field != null) { s.Field[p.Index] = value; return; }
                int part = template![i % World.Volume];
                if (value != 0 && (part == 0 || (value & ~World.Damage) != part))
                    throw new InvalidDataException("Lossy: part outside B1 template");
                s.Set(p.Index, part & 255, (byte)(value == 0 ? 0 : 1 | (value >> 14 & 2)));
                return;
            }
            if (value > 255) throw new ArgumentOutOfRangeException(nameof(value));
            int a = Address(i);
            if (packed != null) packed[a] = (byte)value;
            else if (wide != null) wide[a] = new(value);
            else if (sparse != null)
            {
                if (value == 0) sparse.Remove(a);
                else sparse[a] = (byte)value;
            }
            else
            {
                int size = edge * edge, k = a / size, offset = a % size;
                if (!tiles!.TryGetValue(k, out var tile))
                {
                    if (value == 0) return;
                    tiles.Add(k, tile = new(new byte[size]));
                }
                if (tile.Bytes[offset] == 0) tile.Used++;
                tile.Bytes[offset] = (byte)value;
                if (value == 0 && --tile.Used == 0) tiles.Remove(k);
            }
        }
    }

    internal void Verify(ReadOnlySpan<ushort> expected)
    {
        if (expected.Length != length) throw new InvalidDataException();
        for (int i = 0; i < length; i++)
            if (this[i] != expected[i]) throw new InvalidDataException($"{layout} edge {edge} cell {i}");
    }

    // The version fixes dimensions, origins, scale and section order. Include the
    // shared plan once, so the file cost is self-contained even for one instance.
    internal byte[] Save()
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        w.Write("VA2v1"u8);
        w.Write((byte)layout);
        w.Write((byte)edge);
        w.Write((byte)houses);
        if (packed != null) w.Write(packed);
        if (wide != null) w.Write(MemoryMarshal.AsBytes(wide.AsSpan()));
        if (sparse != null) WriteMap(w, sparse);
        if (tiles != null)
        {
            w.Write(tiles.Count);
            foreach (var (key, tile) in tiles) { w.Write(key); w.Write(tile.Bytes); }
        }
        if (template != null) w.Write(MemoryMarshal.AsBytes(template.AsSpan()));
        if (sections != null)
            foreach (var (key, s) in sections)
            {
                w.Write(key);
                if (s.Field != null) w.Write(MemoryMarshal.AsBytes(s.Field.AsSpan()));
                if (s.Masks != null) w.Write(MemoryMarshal.AsBytes(s.Masks.AsSpan()));
                if (s.Groups != null) { w.Write(s.Groups); WriteMap(w, s.Exceptions!); }
            }
        w.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        return buffer.ToArray();
    }

    private static void WriteMap(BinaryWriter w, Dictionary<int, byte> map)
    {
        w.Write(map.Count);
        foreach (var (i, v) in map) { w.Write(i); w.Write(v); }
    }

    private static void ReadMap(BinaryReader r, Dictionary<int, byte> map, int limit)
    {
        int count = r.ReadInt32();
        if ((uint)count > limit) throw new InvalidDataException();
        for (int j = 0; j < count; j++)
        {
            int key = r.ReadInt32();
            if ((uint)key >= limit || !map.TryAdd(key, r.ReadByte())) throw new InvalidDataException();
        }
    }

    internal static Store Load(byte[] bytes)
    {
        int size = bytes.Length - 32;
        if (size < 8 || !bytes.AsSpan(0, 5).SequenceEqual("VA2v1"u8) ||
            !bytes.AsSpan(size).SequenceEqual(SHA256.HashData(bytes.AsSpan(0, size))))
            throw new InvalidDataException("Damaged VA2 snapshot");
        using var stream = new MemoryStream(bytes, 0, size, false);
        using var r = new BinaryReader(stream);
        stream.Position = 5;
        var store = new Store((Layout)r.ReadByte(), r.ReadByte(), r.ReadByte());
        if (store.packed != null) stream.ReadExactly(store.packed);
        if (store.wide != null) stream.ReadExactly(MemoryMarshal.AsBytes(store.wide.AsSpan()));
        if (store.sparse != null) ReadMap(r, store.sparse, World.Area);
        if (store.tiles != null)
        {
            int count = r.ReadInt32(), n = store.edge * store.edge;
            if ((uint)count > World.Area / n) throw new InvalidDataException();
            for (int j = 0; j < count; j++)
            {
                int key = r.ReadInt32();
                var tile = new Tile(new byte[n]);
                stream.ReadExactly(tile.Bytes);
                tile.Used = n - tile.Bytes.AsSpan().Count((byte)0);
                if ((uint)key >= World.Area / n || tile.Used == 0 || !store.tiles.TryAdd(key, tile))
                    throw new InvalidDataException();
            }
        }
        if (store.template != null && !MemoryMarshal.AsBytes(store.template.AsSpan())
                .SequenceEqual(r.ReadBytes(2 * World.Volume))) throw new InvalidDataException("Unknown B1 plan");
        if (store.sections != null)
            foreach (var (key, s) in store.sections)
            {
                if (key != r.ReadInt32()) throw new InvalidDataException();
                if (s.Field != null) stream.ReadExactly(MemoryMarshal.AsBytes(s.Field.AsSpan()));
                if (s.Masks != null) stream.ReadExactly(MemoryMarshal.AsBytes(s.Masks.AsSpan()));
                if (s.Groups != null) { stream.ReadExactly(s.Groups); ReadMap(r, s.Exceptions!, World.Volume); }
            }
        if (stream.Position != size) throw new InvalidDataException();
        return store;
    }
}
