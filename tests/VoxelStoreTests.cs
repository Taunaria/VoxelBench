using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class VoxelStoreTests
{
    private enum Material : byte { Erde, Stein, Sand, Fels }

    [Theory]
    [InlineData(1, 1, 15, 23, 7)]
    [InlineData(2, 8, 7, 11, 3)]
    [InlineData(4, 64, 3, 5, 1)]
    [InlineData(8, 512, 1, 2, 0)]
    public void EveryBasisPositionReplacesTheSameWholeVoxel(int step, int count, int i, int j, int k)
    {
        // Last voxel of the 8 x 12 x 4 m chunk immediately to the left of x = 0.
        var grid = new SpatialGrid(16, 24, 8, step);
        var points = new List<FineCell>();
        for (int x = -step; x < 0; x++)
        for (int y = 24 - step; y < 24; y++)
        for (int z = 8 - step; z < 8; z++)
            points.Add(new(x, y, z));

        Assert.Equal(count, points.Count);
        var key = Assert.Single(points.Select(p => grid.Locate(p)).Distinct());
        Assert.Equal(new ChunkIndex(-1, 0, 0), key.Chunk);
        Assert.Equal(new LocalCell(i, j, k), key.Local);
        Assert.Equal(points[0], key.Origin);

        var store = new VoxelStore<Material>();
        store.AddChunk(grid, new(-16, 0, 0));
        store.AddChunk(grid, default);
        store.AddChunk(grid, new(-16, 24, 0));
        store.AddChunk(grid, new(-16, 0, 8));
        if (step == 8) store.AddChunk(grid, new(-16, 0, -8));
        FineCell[] neighbours = [new(0, 23, 7), new(-step - 1, 23, 7),
            new(-1, 24, 7), new(-1, 23 - step, 7), new(-1, 23, 8), new(-1, 23, 7 - step)];
        foreach (var point in neighbours) store[grid.Locate(point)] = Material.Fels;
        Assert.Equal(6, store.WrittenCells);

        for (int n = 0; n < count; n++)
        {
            WriteAndCheck(points[n], Material.Erde);
            WriteAndCheck(points[n], Material.Stein);
            WriteAndCheck(points[(n + 1) % count], Material.Sand);
        }

        void WriteAndCheck(FineCell point, Material value)
        {
            store[grid.Locate(point)] = value;
            foreach (var p in points) Assert.Equal(value, store[grid.Locate(p)]);
            foreach (var p in neighbours) Assert.Equal(Material.Fels, store[grid.Locate(p)]);
            Assert.Equal(7, store.WrittenCells);
        }
    }

    [Fact]
    public void SameLocalIndexInDifferentGridsLayersAndChunksIsIndependent()
    {
        var fine = new SpatialGrid(16, 16, 16);
        var coarse = new SpatialGrid(16, 16, 16, 4);
        var store = new VoxelStore<int>();
        store.AddChunk(fine, default);
        store.AddChunk(coarse, default);
        store.AddChunk(coarse, default, 1);
        store.AddChunk(coarse, new(16, 0, 0));

        CellAddress[] keys = [fine.Locate(new(1, 0, 0)), coarse.Locate(new(4, 0, 0)),
            coarse.Locate(new(4, 0, 0), 1), coarse.Locate(new(20, 0, 0))];
        Assert.All(keys, key => Assert.Equal(new LocalCell(1, 0, 0), key.Local));
        for (int i = 0; i < keys.Length; i++) store[keys[i]] = i + 1;
        store[coarse.Locate(new(7, 3, 3))] = 99;
        Assert.Equal(new[] { 1, 99, 3, 4 }, keys.Select(key => store[key]));
        Assert.Equal(4, store.WrittenCells);
    }

    [Theory]
    [InlineData(1, 2, 4, 8)]
    [InlineData(2, 4, 8, 16)]
    [InlineData(4, 8, 16, 32)]
    [InlineData(8, 16, 32, 64)]
    public void FixedCellCountsAllowDifferentPhysicalSpans(int step, int x, int y, int z)
    {
        var grid = SpatialGrid.FromCellCounts(2, 4, 8, step);
        Assert.Equal(new SpatialGrid(x, y, z, step), grid);
        Assert.Equal(new LocalCell(1, 3, 7), grid.Locate(new(x - 1, y - 1, z - 1)).Local);
        Assert.Equal(new ChunkIndex(1, 1, 1), grid.Locate(new(x, y, z)).Chunk);
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 8)]
    public void AdjacentChunksCanUseDifferentSteps(int leftStep, int rightStep)
    {
        var left = new SpatialGrid(16, 16, 16, leftStep);
        var right = new SpatialGrid(16, 16, 16, rightStep);
        var store = new VoxelStore<int>();
        store.AddChunk(left, new(-16, 0, 0));
        store.AddChunk(right, default);
        store[left.Locate(new(-1, 0, 0))] = 11;
        store[right.Locate(new(rightStep - 1, 0, 0))] = 22;
        Assert.Equal(11, store[left.Locate(new(-leftStep, 0, 0))]);
        Assert.Equal(22, store[right.Locate(default)]);
        Assert.Throws<KeyNotFoundException>(() => store[left.Locate(default)]);
        Assert.Throws<KeyNotFoundException>(() => store[right.Locate(new(-1, 0, 0))] = 33);
        Assert.Equal(2, store.WrittenCells);
    }

    [Fact]
    public void OnlyChunkPlacementRequiresAlignmentAndMissingChunksAreNeverCreated()
    {
        var grid = new SpatialGrid(16, 24, 8, 4);
        var store = new VoxelStore<int>();
        foreach (var origin in new FineCell[] { new(-15, 0, 0), new(0, 4, 0), new(0, 0, -4) })
            Assert.Throws<ArgumentException>(() => store.AddChunk(grid, origin));
        var inside = grid.Locate(new(-15, 1, 1));
        Assert.Throws<KeyNotFoundException>(() => store[inside] = 1);
        Assert.Throws<KeyNotFoundException>(() => store[inside]);
        Assert.Equal(0, store.WrittenCells);

        store.AddChunk(grid, new(-16, 0, 0));
        Assert.Equal(0, store[inside]);
        store[inside] = 123;
        Assert.Throws<ArgumentException>(() => store.AddChunk(grid, new(-16, 0, 0)));
        Assert.Equal(123, store[grid.Locate(new(-16, 0, 0))]);
    }

    [Fact]
    public void RejectsOverflowButAllowsLastRepresentableBasisPosition()
    {
        Assert.Throws<OverflowException>(() => SpatialGrid.FromCellCounts(1, long.MaxValue, 1, 2));
        var store = new VoxelStore<int>();
        var uneven = new SpatialGrid(3, 1, 1);
        Assert.Throws<OverflowException>(() => store.AddChunk(uneven, new(long.MaxValue - 1, 0, 0)));
        var grid = new SpatialGrid(8, 8, 8, 8);
        store.AddChunk(grid, new(long.MaxValue - 7, 0, 0));
        store[grid.Locate(new(long.MaxValue, 7, 7))] = 1;
        Assert.Equal(1, store[grid.Locate(new(long.MaxValue - 7, 0, 0))]);
    }
}
