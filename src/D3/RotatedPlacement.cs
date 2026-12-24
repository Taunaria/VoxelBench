using VoxelBench.Spatial;

namespace VoxelBench.D3;

// D1 fixture dimensions 4×6×2 coarse cells, four fine addresses per axis.
internal sealed class RotatedPlacement(int variant, bool quarterTurn)
{
    private readonly StoreFacade changes = new(8, 8, 2, variant);
    internal int Count => changes.Count;
    internal int Revision { get; private set; }

    internal bool TryAddress(FineCell world, out int key)
    {
        long x = checked(world.X + 16), y = world.Y, z = world.Z;
        long sizeX = (quarterTurn ? 2 : 4) * 4;
        long sizeZ = (quarterTurn ? 4 : 2) * 4;
        if (x < 0 || x >= sizeX || y < 0 || y >= 24 || z < 0 || z >= sizeZ)
        {
            key = -1;
            return false;
        }
        int px = (int)(x / 4), py = (int)(y / 4), pz = (int)(z / 4);
        int sx = quarterTurn ? pz : px;
        int sz = quarterTurn ? 1 - px : pz;
        key = sx + 4 * (py + 6 * sz);
        return true;
    }

    internal Change Get(FineCell point)
        => TryAddress(point, out int key) ? changes.Get(key) : throw new ArgumentOutOfRangeException(nameof(point));

    internal void Put(FineCell point, Change change)
    {
        if (!TryAddress(point, out int key)) throw new ArgumentOutOfRangeException(nameof(point));
        if (changes.Get(key) == change) return;
        changes.Put(key, change);
        Revision++;
    }
}
