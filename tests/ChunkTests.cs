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
}
