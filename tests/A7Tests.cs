using Xunit;
using static VoxelBench.A7;

namespace VoxelBench.Tests;

public class A7Tests
{
    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 18)]
    public void StrictDirectionalThresholds(bool full, int boundary)
    {
        Assert.Equal("Schwelle", Filter("S", full, 100, boundary-1, 0));
        Assert.Equal("Schwelle", Filter("S", full, 100, boundary, 0));
        Assert.Null(Filter("S", full, 100, boundary+1, 0));
    }

    [Fact]
    public void ReserveAndDwellAreIndependent()
    {
        Assert.NotNull(Filter("N", true, 100, Reserve-1, 0));
        Assert.NotNull(Filter("N", true, 100, Reserve, 0));
        Assert.Null(Filter("N", true, 100, Reserve+1, 0));
        Assert.NotNull(Filter("D", true, 100, 1, Dwell-1));
        Assert.Null(Filter("D", true, 100, 1, Dwell));
        Assert.Null(Filter("D", true, 100, 1, Dwell+1));
        Assert.NotNull(Filter("SDN", true, 100, 11, Dwell));
        Assert.NotNull(Filter("SDN", false, 100, 16, Dwell));
        Assert.NotNull(Filter("SDN", false, 100, 20, Dwell-1));
        Assert.Null(Filter("SDN", false, 100, 20, Dwell));
        Assert.NotNull(Filter("Sofort", true, 100, 0, Dwell));
    }

    [Theory]
    [InlineData("Sofort", true, 9)]
    [InlineData("Sofort", false, 8)]
    [InlineData("D", true, 3)]
    [InlineData("S", true, 0)]
    [InlineData("N", false, 0)]
    [InlineData("SDN", true, 0)]
    public void OscillationsExerciseTheControl(string mode, bool full, int expected)
    {
        int changes = 0, last = -Dwell;
        for (int step = 0; step < 9; step++)
        {
            if (Hold(mode, full, step%2 == 0 ? 10 : -10, step-last) != null) continue;
            full = !full;
            changes++;
            last = step;
        }
        Assert.Equal(expected, changes);
    }

    [Fact]
    public void DirectionalThresholdCanSuppressOnlyTheReturn()
    {
        Assert.Null(Hold("S", true, 20, Dwell));
        Assert.Equal("Schwelle", Hold("S", false, -20, Dwell));
        Assert.Null(Hold("N", false, -20, Dwell));
    }

    [Fact]
    public void StrongReversalWaitsOnlyUntilFirstEligibleBoundary()
    {
        foreach (var mode in Modes.Skip(2))
        {
            Assert.Null(Hold(mode, true, 40, Dwell));
            Assert.NotNull(Hold(mode, false, 40, 1));
            Assert.Equal(mode.Contains('D'), Hold(mode, false, -40, 2) != null);
            Assert.Null(Hold(mode, false, -40, 3));
            Assert.Null(Hold(mode, true, 40, 3));
        }
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(8, false)]
    [InlineData(16, true)]
    [InlineData(16, false)]
    public void SameInputsPreserveTheEntireValueClass(int edge, bool mask)
    {
        foreach (string scenario in new[] { "Pendel", "Grenze", "Stabil", "Vielfalt", "Sprung" })
        {
            var edits = Sequence(edge, mask, scenario);
            Assert.Equal(9, edits.Length);
            Assert.Equal(edits.SelectMany(e => e.Writes), Sequence(edge, mask, scenario).SelectMany(e => e.Writes));
            uint[] cells = new uint[edge*edge*edge];
            foreach (var edit in edits)
            {
                foreach (var w in edit.Writes) cells[w.Index] = w.Value;
                if (mask) Assert.DoesNotContain(cells, v => v > 1);
                else
                {
                    Assert.DoesNotContain(0u, cells);
                    if (scenario == "Pendel") Assert.Contains(uint.MaxValue, cells);
                }
            }
        }
    }
}
