using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using taunaria.mathtoad.core.mathematics;
using taunaria.voxelnexus.core.chunk;
using VoxelBench;
using static VoxelBench.A6;
using Trace = VoxelBench.Trace;

if (args.Length is not (6 or 7)) throw new ArgumentException("Argumentzahl");
int edge = int.Parse(args[0]);
string initial = args[1], mode = args[2];
bool mask = initial is "FullBool" or "Binary";
var budget = new A5.Scenario(long.Parse(args[3]), long.Parse(args[4]), Trace.Length);
if (edge is not (8 or 16) || (args.Length == 7 ? mode != "A7" : mode is not ("Fest" or "A5" or "Kontrolle")) ||
    budget.HeldBytes <= 0 || budget.PeakBytes <= 0)
    throw new ArgumentException("Ungültiges Szenario.");

var (table, samples) = A5.Read(args[5]);
var training = samples.Where(s => A5.Seed(s.Pattern) == 1095).ToArray();
bool smoke = table.Context.Profile == "a5-smoke-v1";
int cells = edge * edge * edge;
var size = new size3(edge, edge, edge);
string? scenario = args.Length == 7 ? args[6] : null;
var edits = scenario == null ? Terrain(edge, mask) : A7.Sequence(edge, mask, scenario);
uint seed = scenario == null ? 1097u : 1098u;
var reads = Trace.Create(cells, "Read", mask, seed);
var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { edits, reads })));

IStore Create(string format) => format switch
{
    "Binary" when mask => new Store<bool>(format, new BinaryChunk(size), v => v ? 1u : 0u, v => v == 1),
    "FullBool" when mask => new Store<bool>(format, new FullChunk<bool>(size), v => v ? 1u : 0u, v => v == 1),
    "FullUInt32" when !mask => new Store<uint>(format, new FullChunk<uint>(size), v => v, v => v),
    "Flex" when !mask => new Store<uint>(format, new FlexChunk<uint>(size), v => v, v => v),
    _ => throw new InvalidDataException("Unzulässiger Typ.")
};

// Reserve for the graph, not the process. Flex has at most one node per
// octree region down to 2³ leaves. Allow 512 B per node including its array.
long Reserve(string format) => format switch
{
    "Flex" => 512L * ((cells - 1) / 7),
    "Binary" => 512 + cells / 8,
    "FullBool" => 512 + cells,
    "FullUInt32" => 512 + 4*cells,
    _ => throw new InvalidDataException()
};

// Darwin CLOCK_PROCESS_CPUTIME_ID. The separate reference checks are outside these spans.
[DllImport("libSystem.dylib")]
static extern long clock_gettime_nsec_np(int clock);
long Cpu() => scenario == null ? 0 : clock_gettime_nsec_np(12);

Trial Replay(string strategy)
{
    var expected = new uint[cells];
    var actual = new uint[reads.Length];
    var rows = new List<Row>();
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    int lastChange = -A7.Dwell;
    long cpuStart = Cpu();
    long start = Stopwatch.GetTimestamp();
    using var owner = new Owner(Create(initial));
    long setup = Stopwatch.GetTimestamp() - start;
    long cpu = Cpu() - cpuStart;
    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    long checks = 0;
    for (int step = 0; step < edits.Length; step++)
    {
        var edit = edits[step];
        long check = Stopwatch.GetTimestamp();
        foreach (var w in edit.Writes) expected[w.Index] = w.Value;
        checks += Stopwatch.GetTimestamp() - check;

        allocated = GC.GetAllocatedBytesForCurrentThread();
        cpuStart = Cpu();
        start = Stopwatch.GetTimestamp();
        int spread = 0;
        owner.Access(store =>
        {
            foreach (var w in edit.Writes) store[w.Index] = w.Value;
            if (scenario != null) spread = A7.Spread(store);
        });
        string source = owner.Format;
        long before = owner.Bytes;
        bool attempt = false;
        Result result = new("Fest", before);
        if (strategy != "Fest")
        {
            long version = owner.Version;
            var key = owner.Analyze();
            var choice = A5.Choose(key, budget, true, smoke, training);
            string? hold = strategy switch
            {
                "Kontrolle" => null,
                "A5" => choice.Switch ? null : choice.Reason,
                _ => A7.Hold(strategy, source.StartsWith("Full", StringComparison.Ordinal), spread, step-lastChange)
            };
            attempt = hold == null;
            result = attempt
                ? owner.TryChange(version, budget, Reserve(A5.Other(key)), Create, expected)
                : new(hold!, before);
            if (result.Changed) lastChange = step;
        }
        owner.Access(store =>
        {
            for (int j = 0; j < reads.Length; j++) actual[j] = store[reads[j].Index];
        });
        long held = owner.Bytes;
        long ticks = Stopwatch.GetTimestamp() - start;
        cpu += Cpu() - cpuStart;
        bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;

        check = Stopwatch.GetTimestamp();
        if (attempt && !result.Changed && result.Reason is not ("Budget" or "Spitzenbudget"))
            throw new InvalidDataException($"{edit.Name} v{owner.Version} {source}: {result.Reason}");
        for (int j = 0; j < reads.Length; j++)
            if (actual[j] != expected[reads[j].Index])
                throw new InvalidDataException($"{edit.Name} {owner.Format} Abfrage {j} Zelle {reads[j].Index}");
        try { owner.Access(store => Owner.Verify(store, expected)); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"{edit.Name} v{owner.Version}: {ex.Message}", ex); }
        checks += Stopwatch.GetTimestamp() - check;

        long peak = Math.Max(held, result.PeakBytes);
        rows.Add(new(edit.Name, source, owner.Format, attempt, result.Changed, result.Reason, ticks,
            held, peak, held > budget.HeldBytes || peak > budget.PeakBytes, spread));
    }
    cpuStart = Cpu();
    start = Stopwatch.GetTimestamp();
    owner.Dispose();
    long cleanup = Stopwatch.GetTimestamp() - start;
    cpu += Cpu() - cpuStart;
    return new(setup, cleanup, setup + rows.Sum(r => r.Ticks) + cleanup, checks, bytes, rows, cpu);
}

Trial[] Measure(string strategy)
{
    Replay(strategy); // verified warm-up, no result emitted on a mismatch
    return Enumerable.Range(0, 3).Select(_ => Replay(strategy)).ToArray();
}

if (scenario != null)
{
    var variants = A7.Modes.Select(strategy => new { Mode = strategy, Trials = Measure(strategy) }).ToArray();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Edge = edge, Type = mask ? "bool" : "uint32", Start = initial, Scenario = scenario, Seed = seed,
        Steps = edits, Reads = reads, TraceSha256 = hash, Budget = budget, Calibration = table.RawSha256,
        A5Profile = table.Context.Profile, Environment.ProcessId, Runtime = RuntimeInformation.FrameworkDescription,
        Stopwatch.Frequency, VerifiedCellsPerStep = cells, Variants = variants,
        A7.Dwell, A7.Reserve, A7.Analysis, A7.Copy
    }));
    return;
}

var trials = Measure(mode);
Console.WriteLine(JsonSerializer.Serialize(new
{
    Edge = edge, Type = mask ? "bool" : "uint32", Start = initial, Mode = mode, Seed = seed,
    Steps = edits, Reads = reads, TraceSha256 = hash, Budget = budget, Calibration = table.RawSha256,
    A5Profile = table.Context.Profile, Environment.ProcessId, Runtime = RuntimeInformation.FrameworkDescription,
    Stopwatch.Frequency, VerifiedCellsPerStep = cells, Trials = trials
}));

record Row(string Step, string Source, string Target, bool Attempt, bool Changed, string Reason,
    long Ticks, long HeldBytes, long PeakBytes, bool OverBudget,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    int Spread);
record Trial(long SetupTicks, long CleanupTicks, long TotalTicks, long CheckTicks, long AllocatedBytes, List<Row> Rows,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    long CpuNs);

sealed class Store<T>(string format, Chunk<T> value, Func<T, uint> read, Func<uint, T> write) : IStore where T : unmanaged
{
    private Chunk<T>? chunk = value;
    private Chunk<T> Live => chunk ?? throw new ObjectDisposedException(nameof(Store<T>));
    public int Edge { get; } = value.Size.X;
    public string Format => format;
    public long Bytes => Live.MemoryUsage is { IsComplete: true } usage
        ? usage.EstimatedTotalBytes : throw new InvalidDataException("Lücke im Speichermodell.");
    public uint this[int index]
    {
        get => read(Live[index % Edge, index / Edge % Edge, index / (Edge*Edge)]);
        set => Live[index % Edge, index / Edge % Edge, index / (Edge*Edge)] = write(value);
    }
    public void Dispose() => chunk = null; // VoxelNexus owns only managed storage
}
