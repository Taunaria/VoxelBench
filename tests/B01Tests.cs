using System.Text.Json;
using Xunit;

namespace VoxelBench.Tests;

public sealed class B01Tests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    private string Root => Path.Combine(temp.FullName, "a");
    private string Manifest => Path.Combine(Root, "reference/B01/manifest.json");
    public void Dispose() => temp.Delete(true);

    [Fact]
    public void ReproducibleAndBoundToTheManifest()
    {
        string other = Path.Combine(temp.FullName, "b");
        B01.Generate(Root);
        B01.Generate(other);
        B01.Verify(Root);
        B01.Verify(other);
        foreach (var file in Directory.GetFiles(Root, "*", SearchOption.AllDirectories))
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(other, Path.GetRelativePath(Root, file))));
        Assert.Equal(Archive.Hash(Manifest) + "  manifest.json\n", File.ReadAllText(Manifest + ".sha256"));
        using var json = JsonDocument.Parse(File.ReadAllBytes(Manifest));
        var entries = json.RootElement.GetProperty("Files");
        Assert.Equal(14, entries.GetArrayLength());
        foreach (var entry in entries.EnumerateArray())
        {
            string path = Path.Combine(Root, entry.GetProperty("Path").GetString()!);
            Assert.Equal(entry.GetProperty("Bytes").GetInt64(), new FileInfo(path).Length);
            Assert.Equal(entry.GetProperty("Sha256").GetString(), Archive.Hash(path));
        }
        Assert.Equal(12, json.RootElement.GetProperty("Cases").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("Unity").GetProperty("Patch").ValueKind);
    }

    [Theory]
    [InlineData(8, "Sparse", 54, 27, 485)]
    [InlineData(8, "Checkerboard", 512, 256, 256)]
    [InlineData(16, "Sparse", 54, 215, 3881)]
    [InlineData(16, "Checkerboard", 512, 2048, 2048)]
    public void PreservesP3ResultsAndReportKeys(int edge, string pattern, int hits, int set, int clear)
    {
        B01.Generate(Root);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Manifest));
        var cases = json.RootElement.GetProperty("Cases").EnumerateArray()
            .Where(c => c.GetProperty("Edge").GetInt32() == edge && c.GetProperty("Pattern").GetString() == pattern)
            .ToDictionary(c => c.GetProperty("Operation").GetString()!);
        Assert.Equal(3, cases.Count);
        foreach (var (operation, expected) in new[] { ("IsSet", hits), ("CountSetBits", set), ("CountClearBits", clear) })
        {
            var c = cases[operation];
            Assert.Equal(expected, c.GetProperty("Expected").GetInt32());
            Assert.Equal(operation == "IsSet" ? "1024 Abfragen" : "Chunk", c.GetProperty("Unit").GetString());
            Assert.Equal("bool", c.GetProperty("Type").GetString());
            Assert.Equal("offset=0", c.GetProperty("Seed").GetString());
            Assert.Equal(new[] { "Binary", "Full" }, c.GetProperty("Variants").Deserialize<string[]>());
        }
    }

    [Fact]
    public void LeavesExistingArchivesAlone()
    {
        B01.Generate(Root);
        string archive = Path.Combine(Root, "artifacts/matrices/history");
        Directory.CreateDirectory(archive);
        string file = Path.Combine(archive, "report.txt");
        File.WriteAllText(file, "original");
        Assert.Throws<IOException>(() => B01.Generate(Root));
        B01.Verify(Root);
        Assert.Equal("original", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("8.xyz.bin")]
    [InlineData("16-Sparse.answers.bin")]
    [InlineData("8-Checkerboard.full.bin")]
    [InlineData("16-Checkerboard.words.bin")]
    public void DetectsDamageEvenWithUpdatedHashes(string name)
    {
        B01.Generate(Root);
        string path = Path.Combine(Root, "datasets/B01", name);
        var bytes = File.ReadAllBytes(path);
        string old = Archive.Hash(path);
        if (name.EndsWith(".xyz.bin"))
        {
            // x=1 and x=3 have equal answers for both patterns. Counts cannot detect this swap.
            (bytes[12], bytes[36]) = (bytes[36], bytes[12]);
        }
        else if (name.EndsWith(".words.bin")) Array.Reverse(bytes, 0, 8);
        else bytes[0] ^= 1;
        File.WriteAllBytes(path, bytes);
        File.WriteAllText(Manifest, File.ReadAllText(Manifest).Replace(old, Archive.Hash(path)));
        File.WriteAllText(Manifest + ".sha256", Archive.Hash(Manifest) + "  manifest.json\n");
        Assert.Contains(name, Assert.Throws<InvalidDataException>(() => B01.Verify(Root)).Message);
    }

    [Theory]
    [InlineData("reference/B01/manifest.json")]
    [InlineData("reference/B01/manifest.json.sha256")]
    [InlineData("datasets/B01/16-Sparse.words.bin")]
    public void RejectsTruncation(string name)
    {
        B01.Generate(Root);
        string path = Path.Combine(Root, name);
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^1]);
        Assert.Throws<InvalidDataException>(() => B01.Verify(Root));
    }

    [Theory]
    [InlineData(63, 8, 0x40)]
    [InlineData(64, 8, 0x80)]
    [InlineData(65, 16, 0x01)]
    public void LastBitIsValidAndPaddingIsRejected(int volume, int length, byte mask)
    {
        var cells = new byte[volume];
        cells[^1] = 1;
        byte[] words = B01.Pack(cells);
        Assert.Equal(length, words.Length);
        Assert.Equal(mask, words[(volume - 1) / 8]);
        Assert.Single(words, b => b != 0);
        B01.CheckWords(words, volume);
        Assert.Throws<InvalidDataException>(() => B01.CheckWords(words[..^1], volume));
        if (volume % 64 != 0)
        {
            words[volume / 8] |= (byte)(1 << (volume % 8));
            Assert.Throws<InvalidDataException>(() => B01.CheckWords(words, volume));
        }
    }
}
