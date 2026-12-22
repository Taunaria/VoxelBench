using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using taunaria.mathtoad.core.mathematics;
using taunaria.voxelnexus.core.chunk;

int edge = int.Parse(args[0]);
string variant = args[1];
var bytes = File.ReadAllBytes(args[2]);
var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
int count = edge switch { 8 => 256, 16 => 64, 32 => 8, _ => throw new ArgumentException() };
var size = new size3(edge, edge, edge);
int cells = edge * edge * edge;
if (hash != args[3] || bytes.Length != cells * (variant is "Binary" or "FullBool" ? 1 : 4))
    throw new InvalidDataException("A2 input mismatch.");

var control = Measure(() => new byte[4096], 32);
long allocated = control.FirstAllocated + control.SecondAllocated;
long held = control.Both - control.Empty;
if (held != allocated || allocated != 64 * (4096 + 24))
    throw new InvalidDataException($"Calibration failed: {held} vs {allocated}.");

if (variant is "Binary" or "FullBool")
{
    if (bytes.Any(b => b > 1)) throw new InvalidDataException("Invalid mask.");
    var mask = Array.ConvertAll(bytes, b => b == 1);
    Profile<bool>(mask, () => Populate<bool>(variant == "Binary" ? new BinaryChunk(size) : new FullChunk<bool>(size), mask));
}
else if (variant is "Flex" or "FullUInt32")
{
    var values = new uint[cells];
    for (int i = 0; i < cells; i++)
        values[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 * i));
    // Match P5 ConversionData.Full: the input and both representations share one UId.
    FullChunk<uint> Full() => new(size) { Base = 0, UId = "conversion-414" };
    var source = Full();
    Populate(source, values);
    Check(source, values);
    Profile<uint>(values, () => variant == "Flex" ? ChunkConverter.ToFlex(source) : Populate(Full(), values));
    Check(source, values);
}
else throw new ArgumentException("Unknown variant.");

Chunk<T> Populate<T>(Chunk<T> chunk, T[] data) where T : unmanaged
{
    for (int i = 0; i < cells; i++)
        chunk[i % edge, i / edge % edge, i / (edge * edge)] = data[i];
    return chunk;
}

void Check<T>(Chunk<T> chunk, T[] data) where T : unmanaged
{
    for (int i = 0; i < cells; i++)
        if (!EqualityComparer<T>.Default.Equals(chunk[i % edge, i / edge % edge, i / (edge * edge)], data[i]))
            throw new InvalidDataException($"Cell mismatch at {i}.");
}

void Profile<T>(T[] data, Func<Chunk<T>> create) where T : unmanaged
{
    var sample = create();
    Check(sample, data);
    var usage = sample.MemoryUsage;
    if (!usage.IsComplete) throw new InvalidDataException("Incomplete accounting.");
    // Read-only pass after warm-up, without retaining any query results.
    Action read = () => Check(sample, data);
    Action empty = () => { };
    Allocations(empty);
    Allocations(read);
    long baseline = Allocations(empty), temporary = Allocations(read);
    if (baseline != 0) throw new InvalidDataException("Nonzero empty call.");
    var heap = Measure(create, count);
    Check(sample, data);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Edge = edge, Variant = variant, InputSha256 = hash,
        SharedId = sample.UId == "conversion-414", N = count, Environment.ProcessId,
        Runtime = RuntimeInformation.FrameworkDescription, ServerGC = System.Runtime.GCSettings.IsServerGC,
        PointerBytes = IntPtr.Size, Control = new { Allocated = allocated, Held = held },
        Occupied = data.Count(v => !EqualityComparer<T>.Default.Equals(v, default)),
        VerifiedCells = cells, usage.PayloadBytes, usage.ObjectOverheadBytes, usage.ArrayOverheadBytes,
        usage.PlacementOverheadBytes, TemporaryReadBytes = temporary, EmptyCallBytes = baseline, Heap = heap
    }));
}

static long Allocations(Action action)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    action();
    return GC.GetAllocatedBytesForCurrentThread() - before;
}

// P5: same holder, full compacting collections, identical source across the four snapshots.
static Snapshot Measure(Func<object> create, int n)
{
    var roots = new object[2 * n];
    Fill(roots, 0, 1, create);
    Array.Clear(roots);
    Heap();
    long empty = Heap();
    long first = Fill(roots, 0, n, create);
    long single = Heap();
    long second = Fill(roots, n, roots.Length, create);
    long both = Heap();
    Array.Clear(roots);
    long released = Heap();
    GC.KeepAlive(roots);
    GC.KeepAlive(create);
    return new(empty, single, both, released, first, second);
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

record Snapshot(long Empty, long Single, long Both, long Released, long FirstAllocated, long SecondAllocated);
