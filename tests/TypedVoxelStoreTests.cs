using System.Buffers.Binary;
using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class TypedVoxelStoreTests
{
    private static readonly Payload[] Types = Enum.GetValues<Payload>();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void WholeVoxelsSurviveAllTypePairsAndRoundtrip(int step)
    {
        var grid = new SpatialGrid(16, 24, 8, step);
        var store = new TypedVoxelStore();
        foreach (var type in Types)
        {
            store.AddChunk(grid, new(-16, 0, 0), (int)type, type);
            store.AddChunk(grid, default, (int)type, type);
        }

        // All layers overlap. A mismatched access must fail even for one-byte bool and byte.
        Exercise<byte>(Payload.Terrain, 1, 0, 1, 255);
        Exercise<ushort>(Payload.Building, 2, 0, 1, 255, 256, 65535);
        Exercise(Payload.Farm8, new Farm8(3, 4, 5), default, new(255, 0, 0), new(0, 255, 0),
            new(0, 0, 255), new(1, 1, 1), new(1, 2, 255));
        Exercise(Payload.Mask, true, true, false, true);
        Exercise(Payload.Farm16, new Farm16(3, 4, 500), default, new(255, 0, 0), new(0, 255, 0),
            new(0, 0, 1), new(1, 1, 255), new(1, 2, 256), new(1, 2, 65535));

        var image = store.Save();
        var loaded = TypedVoxelStore.Load(image);
        Assert.Equal(image, loaded.Save());
        Assert.Equal((byte)255, loaded.Read<byte>(Last(Payload.Terrain)));
        Assert.Equal(ushort.MaxValue, loaded.Read<ushort>(Last(Payload.Building)));
        Assert.Equal(new Farm8(1, 2, 255), loaded.Read<Farm8>(Last(Payload.Farm8)));
        Assert.True(loaded.Read<bool>(Last(Payload.Mask)));
        Assert.Equal(new Farm16(1, 2, 65535), loaded.Read<Farm16>(Last(Payload.Farm16)));

        CellAddress Last(Payload type) => grid.Locate(new(-1, 23, 7), (int)type);

        void Exercise<T>(Payload type, T control, params T[] values) where T : unmanaged
        {
            var last = Last(type);
            var neighbour = grid.Locate(new(0, 23, 7), (int)type);
            var left = grid.Locate(new(-step - 1, 23, 7), (int)type);
            Assert.Equal(default, store.Read<T>(last));
            store.Write(neighbour, control);
            store.Write(left, control);
            foreach (var value in values)
            {
                store.Write(last, value);
                for (int x = -step; x < 0; x++)
                for (int y = 24 - step; y < 24; y++)
                for (int z = 8 - step; z < 8; z++)
                    Assert.Equal(value, store.Read<T>(grid.Locate(new(x, y, z), (int)type)));
                Assert.Equal(control, store.Read<T>(neighbour));
                Assert.Equal(control, store.Read<T>(left));
            }
            var before = store.Save();
            foreach (var other in Types.Where(other => other != type))
            {
                Assert.Throws<InvalidOperationException>(() => store.Read<T>(Last(other)));
                Assert.Throws<InvalidOperationException>(() => store.Write(Last(other), control));
            }
            Assert.Equal(before, store.Save());
            var copy = TypedVoxelStore.Load(before);
            Assert.Equal(control, copy.Read<T>(neighbour));
            Assert.Equal(control, copy.Read<T>(left));
            copy.Write<T>(last, default);
            Assert.Equal(default, copy.Read<T>(last));
            Assert.Equal(values[^1], store.Read<T>(last));
        }
    }

    [Fact]
    public void GridsArePartOfTheKeyAndTypesCanChangeAcrossChunks()
    {
        var grids = new[] { 1, 2, 4, 8 }.Select(s => new SpatialGrid(16, 24, 8, s)).ToArray();
        var store = new TypedVoxelStore();
        foreach (var grid in grids)
        {
            store.AddChunk(grid, default, 0, Payload.Building);
            store.AddChunk(grid, new(16, 0, 0), 0, Payload.Terrain);
            store.Write(grid.Locate(new(grid.Step, 0, 0)), (ushort)(256 + grid.Step));
            store.Write(grid.Locate(new(16, 0, 0)), (byte)grid.Step);
        }
        var copy = TypedVoxelStore.Load(store.Save());
        foreach (var grid in grids)
        {
            Assert.Equal((ushort)(256 + grid.Step), copy.Read<ushort>(grid.Locate(new(grid.Step, 0, 0))));
            Assert.Equal((byte)grid.Step, copy.Read<byte>(grid.Locate(new(16, 0, 0))));
        }
    }

    [Fact]
    public void AllCellsInUnequalDimensionsMatchAnIndependentReference()
    {
        var grid = SpatialGrid.FromCellCounts(3, 4, 5, 2);
        var store = new TypedVoxelStore();
        store.AddChunk(grid, default, 0, Payload.Farm16);
        var expected = new Farm16[3, 4, 5];
        for (byte x = 0; x < 3; x++)
        for (byte y = 0; y < 4; y++)
        for (byte z = 0; z < 5; z++)
        {
            expected[x, y, z] = new(x, y, (ushort)(256 + z));
            store.Write(grid.Locate(new(2 * x + 1, 2 * y, 2 * z)), expected[x, y, z]);
        }
        var image = store.Save();
        var copy = TypedVoxelStore.Load(image);
        for (int z = 0; z < 5; z++)
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 3; x++)
        {
            Assert.Equal(expected[x, y, z], copy.Read<Farm16>(grid.Locate(new(2 * x, 2 * y + 1, 2 * z + 1))));
            int offset = 8 + 63 + 4 * (x + 3 * (y + 4 * z));
            Assert.Equal(new byte[] { (byte)x, (byte)y, (byte)z, 1 }, image[offset..(offset + 4)]);
        }
    }

    [Fact]
    public void BadRegistrationAndMissingAccessNeverChangeExistingData()
    {
        var grid = new SpatialGrid(16, 24, 8, 4);
        var store = new TypedVoxelStore();
        store.AddChunk(grid, default, 0, Payload.Terrain);
        store.Write(grid.Locate(default), (byte)42);
        var saved = store.Save();
        var absent = grid.Locate(default, 1);
        Assert.Throws<KeyNotFoundException>(() => store.Read<byte>(absent));
        Assert.Throws<KeyNotFoundException>(() => store.Write(absent, (byte)1));
        Assert.Throws<ArgumentException>(() => store.AddChunk(grid, default, 0, Payload.Mask));
        Assert.Throws<ArgumentException>(() => store.AddChunk(grid, new(1, 0, 0), 0, Payload.Mask));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.AddChunk(grid, default, 1, (Payload)99));
        Assert.Throws<OverflowException>(() => store.AddChunk(new(long.MaxValue, 2, 1), default, 1, Payload.Mask));
        Assert.Throws<OverflowException>(() => store.AddChunk(new(3, 1, 1), new(long.MaxValue - 1, 0, 0), 1, Payload.Mask));
        Assert.Throws<OverflowException>(() => store.AddChunk(new(1L << 30, 1, 1), default, 1, Payload.Farm16));
        Assert.Equal(saved, store.Save());
    }

    [Fact]
    public void SameWidthDoesNotImplySchemaCompatibility()
    {
        var grid = new SpatialGrid(1, 1, 1);
        var store = new TypedVoxelStore();
        store.AddChunk(grid, default, 0, Payload.Farm16);
        store.AddChunk(grid, default, 1, Payload.Building);
        store.Write(grid.Locate(default), new Farm16(255, 254, 256));
        store.Write(grid.Locate(default, 1), ushort.MaxValue);
        var saved = store.Save();
        Assert.Throws<InvalidOperationException>(() => store.Write(grid.Locate(default), uint.MaxValue));
        Assert.Throws<InvalidOperationException>(() => store.Read<uint>(grid.Locate(default)));
        Assert.Throws<InvalidOperationException>(() => store.Write(grid.Locate(default, 1), (short)-1));
        Assert.Throws<InvalidOperationException>(() => store.Read<short>(grid.Locate(default, 1)));
        Assert.Equal(saved, store.Save());
    }

    [Fact]
    public void InvalidImagesAreRejectedIncludingDamageAfterACompleteFirstChunk()
    {
        var grid = new SpatialGrid(1, 1, 1);
        var store = new TypedVoxelStore();
        store.AddChunk(grid, default, 1, Payload.Mask);
        store.AddChunk(grid, default, 0, Payload.Terrain);
        store.Write(grid.Locate(default), (byte)255);
        store.Write(grid.Locate(default, 1), true);
        var saved = store.Save();
        const int second = 8 + 60 + 1;
        Assert.Equal(130, saved.Length);
        Assert.Equal(1, saved[8 + 53]); // Ordered by layer regardless of insertion order.
        Assert.Equal(4, saved[second + 53]);
        foreach (int offset in new[] { 0, second + 48, second + 52, second + 53, second + 54,
                                       second + 55, second + 59, second + 60 })
        {
            var bad = saved.ToArray();
            bad[offset] = offset == second + 48 ? (byte)0 : (byte)99;
            Assert.Throws<InvalidDataException>(() => TypedVoxelStore.Load(bad));
        }
        var wrongWidth = saved.ToArray();
        wrongWidth[8 + 53] = (byte)Payload.Farm16;
        Assert.Throws<InvalidDataException>(() => TypedVoxelStore.Load(wrongWidth));
        var huge = saved.ToArray();
        BinaryPrimitives.WriteInt64LittleEndian(huge.AsSpan(second), long.MaxValue);
        Assert.Throws<InvalidDataException>(() => TypedVoxelStore.Load(huge));
        for (int n = 0; n < saved.Length; n++)
            Assert.Throws<InvalidDataException>(() => TypedVoxelStore.Load(saved[..n]));
        Assert.Throws<InvalidDataException>(() => TypedVoxelStore.Load([.. saved, 0]));
        Assert.Equal(saved, store.Save());
    }

    [Fact]
    public void LayoutSeparatesFieldBytesManagedPaddingAndFileHeaders()
    {
        var grid = SpatialGrid.FromCellCounts(32, 32, 32, 4);
        var store = new TypedVoxelStore();
        int expected = 8;
        foreach (var (type, width) in new[] { (Payload.Terrain, 1), (Payload.Building, 2),
                     (Payload.Farm8, 3), (Payload.Mask, 1), (Payload.Farm16, 4) })
        {
            store.AddChunk(grid, default, (int)type, type);
            var layout = store.Layout(grid.Locate(default, (int)type));
            Assert.Equal(new ChunkLayout(type, 32768, width, width), layout);
            Assert.Equal(0, layout.Padding);
            expected += 59 + width + 32768 * width;
        }
        Assert.Equal(expected, store.Save().Length);
        using var output = new StringWriter();
        M3Table.Write(output);
        Assert.Contains("360448 B Nutzdaten + 314 B Metadaten = 360762 B", output.ToString());
        Assert.Contains("Farm8 255 · Farm16 256", output.ToString());
    }
}
