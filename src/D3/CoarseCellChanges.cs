using VoxelBench.Spatial;

namespace VoxelBench.D3;

// Isolated 2 m cell and one-cell border in half-metre coordinates.
internal sealed class CoarseCellChanges
{
    private readonly SpatialGrid grid = new(4, 4, 4, 4);
    private readonly FineCell origin;
    private readonly StoreFacade changes;
    internal CoarseCellChanges(FineCell origin, int variant)
    {
        if (origin.X % 4 != 0 || origin.Y % 4 != 0 || origin.Z % 4 != 0)
            throw new ArgumentException("Origin must be aligned", nameof(origin));
        this.origin = origin;
        changes = new(8, 4, 2, variant);
    }
    internal int Count => changes.Count;

    private int Key(FineCell point)
    {
        var cell = grid.Locate(point).Origin;
        long x = checked(cell.X - origin.X) / 4 + 1;
        long y = checked(cell.Y - origin.Y) / 4 + 1;
        long z = checked(cell.Z - origin.Z) / 4 + 1;
        if (x is < 0 or > 2 || y is < 0 or > 2 || z is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(point));
        return checked((int)(x + 3 * y + 9 * z));
    }

    internal void Put(FineCell point, Change value) => changes.Put(Key(point), value);
    internal Change Get(FineCell point) => changes.Get(Key(point));
}
