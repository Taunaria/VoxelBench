using System.Runtime.CompilerServices;

namespace VoxelBench.Spatial;

internal readonly record struct Farm8(byte Soil, byte Status, byte Moisture);
internal readonly record struct Farm16(byte Soil, byte Status, ushort Moisture);

// Stable laboratory IDs. A schema describes a whole chunk, never an individual cell.
internal enum Payload : byte { Terrain = 1, Building = 2, Farm8 = 3, Mask = 4, Farm16 = 5 }

internal readonly record struct ChunkLayout(Payload Type, int Count, int FieldBytes, int Stride)
{
    internal int Padding => Stride - FieldBytes;
    internal int DataBytes => checked(Count * FieldBytes);
    // Spans and origin (6 Int64), layer, step, type, schema version, byte length, empty value.
    internal int HeaderBytes => 48 + 4 + 1 + 1 + 1 + 4 + FieldBytes;
}

internal sealed class TypedVoxelStore
{
    private readonly Dictionary<(SpatialGrid Grid, int Layer, ChunkIndex Chunk), Block> blocks = new();

    private abstract class Block(ChunkLayout layout)
    {
        internal ChunkLayout Layout => layout;
        internal abstract void Encode(BinaryWriter writer);
        internal abstract void Decode(BinaryReader reader);
    }

    private sealed class Block<T>(Payload type, int count, int width, Action<BinaryWriter, T> write,
        Func<BinaryReader, T> read) : Block(new(type, count, width, Unsafe.SizeOf<T>())) where T : unmanaged
    {
        internal readonly T[] Cells = new T[count];

        internal override void Encode(BinaryWriter writer)
        {
            write(writer, default);
            foreach (var cell in Cells) write(writer, cell);
        }

        internal override void Decode(BinaryReader reader)
        {
            if (!EqualityComparer<T>.Default.Equals(read(reader), default))
                throw new InvalidDataException("Unexpected empty value.");
            for (int i = 0; i < Cells.Length; i++) Cells[i] = read(reader);
        }
    }

    // Only the codecs know the field order. Never persist CLR padding or type names.
    private static Block Create(Payload type, int count, int? encodedLength)
    {
        Block Make<T>(int width, Action<BinaryWriter, T> write, Func<BinaryReader, T> read) where T : unmanaged
        {
            int bytes = checked(width * count);
            if (encodedLength.HasValue && encodedLength != bytes)
                throw new InvalidDataException("Schema length mismatch.");
            return new Block<T>(type, count, width, write, read);
        }

        return type switch
        {
            Payload.Terrain => Make<byte>(1, (w, v) => w.Write(v), r => r.ReadByte()),
            Payload.Building => Make<ushort>(2, (w, v) => w.Write(v), r => r.ReadUInt16()),
            Payload.Farm8 => Make<Farm8>(3,
                (w, v) => { w.Write(v.Soil); w.Write(v.Status); w.Write(v.Moisture); },
                r => new(r.ReadByte(), r.ReadByte(), r.ReadByte())),
            Payload.Mask => Make<bool>(1, (w, v) => w.Write(v),
                r => r.ReadByte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid mask.") }),
            Payload.Farm16 => Make<Farm16>(4,
                (w, v) => { w.Write(v.Soil); w.Write(v.Status); w.Write(v.Moisture); },
                r => new(r.ReadByte(), r.ReadByte(), r.ReadUInt16())),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }

    internal void AddChunk(SpatialGrid grid, FineCell origin, int layer, Payload type)
        => Register(grid, origin, layer, type, null);

    private Block Register(SpatialGrid grid, FineCell origin, int layer, Payload type, int? encodedLength)
    {
        var address = grid.ChunkStart(origin, layer);
        var key = (grid, layer, address.Chunk);
        if (blocks.ContainsKey(key)) throw new ArgumentException("Chunk already registered.");
        int count = checked((int)((grid.SpanX / grid.Step) * (grid.SpanY / grid.Step) * (grid.SpanZ / grid.Step)));
        var block = Create(type, count, encodedLength);
        blocks.Add(key, block);
        return block;
    }

    internal int ChunkSlots => blocks.EnsureCapacity(0);

    internal bool ContainsChunk(CellAddress a) => blocks.ContainsKey((a.Grid, a.Layer, a.Chunk));

    private Block At(CellAddress a) => blocks[(a.Grid, a.Layer, a.Chunk)];

    internal ChunkLayout Layout(CellAddress a) => At(a).Layout;

    // CellAddress already validates all three coordinates. X varies fastest.
    private ref T Cell<T>(CellAddress a) where T : unmanaged
    {
        if (At(a) is not Block<T> block)
            throw new InvalidOperationException("Voxel schema mismatch.");
        var (x, y, z) = a.Local;
        var grid = a.Grid;
        int offset = checked((int)(x + grid.SpanX / grid.Step * (y + grid.SpanY / grid.Step * z)));
        return ref block.Cells[offset];
    }

    internal T Read<T>(CellAddress address) where T : unmanaged => Cell<T>(address);
    internal void Write<T>(CellAddress address, T value) where T : unmanaged => Cell<T>(address) = value;

    internal const int FileHeaderBytes = 8;
    private const byte SchemaVersion = 1;

    internal byte[] Save()
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("VBM3"u8);
        writer.Write(blocks.Count);
        foreach (var ((grid, layer, chunk), block) in blocks.OrderBy(p => p.Key.Layer)
                     .ThenBy(p => p.Key.Grid.Step)
                     .ThenBy(p => (p.Key.Grid.SpanX, p.Key.Grid.SpanY, p.Key.Grid.SpanZ))
                     .ThenBy(p => (p.Key.Chunk.X, p.Key.Chunk.Y, p.Key.Chunk.Z)))
        {
            var origin = new CellAddress(grid, layer, chunk, default).Origin;
            writer.Write(grid.SpanX);
            writer.Write(grid.SpanY);
            writer.Write(grid.SpanZ);
            writer.Write(origin.X);
            writer.Write(origin.Y);
            writer.Write(origin.Z);
            writer.Write(layer);
            writer.Write((byte)grid.Step);
            writer.Write((byte)block.Layout.Type);
            writer.Write(SchemaVersion);
            writer.Write(block.Layout.DataBytes);
            block.Encode(writer);
        }
        return buffer.ToArray();
    }

    // Decode into an isolated store. An invalid final chunk cannot publish a valid prefix.
    internal static TypedVoxelStore Load(byte[] data)
    {
        using var buffer = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(buffer);
        var store = new TypedVoxelStore();
        try
        {
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual("VBM3"u8))
                throw new InvalidDataException("Unknown laboratory format.");
            int count = reader.ReadInt32();
            if (count < 0) throw new InvalidDataException("Invalid chunk count.");
            for (int i = 0; i < count; i++)
            {
                long sx = reader.ReadInt64(), sy = reader.ReadInt64(), sz = reader.ReadInt64();
                var origin = new FineCell(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
                int layer = reader.ReadInt32();
                var grid = new SpatialGrid(sx, sy, sz, reader.ReadByte());
                var type = (Payload)reader.ReadByte();
                if (reader.ReadByte() != SchemaVersion) throw new InvalidDataException("Unknown schema version.");
                int length = reader.ReadInt32();
                if (length <= 0 || length >= buffer.Length - buffer.Position)
                    throw new InvalidDataException("Invalid chunk length.");
                var block = store.Register(grid, origin, layer, type, length);
                block.Decode(reader);
            }
            if (buffer.Position != buffer.Length) throw new InvalidDataException("Unexpected trailing bytes.");
            return store;
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Malformed laboratory chunk.", ex);
        }
    }
}
