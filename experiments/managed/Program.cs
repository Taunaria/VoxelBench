using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using VoxelBench.Managed;
using VoxelNexus.Benchmarks;

if (args is not [var root, var revision, var head, var hardware, var load, var output])
    throw new ArgumentException("Use tools/run-managed.sh");
if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
    throw new InvalidOperationException("Run with tiered compilation disabled, as in the memory profile.");
var start = DateTimeOffset.UtcNow;
byte[] manifest = File.ReadAllBytes(Path.Combine(root, "reference/B01/manifest.json"));
using var document = JsonDocument.Parse(manifest);
var data = document.RootElement;
var cases = data.GetProperty("Cases").Deserialize<Case[]>()!;
if (data.GetProperty("Dataset").GetString() != "B01" || data.GetProperty("Revision").GetString() != revision ||
    cases.Length != 12)
    throw new InvalidDataException("Expected 12 B01 cases from the pinned revision.");

// Finish every comparison before collecting even the first timing sample.
var states = cases.Select(c => (c.Edge, Pattern: Enum.Parse<OccupancyPattern>(c.Pattern))).Distinct().ToArray();
var reads = new List<Read>();
foreach (var (edge, pattern) in states)
    reads.AddRange(new Fixture(edge, pattern).Verify(root, cases));
if (reads.Count != 48) throw new InvalidDataException("Expected 48 verified reads.");

const int warmup = 3, samples = 5, batch = 16;
var preparation = new List<object>();
foreach (var (edge, pattern) in states)
{
    var fixture = new Fixture(edge, pattern);
    preparation.Add(new
    {
        Edge = edge, Pattern = pattern.ToString(),
        Setup = Measure(() => new Fixture(edge, pattern), 1),
        FullToLinear = Measure(fixture.CopyFull, 1),
        BinaryToWords = Measure(fixture.PackBinary, 1),
        CoordinatesToQueries = Measure(fixture.CopyQueries, 1)
    });
}

var rows = new List<object>();
foreach (var read in reads)
{
    var c = read.Case;
    var timing = Measure(read.Invoke, batch, read.Check);
    int actual = read.Invoke();
    read.Check(actual);
    rows.Add(new
    {
        c.Edge, c.Pattern, c.Type, c.Operation, c.Seed, c.Unit, c.Expected, Actual = actual,
        read.Variant, read.Layout, read.Algorithm, Core = timing
    });
}
var result = new
{
    Profile = "managed-smoke-v1", Dataset = "B01", PerformanceEligible = false,
    ManifestSha256 = Hash(manifest), Revision = revision, BenchHead = head,
    RunnerSha256 = Hash(File.ReadAllBytes(typeof(Fixture).Assembly.Location)),
    RunId = Guid.NewGuid(), StartedUtc = start, FinishedUtc = DateTimeOffset.UtcNow,
    Hardware = hardware, LoadBeforeRun = load, OS = RuntimeInformation.OSDescription,
    Architecture = RuntimeInformation.ProcessArchitecture.ToString(), Runtime = RuntimeInformation.FrameworkDescription,
    Configuration = "Release", TieredCompilation = false,
    LinearSource = "FullChunk<bool> public indexer to bool[], 1 byte/cell",
    WordsSource = "BinaryChunk.IsSet repacked to ulong[], 64 cells/word, LSB first",
    QuerySource = "Suite coordinates copied to Query[] (int32 x,y,z)",
    WarmupCalls = warmup, Samples = samples, TimerHz = Stopwatch.Frequency,
    CellsChecked = states.Sum(s => s.Edge * s.Edge * s.Edge), QueriesChecked = states.Length * 1024,
    Preparation = preparation, Cases = rows
};
using var file = File.Open(output, FileMode.CreateNew);
JsonSerializer.Serialize(file, result, new JsonSerializerOptions { WriteIndented = true });

static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

static object Measure<T>(Func<T> invoke, int calls, Action<T>? check = null)
{
    // Keep every return alive and verify it after the counters have stopped.
    var results = new T[calls];
    for (int i = 0; i < warmup; i++)
    {
        var value = invoke();
        check?.Invoke(value);
        GC.KeepAlive(value);
    }
    var ns = new double[samples];
    var bytes = new double[samples];
    for (int i = 0; i < samples; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long t = Stopwatch.GetTimestamp();
        for (int j = 0; j < calls; j++) results[j] = invoke();
        long elapsed = Stopwatch.GetTimestamp() - t;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        ns[i] = elapsed * 1e9 / Stopwatch.Frequency / calls;
        bytes[i] = (double)allocated / calls;
        if (check != null) foreach (var value in results) check(value);
    }
    GC.KeepAlive(results);
    return new { CallsPerSample = calls, Nanoseconds = Stats(ns), AllocatedBytes = Stats(bytes) };
}

static object Stats(double[] values)
{
    double mean = values.Average();
    return new
    {
        Values = values, Median = values.Order().ElementAt(values.Length / 2),
        SampleSd = Math.Sqrt(values.Sum(x => (x - mean) * (x - mean)) / (values.Length - 1))
    };
}
