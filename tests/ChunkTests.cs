using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace VoxelBench.Tests;

public class ChunkTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    private string Raw => Path.Combine(temp.FullName, "pair.json");
    public void Dispose() => temp.Delete(true);

    private void Fixture(string op = "CountSetBits", int edge = 8, string pattern = "Sparse",
        Action<JsonNode, JsonNode>? change = null)
    {
        string size = $"{edge}x{edge}x{edge}";
        string type = op == "IsSet" ? "BinaryChunkAccessBenchmarks" : "BinaryChunkCountingBenchmarks";
        object Row(string side, string parameters) => new
        {
            Namespace = "VoxelNexus.Benchmarks", Type = type, Method = $"{side}_{op}", Parameters = parameters,
            DisplayInfo = $"{type}.{side}_{op}: ShortRun(LaunchCount=1) [{parameters.Replace("&", ", ")}]",
            HardwareIntrinsics = "ArmBase",
            Statistics = new { N = 3, Median = 5, StandardDeviation = 2 },
            Measurements = new[]
            {
                new { IterationMode = "Workload", IterationStage = "Warmup", Operations = 1, Nanoseconds = 900 },
                new { IterationMode = "Overhead", IterationStage = "Result", Operations = 1, Nanoseconds = 800 },
                new { IterationMode = "Workload", IterationStage = "Result", Operations = 2, Nanoseconds = 14 },
                new { IterationMode = "Workload", IterationStage = "Result", Operations = 3, Nanoseconds = 9 },
                new { IterationMode = "Workload", IterationStage = "Result", Operations = 4, Nanoseconds = 20 }
            }
        };
        var export = JsonSerializer.SerializeToNode(new
        {
            Title = "fixture",
            HostEnvironmentInfo = new
            {
                BenchmarkDotNetVersion = "0.15.6", OsVersion = "macOS", ProcessorName = "CPU",
                RuntimeVersion = ".NET 10", Architecture = "Arm64", Configuration = "RELEASE", DotNetCliVersion = "10"
            },
            Benchmarks = new[] { Row("Full", $"SizeLabel={size}&Pattern={pattern}"),
                Row("Binary", $"Pattern={pattern}&SizeLabel={size}") }
        })!;
        var check = JsonSerializer.SerializeToNode(new
        {
            Revision = "a65c24eccb1128dd277074d41ad013b059f2ae96",
            StartedUtc = "2026-01-01T10:00:00Z", FinishedUtc = "2026-01-01T10:01:00Z",
            SizeLabel = size, Pattern = pattern, Operation = op, CellsChecked = edge * edge * edge,
            QueriesChecked = 1024, Binary = 27, Full = 27
        })!;
        change?.Invoke(export["Benchmarks"]!, check);
        File.WriteAllText(Raw, export.ToJsonString());
        check["Sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Raw)));
        File.WriteAllText(Raw + ".check.json", check.ToJsonString());
    }

    [Theory]
    [InlineData("IsSet", 16, "Checkerboard", "1024 Abfragen")]
    [InlineData("CountSetBits", 8, "Sparse", "Chunk")]
    [InlineData("CountClearBits", 16, "Sparse", "Chunk")]
    public void MatchesByNameAndUsesOnlyResultTimesPerOperation(string op, int edge, string pattern, string unit)
    {
        Fixture(op, edge, pattern);
        string file = Archive.Chunks(Raw, temp.FullName);
        string text = File.ReadAllText(file).Replace(',', '.');
        Assert.Contains($"{edge}x{edge}x{edge} {pattern} bool {op}\n", text.ReplaceLineEndings("\n"));
        Assert.Contains($"n=3 | Median 5.000 ns/{unit} | Standardabweichung 2.000 ns/{unit}", text);
        Assert.Equal(11, text.Split("Lücke:").Length - 1);
        Assert.DoesNotContain("Naive", text);
        var copy = Path.Combine(Path.GetDirectoryName(file)!, "raw.json");
        Assert.Equal(File.ReadAllBytes(Raw), File.ReadAllBytes(copy));
        Assert.Equal(File.ReadAllBytes(Raw + ".check.json"), File.ReadAllBytes(copy + ".check.json"));
        Assert.NotEqual(file, Archive.Chunks(copy, temp.FullName));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("pattern")]
    [InlineData("size")]
    [InlineData("outside matrix")]
    [InlineData("source")]
    [InlineData("operation")]
    [InlineData("duplicate key")]
    [InlineData("suite")]
    [InlineData("job")]
    [InlineData("return")]
    [InlineData("cells")]
    [InlineData("queries")]
    [InlineData("samples")]
    [InlineData("spread")]
    [InlineData("unit")]
    [InlineData("zero divisor")]
    [InlineData("checksum")]
    public void RejectsUnverifiedPairsWithoutPublishing(string error)
    {
        Fixture(change: (rows, check) =>
        {
            var row = rows[0]!;
            switch (error)
            {
                case "missing": rows.AsArray().RemoveAt(0); break;
                case "duplicate": rows.AsArray().Add(row.DeepClone()); break;
                case "pattern": row["Parameters"] = "Pattern=Checkerboard&SizeLabel=8x8x8"; break;
                case "size": row["Parameters"] = "SizeLabel=16x16x16&Pattern=Sparse"; break;
                case "outside matrix": check["SizeLabel"] = "4x4x4"; break;
                case "source": check["Revision"] = "unknown"; break;
                case "operation": check["Operation"] = "CountClearBits"; break;
                case "duplicate key": row["Parameters"] = "Pattern=Sparse&Pattern=Sparse"; break;
                case "suite": row["Type"] = "BinaryChunkHotPathBenchmarks"; break;
                case "job": row["DisplayInfo"] = row["DisplayInfo"]!.ToString().Replace("Count=1", "Count=2"); break;
                case "return": check["Full"] = 26; break;
                case "cells": check["CellsChecked"] = 511; break;
                case "queries": check["QueriesChecked"] = 1000; break;
                case "samples": row["Statistics"]!["N"] = 5; break;
                case "spread": row["Statistics"]!["StandardDeviation"] = 0; break;
                case "unit": row["Statistics"]!["Median"] = 0.005; break;
                case "zero divisor": row["Measurements"]![2]!["Operations"] = 0; break;
            }
        });
        if (error == "checksum") File.AppendAllText(Raw, " ");
        var ex = Assert.Throws<InvalidDataException>(() => Archive.Chunks(Raw, temp.FullName));
        if (error == "missing") Assert.Contains("Full_CountSetBits fehlt", ex.Message);
        Assert.Empty(temp.GetDirectories());
    }

    [Fact]
    public void DoesNotTrustTimingDataAlone()
    {
        Fixture();
        File.Delete(Raw + ".check.json");
        Assert.Throws<FileNotFoundException>(() => Archive.Chunks(Raw, temp.FullName));
        Assert.Empty(temp.GetDirectories());
    }

    [Theory]
    [InlineData("pilot")]
    [InlineData("long")]
    public void SeparatesShortAndLongProfiles(string profile)
    {
        Fixture(change: (_, check) => check["Profile"] = profile);
        Assert.Throws<InvalidDataException>(() => Archive.Chunks(Raw, temp.FullName));
        string input = MatrixFixture();
        var error = Assert.Throws<InvalidDataException>(() => Archive.Matrix(input, temp.FullName, profile));
        Assert.Contains("Profil", error.Message);
        Assert.Equal(input, Assert.Single(temp.GetDirectories()).FullName);
    }

    [Theory]
    [InlineData("stable")]
    [InlineData("short")]
    [InlineData("duplicate pid")]
    [InlineData("wrong job")]
    [InlineData("missing log count")]
    [InlineData("unstable")]
    public void PilotRequiresSixCompleteStableProcesses(string scenario)
    {
        var input = temp.CreateSubdirectory("pilot").FullName;
        Fixture(change: (rows, check) =>
        {
            LongFixture(rows, check, Raw, scenario);
            check["Profile"] = "pilot";
            check["RunId"] = Guid.NewGuid();
        });
        foreach (var file in Directory.GetFiles(temp.FullName))
            File.Move(file, Path.Combine(input, Path.GetFileName(file)));
        string Import() => Archive.Matrix(input, temp.FullName, "pilot");
        if (scenario == "stable")
        {
            var report = File.ReadAllText(Import());
            Assert.Contains("Paar stabil", report);
            Assert.Equal(6, report.Split("n=15").Length - 1);
            Assert.Throws<InvalidDataException>(() => Archive.Matrix(input, temp.FullName, "long"));
        }
        else
        {
            var error = Assert.Throws<InvalidDataException>(Import);
            if (scenario is "short" or "unstable") Assert.Contains("Keine Matrix", error.Message);
            Assert.Equal(input, Assert.Single(temp.GetDirectories()).FullName);
        }
    }

    private static void LongFixture(JsonNode rows, JsonNode check, string path, string scenario, int pid = 100)
    {
        var log = new List<string>();
        foreach (var row in rows.AsArray())
        {
            var samples = LongTests.Samples();
            if (scenario == "short")
            {
                int index = Array.FindIndex(samples, m => m.IterationMode == "Workload" && m.IterationStage == "Actual");
                samples[index] = samples[index] with { Nanoseconds = 99_999_999 };
            }
            if (scenario == "unstable")
                samples[^1] = samples[^1] with { Nanoseconds = 30_000_000 };
            row!["Measurements"] = JsonSerializer.SerializeToNode(samples);
            row["Statistics"] = JsonSerializer.SerializeToNode(new
            {
                N = 45, Median = 90, StandardDeviation = scenario == "unstable" ? 80 / Math.Sqrt(45) : 0
            });
            row["Namespace"] = "VoxelBench.Benchmarks";
            row["Type"] = "LongReads";
            string job = scenario == "wrong job" ? "LongReads(LaunchCount=1)" : ChunkReport.LongJob;
            string display = $"LongReads.{row["Method"]}: {job} [{row["Parameters"]!.ToString().Replace("&", ", ")}]";
            row["DisplayInfo"] = display;
            log.Add("// Benchmark: " + display);
            for (int launch = 1; launch <= 3; launch++)
            {
                if (scenario != "duplicate pid") pid++;
                log.Add($"// Launch: {launch} / 3");
                log.Add($"VBH pid={pid} priority=Normal qos=userInitiated uptime=load averages: 1 1 1");
                foreach (var m in samples.Where(m => m.LaunchIndex == launch && m.IterationMode == "Workload" &&
                    m.IterationStage == "Actual" && (scenario != "missing log count" || m.IterationIndex != 1)))
                    log.Add(FormattableString.Invariant($"WorkloadActual {m.IterationIndex}: {m.Operations} op, {m.Nanoseconds:F2} ns, ..."));
                log.Add($"// Benchmark Process {pid} has exited with code 0.");
            }
        }
        File.WriteAllLines(path + ".log", log);
        check["Profile"] = "long";
        check["BenchHead"] = new string('a', 40);
        check["RunnerSha256"] = new string('b', 64);
        check["LogSha256"] = Archive.Hash(path + ".log");
    }

    [Fact]
    public void CompleteLongMatrixKeepsUnstablePairButExcludesItFromPerformanceResults()
    {
        var input = MatrixFixture(extended: true);
        var report = File.ReadAllText(Archive.Matrix(input, temp.FullName, "long"));
        Assert.Equal(11, report.Split("Paar stabil").Length - 1);
        Assert.Equal(1, report.Split("Paar ausgeschlossen").Length - 1);
        Assert.Equal(72, report.Split("n=15").Length - 1);
        Assert.Contains("ns/1024 Abfragen", report);
        Assert.Contains("ns/Chunk", report);
        Assert.Throws<InvalidDataException>(() => Archive.Matrix(input, temp.FullName));
    }

    [Fact]
    public void HtmlReloadsLongArchiveWithoutMixingDiagnosticsOrRepeatedImports()
    {
        var root = temp.FullName;
        var target = Path.Combine(root, "index.html");
        var shortInput = MatrixFixture();
        Archive.Matrix(shortInput, Path.Combine(root, "matrices"));
        HtmlReport.Write(root, target);
        var before = File.ReadAllText(target);
        Assert.DoesNotContain("LongReads(", before);
        Assert.Single(HtmlReport.Scan(root).Runs);

        // Independent, synthetic fixture. No benchmark process or real archive involved.
        var longInput = MatrixFixture(extended: true);
        var longRoot = Path.Combine(root, "long-matrices");
        string report = Archive.Matrix(longInput, longRoot, "long");
        Archive.Matrix(longInput, longRoot, "long");
        HtmlReport.Write(root, target);
        Assert.Contains("LongReads(", File.ReadAllText(target));
        var catalog = HtmlReport.Scan(root);
        Assert.Empty(catalog.Issues);
        Assert.Equal(2, catalog.Runs.Count);
        var diagnostic = Assert.Single(catalog.Runs, r => r.Profile.StartsWith("P3"));
        Assert.All(diagnostic.Rows, r => Assert.Equal(3, r.Metrics[0].N));
        var measurement = Assert.Single(catalog.Runs, r => r.Profile == "P4 · Langmessung");
        Assert.Equal(2, measurement.Imports.Count);
        Assert.Equal(24, measurement.Rows.Count);
        Assert.Equal(2, measurement.Rows.Count(r => r.Excluded));
        Assert.Contains(measurement.Rows, r => r.Metrics[0].Unit == "ns/1024 Abfragen");

        File.Delete(Path.Combine(Path.GetDirectoryName(report)!, "raw", "0.json.log"));
        var damaged = HtmlReport.Scan(root);
        Assert.Single(damaged.Issues);
        Assert.Equal(2, damaged.Runs.Count);
    }

    [Fact]
    public void HtmlKeepsCompleteRunsWhenOtherFoldersAreDamaged()
    {
        var root = temp.FullName;
        var path = Path.Combine(root, "report.html");
        HtmlReport.Write(root, path);
        Assert.Contains("\"Runs\":[]", File.ReadAllText(path));
        Assert.Throws<ArgumentException>(() => HtmlReport.Write(root, Raw));

        var folder = Path.Combine(root, "chunks");
        Fixture();
        var report = Archive.Chunks(Raw, folder);
        Archive.Chunks(Raw, folder);
        Directory.CreateDirectory(Path.Combine(folder, "pending.partial"));
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(report)!, "raw.json"), " ");
        var archive = HtmlReport.Scan(root);
        Assert.Equal(2, archive.Issues.Count);
        var run = Assert.Single(archive.Runs);
        Assert.Equal(2, run.Rows.Count);
        Assert.Null(run.Rows[0].Metrics[1].Median);
    }

    private string MatrixFixture(bool extended = false)
    {
        var input = temp.CreateSubdirectory(extended ? "long" : "input").FullName;
        var id = Guid.NewGuid();
        int index = 0;
        foreach (var (edge, pattern, hits, set, clear) in new[]
        {
            (16, "Sparse", 54, 215, 3881), (8, "Checkerboard", 512, 256, 256),
            (8, "Sparse", 54, 27, 485), (16, "Checkerboard", 512, 2048, 2048)
        })
        foreach (var (op, expected) in new[] { ("IsSet", hits), ("CountClearBits", clear), ("CountSetBits", set) })
        {
            string path = Path.Combine(input, $"{index}.json");
            File.WriteAllText(path + ".log", "// Failed to set up high priority\n// * Warnings *\nMinIterationTime\n// * Legends *\nIgnore");
            Fixture(op, edge, pattern, (rows, check) =>
            {
                check["Binary"] = expected;
                check["Full"] = expected;
                check["StartedUtc"] = $"2026-01-01T10:{index:D2}:00Z";
                check["FinishedUtc"] = $"2026-01-01T10:{index:D2}:30Z";
                check["RunId"] = id;
                if (extended) LongFixture(rows, check, path, index == 0 ? "unstable" : "stable", 100 + 10 * index);
                else check["LogSha256"] = Archive.Hash(path + ".log");
            });
            File.Move(Raw, path);
            File.Move(Raw + ".check.json", path + ".check.json");
            index++;
        }
        return input;
    }

    [Fact]
    public void PublishesOnlyOneCompleteOrderedMatrixWithAllEvidence()
    {
        var input = MatrixFixture();
        string report = Archive.Matrix(input, temp.FullName);
        string text = File.ReadAllText(report);
        Assert.Contains("12/12 gültige Paare", text);
        Assert.Contains("Diagnose", text);
        Assert.Contains("512/512 Zellen", text);
        Assert.Contains("1024/4096 Zellen", text);
        Assert.True(text.IndexOf("8x8x8 Sparse bool IsSet", StringComparison.Ordinal) <
            text.IndexOf("16x16x16 Sparse bool IsSet", StringComparison.Ordinal));
        Assert.Equal(24, text.Split("n=3 | Median").Length - 1);
        Assert.Equal(12, text.Split("Failed to set up high priority | MinIterationTime").Length - 1);
        Assert.DoesNotContain("Ignore", text);
        Assert.DoesNotContain("Lücke", text);
        Assert.DoesNotContain("Naive", text);
        foreach (var file in Directory.GetFiles(input))
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(
                Path.GetDirectoryName(report)!, "raw", Path.GetFileName(file))));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra duplicate")]
    [InlineData("duplicate instead")]
    [InlineData("missing check")]
    [InlineData("different run")]
    [InlineData("different host")]
    [InlineData("overlap")]
    [InlineData("different returns")]
    [InlineData("both wrong")]
    [InlineData("wrong size")]
    [InlineData("bad stats")]
    [InlineData("damaged log")]
    [InlineData("damaged export")]
    [InlineData("orphan")]
    [InlineData("P0")]
    public void RejectsInvalidMatrixWithoutPublishing(string error)
    {
        var input = MatrixFixture();
        var raw = Path.Combine(input, "0.json");
        var check = JsonNode.Parse(File.ReadAllText(raw + ".check.json"))!;
        var export = JsonNode.Parse(File.ReadAllText(raw))!;
        switch (error)
        {
            case "different run": check["RunId"] = Guid.NewGuid(); break;
            case "different host": export["HostEnvironmentInfo"]!["ProcessorName"] = "other"; break;
            case "overlap": check["FinishedUtc"] = "2026-01-01T10:01:01Z"; break;
            case "different returns": check["Full"] = 53; break;
            case "both wrong": check["Full"] = 53; check["Binary"] = 53; break;
            case "wrong size": check["SizeLabel"] = "8x8x8"; check["CellsChecked"] = 512; break;
            case "bad stats": export["Benchmarks"]![0]!["Statistics"]!["Median"] = 99; break;
        }
        File.WriteAllText(raw, export.ToJsonString());
        check["Sha256"] = Archive.Hash(raw);
        File.WriteAllText(raw + ".check.json", check.ToJsonString());
        switch (error)
        {
            case "missing":
            case "extra duplicate":
            case "duplicate instead":
                foreach (string suffix in new[] { "", ".check.json", ".log" })
                {
                    if (error == "missing") File.Delete(raw + suffix);
                    else File.Copy(raw + suffix, Path.Combine(input,
                        (error == "extra duplicate" ? "12.json" : "1.json") + suffix), true);
                }
                break;
            case "missing check": File.Delete(raw + ".check.json"); break;
            case "damaged log": File.AppendAllText(raw + ".log", "x"); break;
            case "damaged export": File.AppendAllText(raw, " "); break;
            case "orphan": File.Copy(raw + ".check.json", raw + ".extra.check.json"); break;
            case "P0": File.WriteAllText(raw + "l", "{}"); break;
        }
        var ex = Assert.Throws<InvalidDataException>(() => Archive.Matrix(input, temp.FullName));
        if (error.Contains("duplicate")) Assert.Contains("Doppeltes Paar", ex.Message);
        if (error == "missing") Assert.Contains("16x16x16 Sparse bool IsSet", ex.Message);
        Assert.Equal(input, Assert.Single(temp.GetDirectories()).FullName);
    }
}
