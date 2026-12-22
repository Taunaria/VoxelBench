using System.Security.Cryptography;
using VoxelBench.VA2;
using Xunit;

namespace VoxelBench.Tests;

public class VA2Tests
{
    [Fact]
    public void EveryBitPreservesUnrelatedFieldsAndNeighbours()
    {
        foreach (var layout in World.Ground("empty", []).Formats)
        {
            var s = new Store(World.Ground("empty", []), layout, 16);
            s[62] = 77;
            s[64] = 245;
            for (int v = 0; v <= 255; v++)
            {
                Assert.Equal(v, World.Pack(v & 3, v >> 2 & 3, v >> 4 & 3, v >> 6 & 1, v >> 7));
                s[63] = (byte)v;
                for (int bit = 0; bit < 8; bit++)
                {
                    int changed = v ^ (1 << bit);
                    s[63] = (byte)changed;
                    Assert.Equal(changed, s[63]);
                    s[63] = (byte)v;
                    Assert.Equal(v, s[63]);
                    Assert.Equal(77, s[62]);
                    Assert.Equal(245, s[64]);
                }
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => s[-1] = 0);
            Assert.Throws<ArgumentOutOfRangeException>(() => s[World.Area] = 0);
            Assert.Throws<ArgumentOutOfRangeException>(() => s[0] = 256);
            s[World.Area - 1] = 255;
            Assert.Equal(255, Store.Load(s.Save())[World.Area - 1]);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => World.Pack(4, 0, 0, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => World.Pack(0, 0, 0, -1, 0));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void ActiveTilesReleaseLastEntryAndRespectWorldPositions(int edge)
    {
        var block = World.Matrix().First(w => w.Name == "Block48");
        var spread = World.Matrix().First(w => w.Name == "Spread48");
        Assert.Equal(1, new Store(block, Layout.Active, edge).Blocks);
        var s = new Store(spread, Layout.Active, edge);
        Assert.Equal(48, s.Blocks);
        s = Store.Load(s.Save());
        for (int i = 0; i < World.Area; i++)
            if (spread.Cells[i] != 0) s[i] = 0;
        Assert.Equal(0, s.Blocks);
        Assert.Equal(44, s.Save().Length);
    }

    [Fact]
    public void SingleHoleSingleCellAndReclaimedTiles()
    {
        foreach (var edge in World.Edges)
        foreach (var layout in new[] { Layout.Packed, Layout.Four, Layout.Sparse, Layout.Active })
        {
            var world = World.Ground("OneHole", Enumerable.Range(1, World.Area - 1));
            var store = new Store(world, layout, edge);
            store.Verify(world.Cells);
            store[0] = 255;
            for (int i = 1; i < World.Area; i++) store[i] = 0;
            var expected = new ushort[World.Area];
            expected[0] = 255;
            Store.Load(store.Save()).Verify(expected);
            if (layout == Layout.Active) Assert.Equal(1, store.Blocks);
        }
    }

    [Fact]
    public void FieldSupportsEveryBitButTemplateRejectsUnrepresentableParts()
    {
        var world = World.Building(5, 1);
        var field = new Store(world, Layout.Field, 16);
        for (int bit = 0; bit < 16; bit++)
        {
            ushort changed = (ushort)(world.Cells[63] ^ (1 << bit));
            field[63] = changed;
            Assert.Equal(changed, field[63]);
            Assert.Equal(world.Cells[64], field[64]);
            field[63] = world.Cells[63];
        }
        foreach (var format in new[] { Layout.Masks, Layout.Groups })
        {
            var s = new Store(world, format, 16);
            Assert.Equal(0, s[1153]);
            Assert.Throws<InvalidDataException>(() => s[63] = 65535);
            foreach (int i in new[] { 63, 64, 127, 128 })
            {
                s[i] |= World.Damage;
                Assert.Equal(world.Cells[i] | World.Damage, s[i]);
                s[i] = world.Cells[i];
            }
            // The first house is split at x=8, z=6. Local section slots 55, 63 and 71
            // exercise both sides of the first word boundary.
            var expected = (ushort[])world.Cells.Clone();
            foreach (int i in new[] { 192 + 16 + 15, 192 + 16 + 15 - 16, 192 + 2 * 16 + 15 })
            {
                s[i] = expected[i] = (ushort)(expected[i] | World.Damage);
                s.Verify(expected);
            }
            var save = s.Save();
            Store.Load(save).Verify(expected);
            Assert.Throws<InvalidDataException>(() => Store.Load(save[..^1]));
            save[8] ^= 1;
            Assert.Throws<InvalidDataException>(() => Store.Load(save));
            SHA256.HashData(save.AsSpan(0, save.Length - 32)).CopyTo(save, save.Length - 32);
            Assert.Throws<InvalidDataException>(() => Store.Load(save));
        }
    }

    [Fact]
    public void EachPhaseAndEditSurvivesFreshLoadAcrossSections()
    {
        foreach (int phase in Enumerable.Range(1, 6))
        foreach (int edge in World.Edges)
        {
            var world = World.Building(phase, 8);
            foreach (var layout in world.Formats)
            {
                ushort[] expected = [.. world.Cells];
                var s = Store.Load(new Store(world, layout, edge).Save());
                s.Verify(expected);
                foreach (var edit in world.Actions)
                {
                    foreach (var step in edit.Writes) s[step.Index] = expected[step.Index] = (ushort)step.Value;
                    s = Store.Load(s.Save());
                    s.Verify(expected);
                }
            }
        }
    }
}
