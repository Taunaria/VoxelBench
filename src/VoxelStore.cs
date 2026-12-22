namespace VoxelBench.Spatial;

/// <summary>One value per written voxel. Resolve basis positions with SpatialGrid.Locate.</summary>
internal sealed class VoxelStore<T> where T : unmanaged
{
    private readonly Dictionary<(SpatialGrid Grid, int Layer, ChunkIndex Chunk), Dictionary<LocalCell, T>> chunks = new();

    internal void AddChunk(SpatialGrid grid, FineCell origin, int layer = 0)
    {
        var address = grid.ChunkStart(origin, layer);
        chunks.Add((grid, layer, address.Chunk), new());
    }

    // Missing chunks fail on both paths. Only an unwritten voxel in a known chunk reads as default.
    internal T this[CellAddress address]
    {
        get => chunks[(address.Grid, address.Layer, address.Chunk)].GetValueOrDefault(address.Local);
        set => chunks[(address.Grid, address.Layer, address.Chunk)][address.Local] = value;
    }

    internal int ChunkSlots => chunks.EnsureCapacity(0);
    internal int CellSlots => chunks.Values.Sum(cells => cells.EnsureCapacity(0));

    internal int WrittenCells => chunks.Values.Sum(cells => cells.Count);
}
