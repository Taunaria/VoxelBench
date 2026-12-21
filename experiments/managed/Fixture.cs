using System.Buffers.Binary;
using VoxelNexus.Benchmarks;

namespace VoxelBench.Managed;

internal record Case(int Edge, string Pattern, string Operation, string Unit, int Expected, string Type, string Seed);
internal record Read(Case Case, string Variant, string Layout, string Algorithm, Func<int> Invoke)
{
    public void Check(int result)
    {
        if (result != Case.Expected)
            throw new InvalidDataException($"{Case} {Variant}: got {result}.");
    }
}

internal sealed class Fixture : BinaryChunkAccessBenchmarks
{
    private readonly BinaryChunkCountingBenchmarks counts;

    public Fixture(int edge, OccupancyPattern pattern)
    {
        SizeLabel = $"{edge}x{edge}x{edge}";
        Pattern = pattern;
        counts = new BinaryChunkCountingBenchmarks { SizeLabel = SizeLabel, Pattern = pattern };
        GlobalSetup();
        counts.GlobalSetup();
    }

    public bool[] CopyFull()
    {
        var cells = new bool[Size.Volume];
        foreach (var (x, y, z) in Size)
            cells[x + Size.X * (y + Size.Y * z)] = FullChunk[x, y, z];
        return cells;
    }

    public ulong[] PackBinary()
    {
        var words = new ulong[(Size.Volume + 63) / 64];
        foreach (var (x, y, z) in Size)
        {
            int i = x + Size.X * (y + Size.Y * z);
            if (BinaryChunk.IsSet(x, y, z)) words[i >> 6] |= 1UL << (i & 63);
        }
        return words;
    }

    public Query[] CopyQueries()
    {
        var queries = new Query[Coordinates.Count];
        for (int i = 0; i < queries.Length; i++)
        {
            var p = Coordinates[i];
            queries[i] = new Query(p.X, p.Y, p.Z);
        }
        return queries;
    }

    public List<Read> Verify(string root, Case[] cases)
    {
        int edge = Size.X;
        string prefix = Path.Combine(root, "datasets/B01", edge.ToString());
        string state = $"{prefix}-{Pattern}";
        var cells = CopyFull();
        var words = PackBinary();
        var queries = CopyQueries();
        var dense = File.ReadAllBytes(state + ".full.bin");
        var packed = File.ReadAllBytes(state + ".words.bin");
        var xyz = File.ReadAllBytes(prefix + ".xyz.bin");
        var answers = File.ReadAllBytes(state + ".answers.bin");
        if (dense.Length != cells.Length || packed.Length != words.Length * 8 ||
            queries.Length != 1024 || answers.Length != queries.Length || xyz.Length != queries.Length * 12)
            throw new InvalidDataException($"Invalid B01 lengths for {state}.");
        for (int i = 0; i < words.Length; i++)
            if (words[i] != BinaryPrimitives.ReadUInt64LittleEndian(packed.AsSpan(8 * i)))
                throw new InvalidDataException($"{state} word {i}");
        for (int i = 0; i < cells.Length; i++)
            if (dense[i] != (cells[i] ? 1 : 0) || Kernels.IsSet(words, i) != cells[i])
                throw new InvalidDataException($"{state} cell {i}");

        for (int i = 0; i < queries.Length; i++)
        {
            var q = queries[i];
            var p = Coordinates[i];
            var bytes = xyz.AsSpan(i * 12, 12);
            if (BinaryPrimitives.ReadInt32LittleEndian(bytes) != q.X ||
                BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]) != q.Y ||
                BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]) != q.Z ||
                p.X != q.X || p.Y != q.Y || p.Z != q.Z)
                throw new InvalidDataException($"{state} coordinate {i}");
            int j = q.Index(edge, edge);
            bool expected = ExpectedValues[i];
            if (answers[i] != (expected ? 1 : 0) || BinaryChunk.IsSet(p) != expected ||
                FullChunk[p] != expected || cells[j] != expected || Kernels.IsSet(words, j) != expected)
                throw new InvalidDataException($"{state} answer {i}");
        }

        var reads = new List<Read>();
        Add("IsSet", Full_IsSet, Binary_IsSet,
            () => Kernels.Hits(cells, queries, edge, edge), () => Kernels.Hits(words, queries, edge, edge));
        Add("CountSetBits", counts.Full_CountSetBits, counts.Binary_CountSetBits,
            () => Kernels.CountSet(cells), () => Kernels.CountSet(words, cells.Length));
        Add("CountClearBits", counts.Full_CountClearBits, counts.Binary_CountClearBits,
            () => Kernels.CountClear(cells), () => Kernels.CountClear(words, cells.Length));
        foreach (var read in reads) read.Check(read.Invoke());
        return reads;

        void Add(string operation, Func<int> full, Func<int> binary, Func<int> linear, Func<int> packedRead)
        {
            var c = cases.Single(c => c.Edge == edge && c.Pattern == Pattern.ToString() && c.Operation == operation);
            bool access = operation == "IsSet";
            reads.Add(new(c, "Full", "FullChunk<bool>", access ? "Indexer" : "Enumeration", full));
            reads.Add(new(c, "Binary", "BinaryChunk", access ? "IsSet" : "PopCount", binary));
            reads.Add(new(c, "Linear", "bool[]", access ? "Index" : "Loop", linear));
            reads.Add(new(c, "Words", "ulong[]", access ? "Mask" : "PopCount", packedRead));
        }
    }
}
