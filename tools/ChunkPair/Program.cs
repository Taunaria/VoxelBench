using System.Security.Cryptography;
using System.Text.Json;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Running;
using VoxelNexus.Benchmarks;

if (args is not [var revision, "8" or "16", "Sparse" or "Checkerboard",
    "CountSetBits" or "CountClearBits" or "IsSet"])
    throw new ArgumentException("Expected revision, edge, pattern and operation.");

var start = DateTimeOffset.UtcNow;
string size = $"{args[1]}x{args[1]}x{args[1]}";
var pattern = Enum.Parse<OccupancyPattern>(args[2]);
string operation = args[3];
var type = operation == "IsSet" ? typeof(BinaryChunkAccessBenchmarks) : typeof(BinaryChunkCountingBenchmarks);
string[] methods = [$"Binary_{operation}", $"Full_{operation}"];
var config = ManualConfig.Create(DefaultConfig.Instance)
    .AddExporter(JsonExporter.Full)
    .AddFilter(new SimpleFilter(c => methods.Contains(c.Descriptor.WorkloadMethod.Name)
        && Equals(c.Parameters["SizeLabel"], size) && Equals(c.Parameters["Pattern"], pattern)));
using var selection = BenchmarkConverter.TypeToBenchmarks(type, config);
if (!selection.BenchmarksCases.Select(c => c.Descriptor.WorkloadMethod.Name).Order().SequenceEqual(methods))
    throw new InvalidDataException("Expected exactly the requested Binary and Full cases.");

// The original benchmarks share one setup and coordinate list. Check the actual data
// and both original method returns outside BenchmarkDotNet's timed processes.
var probe = new Inputs { SizeLabel = size, Pattern = pattern };
probe.GlobalSetup();
probe.IterationSetup();
var (cells, queries) = probe.Verify();
var suite = (BinaryChunkBenchmarkBase)Activator.CreateInstance(type)!;
suite.SizeLabel = size;
suite.Pattern = pattern;
suite.GlobalSetup();
int Invoke(string method)
{
    suite.IterationSetup();
    return (int)type.GetMethod(method)!.Invoke(suite, null)!;
}
int binary = Invoke(methods[0]);
int full = Invoke(methods[1]);
if (binary != full) throw new InvalidDataException($"Different returns: Binary={binary}, Full={full}.");
Console.WriteLine($"Verified {cells} cells, {queries} queries, {size} {pattern} {operation} = {binary}.");

var summary = BenchmarkRunner.Run(selection);
if (summary.Reports.Length != 2 || summary.Reports.Any(r => !r.Success || r.ResultStatistics == null))
    throw new InvalidDataException("No successful benchmark pair. See BenchmarkDotNet log.");
var file = Directory.GetFiles(summary.ResultsDirectoryPath, "*-report-full.json").Single();
var evidence = new
{
    Revision = revision, StartedUtc = start, FinishedUtc = DateTimeOffset.UtcNow,
    SizeLabel = size, Pattern = args[2], Operation = operation,
    CellsChecked = cells, QueriesChecked = queries, Binary = binary, Full = full,
    Sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))
};
using (var output = File.Open(file + ".check.json", FileMode.CreateNew))
    JsonSerializer.Serialize(output, evidence);
Console.WriteLine(file);

sealed class Inputs : BinaryChunkBenchmarkBase
{
    public (int Cells, int Queries) Verify()
    {
        int cells = 0;
        foreach (var (x, y, z) in Size)
        {
            if (BinaryChunk[x, y, z] != FullChunk[x, y, z])
                throw new InvalidDataException($"Occupancy differs at {x},{y},{z}.");
            cells++;
        }
        for (int i = 0; i < Coordinates.Count; i++)
        {
            var p = Coordinates[i];
            if (BinaryChunk.IsSet(p) != ExpectedValues[i] || FullChunk[p] != ExpectedValues[i])
                throw new InvalidDataException($"Query {i} differs.");
        }
        if (cells != Size.Volume || Coordinates.Count != 1024)
            throw new InvalidDataException("Incomplete checks.");
        return (cells, Coordinates.Count);
    }
}
