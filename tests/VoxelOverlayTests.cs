using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class VoxelOverlayTests
{
    private static readonly OverlayRules Rules = new(new Dictionary<ushort, byte>
        { [513] = 23, [1] = 7, [65535] = 255 });

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public void EveryFineEditPreservesOther63AndNeighbour(int start)
    {
        var world = new VoxelOverlay();
        world.AddRegion(new(start, 0, 0));
        world.AddRegion(new(start + 4, 0, 0));
        world.SetTerrain(new(start + 3, 3, 3), 7);
        world.SetTerrain(new(start + 4, 0, 0), 9);
        world.SetBaseMask(new(start, 0, 0), true);
        var ground = new VisibleVoxel(Surface.Terrain, 7, true);
        var raw = new OverlayLayers(7, 0, false, true, null);

        // Independent, dense reference in world order. No grid keys or resolver.
        var reference = new (OverlayLayers Layers, VisibleVoxel View, Farm16 Farm)[8, 4, 4];
        for (int x = 0; x < 8; x++)
        for (int y = 0; y < 4; y++)
        for (int z = 0; z < 4; z++)
        {
            var farm = new Farm16((byte)x, (byte)y, (ushort)(256 + z));
            world.SetFarm(new(start + x, y, z), farm);
            reference[x, y, z] = x < 4 ? (raw, ground, farm) :
                (new OverlayLayers(9, 0, false, false, null), new VisibleVoxel(Surface.Terrain, 9, false), farm);
        }

        for (int x = 0; x < 4; x++)
        for (int y = 0; y < 4; y++)
        for (int z = 0; z < 4; z++)
        {
            var target = new FineCell(start + x, y, z);
            var built = raw with { Building = 513 };
            var house = new VisibleVoxel(Surface.Building, 23, true);
            var hole = new VisibleVoxel(Surface.Excavated, 0, true);
            world.SetBuilding(target, 513);
            Verify(built, house);
            world.SetCut(target, true);
            Verify(built with { Cut = true }, hole);
            world.SetFineMask(target, false);
            Verify(built with { Cut = true, FineMask = false }, hole with { Mask = false });
            world.SetFineMask(target, null);
            Verify(built with { Cut = true }, hole);
            world.SetCut(target, false);
            Verify(built, house);
            world.SetBuilding(target, 0);
            Verify(raw, ground);

            void Verify(OverlayLayers layers, VisibleVoxel view)
            {
                reference[x, y, z].Layers = layers;
                reference[x, y, z].View = view;
                for (int i = 0; i < 8; i++)
                for (int j = 0; j < 4; j++)
                for (int k = 0; k < 4; k++)
                {
                    var p = new FineCell(start + i, j, k);
                    var expected = reference[i, j, k];
                    Assert.Equal(expected.Layers, world.ReadLayers(p));
                    Assert.Equal(expected.View, world.Read(p, Rules));
                    Assert.Equal(expected.Farm, world.ReadFarm(p));
                }
            }
        }
    }

    [Fact]
    public void EmptyCutAndSameMaterialReplacementHaveDistinctOrigins()
    {
        var world = new VoxelOverlay();
        world.AddRegion(default);
        Assert.Equal(new VisibleVoxel(Surface.Empty, 0, false), world.Read(default, Rules));
        world.SetCut(default, true);
        Assert.Equal(new VisibleVoxel(Surface.Excavated, 0, false), world.Read(default, Rules));
        world.SetTerrain(new(3, 3, 3), 7);
        world.SetBuilding(default, 1);
        Assert.False(world.Read(default, Rules).Occupied);
        Assert.Equal(new VisibleVoxel(Surface.Building, 7, false), world.Read(default, Rules with { CutEnabled = false }));
        world.SetBuilding(default, 0);
        Assert.Equal(Surface.Excavated, world.Read(default, Rules).Source);
        world.SetCut(default, false);
        Assert.True(world.Read(default, Rules).Occupied);
        Assert.Equal(Surface.Terrain, world.Read(default, Rules).Source);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConflictsAreLocalAndIndependentOfWriteOrder(bool buildingFirst)
    {
        var world = new VoxelOverlay();
        world.AddRegion(default);
        var p = new FineCell(2, 1, 3);
        world.SetTerrain(p, 7);
        var tie = Rules with { BuildingRank = 20 };
        if (buildingFirst) world.SetBuilding(p, 513);
        else world.SetCut(p, true);
        Assert.Equal(buildingFirst ? Surface.Building : Surface.Excavated, world.Read(p, tie).Source);
        if (buildingFirst) world.SetCut(p, true);
        else world.SetBuilding(p, 513);
        var before = world.ReadLayers(p);
        var error = Assert.Throws<InvalidDataException>(() => world.Read(p, tie));
        Assert.Contains(p.ToString(), error.Message);
        Assert.Contains("20", error.Message);
        Assert.Contains("Building", error.Message);
        Assert.Contains("Excavated", error.Message);
        Assert.Equal(Surface.Terrain, world.Read(default, tie).Source);
        Assert.Equal(Surface.Terrain, world.Read(p, tie with { TerrainRank = 21 }).Source);
        Assert.Equal(Surface.Excavated, world.Read(p, Rules with { TerrainRank = 10 }).Source);
        Assert.Equal(before, world.ReadLayers(p));
    }

    [Fact]
    public void RemovingBuildingFirstLeavesTunnelOverUpdatedTerrain()
    {
        var world = new VoxelOverlay();
        world.AddRegion(default);
        world.SetTerrain(default, 7);
        for (int x = 0; x < 4; x++)
        {
            world.SetCut(new(x, 1, 1), true);
            if (x is 1 or 2) world.SetBuilding(new(x, 1, 1), 513);
        }
        world.SetTerrain(new(2, 1, 1), 8);
        var tie = Rules with { BuildingRank = Rules.CutRank };
        for (int x = 1; x <= 2; x++)
        {
            var p = new FineCell(x, 1, 1);
            Assert.Throws<InvalidDataException>(() => world.Read(p, tie));
            Assert.Equal(new OverlayLayers(8, 513, true, false, null), world.ReadLayers(p));
            world.SetBuilding(p, 0);
        }
        for (int x = 0; x < 4; x++)
        {
            var p = new FineCell(x, 1, 1);
            Assert.Equal(new VisibleVoxel(Surface.Excavated, 0, false), world.Read(p, tie));
            world.SetCut(p, false);
        }
        for (int x = 0; x < 4; x++)
        for (int y = 0; y < 4; y++)
        for (int z = 0; z < 4; z++)
            Assert.Equal(new VisibleVoxel(Surface.Terrain, 8, false), world.Read(new(x, y, z), tie));
    }

    [Fact]
    public void MaskPriorityAndPresenceAreIndependentOfMaterial()
    {
        var world = new VoxelOverlay();
        world.AddRegion(default);
        world.SetFineMask(default, true);
        Assert.Equal(new VisibleVoxel(Surface.Empty, 0, true), world.Read(default, Rules));
        Assert.False(world.Read(default, Rules with { BaseMaskRank = 11 }).Mask);
        var tie = Rules with { BaseMaskRank = 10 };
        Assert.Throws<InvalidDataException>(() => world.Read(default, tie));
        world.SetFineMask(default, null);
        Assert.False(world.Read(default, tie).Mask);
        Assert.Null(world.ReadLayers(default).FineMask);
    }

    [Fact]
    public void MissingRegionsAndInvalidMappingsCannotEraseRawData()
    {
        var world = new VoxelOverlay();
        Assert.Throws<KeyNotFoundException>(() => world.Read(default, Rules));
        Assert.Throws<KeyNotFoundException>(() => world.SetBuilding(default, 1));
        Assert.Throws<ArgumentException>(() => world.AddRegion(new(1, 0, 0)));
        world.AddRegion(default);
        world.SetBuilding(default, ushort.MaxValue);
        Assert.Equal(new VisibleVoxel(Surface.Building, 255, false), world.Read(default, Rules));
        var table = new Dictionary<ushort, byte>();
        var custom = new OverlayRules(table);
        Assert.Throws<InvalidDataException>(() => world.Read(default, custom));
        table[ushort.MaxValue] = 0;
        Assert.Throws<InvalidDataException>(() => world.Read(default, custom));
        table[ushort.MaxValue] = 42;
        Assert.Equal((byte)42, world.Read(default, custom).Material);
        Assert.Equal(ushort.MaxValue, world.ReadLayers(default).Building);
    }

    [Fact]
    public void FoundationAndTunnelRevealCurrentTerrainOnRemoval()
    {
        using var output = new StringWriter();
        M4Table.Write(output);
        string text = output.ToString();
        Assert.Contains("| Tunnel | 58 | 2 | 4 | 7 |", text);
        Assert.Contains("| Bau hat Vorrang | 58 | 4 | 2 | 7 |", text);
        Assert.Contains("| Tunnel entfernt | 60 | 4 | 0 | 7 |", text);
        Assert.Contains("| Grundwert geändert | 60 | 4 | 0 | 8 |", text);
        Assert.Contains("| Fundament entfernt | 64 | 0 | 0 | 8 |", text);
        Assert.Contains("M4 OK · 7 Schritte", text);
    }
}
