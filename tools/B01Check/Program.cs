using System.Buffers.Binary;
using System.Text.Json;
using VoxelNexus.Benchmarks;

// This project only references the pinned VoxelNexus archive, never the generator.
string root = args[0];
using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "reference/B01/manifest.json")));
var manifest = json.RootElement;
var cases = manifest.GetProperty("Cases");
if (manifest.GetProperty("Revision").GetString() != args[1] || cases.GetArrayLength() != 12)
    throw new InvalidDataException("Unexpected source or case count.");

foreach (int edge in new[] { 8, 16 })
foreach (var pattern in new[] { OccupancyPattern.Sparse, OccupancyPattern.Checkerboard })
{
    string size = $"{edge}x{edge}x{edge}";
    var inputs = new Probe { SizeLabel = size, Pattern = pattern };
    inputs.GlobalSetup();
    inputs.IterationSetup();
    inputs.Check(Path.Combine(root, "datasets/B01", edge.ToString()));

    var access = new BinaryChunkAccessBenchmarks { SizeLabel = size, Pattern = pattern };
    var counts = new BinaryChunkCountingBenchmarks { SizeLabel = size, Pattern = pattern };
    access.GlobalSetup();
    counts.GlobalSetup();
    Compare("IsSet", access, access.Binary_IsSet, access.Full_IsSet);
    Compare("CountSetBits", counts, counts.Binary_CountSetBits, counts.Full_CountSetBits);
    Compare("CountClearBits", counts, counts.Binary_CountClearBits, counts.Full_CountClearBits);

    void Compare(string operation, BinaryChunkBenchmarkBase suite, Func<int> binary, Func<int> full)
    {
        var row = cases.EnumerateArray().Single(c => c.GetProperty("Edge").GetInt32() == edge &&
            c.GetProperty("Pattern").GetString() == pattern.ToString() &&
            c.GetProperty("Operation").GetString() == operation);
        int expected = row.GetProperty("Expected").GetInt32();
        suite.IterationSetup();
        int a = binary();
        suite.IterationSetup();
        int b = full();
        if (a != expected || b != expected)
            throw new InvalidDataException($"{size} {pattern} {operation}: {a}/{b} != {expected}");
        Console.WriteLine($"{size} {pattern} {operation} Binary=Full={expected}");
    }
}
Console.WriteLine("B01 OK: 12/12 pairs, 24 original methods, 9216 cells, 4096 queries.");

sealed class Probe : BinaryChunkBenchmarkBase
{
    public void Check(string prefix)
    {
        string state = $"{prefix}-{Pattern}";
        var cells = File.ReadAllBytes(state + ".full.bin");
        var words = File.ReadAllBytes(state + ".words.bin");
        var answers = File.ReadAllBytes(state + ".answers.bin");
        var xyz = File.ReadAllBytes(prefix + ".xyz.bin");
        if (cells.Length != Size.Volume || words.Length * 8 != Size.Volume ||
            Coordinates.Count != 1024 || answers.Length != 1024 || xyz.Length != 12288)
            throw new InvalidDataException($"Invalid length for {state}.");

        foreach (var (x, y, z) in Size)
        {
            int j = x + Size.X * (y + Size.Y * z);
            ulong word = BinaryPrimitives.ReadUInt64LittleEndian(words.AsSpan(8 * (j / 64)));
            if (cells[j] != (FullChunk[x,y,z] ? 1 : 0) || cells[j] != (BinaryChunk[x,y,z] ? 1 : 0) ||
                ((word >> (j % 64)) & 1) != cells[j])
                throw new InvalidDataException($"{state} cell {x},{y},{z}");
        }

        for (int i = 0; i < Coordinates.Count; i++)
        {
            var p = Coordinates[i];
            var point = xyz.AsSpan(i * 12, 12);
            if (BinaryPrimitives.ReadUInt32LittleEndian(point) != p.X ||
                BinaryPrimitives.ReadUInt32LittleEndian(point[4..]) != p.Y ||
                BinaryPrimitives.ReadUInt32LittleEndian(point[8..]) != p.Z ||
                answers[i] != (ExpectedValues[i] ? 1 : 0) ||
                answers[i] != (BinaryChunk.IsSet(p) ? 1 : 0) || answers[i] != (FullChunk[p] ? 1 : 0))
                throw new InvalidDataException($"{state} query {i}");
        }
    }
}
