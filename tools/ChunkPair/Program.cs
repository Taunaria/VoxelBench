using System.Security.Cryptography;
using System.Text.Json;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using Perfolizer.Horology;
using Perfolizer.Mathematics.OutlierDetection;
using VoxelBench.Benchmarks;
using VoxelNexus.Benchmarks;

if (args is [_, "--matrix"] or [_, "--pilot" or "--long", _, _])
{
    var run = Guid.NewGuid();
    string profile = args[1][2..];
    string root = Directory.CreateDirectory(Path.GetFullPath($"../{profile}-{run:N}")).FullName;
    if (profile == "pilot")
        Measure(args[0], "8", "Sparse", "CountSetBits", run, root, profile);
    else
        foreach (string edge in new[] { "8", "16" })
        foreach (string pattern in new[] { "Sparse", "Checkerboard" })
        foreach (string operation in new[] { "IsSet", "CountSetBits", "CountClearBits" })
            Measure(args[0], edge, pattern, operation, run, root, profile);
    Console.WriteLine(root);
}
else if (args is [var source, "8" or "16", "Sparse" or "Checkerboard",
    "CountSetBits" or "CountClearBits" or "IsSet"])
    Console.WriteLine(Measure(source, args[1], args[2], args[3]));
else
    throw new ArgumentException("Expected revision and --matrix or edge, pattern and operation.");

string Measure(string revision, string edge, string occupancy, string operation,
    Guid? run = null, string? root = null, string profile = "matrix")
{
    bool extended = profile != "matrix";
    var start = DateTimeOffset.UtcNow;
    string size = $"{edge}x{edge}x{edge}";
    var pattern = Enum.Parse<OccupancyPattern>(occupancy);
    var type = operation == "IsSet" ? typeof(BinaryChunkAccessBenchmarks) : typeof(BinaryChunkCountingBenchmarks);
    string[] methods = [$"Binary_{operation}", $"Full_{operation}"];
    var config = ManualConfig.Create(DefaultConfig.Instance)
        .AddExporter(JsonExporter.Full)
        .AddFilter(new SimpleFilter(c => methods.Contains(c.Descriptor.WorkloadMethod.Name)
            && Equals(c.Parameters["SizeLabel"], size) && Equals(c.Parameters["Pattern"], pattern)));
    if (extended)
        config.AddJob(Job.Default.WithId("LongReads").WithLaunchCount(3).WithWarmupCount(5)
            .WithIterationCount(15).WithIterationTime(TimeInterval.FromMilliseconds(500))
            .WithEnvironmentVariable("DOTNET_TieredCompilation", "0").WithOutlierMode(OutlierMode.DontRemove));
    string key = $"{size}-{occupancy}-{operation}";
    if (root != null)
        config.WithArtifactsPath(Path.GetFullPath($"../bdn-{run:N}-{key}"));
    using var selection = BenchmarkConverter.TypeToBenchmarks(extended ? typeof(LongReads) : type, config);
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
        var call = type.GetMethod(method)!.CreateDelegate<Func<int>>(suite);
        int value = call();
        if (extended && call() != value) throw new InvalidDataException("Read was not repeatable.");
        return value;
    }
    int binary = Invoke(methods[0]);
    int full = Invoke(methods[1]);
    if (binary != full) throw new InvalidDataException($"Different returns: Binary={binary}, Full={full}.");
    Console.WriteLine($"Verified {cells} cells, {queries} queries, {size} {pattern} {operation} = {binary}.");

    var summary = BenchmarkRunner.Run(selection);
    if (summary.Reports.Length != 2 || summary.Reports.Any(r => !r.Success || r.ResultStatistics == null))
        throw new InvalidDataException("No successful benchmark pair. See BenchmarkDotNet log.");
    var file = Directory.GetFiles(summary.ResultsDirectoryPath, "*-report-full.json").Single();
    string? logHash = null;
    if (root != null)
    {
        string raw = Path.Combine(root, key + ".json");
        File.Copy(file, raw);
        file = raw;
        File.Copy(Directory.GetFiles(config.ArtifactsPath, "*.log").Single(), file + ".log");
        logHash = Hash(file + ".log");
    }
    var evidence = new
    {
        Revision = revision, StartedUtc = start, FinishedUtc = DateTimeOffset.UtcNow,
        SizeLabel = size, Pattern = occupancy, Operation = operation,
        CellsChecked = cells, QueriesChecked = queries, Binary = binary, Full = full,
        Sha256 = Hash(file), RunId = run, LogSha256 = logHash,
        Profile = extended ? profile : null, BenchHead = extended ? args[2] : null,
        RunnerSha256 = extended ? args[3] : null
    };
    using (var output = File.Open(file + ".check.json", FileMode.CreateNew))
        JsonSerializer.Serialize(output, evidence);
    return file;
}

static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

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
            if (p.X + Size.X * (p.Y + Size.Y * p.Z) != i % Size.Volume)
                throw new InvalidDataException($"Unexpected coordinate at query {i}.");
            if (BinaryChunk.IsSet(p) != ExpectedValues[i] || FullChunk[p] != ExpectedValues[i])
                throw new InvalidDataException($"Query {i} differs.");
        }
        if (cells != Size.Volume || Coordinates.Count != 1024)
            throw new InvalidDataException("Incomplete checks.");
        return (cells, Coordinates.Count);
    }
}
