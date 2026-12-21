using Xunit;
using static VoxelBench.ChunkReport;

namespace VoxelBench.Tests;

public class LongTests
{
    internal static SampleTime[] Samples()
    {
        var samples = new List<SampleTime>();
        for (int launch = 1; launch <= 3; launch++)
        {
            long calls = 1_000_000 * launch;
            samples.Add(new("Workload", "Pilot", 16, 200, launch, 1));
            samples.Add(new("Overhead", "Actual", calls, 500, launch, 1));
            for (int i = 1; i <= 5; i++)
                samples.Add(new("Workload", "Warmup", calls, 500, launch, i));
            for (int i = 1; i <= 15; i++)
            {
                samples.Add(new("Workload", "Actual", calls, calls * 100, launch, i));
                samples.Add(new("Workload", "Result", calls, calls * 90, launch, i));
            }
        }
        return samples.ToArray();
    }

    [Fact]
    public void NormalizesOncePerLaunchAndAppliesDurationLimitBeforeOverhead()
    {
        var runs = Analyze(Samples().Reverse().ToArray());
        Assert.Equal(3, runs.Length);
        Assert.All(runs, run =>
        {
            Assert.Equal(90, run.Median);
            Assert.Equal(100 * run.Index, run.MinimumMs);
            Assert.False(run.Short);
            Assert.False(run.Unstable);
            Assert.Equal(0, run.Deviation);
        });
        Assert.Equal(0, RelativeRange(runs));
    }

    [Fact]
    public void KeepsOutliersAndFlagsShortSamplesAndDrift()
    {
        var samples = Samples();
        int first = Array.FindIndex(samples, m => m.IterationMode == "Workload" && m.IterationStage == "Actual");
        samples[first] = samples[first] with { Nanoseconds = 99_999_999 };
        samples[first + 1] = samples[first + 1] with { Nanoseconds = 1_000_000 };
        var runs = Analyze(samples);
        Assert.True(runs[0].Short);
        Assert.True(runs[0].Unstable);
        Assert.Equal(90, runs[0].Median);
        Assert.Equal(89 / Math.Sqrt(15), runs[0].Deviation, 8);
        runs[2] = runs[2] with { Median = 99 };
        Assert.Equal(0.10, RelativeRange(runs));
        runs[2] = runs[2] with { Median = 100 };
        Assert.True(RelativeRange(runs) > 0.10);
    }

    [Theory]
    [InlineData("Pilot")]
    [InlineData("Warmup")]
    [InlineData("Actual")]
    [InlineData("Result")]
    public void RejectsMissingOrRepeatedIterations(string stage)
    {
        var samples = Samples().ToList();
        var sample = samples.First(m => m.IterationMode == "Workload" && m.IterationStage == stage);
        samples.Remove(sample);
        Assert.Throws<InvalidDataException>(() => Analyze(samples.ToArray()));
        if (stage == "Pilot") return;
        samples.Add(sample with { IterationIndex = 2 });
        Assert.Throws<InvalidDataException>(() => Analyze(samples.ToArray()));
    }

    [Fact]
    public void RejectsMissingStartsAndConflictingOperationCounts()
    {
        var samples = Samples();
        Assert.Throws<InvalidDataException>(() => Analyze(samples.Where(m => m.LaunchIndex < 3).ToArray()));
        samples[^1] = samples[^1] with { Operations = 123 };
        Assert.Throws<InvalidDataException>(() => Analyze(samples));
    }
}
