using System.Text.Json;
using Xunit;

namespace VoxelBench.Tests;

public class ImportTests
{
    // One complete smoke matrix. Access timings deliberately dwarf conversion timings.
    private static List<string> Fixture()
    {
        var lines = new List<string>
        {
            """{"record":"environment","startedUtc":"2026-01-01T10:00:00Z","smoke":true,"samples":5}"""
        };
        string[] modes = [
            "ToFlex", "NaiveToFlex", "ToFull", "NaiveToFull",
            "FullRoundtrip", "NaiveFullRoundtrip", "FlexRoundtrip", "NaiveFlexRoundtrip",
            "FullReadSequential", "FullReadDistributed", "FullWriteSequential", "FullWriteDistributed",
            "FlexReadSequential", "FlexReadDistributed", "FlexWriteSequential", "FlexWriteDistributed"
        ];
        foreach (var pattern in new[] { "Homogeneous", "Random" })
        foreach (var mode in modes)
        {
            bool access = mode.Contains("Read") || mode.Contains("Write");
            int scale = access ? 10000 : mode.StartsWith("Naive") ? 3 : 1;
            lines.Add(JsonSerializer.Serialize(new
            {
                record = "measurement", edge = 8, pattern, mode, type = "uint32",
                unit = access ? "access" : "chunk", iterations = 1, accessesPerIteration = access ? 4096 : 0,
                peakResidentBytes = 987654, runtime = "net10",
                samples = new[] { 7, 1, 900, 2, 5 }.Select(i => new
                {
                    nanoseconds = i * scale, allocatedBytes = 10 * i, gen0 = 0.1, gen1 = 0, gen2 = 0
                })
            }));
        }
        lines.Add("""{"record":"finished","endedUtc":"2026-01-01T10:01:00Z"}""");
        return lines;
    }

    [Fact]
    public void HtmlOrdersByMeasurementUtcEscapesTextAndPreservesAccessUnits()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(temp.FullName, "raw.jsonl");
            string folder = Path.Combine(temp.FullName, "runs");
            var input = Fixture();
            input[0] = input[0].Replace("{", "{\"cpu\":\"</script><img src=x>\",");
            File.WriteAllLines(path, input);
            Archive.Import(path, folder);
            Archive.Import(path, folder);
            input[0] = input[0].Replace("10:00:00Z", "11:00:00+02:00");
            File.WriteAllLines(path, input);
            Archive.Import(path, folder);
            var catalog = HtmlReport.Scan(temp.FullName);
            Assert.Equal(2, catalog.Runs.Count);
            Assert.Equal(9, catalog.Runs[0].Utc.Hour);
            Assert.Equal(2, catalog.Runs[1].Imports.Count);
            Assert.Contains(catalog.Runs[0].Rows, r => r.Metrics[0].Unit == "ns/Zugriff");
            var html = File.ReadAllText(HtmlReport.Write(temp.FullName, Path.Combine(temp.FullName, "report.html")));
            Assert.DoesNotContain("</script><img", html);
            Assert.Contains(@"\u003C/script", html);
            Assert.Contains("default-src 'none'", html);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void MedianAndRatioUseOnlyMatchingChunkSamples()
    {
        Assert.Equal(2.5, Pair.Median([4, 1, 2, 3]));
        var lines = Fixture();
        lines.Reverse(1, lines.Count - 2);
        var run = Runner.Read(lines);
        Assert.Equal(8, run.Pairs.Count);
        var report = run.Report().Replace(',', '.');
        Assert.Contains("5.000 ns/Chunk", report);
        Assert.Contains("15.000 ns/Chunk", report);
        Assert.Contains("50.000 B/Chunk", report);
        Assert.Contains("n=5", report);
        Assert.Contains("naiv/optimiert = 3.000", report);
        Assert.Contains("RSS 987654 B", report);
        Assert.Contains("GC 0/1/2 pro Chunk 0.1/0/0", report);
        Assert.Contains("Seed k.A.", report);
        Assert.DoesNotContain("50000.000 ns/Chunk", report);
    }

    [Theory]
    [InlineData("Homogeneous", "Random")]
    [InlineData("\"edge\":8", "\"edge\":16")]
    [InlineData("uint32", "bool")]
    [InlineData("chunk", "access")]
    [InlineData("NaiveToFlex", "NaiveToFull")]
    [InlineData("net10", "net8")]
    [InlineData("\"iterations\":1", "\"iterations\":1,\"seed\":2")]
    [InlineData("\"gen0\":0.1,", "")]
    [InlineData("\"allocatedBytes\":70", "\"allocatedBytes\":-1")]
    [InlineData("\"edge\":8", "\"edge\":9,\"edge\":8")]
    public void RejectsMismatchedOrDamagedRow(string before, string after)
    {
        var lines = Fixture();
        Assert.Contains(before, lines[2]);
        lines[2] = lines[2].Replace(before, after);
        Assert.Throws<InvalidDataException>(() => Runner.Read(lines));
    }

    [Fact]
    public void MissingBaselineEvenWithFinishedMarker()
    {
        var lines = Fixture();
        lines.RemoveAt(2);
        Assert.Contains("NaiveToFlex", Assert.Throws<InvalidDataException>(() => Runner.Read(lines)).Message);
    }

    [Fact]
    public void ZeroDenominatorIsExplicit()
    {
        var lines = Fixture();
        lines[1] = System.Text.RegularExpressions.Regex.Replace(lines[1], @"""nanoseconds"":\d+", "\"nanoseconds\":0");
        Assert.Contains("n/a (Nenner 0)", Runner.Read(lines).Report());
    }

    [Fact]
    public void RejectsTruncationConcatenationAndInvalidJson()
    {
        var lines = Fixture();
        Assert.Throws<InvalidDataException>(() => Runner.Read([]));
        Assert.Throws<InvalidDataException>(() => Runner.Read(lines.Skip(1)));
        Assert.Throws<InvalidDataException>(() => Runner.Read(lines.SkipLast(1)));
        Assert.Throws<InvalidDataException>(() => Runner.Read(lines.Concat(lines)));
        lines[3] = "{";
        Assert.Contains("Zeile 4", Assert.Throws<InvalidDataException>(() => Runner.Read(lines)).Message);
    }

    [Fact]
    public void ReimportPreservesBytesAndFailedImportsPublishNothing()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string input = Path.Combine(temp.FullName, "data.jsonl");
            var lines = Fixture();
            File.WriteAllLines(input, lines);
            var first = Archive.Import(input, temp.FullName);
            var second = Archive.Import(input, temp.FullName);
            Assert.NotEqual(first, second);
            Assert.True(File.Exists(second));
            var raw = Path.Combine(Path.GetDirectoryName(first)!, "raw.jsonl");
            Assert.Equal(File.ReadAllBytes(input), File.ReadAllBytes(raw));
            File.WriteAllLines(input, lines.Take(3));
            Assert.Throws<InvalidDataException>(() => Archive.Import(input, temp.FullName));
            Assert.Equal(2, temp.GetDirectories().Length);
            Assert.Equal(lines, File.ReadAllLines(raw));
        }
        finally { temp.Delete(true); }
    }
}
