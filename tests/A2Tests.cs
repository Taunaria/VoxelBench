using System.Text.Json;
using Xunit;

namespace VoxelBench.Tests;

public sealed class A2Tests
{
    [Theory]
    [InlineData(8, 64, 1344)]
    [InlineData(16, 256, 11520)]
    [InlineData(32, 1024, 95232)]
    public void SameHistogramDifferentStructure(int n, int plane, int faces)
    {
        foreach (string pattern in new[] { "Compact", "Checkerboard" })
        {
            var order = A2.Order(n, pattern);
            var cells = new uint[order.Length];
            foreach (int i in order.Take(cells.Length / 2)) cells[i] = 1;
            A2.CheckHistogram(new() { [0] = cells.Length / 2, [1] = cells.Length / 2 }, cells);
            var result = A2.Measure(n, cells);
            bool compact = pattern == "Compact";
            Assert.Equal(faces, result.Pairs.Total);
            Assert.Equal(compact ? plane : faces, result.MaskChanges.Total);
            Assert.Equal(compact ? plane : faces / 3, result.MaskChanges.X);
            Assert.Equal(result.MaskChanges, result.ValueChanges);
            Assert.Equal(0, result.MaterialChanges.Total);
            Assert.Equal(int.Log2(n), result.Levels.Count);
            foreach (var level in result.Levels)
            {
                int homogeneous = compact && level.Edge < n ? level.Blocks : 0;
                Assert.Equal(homogeneous, level.HomogeneousValues);
                Assert.Equal(homogeneous / 2, level.Empty);
            }

            // Only high bytes distinguish these two occupied materials.
            for (int j = 0; j < cells.Length; j++) if (cells[j] == 0) cells[j] = 0x01000001;
            var full = A2.Measure(n, cells);
            Assert.Equal(0, full.MaskChanges.Total);
            Assert.Equal(result.ValueChanges, full.MaterialChanges);
            Assert.Equal(full.MaterialChanges, full.ValueChanges);
            Assert.All(full.Levels, l => Assert.Equal(l.Blocks, l.HomogeneousMask));
            Assert.Equal(result.Levels.Select(l => l.HomogeneousValues), full.Levels.Select(l => l.HomogeneousValues));
        }
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(7, 3)]
    [InlineData(511, 3)]
    [InlineData(73, 6)]
    public void SingleCellAndSingleHole(int index, int faces)
    {
        foreach (uint background in new uint[] { 0, 1 })
        {
            var values = Enumerable.Repeat(background, 512).ToArray();
            values[index] = 1 - background;
            var result = A2.Measure(8, values);
            Assert.Equal(faces, result.MaskChanges.Total);
            Assert.All(result.Levels, l => Assert.Equal(l.Blocks - 1, l.HomogeneousValues));
        }
    }

    [Fact]
    public void PatternsPreserveAllPositionsAndHandlePartialBlocks()
    {
        foreach (string pattern in new[] { "Compact", "Layers", "Scattered", "Checkerboard" })
            Assert.Equal(Enumerable.Range(0, 512), A2.Order(8, pattern).Order());
        Assert.Equal(Enumerable.Range(0, 65), A2.Order(8, "Layers").Take(65));
        var compact = A2.Order(8, "Compact").Take(8);
        Assert.Equal(new[] { 0, 1, 8, 9, 64, 65, 72, 73 }, compact.Order());
        var scattered = A2.Order(8, "Scattered");
        int Block(int j) => j % 8 / 2 + 4 * (j / 8 % 8 / 2) + 16 * (j / 128);
        Assert.Equal(64, scattered.Take(64).Select(Block).Distinct().Count());
        Assert.Equal(64, scattered.TakeLast(64).Select(Block).Distinct().Count());
        Assert.Throws<ArgumentException>(() => A2.Measure(8, new uint[511]));
        Assert.Throws<InvalidDataException>(() =>
            A2.CheckHistogram(new() { [0] = 1, [1] = 2 }, [0, 1, 0x01000001]));
    }

    [Fact]
    public void MatrixRejectsDamagedInputsAndSwappedOutputsWithRecomputedHashes()
    {
        using var temp = new TemporaryRoot();
        string root = temp.Path;
        B01.Generate(root);
        A1.Run(root, "source", true);
        string Run(bool generate) => A2.Run(root, "source", "result", generate);
        Assert.Equal(Run(true), Run(false));
        Assert.Throws<IOException>(() => Run(true));
        Assert.Throws<ArgumentException>(() => A2.Run(root, "source", "../escape", true));
        string directory = A1.DirectoryFor(root, "result");
        string path = Path.Combine(directory, "manifest.json");
        string json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        var rows = doc.RootElement.GetProperty("Cases");
        Assert.Equal(33, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            int target = row.GetProperty("TargetPercent").GetInt32();
            var variants = row.GetProperty("Variants");
            Assert.Equal(target is 0 or 100 ? 1 : target == 50 ? 5 : 4, variants.GetArrayLength());
            if (target is 0 or 100) Assert.Equal(3, variants[0].GetProperty("Aliases").GetArrayLength());
        }
        string material = Path.Combine(directory, "control-8-Compact.uint32.bin");
        string old = Archive.Hash(material);
        byte[] bytes = File.ReadAllBytes(material);
        (bytes[3], bytes[19]) = (bytes[19], bytes[3]);
        Assert.NotEqual(bytes[3], bytes[19]);
        File.WriteAllBytes(material, bytes);
        File.WriteAllText(path, json.Replace(old, Archive.Hash(material)));
        File.WriteAllText(path + ".sha256", Archive.Hash(path) + "  manifest.json\n");
        Assert.Throws<InvalidDataException>(() => Run(false));

        File.AppendAllText(Path.Combine(A1.DirectoryFor(root, "source"), "8-005.bool.bin"), "!");
        Assert.Throws<InvalidDataException>(() => A2.Run(root, "source", "broken", true));
        Assert.False(Directory.Exists(A1.DirectoryFor(root, "broken")));
    }

    private sealed class TemporaryRoot : IDisposable
    {
        private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
        public string Path => System.IO.Path.Combine(temp.FullName, "root");
        public void Dispose() => temp.Delete(true);
    }
}
