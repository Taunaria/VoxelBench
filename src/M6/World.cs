using System.Numerics;
using System.Runtime.CompilerServices;
using VoxelBench.Spatial;

namespace VoxelBench.M6;

internal enum Variant { Fine, Wide, ZFirst, Grid1m, Grid2m, Grid4m, Map2m, Overlay2m }

internal readonly record struct Detail(ushort Building, bool Cut, bool? Mask, Farm16 Farm);
internal readonly record struct Value(OverlayLayers Layers, Farm16 Farm, VisibleVoxel Visible);

// Index is the capacity of keys, buckets, links and references, excluding object headers.
// Fine layers have fixed capacity even when no override is active.
internal sealed record Model(int TerrainBytes, int BaseMaskBytes, int FarmBytes, int OverlayBytes,
    int IndexBytes, int SpareBytes, int PaddingBytes)
{
    internal int Payload => TerrainBytes + BaseMaskBytes + FarmBytes + OverlayBytes;
}

internal abstract class World
{
    internal const int Cells = 16 * 8 * 8;
    protected static readonly OverlayRules Rules = new(new Dictionary<ushort, byte> { [513] = 23, [514] = 24 });

    internal static FineCell Point(int i) => new(i % 16 - 8, i / 16 % 8, i / 128);
    internal static World Create(Variant kind)
    {
        World world = kind switch
        {
            Variant.Wide => new Arrays<ushort>(1),
            Variant.ZFirst => new Arrays<byte>(1, zFirst: true),
            Variant.Grid1m => new Arrays<byte>(2),
            Variant.Grid2m => new Arrays<byte>(4),
            Variant.Grid4m => new Arrays<byte>(8),
            Variant.Map2m => new Map(),
            Variant.Overlay2m => new Overlay(),
            Variant.Fine => new Arrays<byte>(1),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        world.Paint(false, 7);
        world.Paint(true, 9);
        return world;
    }

    internal abstract Value Read(FineCell p);
    internal abstract void Write(FineCell p, Detail d);
    // One logical edit is always a whole 4 m cube, including in the fine reference.
    internal abstract void Paint(bool right, byte terrain);
    internal abstract Model Shape { get; }

    private abstract class Planes : World
    {
        private readonly Detail[] details = new Detail[Cells];
        protected virtual int Offset(FineCell p) => (int)(p.X + 8 + 16 * (p.Y + 8 * p.Z));
        protected abstract byte Terrain(FineCell p);
        internal override void Write(FineCell p, Detail d) => details[Offset(p)] = d;

        internal override Value Read(FineCell p)
        {
            var d = details[Offset(p)];
            var layers = new OverlayLayers(Terrain(p), d.Building, d.Cut, false, d.Mask);
            return new(layers, d.Farm, Rules.Resolve(p, layers));
        }

        protected static Model Layout(int bytes, int index = 0, int spare = 0) =>
            new(bytes, 0, 4 * Cells, 5 * Cells, index, spare, Cells * (Unsafe.SizeOf<Detail>() - 9));
    }

    // Only the terrain varies. A constant false base mask needs no array in these controls.
    private sealed class Arrays<T>(int step, bool zFirst = false) : Planes where T : unmanaged, IBinaryInteger<T>
    {
        private readonly T[] terrain = new T[Cells / (step * step * step)];
        protected override int Offset(FineCell p) => zFirst
            ? (int)(p.Z + 8 * (p.Y + 8 * (p.X + 8))) : base.Offset(p);
        private int Index(FineCell p) => zFirst ? Offset(p) :
            (int)((p.X + 8) / step + 16 / step * (p.Y / step + 8 / step * (p.Z / step)));
        protected override byte Terrain(FineCell p) => byte.CreateChecked(terrain[Index(p)]);
        internal override Model Shape => Layout(terrain.Length * Unsafe.SizeOf<T>());
        internal override void Paint(bool right, byte value)
        {
            for (int z = 0; z < 8; z += step)
            for (int y = 0; y < 8; y += step)
            for (int x = right ? 0 : -8; x < (right ? 8 : 0); x += step)
                terrain[Index(new(x, y, z))] = T.CreateChecked(value);
        }
    }

    private sealed class Map : Planes
    {
        private static readonly SpatialGrid Grid = new(8, 8, 8, 4);
        private readonly VoxelStore<byte> terrain = new();
        internal Map()
        {
            terrain.AddChunk(Grid, new(-8, 0, 0));
            terrain.AddChunk(Grid, default);
        }
        protected override byte Terrain(FineCell p) => terrain[Grid.Locate(p)];
        internal override void Paint(bool right, byte value)
        {
            for (int z = 0; z < 8; z += 4)
            for (int y = 0; y < 8; y += 4)
            for (int x = 0; x < 8; x += 4)
                terrain[Grid.Locate(new(x + (right ? 0 : -8), y, z))] = value;
        }
        internal override Model Shape => Layout(terrain.WrittenCells,
            terrain.ChunkSlots * ChunkIndexBytes + terrain.CellSlots * (12 + Unsafe.SizeOf<LocalCell>()),
            terrain.CellSlots - terrain.WrittenCells);
    }

    // One bucket, hash, next, key and reference per allocated dictionary slot.
    private static int ChunkIndexBytes => 12 + Unsafe.SizeOf<(SpatialGrid, int, ChunkIndex)>() + IntPtr.Size;

    private sealed class Overlay : World
    {
        private readonly VoxelOverlay layers = new();
        internal Overlay()
        {
            for (int z = 0; z < 8; z += 4)
            for (int y = 0; y < 8; y += 4)
            for (int x = -8; x < 8; x += 4)
                layers.AddRegion(new(x, y, z));
        }
        internal override void Paint(bool right, byte value)
        {
            for (int z = 0; z < 8; z += 4)
            for (int y = 0; y < 8; y += 4)
            for (int x = 0; x < 8; x += 4)
                layers.SetTerrain(new(x + (right ? 0 : -8), y, z), value);
        }
        internal override void Write(FineCell p, Detail d)
        {
            layers.SetBuilding(p, d.Building);
            layers.SetCut(p, d.Cut);
            layers.SetFineMask(p, d.Mask);
            layers.SetFarm(p, d.Farm);
        }
        internal override Value Read(FineCell p)
        {
            var raw = layers.ReadLayers(p);
            return new(raw, layers.ReadFarm(p), Rules.Resolve(p, raw));
        }
        internal override Model Shape => new(16, 16, Cells * 4, Cells * 5,
            layers.ChunkSlots * ChunkIndexBytes, 0, 0);
    }
}
