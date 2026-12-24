namespace VoxelBench.D3;

// Eight independent placements share one immutable 4×2×2 template.
internal sealed class InstanceChanges(int variant)
{
    private readonly StoreFacade[] instances = Enumerable.Range(0, 8)
        .Select(_ => new StoreFacade(4, 4, 2, variant)).ToArray();
    private readonly bool[] mirrored = new bool[8];

    internal void MirrorX(int instance) => mirrored[instance] = !mirrored[instance];
    internal void Put(int instance, int x, int y, int z, Change change)
        => instances[instance].Put(Address(x, y, z), change);
    internal Change Get(int instance, int x, int y, int z)
        => instances[instance].Get(Address(x, y, z));
    internal int Count(int instance) => instances[instance].Count;
    internal int WorldX(int instance, int localX) => -32 + 8 * instance + (mirrored[instance] ? 3 - localX : localX);

    private static int Address(int x, int y, int z)
    {
        if ((uint)x >= 4 || (uint)y >= 2 || (uint)z >= 2) throw new ArgumentOutOfRangeException(nameof(x));
        return x + 4 * (y + 2 * z);
    }
}
