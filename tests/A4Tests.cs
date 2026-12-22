using System.Text.Json;
using Xunit;
using static VoxelBench.A4;
using static VoxelBench.Trace;

namespace VoxelBench.Tests;

public sealed class A4Tests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    public void Dispose() => temp.Delete(true);

    [Theory]
    [InlineData(12000, 4000, 4001)]
    [InlineData(12001, 4001, 4001)]
    [InlineData(21000, 7000, 7001)]
    public void EqualityIsNotYetFaster(long cost, long equal, long win)
    {
        Assert.Equal(new Payback(equal, win, null), Amortize(cost, 3));
        Assert.Null(Amortize(cost, 0).FirstGain);
        Assert.Null(Amortize(cost, -1).BreakEven);
        Assert.False(Budget(501, 500));
        Assert.True(Budget(500, 500));
        Assert.Null(Budget(null, 500));
        Assert.Null(Budget(500, null));
    }

    private static PairedSample[] Pairs() => Enumerable.Range(0, 6).Select(i =>
        new PairedSample(i % 2 == 0, new(12288, 0), new(2000, 0), new(10000, 500), new(9216, 0), new(9000, 300))).ToArray();

    [Fact]
    public void UsesMatchedSavingsAndIncludesAnalysisAndReturn()
    {
        var pairs = Pairs();
        Assert.Equal(4001, Estimate(pairs, false, false, "Read").FirstGain);
        Assert.Equal(7001, Estimate(pairs, false, true, "Read").FirstGain);
        Assert.Null(Estimate(pairs, true, false, "Read").FirstGain);
        Assert.Null(Estimate(pairs, false, false, "Write").FirstGain);
        pairs[1] = pairs[1] with { Control = new(9000, 0) };
        Assert.Null(Estimate(pairs, false, false, "Read").FirstGain);
        Assert.Null(Estimate([pairs[1]], false, false, "Read").BreakEven);
    }

    [Fact]
    public void CoexistenceUsesOneHeapAndRejectsResidue()
    {
        Heap h = new(10, 500, 1500, 2300, 1400, 500);
        Assert.Equal(new Footprint(100, 180, 90, 200), Held(h, 100));
        Assert.Null(Held(h, 79));
        Assert.Null(Held(h with { Released = 600 }, 100));
        Assert.Null(Held(h with { Both = 1350 }, 100));
    }

    [Fact]
    public void TraceCoversDistinctMaterialIdsAndIsReproducible()
    {
        var mixed = Trace.Create(512, "Mixed", false, 1095);
        Assert.Equal(256, mixed.Count(s => s.Write));
        Assert.Equal(new uint[] { 0, 1, 2, uint.MaxValue }, mixed.Where(s => s.Write).Select(s => s.Value).Distinct().Order());
        Assert.All(Trace.Create(512, "Write", true, 1095), s => Assert.InRange(s.Value, 0u, 1u));
        Assert.Equal(Trace.Hash(mixed), Trace.Hash(Trace.Create(512, "Mixed", false, 1095)));
        Assert.NotEqual(Trace.Hash(mixed), Trace.Hash(Trace.Create(512, "Mixed", false, 1096)));
    }

    [Fact]
    public void StrictImportBindsMatrixTraceAndRun()
    {
        string root = Path.Combine(temp.FullName, "data");
        B01.Generate(root);
        A1.Run(root, "first", true);
        A2.Run(root, "first", "second", true);
        var manifest = File.ReadAllBytes(Path.Combine(A1.DirectoryFor(root, "second"), "manifest.json"));
        var start = DateTimeOffset.UtcNow;
        var context = new MemoryReport.Context("a4-smoke-v1", Guid.NewGuid(), start, B01.Revision,
            new string('a', 40), new string('b', 64), "macOS", "M5", "arm64", 1024, "Release", false);
        var lines = new List<string> { JsonSerializer.Serialize(new A4.Header(context, manifest, "idle", null)) };
        var cases = A3.Cases(manifest, true).ToArray();
        string[] workloads = ["Read", "Write", "Mixed"];
        for (int i = 0; i < workloads.Length; i++)
        foreach (var item in cases)
        foreach (var source in i == 1 ? new[] { item.Alternative, item.Full } : new[] { item.Full, item.Alternative })
        {
            var trace = Trace.Create(512, workloads[i], item.Input.Type == "bool", 1095);
            Heap heap = new(64, 500, 1500, 2300, 1400, 500);
            var p = new Probe(8, source, workloads[i], item.Input.Sha256, Trace.Hash(trace), lines.Count, ".NET", false,
                1000000000, 512, item.Source.Occupied, 0, Pairs(), heap, heap);
            var trial = new Trial(context.RunId, i + 1, item.Input.Path, start.AddSeconds(lines.Count),
                start.AddSeconds(lines.Count + 1), null, p);
            lines.Add(JsonSerializer.Serialize(trial));
            if (lines.Count != 2) continue;
            foreach (var bad in new[] { p with { Source = "Flex" }, p with { VerifiedCells = 511 },
                p with { TraceSha256 = p.InputSha256 }, p with { Samples = [] }, p with { InputSha256 = "wrong" } })
                Assert.Throws<InvalidDataException>(() => Evaluate(item, trial with { Probe = bad }, true, null));
        }
        var path = Path.Combine(root, "a4.jsonl");
        File.WriteAllLines(path, lines);
        Assert.Throws<InvalidDataException>(() => Analyze(path));
        lines.Add(JsonSerializer.Serialize(new MemoryReport.End(context.RunId, start.AddSeconds(100))));
        File.WriteAllLines(path, lines);
        var table = Analyze(path);
        Assert.Equal(96, table.Cases.Count);
        Assert.All(table.Cases, c => Assert.Null(c.Roundtrip.FirstGain));
        Assert.Equal(2000 + 10000 + 9216 + 9000, table.Cases[0].Metrics.Single(m => m.Name == "Hin und zurück").Median);
        lines[2] = lines[1];
        File.WriteAllLines(path, lines);
        Assert.Throws<InvalidDataException>(() => Analyze(path));
    }
}
