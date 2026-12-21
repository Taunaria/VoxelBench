using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using taunaria.mathtoad.core.mathematics;
using taunaria.voxelnexus.core.chunk;
using VoxelNexus.Benchmarks;
using VoxelNexus.Conversion;

int edge = int.Parse(args[0]), count = int.Parse(args[3]);
string pattern = args[1], variant = args[2];
int volume = edge * edge * edge;
var access = new Dictionary<string, long>();
var control = Calibrate();
Measure("Empty", () => 0, 0);
Measure("Empty", () => 0, 0);
var storage = variant switch
{
    "Binary" or "FullBool" => BooleanCase(),
    "FullUInt32" or "Flex" => UIntCase(),
    _ => throw new ArgumentException("Unknown chunk type.")
};
Console.WriteLine(JsonSerializer.Serialize(new
{
    Edge = edge, Pattern = pattern, Variant = variant, N = count, Environment.ProcessId,
    Runtime = RuntimeInformation.FrameworkDescription, ServerGC = System.Runtime.GCSettings.IsServerGC,
    PointerBytes = IntPtr.Size, Storage = storage, AccessBytes = access, Control = control
}));

void Measure(string name, Func<long> invoke, long expected)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    long result = invoke();
    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
    if (result != expected) throw new InvalidDataException($"Reference mismatch for {name}.");
    access[name] = bytes;
}

Storage BooleanCase()
{
    bool binary = variant == "Binary";
    var size = new size3(edge, edge, edge);
    string label = $"{edge}x{edge}x{edge}";
    var occupancy = Enum.Parse<OccupancyPattern>(pattern);
    var reference = new ReferenceInputs { SizeLabel = label, Pattern = occupancy };
    var reads = new BinaryChunkAccessBenchmarks { SizeLabel = label, Pattern = occupancy };
    var counts = new BinaryChunkCountingBenchmarks { SizeLabel = label, Pattern = occupancy };
    reference.GlobalSetup();
    reads.GlobalSetup();
    counts.GlobalSetup();
    bool Value(int x, int y, int z) => pattern switch
    {
        "Sparse" => (31*x + 17*y + 13*z) % 19 == 0,
        "Checkerboard" => (x + y + z) % 2 == 0,
        _ => throw new ArgumentException("Unknown pattern.")
    };
    Chunk<bool> Create()
    {
        Chunk<bool> chunk = binary ? new BinaryChunk(size) : new FullChunk<bool>(size);
        foreach (var (x, y, z) in size) chunk[x, y, z] = Value(x, y, z);
        return chunk;
    }

    var probe = Create();
    int set = 0;
    foreach (var (x, y, z) in size)
    {
        bool expected = Value(x, y, z);
        if (probe[x, y, z] != expected || !reference.Matches(x, y, z, expected))
            throw new InvalidDataException("Mismatched bool cells.");
        if (expected) set++;
    }
    int hits = reference.VerifyQueries();
    for (int pass = 0; pass < 2; pass++)
    {
        Measure("IsSet", () => binary ? reads.Binary_IsSet() : reads.Full_IsSet(), hits);
        Measure("CountSetBits", () => binary ? counts.Binary_CountSetBits() : counts.Full_CountSetBits(), set);
        Measure("CountClearBits", () => binary ? counts.Binary_CountClearBits() : counts.Full_CountClearBits(), volume - set);
    }
    return Profile(Create, set, probe.MemoryUsage, 1, 0);
}

Storage UIntCase()
{
    var full = ConversionData.Full(edge, pattern, v => v);
    bool flex = variant == "Flex";
    Chunk<uint> Create() => flex ? ChunkConverter.ToFlex(full) : ConversionData.Full(edge, pattern, v => v);
    var probe = Create();
    int occupied = 0;
    var expected = new uint[volume];
    for (int i = 0; i < volume; i++)
    {
        int x = i % edge, y = i / edge % edge, z = i / (edge * edge);
        uint value = expected[i] = ConversionData.Value(edge, pattern, x, y, z);
        if (probe[x, y, z] != value || full[x, y, z] != value)
            throw new InvalidDataException("Mismatched uint32 cells.");
        if (value != 0) occupied++;
    }

    foreach (bool write in new[] { false, true })
    foreach (int stride in new[] { 1, 4051 })
    {
        string name = (write ? "Write" : "Read") + (stride == 1 ? "Sequential" : "Distributed");
        var after = (uint[])expected.Clone();
        long sum = 0;
        for (int i = 0; i < 4096; i++)
        {
            int p = i * stride % volume;
            if (write) after[p] = (uint)(23 + (i & 1));
            else sum += expected[p];
        }
        for (int pass = 0; pass < 2; pass++)
        {
            var target = Create();
            Measure(name, () =>
            {
                long result = 0;
                for (int i = 0; i < 4096; i++)
                {
                    int p = i * stride & (volume - 1);
                    int x = p % edge, y = p / edge % edge, z = p / (edge * edge);
                    if (write) target[x, y, z] = (uint)(23 + (i & 1));
                    else result += target[x, y, z];
                }
                return result;
            }, sum);
            for (int p = 0; p < volume; p++)
                if (target[p % edge, p / edge % edge, p / (edge * edge)] != after[p])
                    throw new InvalidDataException($"Invalid cells after {name}.");
        }
    }

    // Match the source collector's reference identity semantics, including shared subtrees.
    var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
    int nodes = 0, childSlots = 0;
    void Visit(FlexChunk<uint> node)
    {
        if (!seen.Add(node)) return;
        nodes++;
        if (node.Children is not { } children || !seen.Add(children)) return;
        childSlots += children.Length;
        foreach (var child in children) Visit(child);
    }
    if (probe is FlexChunk<uint> tree) Visit(tree);
    else nodes = 1;
    return Profile(Create, occupied, probe.MemoryUsage, nodes, childSlots);
}

Storage Profile(Func<object> create, int occupied,
    taunaria.voxelnexus.core.chunk.diagnostic.ChunkMemoryUsage usage, int nodes, int childSlots)
{
    if (!usage.IsComplete) throw new InvalidDataException("Incomplete buffer accounting.");
    // Warm the same allocation and collection paths. Only the holder survives across stages.
    var roots = new object[2 * count];
    Fill(roots, 0, 1, create);
    Array.Clear(roots);
    Heap();
    long empty = Heap();
    long first = Fill(roots, 0, count, create);
    long single = Heap();
    long second = Fill(roots, count, roots.Length, create);
    long both = Heap();
    GC.KeepAlive(roots);
    Array.Clear(roots);
    long released = Heap();
    GC.KeepAlive(roots);
    GC.KeepAlive(create);
    return new Storage(occupied, usage.DensePayloadBytes, usage.PayloadBytes, nodes, childSlots,
        empty, single, both, released, first, second);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static long Fill(object[] roots, int start, int end, Func<object> create)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = start; i < end; i++) roots[i] = create();
    return GC.GetAllocatedBytesForCurrentThread() - before;
}

static long Heap()
{
    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    GC.WaitForPendingFinalizers();
    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    var info = GC.GetGCMemoryInfo();
    return info.HeapSizeBytes - info.FragmentedBytes;
}

static object Calibrate()
{
    var roots = new object[64];
    Func<object> create = () => new byte[4096];
    Fill(roots, 0, 1, create);
    Array.Clear(roots);
    Heap();
    long baseline = Heap();
    long allocated = Fill(roots, 0, roots.Length, create);
    long held = Heap() - baseline;
    GC.KeepAlive(roots);
    if (allocated < roots.Length * 4096 || held != allocated)
        throw new InvalidDataException($"Control failed: {held} retained vs {allocated} allocated.");
    return new { Allocated = allocated, Held = held };
}

record Storage(int Occupied, long DenseBytes, long PayloadBytes, int Nodes, int ChildSlots,
    long Empty, long Single, long Both, long Released, long FirstAllocated, long SecondAllocated);

sealed class ReferenceInputs : BinaryChunkBenchmarkBase
{
    public bool Matches(int x, int y, int z, bool expected) =>
        BinaryChunk[x, y, z] == expected && FullChunk[x, y, z] == expected;

    public int VerifyQueries()
    {
        if (Coordinates.Count != 1024) throw new InvalidDataException("Incomplete query set.");
        int hits = 0;
        for (int i = 0; i < Coordinates.Count; i++)
        {
            var p = Coordinates[i];
            if (p.X + Size.X * (p.Y + Size.Y * p.Z) != i % Size.Volume ||
                BinaryChunk.IsSet(p) != ExpectedValues[i] || FullChunk[p] != ExpectedValues[i])
                throw new InvalidDataException($"Unexpected query {i}.");
            if (ExpectedValues[i]) hits++;
        }
        return hits;
    }
}
