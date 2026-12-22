using System.Security.Cryptography;
using System.Text.Json;
using VoxelBench.M6;
using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class M6Tests
{
    [Theory]
    [InlineData("Fine", 1024)]
    [InlineData("Wide", 2048)]
    [InlineData("ZFirst", 1024)]
    [InlineData("Grid1m", 128)]
    [InlineData("Grid2m", 16)]
    [InlineData("Grid4m", 2)]
    [InlineData("Map2m", 16)]
    [InlineData("Overlay2m", 16)]
    public void WholeWorldAndKnownSeam(string name, int terrain)
    {
        var world = World.Create(Enum.Parse<Variant>(name));
        var m = world.Shape;
        Assert.Equal(terrain, m.TerrainBytes);
        Assert.Equal(4096, m.FarmBytes);
        Assert.Equal(5120, m.OverlayBytes);
        Assert.Equal(name is "Map2m" or "Overlay2m", m.IndexBytes > 0);
        const string initial = "b0eb69791962a803f98b0a5e0e7843875a3bd316070a59e18588bdb4f0e43905";
        string Hash()
        {
            var bytes = new byte[128];
            for (int i = 0; i < bytes.Length; i++)
            {
                var value = world.Read(new(i % 8 - 4, i / 8 % 4, i / 32));
                Assert.Equal(i % 8 < 4 ? 7 : 9, value.Layers.Terrain);
                bytes[i] = value.Visible.Material;
            }
            return Convert.ToHexStringLower(SHA256.HashData(bytes));
        }
        var a = new FineCell(-1, 0, 0);
        Assert.Equal(initial, Hash());
        world.Write(a, new(513, false, false, new(2, 1, 65535)));
        Assert.Equal("114c24b5a4d63715598e442fa1e457027749dbb617a2d21cd9d3a0a2e0aed05c", Hash());
        world.Write(default, new(514, false, true, default));
        Assert.Equal("8a6c03b121918de15f09f8d5546df9bdbe057539174d238f7191c8618c82ae7b", Hash());
        world.Write(a, default);
        world.Write(default, default);
        Assert.Equal(initial, Hash());
        Assert.Equal(m, world.Shape);
    }

    [Fact]
    public void AllVariantsPreserveEveryLayerAndBoundary()
    {
        foreach (var s in Scenario.All)
        {
            Assert.Equal(128, s.Points.Distinct().Count());
            var fine = Probe.Replay(Variant.Fine, s);
            foreach (var v in Enum.GetValues<Variant>())
                Assert.Equal(fine.Select(x => x.Sha256), Probe.Replay(v, s).Select(x => x.Sha256));
        }
    }

    [Fact]
    public void HiddenDifferenceFailsBeforeScoring()
    {
        var s = Scenario.All[2];
        var world = World.Create(Variant.Overlay2m);
        s.Apply(world, 128);
        var p = s.Points[3];
        var before = world.Read(p);
        world.Write(p, s.Edits[3] with { Farm = default });
        Assert.Equal(before.Visible, world.Read(p).Visible);
        Assert.Throws<InvalidDataException>(() => s.Check(world, 128));
    }

    private static SmokeRun Fixture()
    {
        var start = DateTimeOffset.UtcNow;
        var now = start;
        var samples = Scenario.All.SelectMany(s => Probe.Replay(Variant.Fine, s))
            .Select(s => s with { Ticks = 1280, Bytes = 0 }).ToArray();
        int pid = 0;
        var trials = Smoke.Order().Select(pair =>
        {
            var model = World.Create(pair.Kind).Shape;
            var heaps = Probe.Counts.Select(count => new MemoryReport.Storage(
                count, 10240, model.Payload, 0, 0, 100, 160100, 320100, 100, 200000, 200000)).ToArray();
            return new Trial(pair.Kind.ToString(), pair.Series, ++pid, now, now = now.AddSeconds(1),
                model, new(263680, 263680), heaps, samples.ToArray(), 1000000);
        }).ToArray();
        return new("m6-v1", Guid.NewGuid(), start, now, "build", new string('a', 64), "Mac", ".NET",
            "idle", 1000000000, 1150, new string('b', 64), trials);
    }

    [Fact]
    public void ImportChecksEvidenceAndKeepsUnknownDistinctFromZero()
    {
        var run = Fixture();
        run.Trials[0] = run.Trials[0] with { PeakBytes = null };
        var t = run.Trials[0];
        t.Heaps[0] = t.Heaps[0] with { Released = 80000 };
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var dir = root.CreateSubdirectory("m6/first").FullName;
            M5Seam.Export(dir);
            run = run with { SeamSha256 = Archive.Hash(Path.Combine(dir, "seam.json")) };
            var raw = Path.Combine(dir, "raw.json");
            File.WriteAllBytes(raw, JsonSerializer.SerializeToUtf8Bytes(run));
            var summary = Results.Analyze(run, Archive.Hash(raw));
            File.WriteAllText(Path.Combine(dir, "report.txt"), Results.Text(summary));
            var file = Path.Combine(dir, "summary.json");
            File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(summary));
            var report = Assert.Single(HtmlReport.Scan(root.FullName).Runs);
            Assert.Equal(8 * 17, report.Rows.Count);
            var fine = report.Rows.Where(r => r.Variant == "Fine");
            Assert.Null(fine.Single(r => r.Operation == "Kapazität").Metrics.Last().Median);
            var uncertain = fine.Single(r => r.Operation == "Heap · 0 Änderungen");
            Assert.Null(uncertain.Metrics[0].Median);
            Assert.NotEmpty(uncertain.Warnings);
            Assert.Equal(20000d, fine.Single(r => r.Operation == "Heap · 1 Änderungen").Metrics[0].Median);
            var read = fine.First(r => r.Operation == "Read");
            Assert.Equal(10d, read.Metrics[0].Median);
            Assert.Equal(0d, read.Metrics[2].Median);
            File.AppendAllText(file, " ");
            Assert.Empty(HtmlReport.Scan(root.FullName).Runs);
            Assert.Throws<InvalidDataException>(() => Results.Analyze(run with { Trials = run.Trials[1..] }, "bad"));
            t.Samples[0] = t.Samples[0] with { Sha256 = new string('0', 64) };
            Assert.Throws<InvalidDataException>(() => Results.Analyze(run, "bad"));
        }
        finally { root.Delete(true); }
    }
}
