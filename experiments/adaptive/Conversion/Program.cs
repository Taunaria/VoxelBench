using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using taunaria.mathtoad.core.mathematics;
using taunaria.voxelnexus.core.chunk;
using Trace = VoxelBench.Trace;
using static VoxelBench.Trace;

if (args is ["check"])
{
    CheckConversions();
    Console.WriteLine("A4 OK: 63/64/65 bits, aborted copy, uint32 roundtrip");
    return;
}

bool selection = args.Length == 6;
uint seed = selection ? uint.Parse(args[5]) : 1095;
int edge = int.Parse(args[0]);
string source = args[1], workload = args[4];
int cells = edge * edge * edge;
var size = new size3(edge, edge, edge);
var bytes = File.ReadAllBytes(args[2]);
var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
bool mask = source is "FullBool" or "Binary";
if (edge is not (8 or 16 or 32) || hash != args[3] || bytes.Length != cells * (mask ? 1 : 4))
    throw new InvalidDataException("A2 input mismatch.");
if (mask)
{
    if (bytes.Any(b => b > 1)) throw new InvalidDataException("Invalid mask.");
    Profile(Array.ConvertAll(bytes, b => b == 1), v => v == 1, c => CopyMask(c));
}
else if (source is "FullUInt32" or "Flex")
{
    var values = new uint[cells];
    for (int i = 0; i < cells; i++)
        values[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 * i));
    Profile(values, v => v, Material);
}
else throw new InvalidDataException("Unknown source.");

void Profile<T>(T[] input, Func<uint, T> decode, Func<Chunk<T>, Chunk<T>> convert) where T : unmanaged
{
    Chunk<T> Fresh()
    {
        var full = new FullChunk<T>(size);
        if (!mask) full.UId = "conversion-414";
        for (int i = 0; i < cells; i++)
            full[i % edge, i / edge % edge, i / (edge * edge)] = input[i];
        return source is "Binary" or "Flex" ? convert(full) : full;
    }

    void Check(Chunk<T> chunk, T[] expected)
    {
        for (int i = 0; i < cells; i++)
            if (!EqualityComparer<T>.Default.Equals(chunk[i % edge, i / edge % edge, i / (edge * edge)], expected[i]))
                throw new InvalidDataException($"Cell mismatch at {i}.");
    }

    // Prepare per-step answers independently, including reads of previously changed cells.
    var steps = Trace.Create(cells, workload, mask, seed);
    var values = Array.ConvertAll(steps, s => decode(s.Value));
    var expected = input.ToArray();
    var answers = new T[steps.Length];
    for (int j = 0; j < steps.Length; j++)
    {
        var step = steps[j];
        if (step.Write) expected[step.Index] = values[j];
        else answers[j] = expected[step.Index];
    }

    Cost Replay(Chunk<T> chunk)
    {
        var actual = new T[steps.Length];
        var cost = Time(() =>
        {
            for (int j = 0; j < steps.Length; j++)
            {
                int i = steps[j].Index;
                int x = i % edge, y = i / edge % edge, z = i / (edge * edge);
                if (steps[j].Write) chunk[x, y, z] = values[j];
                else actual[j] = chunk[x, y, z];
            }
        });
        if (!actual.SequenceEqual(answers)) throw new InvalidDataException("Read mismatch.");
        Check(chunk, expected);
        return cost;
    }

    int occupied = input.Count(v => !EqualityComparer<T>.Default.Equals(v, default));
    int? changes = null;
    Cost Control()
    {
        var chunk = Fresh();
        Check(chunk, input);
        return Replay(chunk);
    }

    PairedSample Run(bool controlFirst)
    {
        var control = controlFirst ? Control() : default;
        var from = Fresh();
        Check(from, input);
        int nonzero = 0, boundaries = 0;
        var analysis = Time(() =>
        {
            for (int i = 0; i < cells; i++)
            {
                int x = i % edge, y = i / edge % edge, z = i / (edge * edge);
                var value = from[x, y, z];
                var comparer = EqualityComparer<T>.Default;
                if (!comparer.Equals(value, default)) nonzero++;
                if (!selection) continue;
                if (x > 0 && !comparer.Equals(value, from[x - 1, y, z])) boundaries++;
                if (y > 0 && !comparer.Equals(value, from[x, y - 1, z])) boundaries++;
                if (z > 0 && !comparer.Equals(value, from[x, y, z - 1])) boundaries++;
            }
        });
        if (selection)
        {
            if (changes.HasValue && changes != boundaries) throw new InvalidDataException("Unstable structure.");
            changes = boundaries;
        }
        if (nonzero != occupied) throw new InvalidDataException("Occupancy mismatch.");
        Chunk<T> target = null!, back = null!;
        var forward = Time(() => target = convert(from));
        Check(from, input);
        Check(target, input);
        var access = Replay(target);
        Check(from, input);
        var reverse = Time(() => back = convert(target));
        Check(target, expected);
        Check(back, expected);
        if (!controlFirst) control = Control();
        return new(controlFirst, control, analysis, forward, access, reverse);
    }

    // Full reference replay and warm-up before collecting any samples.
    Run(true);
    Run(false);
    var empty = Time(() => { });
    if (empty.Bytes != 0) throw new InvalidDataException("Nonzero empty call.");
    var samples = Enumerable.Range(0, 6).Select(i => Run(i % 2 == 0)).ToArray();

    // Separate heap pass. Reproduce the actual mutated destination, including Flex tree history.
    Chunk<T> Changed()
    {
        var chunk = convert(Fresh());
        Replay(chunk);
        return chunk;
    }
    int count = edge == 8 ? 64 : edge == 16 ? 16 : 4;
    var forward = Measure(count, Fresh, convert);
    var reverse = Measure(count, Changed, convert);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Edge = edge, Source = source, Workload = workload, InputSha256 = hash, TraceSha256 = Trace.Hash(steps),
        Environment.ProcessId, Runtime = RuntimeInformation.FrameworkDescription, ServerGC = System.Runtime.GCSettings.IsServerGC,
        Stopwatch.Frequency, VerifiedCells = cells, Occupied = occupied, EmptyCallBytes = empty.Bytes,
        Samples = samples, Forward = forward, Back = reverse, Changes = changes
    }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
}

static Cost Time(Action action)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    action();
    long elapsed = Stopwatch.GetTimestamp() - start;
    return new(elapsed, GC.GetAllocatedBytesForCurrentThread() - before);
}

static Chunk<uint> Material(Chunk<uint> source) => source switch
{
    FullChunk<uint> full => ChunkConverter.ToFlex(full),
    FlexChunk<uint> flex => ChunkConverter.ToFull(flex),
    _ => throw new ArgumentException(nameof(source))
};

static Chunk<bool> CopyMask(Chunk<bool> source, int abortAfter = -1)
{
    var size = source.Size;
    Chunk<bool> target = source is BinaryChunk ? new FullChunk<bool>(size) : new BinaryChunk(size);
    target.UId = source.UId;
    int i = 0;
    for (int z = 0; z < size.Z; z++)
    for (int y = 0; y < size.Y; y++)
    for (int x = 0; x < size.X; x++)
    {
        if (i++ == abortAfter) throw new OperationCanceledException();
        target[x, y, z] = source[x, y, z];
    }
    return target;
}

static void CheckConversions()
{
    foreach (int n in new[] { 63, 64, 65 })
    {
        Chunk<bool> full = new FullChunk<bool>(new size3(n, 1, 1));
        full[n - 1, 0, 0] = true;
        var packed = (BinaryChunk)CopyMask(full);
        if (packed.CountSetBits() != 1 || packed.CountClearBits() != n - 1) throw new InvalidDataException();
        packed.Invert();
        if (packed.CountSetBits() != n - 1) throw new InvalidDataException();
        var restored = CopyMask(packed);
        foreach (var original in new[] { full, packed })
        {
            var current = original;
            try { current = CopyMask(current, n / 2); throw new InvalidDataException("Missing abort."); }
            catch (OperationCanceledException) { }
            if (!ReferenceEquals(current, original)) throw new InvalidDataException("Published partial target.");
        }
        for (int i = 0; i < n; i++)
            if (full[i, 0, 0] != (i == n - 1) || restored[i, 0, 0] != (i != n - 1) ||
                packed[i, 0, 0] != restored[i, 0, 0]) throw new InvalidDataException("Tail mismatch.");
    }
    uint[] ids = [0, 1, 2, uint.MaxValue];
    var data = new FullChunk<uint>(new size3(2, 2, 2));
    for (int i = 0; i < 8; i++) data[i % 2, i / 2 % 2, i / 4] = ids[i % 4];
    var flex = Material(data);
    var copy = Material(flex);
    flex[1, 0, 0] = 2;
    for (int i = 0; i < 8; i++)
        if (data[i % 2, i / 2 % 2, i / 4] != ids[i % 4] || copy[i % 2, i / 2 % 2, i / 4] != ids[i % 4])
            throw new InvalidDataException("Material loss.");
}

static Heap Measure<T>(int count, Func<Chunk<T>> create, Func<Chunk<T>, Chunk<T>> convert) where T : unmanaged
{
    var a = new Chunk<T>[count];
    var b = new Chunk<T>[count];
    Fill(a, b, create, convert, false);
    Fill(a, b, create, convert, true);
    Array.Clear(a);
    Array.Clear(b);
    Snapshot();
    long empty = Snapshot();
    Fill(a, b, create, convert, false);
    long source = Snapshot();
    Fill(a, b, create, convert, true);
    long both = Snapshot();
    Array.Clear(a);
    long target = Snapshot();
    Array.Clear(b);
    long released = Snapshot();
    GC.KeepAlive(a);
    GC.KeepAlive(b);
    GC.KeepAlive(create);
    GC.KeepAlive(convert);
    return new(count, empty, source, both, target, released);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void Fill<T>(Chunk<T>[] a, Chunk<T>[] b, Func<Chunk<T>> create, Func<Chunk<T>, Chunk<T>> convert, bool copy)
    where T : unmanaged
{
    for (int i = 0; i < a.Length; i++)
        if (copy) b[i] = convert(a[i]);
        else a[i] = create();
}

static long Snapshot()
{
    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    GC.WaitForPendingFinalizers();
    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    var info = GC.GetGCMemoryInfo();
    return info.HeapSizeBytes - info.FragmentedBytes;
}
