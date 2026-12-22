using VoxelBench.M7;
using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class M7Tests
{
    [Theory]
    [InlineData("Block48", 1)]
    [InlineData("Spread48", 48)]
    public void SameTraceAcrossTilesAndResolution(string name, int blocks)
    {
        var s = Scenario.Create(name);
        Checkpoint[]? first = null;
        foreach (int edge in VA2.World.Edges)
        foreach (int step in new[] { 1, 4 })
        {
            var scene = new Scene(s, edge, step);
            var expected = new Reference(s);
            Assert.Equal(blocks, scene.Blocks);
            Assert.Equal(step == 1 ? 3145728 : 49152, scene.TerrainBytes);
            var states = new List<Checkpoint>();
            foreach (string action in Scenario.Steps)
            {
                if (action == "Load") scene = Scene.Load(scene.Save(), edge, step);
                else if (action != "Start") scene.Apply(action, s.Edit(action));
                expected.Advance(action);
                states.Add(expected.Check(scene, edge, action));
                foreach (var reads in s.Reads)
                foreach (int i in reads.Addresses)
                    Assert.Equal(expected.Read(i), scene.Read(i));
                foreach (int x in new[] { 63, 64 })
                {
                    Assert.Equal(9, scene.Base(x, 5, 58));
                    var door = scene.Visible(new(x, 5, 58));
                    Assert.Equal(action switch
                    {
                        "Opening" or "Repair" or "Load" => Surface.Excavated,
                        "Remove" => Surface.Terrain,
                        _ => Surface.Building
                    }, door.Source);
                    Assert.Equal(Surface.Terrain, scene.Visible(new(x, 5, 59)).Source);
                }
            }
            Assert.Equal(states[4] with { Step = "Load" }, states[5]);
            Assert.NotEqual(states[0].Farm, states[1].Farm);
            Assert.Equal(states[0].Terrain, states[^1].Terrain);
            Assert.NotEqual(states[5].Visible, states[^1].Visible);
            first ??= states.ToArray();
            Assert.Equal(first, states.ToArray());
        }
    }

    [Fact]
    public void RejectsWrongProfileDamagedSaveAndMissedCut()
    {
        var s = Scenario.Create("Spread48");
        var scene = new Scene(s, 64, 4);
        var data = scene.Save();
        Assert.Throws<InvalidDataException>(() => Scene.Load(data, 16, 4));
        Assert.Throws<InvalidDataException>(() => Scene.Load(data, 64, 1));
        Assert.Throws<InvalidDataException>(() => Scene.Load(data[..^1], 64, 4));
        data[100] ^= 1;
        Assert.Throws<InvalidDataException>(() => Scene.Load(data, 64, 4));
        var reference = new Reference(s);
        reference.Advance("Opening");
        scene.Apply("Remove", s.Edit("Remove"));
        Assert.Throws<InvalidDataException>(() => reference.Check(scene, 64, "Opening"));
        Assert.Throws<InvalidDataException>(() => Results.Validate([], false));
    }
}
