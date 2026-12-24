using Xunit;

namespace VoxelBench.Tests;

public class BatchClockTests
{
    [Fact]
    public void ClockAndBatchPreserveStateAndCounts()
    {
        Assert.True(BatchClock.StepTicks > 0);
        int start = 0, calls = 0;
        var result = BatchClock.Measure(1024, () =>
        {
            Assert.Equal(0, start);
            start++;
            calls++;
        }, () => start--);
        Assert.Equal(1024, calls);
        Assert.Equal(0, start);
        Assert.True(result.Ticks > 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => BatchClock.Measure(0, () => {}));
    }

    [Fact]
    public void Va2BatchesAreIndependentOfFormat()
    {
        foreach (var world in new[] { VA2.World.Building(5, 1), VA2.World.Ground("Compact-0", []) })
        foreach (var format in world.Formats)
        {
            var row = VA2.Probe.RunCase(world, format, 16, 2, 1);
            Assert.Equal(16, row.Samples[0].Batch);
            Assert.Equal(world.Houses == 0 ? 64 : 8, row.Samples[1].Batch);
            Assert.Equal(world.Houses == 0 ? 512 : 1024, row.Samples.Last().Batch);
        }
    }
}
