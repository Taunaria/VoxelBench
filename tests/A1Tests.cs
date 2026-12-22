using System.Buffers.Binary;
using System.Text.Json;
using Xunit;

namespace VoxelBench.Tests;

public sealed class A1Tests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    private string Root => Path.Combine(temp.FullName, "root");
    private string Output(string name) => Path.Combine(Root, "artifacts", "adaptive", name);
    public void Dispose() => temp.Delete(true);

    [Theory]
    [InlineData(8, 1, 5)]
    [InlineData(8, 5, 26)]
    [InlineData(16, 10, 410)]
    [InlineData(32, 99, 32440)]
    public void RoundsToNearestCell(int edge, int percent, int count) =>
        Assert.Equal(count, A1.Occupied(edge, percent));

    [Theory]
    [InlineData(8, -1)]
    [InlineData(16, 101)]
    [InlineData(32, int.MaxValue)]
    [InlineData(64, 50)]
    public void RejectsInvalidInputs(int edge, int percent) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => A1.Occupied(edge, percent));

    [Fact]
    public void ExactSingleCellIsNotTheOnePercentCase()
    {
        int[] order = A1.Order(8);
        var (mask, materials) = A1.Encode(order, 1);
        Assert.Single(mask, b => b == 1);
        Assert.Equal(1, mask[order[0]]);
        Assert.Single(materials, b => b != 0);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(materials.AsSpan(order[0] * 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => A1.Encode(order, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => A1.Encode(order, 513));
    }

    [Fact]
    public void ReproducibleMatrixPreservesB01AndUsesTheSamePositionsForBothTypes()
    {
        B01.Generate(Root);
        A1.Run(Root, "first", true);
        A1.Run(Root, "second", true);
        A1.Run(Root, "first", false);
        B01.Verify(Root);
        string directory = Output("first");
        string manifest = Path.Combine(directory, "manifest.json");
        var files = Directory.GetFiles(directory);
        Assert.Equal(68, files.Length);
        foreach (string file in files)
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(Output("second"), Path.GetFileName(file))));
        Assert.Equal(Archive.Hash(manifest) + "  manifest.json\n", File.ReadAllText(manifest + ".sha256"));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var root = doc.RootElement;
        Assert.Equal(Archive.Hash(Path.Combine(Root, "reference/B01/manifest.json")), root.GetProperty("B01ManifestSha256").GetString());
        Assert.Equal(1092, root.GetProperty("Seed").GetInt32());
        var cases = root.GetProperty("Cases");
        Assert.Equal(33, cases.GetArrayLength());
        int index = 0;
        foreach (int edge in new[] { 8, 16, 32 })
        {
            int volume = edge * edge * edge;
            var previous = new byte[volume];
            foreach (int target in new[] { 0, 1, 5, 10, 25, 50, 75, 90, 95, 99, 100 })
            {
                var item = cases[index++];
                int count = (int)Math.Round(target * volume / 100m, MidpointRounding.AwayFromZero);
                Assert.Equal(edge, item.GetProperty("Edge").GetInt32());
                Assert.Equal(target, item.GetProperty("TargetPercent").GetInt32());
                Assert.Equal(volume, item.GetProperty("Cells").GetInt32());
                Assert.Equal(count, item.GetProperty("Occupied").GetInt32());
                Assert.Equal(volume - count, item.GetProperty("Empty").GetInt32());
                Assert.Equal(100m * count / volume, item.GetProperty("ActualPercent").GetDecimal());
                byte[] mask = Read(item.GetProperty("Mask"), "bool", volume);
                byte[] materials = Read(item.GetProperty("Materials"), "uint32", 4 * volume);
                Assert.Equal(count, mask.Count(b => b == 1));
                for (int j = 0; j < volume; j++)
                {
                    Assert.True(mask[j] <= 1 && mask[j] >= previous[j]);
                    Assert.Equal((uint)mask[j], BinaryPrimitives.ReadUInt32LittleEndian(materials.AsSpan(j * 4)));
                }
                previous = mask;
            }
        }

        byte[] Read(JsonElement input, string type, int bytes)
        {
            Assert.Equal(type, input.GetProperty("Type").GetString());
            string path = Path.Combine(directory, input.GetProperty("Path").GetString()!);
            Assert.Equal(bytes, input.GetProperty("Bytes").GetInt32());
            Assert.Equal(bytes, new FileInfo(path).Length);
            Assert.Equal(Archive.Hash(path), input.GetProperty("Sha256").GetString());
            return File.ReadAllBytes(path);
        }
    }

    [Fact]
    public void DetectsSwappedNonzeroMaterialsEvenWithUnchangedMaskAndHistogram()
    {
        byte[] original = [1, 0, 0, 0, 1, 0, 0, 1];
        var expected = new Dictionary<string, byte[]> { ["m.bin"] = original };
        string path = Path.Combine(temp.FullName, "m.bin");
        File.WriteAllBytes(path, original);
        A1.Verify(temp.FullName, expected);
        File.WriteAllBytes(path, [1, 0, 0, 1, 1, 0, 0, 0]);
        Assert.Throws<InvalidDataException>(() => A1.Verify(temp.FullName, expected));
    }

    [Fact]
    public void RefusesToOverwriteOrPublishWithBrokenB01()
    {
        B01.Generate(Root);
        A1.Run(Root, "first", true);
        Assert.Throws<IOException>(() => A1.Run(Root, "first", true));
        Assert.Throws<ArgumentException>(() => A1.Run(Root, "../../datasets/B01", true));
        File.AppendAllText(Path.Combine(Root, "reference/B01/manifest.json"), " ");
        Assert.Throws<InvalidDataException>(() => A1.Run(Root, "second", true));
        Assert.False(Directory.Exists(Output("second")));
        Assert.Throws<InvalidDataException>(() => A1.Run(Root, "first", false));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("swap")]
    [InlineData("reference")]
    public void RejectsInconsistentDatasetsEvenWithRecomputedHashes(string damage)
    {
        B01.Generate(Root);
        A1.Run(Root, "a", true);
        string directory = Output("a");
        string file = Path.Combine(directory, "8-005.bool.bin");
        string manifest = Path.Combine(directory, "manifest.json");
        string json = File.ReadAllText(manifest);
        switch (damage)
        {
            case "missing": File.Delete(file); break;
            case "extra": File.WriteAllText(file + ".extra", ""); break;
            case "reference": json = json.Replace(B01.Reference().Hash, new string('0', 64)); break;
            case "swap":
                string hash = Archive.Hash(file);
                byte[] mask = File.ReadAllBytes(file);
                int empty = Array.IndexOf(mask, (byte)0);
                int occupied = Array.IndexOf(mask, (byte)1);
                (mask[empty], mask[occupied]) = (mask[occupied], mask[empty]);
                File.WriteAllBytes(file, mask);
                json = json.Replace(hash, Archive.Hash(file));
                break;
        }
        File.WriteAllText(manifest, json);
        File.WriteAllText(manifest + ".sha256", Archive.Hash(manifest) + "  manifest.json\n");
        Assert.Throws<InvalidDataException>(() => A1.Run(Root, "a", false));
    }
}
