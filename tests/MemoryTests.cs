using System.Text.Json;
using Xunit;
using static VoxelBench.MemoryReport;

namespace VoxelBench.Tests;

public class MemoryTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    public void Dispose() => temp.Delete(true);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 8)]
    [InlineData(64, 8)]
    [InlineData(65, 16)]
    [InlineData(512, 64)]
    [InlineData(4096, 512)]
    public void WordCapacity(int cells, long expected) => Assert.Equal(expected, PackedBytes(cells));

    [Fact]
    public void SharedBaselineCancelsAndBadEstimatesStayUnknown()
    {
        var s = new Storage(0, 512, 65, 1, 0, 100000, 100528, 101056, 100000, 656, 656);
        Assert.Equal(264d, Retained(s, 2));
        Assert.Throws<InvalidDataException>(() => Retained(s, 0));
        Assert.Null(Retained(s with { Single = 99999 }, 2));
        Assert.Null(Retained(s with { FirstAllocated = 500 }, 2));
        Assert.Null(Retained(s with { Both = 101156 }, 2));
        Assert.Null(Retained(s with { Released = 100128 }, 2));
    }

    private string Fixture(Func<Row, Row>? mutate = null)
    {
        var run = Guid.NewGuid();
        var time = DateTimeOffset.UtcNow;
        var path = Path.Combine(temp.FullName, "input");
        using var file = File.CreateText(path);
        file.WriteLine(JsonSerializer.Serialize(new Context("memory-v1", run, time,
            "a65c24eccb1128dd277074d41ad013b059f2ae96", new string('a', 40), new string('b', 64),
            "macOS", "CPU", "arm64", 1024, "Release", false)));
        int pid = 0;
        for (int series = 1; series <= 5; series++)
        foreach (int edge in new[] { 8, 16, 32, 64 })
        foreach (string variant in new[] { "Binary", "FullBool", "FullUInt32", "Flex" })
        {
            bool boolean = variant is "Binary" or "FullBool";
            if (boolean && edge > 16) continue;
            string[] patterns = boolean ? ["Sparse", "Checkerboard"] :
                ["Air", "Homogeneous", "ThinWalls", "Opening", "Destroyed", "Organic", "Checkerboard", "Random"];
            foreach (string pattern in patterns)
            {
                int cells = edge * edge * edge, width = boolean ? 1 : 4;
                int occupied = pattern switch { "Air" => 0, "Homogeneous" => cells, _ => cells / 2 };
                int n = edge switch { 8 => 256, 16 => 64, 32 => 8, _ => 2 };
                long buffer = variant switch { "Binary" => PackedBytes(cells), "Flex" => 0, _ => width * cells };
                long delta = (buffer + 128) * n;
                var s = new Storage(occupied, cells * width, buffer + width, 1, 0, 100, 100 + delta,
                    100 + 2 * delta, 100, delta, delta);
                var access = boolean
                    ? new Dictionary<string, long> { ["Empty"] = 0, ["IsSet"] = 0, ["CountSetBits"] = series, ["CountClearBits"] = 0 }
                    : new Dictionary<string, long> { ["Empty"] = 0, ["ReadSequential"] = 0, ["ReadDistributed"] = 0,
                        ["WriteSequential"] = 4096, ["WriteDistributed"] = 0 };
                var row = new Row(run, edge, pattern, variant, n, series, ++pid, time, time.AddSeconds(1),
                    ".NET", false, 8, s, access, new Control(263680, 263680), 123456);
                file.WriteLine(JsonSerializer.Serialize(mutate?.Invoke(row) ?? row));
                time = row.EndedUtc;
            }
        }
        file.WriteLine(JsonSerializer.Serialize(new End(run, time)));
        return path;
    }

    [Fact]
    public void ArchivePreservesRawAndDistinguishesZeroFromUnknown()
    {
        string input = Fixture(r => r.ProcessId == 1 ? r with { PeakRssBytes = null } : r);
        string report = Archive.Memory(input, temp.FullName);
        string root = Path.GetDirectoryName(report)!;
        Assert.Equal(File.ReadAllBytes(input), File.ReadAllBytes(Path.Combine(root, "memory.jsonl")));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "summary.json")));
        var cases = doc.RootElement.GetProperty("Cases");
        Assert.Equal(72, cases.GetArrayLength());
        var metrics = cases[0].GetProperty("Metrics").EnumerateArray().ToDictionary(
            m => (m.GetProperty("Name").GetString()!, m.GetProperty("Unit").GetString()!));
        Assert.Equal(0, metrics[("IsSet", "B/Zugriff")].GetProperty("Median").GetDouble());
        Assert.Equal(0.125, metrics[("ValueBuffer", "B/Zelle")].GetProperty("Median").GetDouble());
        Assert.Equal(3, metrics[("CountSetBits", "B/Aufruf")].GetProperty("Median").GetDouble());
        Assert.Equal(Math.Sqrt(2.5), metrics[("CountSetBits", "B/Aufruf")].GetProperty("SD").GetDouble(), 9);
        Assert.Equal(JsonValueKind.Null, metrics[("PeakRss", "B/Prozess")].GetProperty("Median").ValueKind);
        Assert.Contains("PeakRss fehlt", File.ReadAllText(report));
        Assert.Contains(cases.EnumerateArray(), c => c.GetProperty("Occupied").GetInt32() == 0);
        Assert.Contains(cases.EnumerateArray(), c => c.GetProperty("Occupied").GetInt32() == 512);
    }

    [Fact]
    public void HtmlRechecksSummaryAndRejectsRunIdConflicts()
    {
        string input = Fixture(r => r.ProcessId == 1 ? r with { PeakRssBytes = null } : r);
        string folder = Path.Combine(temp.FullName, "memory");
        var report = Archive.Memory(input, folder);
        var run = Assert.Single(HtmlReport.Scan(temp.FullName).Runs);
        Assert.Contains(run.Rows, r => r.Operation == "Prozessspitze" && r.Metrics[0].Median == null);
        Assert.Contains(run.Rows, r => r.Operation == "IsSet" && r.Metrics[0].Median == 0);

        var lines = File.ReadAllLines(input);
        lines[0] += " ";
        File.WriteAllLines(input, lines);
        Archive.Memory(input, folder);
        var conflict = HtmlReport.Scan(temp.FullName);
        Assert.Empty(conflict.Runs);
        Assert.Contains("Lauf-ID", Assert.Single(conflict.Issues));

        File.WriteAllText(Path.Combine(Path.GetDirectoryName(report)!, "summary.json"), "{}");
        var partial = HtmlReport.Scan(temp.FullName);
        Assert.Single(partial.Runs);
        Assert.Contains("summary.json", Assert.Single(partial.Issues));
    }

    [Theory]
    [InlineData("outlier")]
    [InlineData("negative")]
    public void ExcludesUnstableHeapEstimatesWithoutLosingAllocationData(string problem)
    {
        string input = Fixture(r => r.ProcessId != 1 ? r : r with
        {
            Storage = r.Storage with { Single = problem == "outlier" ? 100 + 160 * r.N : 1,
                Both = 100 + 320 * r.N }
        });
        var report = File.ReadAllText(Archive.Memory(input, temp.FullName));
        Assert.Contains("RetainedEstimate k.A. | Create 192", report);
        Assert.Contains("Warnung", report);
    }

    [Theory]
    [InlineData("control")]
    [InlineData("duplicate")]
    [InlineData("overlap")]
    [InlineData("occupancy")]
    [InlineData("foreign")]
    [InlineData("capacity")]
    [InlineData("missing")]
    [InlineData("zero")]
    [InlineData("bad-operation")]
    public void InvalidInputPublishesNothing(string error)
    {
        string path = Fixture(r => r.ProcessId != 1 ? r : error switch
        {
            "control" => r with { Control = r.Control with { Held = 0 } },
            "duplicate" => r with { Series = 2 },
            "overlap" => r with { EndedUtc = r.EndedUtc.AddSeconds(1) },
            "occupancy" => r with { Storage = r.Storage with { Occupied = 0 } },
            "foreign" => r with { RunId = Guid.NewGuid() },
            "capacity" => r with { Storage = r.Storage with { PayloadBytes = 64 } },
            "zero" => r with { N = 0 },
            "bad-operation" => r with { AccessBytes = [] },
            _ => r
        });
        if (error == "missing") File.WriteAllLines(path, File.ReadAllLines(path).SkipLast(1));
        Assert.Throws<InvalidDataException>(() => Archive.Memory(path, temp.FullName));
        Assert.Empty(temp.GetDirectories());
    }
}
