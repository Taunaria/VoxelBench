namespace VoxelBench.Spatial;

/// <summary>One value per written voxel. Resolve basis positions with SpatialGrid.Locate.</summary>
internal sealed class VoxelStore<T> where T : unmanaged
{
    private readonly Dictionary<(SpatialGrid Grid, int Layer, ChunkIndex Chunk), Dictionary<LocalCell, T>> chunks = new();

    internal void AddChunk(SpatialGrid grid, FineCell origin, int layer = 0)
    {
        var address = grid.Locate(origin, layer);
        if (address.Local != default || address.Origin != origin)
            throw new ArgumentException("Expected an aligned chunk origin.", nameof(origin));

        // The entire chunk, including its last half-metre position, must be addressable.
        checked
        {
            _ = origin.X + (grid.SpanX - 1);
            _ = origin.Y + (grid.SpanY - 1);
            _ = origin.Z + (grid.SpanZ - 1);
        }
        chunks.Add((grid, layer, address.Chunk), new());
    }

    // Missing chunks fail on both paths. Only an unwritten voxel in a known chunk reads as default.
    internal T this[CellAddress address]
    {
        get => chunks[(address.Grid, address.Layer, address.Chunk)].GetValueOrDefault(address.Local);
        set => chunks[(address.Grid, address.Layer, address.Chunk)][address.Local] = value;
    }

    internal int WrittenCells => chunks.Values.Sum(cells => cells.Count);
}
