using System.Text.Json;
using Xunit;
using static VoxelBench.A3;

namespace VoxelBench.Tests;

public sealed class A3Tests
{
    [Fact]
    public void RatiosUseMatchedSeriesRatherThanMarginalMedians()
    {
        var metric = Compare("Create", "B/Chunk", [1, 2, 4, 8, 16], [1, 8, 4, 16, 32]);
        Assert.Equal(2, metric.Ratio.Median);
        Assert.Equal(3, metric.Ratio.Range);
        Assert.Equal(Math.Sqrt(1.5), metric.Ratio.SD!.Value, 10);
        Assert.Null(metric.Gap);
    }

    [Fact]
    public void MissingUnstableAndZeroAreDistinct()
    {
        double?[] baseline = [100, 100, 100, 100, 100];
        var missing = Compare("Payload", "B/Chunk", baseline, [0, null, 0, 0, 0]);
        Assert.Equal(4, missing.Ratio.N);
        Assert.Null(missing.Ratio.Median);
        Assert.Null(missing.Ratios[1]);
        var unstable = Compare("RetainedEstimate", "B/Chunk", baseline, [100, 100, 100, 100, 106]);
        Assert.Null(unstable.Alternative.Median);
        Assert.Null(unstable.Ratio.Median);
        Assert.Equal(100, unstable.Full.Median);
        var zero = Compare("TemporaryRead", "B/Volumendurchlauf", new double?[5] { 0, 0, 0, 0, 0 }, baseline);
        Assert.Equal(0, zero.Full.Median);
        Assert.Equal(0, zero.Ratio.N);
        Assert.Null(zero.Ratio.Median);
    }

    [Theory]
    [InlineData(63, 8)]
    [InlineData(64, 8)]
    [InlineData(65, 16)]
    public void WordBoundary(int cells, long expected) =>
        Assert.Equal(expected, MemoryReport.PackedBytes(cells));

    [Fact]
    public void ArchiveVerifiesInputPairsCalibrationAndTable()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string root = Path.Combine(temp.FullName, "data");
            B01.Generate(root);
            A1.Run(root, "a1", true);
            A2.Run(root, "a1", "a2", true);
            var manifest = File.ReadAllBytes(Path.Combine(A1.DirectoryFor(root, "a2"), "manifest.json"));
            Assert.Equal(236, Cases(manifest, false).Count());
            var cases = Cases(manifest, true).ToArray();
            Assert.Equal(16, cases.Length);
            var item = cases.Single(c => c.Input.Type == "bool" && c.Source.Occupied == 0);
            var start = DateTimeOffset.UtcNow;
            var context = new MemoryReport.Context("a3-smoke-v1", Guid.NewGuid(), start, B01.Revision,
                new string('a', 40), new string('b', 64), "macOS", "M5", "arm64", 1024, "Release", false);
            var header = new A3.Header(context, manifest, "idle");
            var end = new MemoryReport.End(context.RunId, start.AddSeconds(20));
            var probe = new Probe(8, "Binary", item.Input.Sha256, false, 256, 1, ".NET", false, 8,
                new(263680, 263680), 0, 512, 65, 175, 24, 0, 0, 0,
                new(1000, 68584, 136168, 1000, 83968, 83968));
            Validate(item, probe);
            foreach (var bad in new[] { probe with { SharedId = true }, probe with { PayloadBytes = 64 }, probe with { VerifiedCells = 511 },
                probe with { Variant = "Flex" }, probe with { InputSha256 = cases[1].Input.Sha256 },
                probe with { Control = new(263680, 263679) }, probe with { Occupied = 1 } })
                Assert.Throws<InvalidDataException>(() => Validate(item, bad));

            string path = Path.Combine(root, "a3.jsonl");
            File.WriteAllText(path, "");
            Assert.Throws<InvalidDataException>(() => Analyze(path));
            var trial = new Trial(context.RunId, 1, item.Input.Path, start, start.AddSeconds(1), null, probe);
            void Write(params Trial[] trials) => File.WriteAllLines(path, [JsonSerializer.Serialize(header),
                .. trials.Select(t => JsonSerializer.Serialize(t)), JsonSerializer.Serialize(end)]);
            Write(trial, trial with { StartedUtc = start.AddSeconds(2), EndedUtc = start.AddSeconds(3),
                Probe = probe with { ProcessId = 2 } });
            Assert.Throws<InvalidDataException>(() => Analyze(path));
            Write(trial with { RunId = Guid.NewGuid() });
            Assert.Throws<InvalidDataException>(() => Analyze(path));
            Write(trial);
            var table = Analyze(path);
            Assert.Equal(16, table.Cases.Count);
            var retained = table.Cases.Single(c => c.Input == item.Input).Metrics[0];
            Assert.Equal(1, retained.Alternative.N);
            Assert.Equal(0, retained.Ratio.N);
            Assert.Null(retained.Ratio.Median);
            string imports = Path.Combine(root, "a3");
            var report = Archive.AdaptiveMemory(path, imports);
            Archive.AdaptiveMemory(path, imports);
            Assert.Equal(2, Assert.Single(HtmlReport.Scan(root).Runs).Imports.Count);
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(report)!, "summary.json"), " ");
            Assert.Single(HtmlReport.Scan(root).Issues);
            manifest[0] ^= 1;
            Assert.Throws<InvalidDataException>(() => Cases(manifest, true).ToList());
        }
        finally { temp.Delete(true); }
    }
}
