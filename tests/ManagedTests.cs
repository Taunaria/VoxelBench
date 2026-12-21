using VoxelBench.Managed;
using Xunit;

namespace VoxelBench.Tests;

public class ManagedTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(765)]
    public void CountsOnlyValidBits(int volume)
    {
        foreach (var pattern in new[] { "empty", "full", "last", "mixed" })
        {
            bool[] cells = Enumerable.Range(0, volume).Select(i => pattern switch
            {
                "empty" => false, "full" => true, "last" => i == volume - 1, _ => i % 3 == 1
            }).ToArray();
            ulong[] words = new ulong[(volume + 63) / 64];
            for (int i = 0; i < words.Length * 64; i++)
                if (i >= volume || cells[i]) words[i / 64] |= 1UL << (i % 64);
            int expected = cells.Count(v => v);
            Assert.Equal(expected, Kernels.CountSet(cells));
            Assert.Equal(expected, Kernels.CountSet(words, volume));
            Assert.Equal(volume - expected, Kernels.CountClear(cells));
            Assert.Equal(volume - expected, Kernels.CountClear(words, volume));
            for (int i = 0; i < volume; i++) Assert.Equal(cells[i], Kernels.IsSet(words, i));
        }
    }

    [Fact]
    public void NonCubicCoordinatesCrossPlanesAndWordBoundaries()
    {
        bool[] cells = new bool[17 * 9 * 5];
        ulong[] words = new ulong[12];
        foreach (int i in new[] { 63, 153, 764 })
        {
            cells[i] = true;
            words[i / 64] |= 1UL << (i % 64);
        }
        Query[] stream = [new(16, 8, 4), new(13, 3, 0), new(12, 3, 0), new(0, 0, 1), new(12, 3, 0)];
        Assert.Equal(new[] { 764, 64, 63, 153, 63 }, stream.Select(q => q.Index(17, 9)));
        Assert.Equal(4, Kernels.Hits(cells, stream, 17, 9));
        Assert.Equal(4, Kernels.Hits(words, stream, 17, 9));
    }
}
