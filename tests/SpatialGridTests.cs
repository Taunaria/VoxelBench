using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class SpatialGridTests
{
    // Independent expectations from the M1 boundary table, with a fixed 8 m span.
    private static readonly (decimal X, long Fine, long Chunk, long Local, decimal CoarseOrigin)[] Cases =
    [
        (-8.01m, -17L, -2L, 15, -10m),
        (-8.00m, -16L, -1L, 0, -8m),
        (-7.99m, -16L, -1L, 0, -8m),
        (-0.50m, -1L, -1L, 15, -2m),
        (-0.01m, -1L, -1L, 15, -2m),
        (0.00m, 0L, 0L, 0, 0m),
        (0.49m, 0L, 0L, 0, 0m),
        (0.50m, 1L, 0L, 1, 0m),
        (1.99m, 3L, 0L, 3, 0m),
        (2.00m, 4L, 0L, 4, 2m),
        (7.99m, 15L, 0L, 15, 6m),
        (8.00m, 16L, 1L, 0, 8m),
        (8.01m, 16L, 1L, 0, 8m),
        (-4611686018427387904.00m, -9223372036854775808L, -576460752303423488L, 0, -4611686018427387904m),
        (4611686018427387903.50m, 9223372036854775807L, 576460752303423487L, 15, 4611686018427387902m)
    ];

    [Fact]
    public void BoundariesBelongToExactlyOneCellOnEveryAxis()
    {
        var fine = new SpatialGrid(16, 16, 16);
        var coarse = new SpatialGrid(16, 16, 16, 4);
        foreach (var (x, f, q, r, u) in Cases)
        {
            var point = new WorldPosition(x, x, x).ToFine();
            Assert.Equal(new FineCell(f, f, f), point);
            var address = fine.Locate(point);
            Assert.Equal(new ChunkIndex(q, q, q), address.Chunk);
            Assert.Equal(new LocalCell(r, r, r), address.Local);
            Assert.Equal(point, address.Origin);
            var large = coarse.Locate(point);
            Assert.Equal(address.Chunk, large.Chunk);
            Assert.Equal(new WorldPosition(u, u, u), large.Origin.WorldOrigin);
        }
    }

    [Fact]
    public void DecimalInputDoesNotRoundAcrossHalfMetreBoundaries()
    {
        var position = new WorldPosition(3.9999999999999999999999999999m,
            -0.0000000000000000000000000001m, -4.0000000000000000000000000001m);
        Assert.Equal(new FineCell(7, -1, -9), position.ToFine());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void RoundTripsAcrossDifferentSpansAndInt64Limits(int step)
    {
        var grid = new SpatialGrid(3 * step, 5 * step, 7 * step, step);
        long[] samples = [long.MinValue, long.MinValue + 1, -9007199254740993L, -57, -56, -55,
            -2, -1, 0, 1, 2, 55, 56, 57, 9007199254740993L, long.MaxValue - 1, long.MaxValue];
        foreach (long x in samples)
        foreach (long y in samples)
        {
            var point = new FineCell(x, y, ~x);
            Assert.Equal(point, point.WorldOrigin.ToFine());
            var address = grid.Locate(point, 19);
            Assert.Equal(19, address.Layer);
            var origin = address.Origin;
            Assert.Equal(address, grid.Locate(origin.WorldOrigin.ToFine(), 19));
            Check(point.X, origin.X, address.Chunk.X, address.Local.X, 3);
            Check(point.Y, origin.Y, address.Chunk.Y, address.Local.Y, 5);
            Check(point.Z, origin.Z, address.Chunk.Z, address.Local.Z, 7);
        }

        void Check(long value, long origin, long chunk, long local, int count)
        {
            Assert.InRange(local, 0L, count - 1L);
            Assert.Equal((decimal)origin, ((decimal)chunk * count + local) * step);
            Assert.InRange((decimal)value - origin, 0m, step - 1m);
        }
    }

    [Fact]
    public void All64FineCellsShareOneOriginButNotTheirOutsideNeighbours()
    {
        var grid = new SpatialGrid(16, 16, 16, 4);
        var address = grid.Locate(new WorldPosition(-0.01m, 0.50m, 8m).ToFine(), 2);
        Assert.Equal(new ChunkIndex(-1, 0, 1), address.Chunk);
        Assert.Equal(new LocalCell(3, 0, 0), address.Local);
        Assert.Equal(new WorldPosition(-2, 0, 8), address.Origin.WorldOrigin);
        for (int x = -4; x < 0; x++)
        for (int y = 0; y < 4; y++)
        for (int z = 16; z < 20; z++)
            Assert.Equal(address, grid.Locate(new(x, y, z), 2));

        FineCell[] neighbours = [new(-5, 0, 16), new(0, 0, 16), new(-4, -1, 16),
            new(-4, 4, 16), new(-4, 0, 15), new(-4, 0, 20)];
        foreach (var point in neighbours) Assert.NotEqual(address, grid.Locate(point, 2));
    }

    [Fact]
    public void GridAndLayerArePartOfTheAddressKey()
    {
        var grid = new SpatialGrid(16, 16, 16);
        var keys = new HashSet<CellAddress>
        {
            grid.Locate(default),
            new SpatialGrid(16, 16, 16).Locate(default, 0),
            grid.Locate(default, 1),
            new SpatialGrid(16, 16, 16, 2).Locate(default),
            new SpatialGrid(16, 16, 32).Locate(default)
        };
        Assert.Equal(4, keys.Count);
    }

    [Fact]
    public void RejectsUnsupportedGridsAndInvalidAddresses()
    {
        foreach (int step in new[] { -1, 0, 3, 16 })
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpatialGrid(48, 48, 48, step));
        Assert.Throws<ArgumentException>(() => new SpatialGrid(0, 16, 16));
        Assert.Throws<ArgumentException>(() => new SpatialGrid(16, -1, 16));
        Assert.Throws<ArgumentException>(() => new SpatialGrid(16, 16, 15, 2));
        var grid = new SpatialGrid(16, 16, 16, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Locate(default, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellAddress(grid, 0, default, new(-1, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellAddress(grid, 0, default, new(0, 4, 0)));
    }

    [Fact]
    public void RejectsOverflowWithoutWrappingOrClamping()
    {
        foreach (decimal x in new[] { decimal.MinValue, -4611686018427387904.1m, 4611686018427387904m, decimal.MaxValue })
            Assert.Throws<OverflowException>(() => new WorldPosition(0, x, 0).ToFine());
        var grid = new SpatialGrid(16, 16, long.MaxValue);
        foreach (long z in new[] { long.MinValue, -2L, 2L, long.MaxValue })
            Assert.Throws<OverflowException>(() => new CellAddress(grid, 0, new(0, 0, z), default));
        Assert.Equal(long.MinValue, grid.Locate(new(0, 0, long.MinValue)).Origin.Z);
    }
}
