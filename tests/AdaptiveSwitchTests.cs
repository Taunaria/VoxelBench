using VoxelBench.D3;
using Xunit;

namespace VoxelBench.Tests;

public class AdaptiveSwitchTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void SparseReplacementsKeepStateAndDoNotMaskTransitions(int edge)
    {
        var store = new AdaptiveStore(512, 384, edge, 49, 24);
        var reference = new ChangeStore(512, 384, edge, Layout.Sparse);
        int[] positions = Enumerable.Range(0, 49).Select(i => (1092 + 65537 * i) % 196608).ToArray();
        foreach (var value in new[] { new Change(ChangeKind.Set, 1), new Change(ChangeKind.Set, 2),
                                      new Change(ChangeKind.Remove, 0), new Change(ChangeKind.Clear, 0),
                                      new Change(ChangeKind.Set, 0) })
        {
            foreach (int i in positions.Take(48))
            {
                reference.Put(i, value);
                store.Put(i, value);
                Assert.Equal(reference.Get(i), store.Get(i));
            }
            store.Put(positions[48], default);
            Assert.Equal(48, store.Count);
            Assert.Equal(0, store.Switches);
            Assert.Equal(49, store.NextCheck);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Get(-1));
        Assert.Throws<ArgumentException>(() => store.Put(positions[0], new(ChangeKind.Remove, 1)));
        Assert.Equal(reference.Get(positions[0]), store.Get(positions[0]));
        store.Put(positions[48], new(ChangeKind.Set, 42));
        Assert.Equal(Layout.Blocks, store.Layout);
        foreach (int i in positions.Skip(24)) store.Put(i, default);
        Assert.Equal(24, store.Count);
        Assert.Equal(Layout.Sparse, store.Layout);
        Assert.Equal(2, store.Switches);
        foreach (int i in positions.Take(24)) Assert.Equal(reference.Get(i), store.Get(i));
    }

    [Fact]
    public void NextCheckPrecedesDictionaryGrowthAndSurvivesRedistribution()
    {
        var store = new AdaptiveStore(512, 384, 64, 4096, 2048, considerFootprint: true);
        var value = new Change(ChangeKind.Set, 1);
        var indices = Enumerable.Range(0, 196608).Select(i => (int)((1092 + 65537L * i) % 196608)).ToArray();
        for (int i = 0; i < 4096; i++) store.Put(indices[i], value);
        Assert.Equal(Layout.Sparse, store.Layout);
        // Use the capacity of an incrementally populated dictionary on this runtime.
        var reference = new Dictionary<int, Change>();
        for (int i = 0; i < 4096; i++) reference.Add(indices[i], value);
        int capacity = reference.EnsureCapacity(0);
        Assert.Equal(capacity, store.NextCheck);
        for (int i = 4096; i < capacity; i++) store.Put(indices[i], value);
        Assert.Equal(Layout.Blocks, store.Layout);
        Assert.Equal(capacity, store.Count);
        for (int i = capacity - 1; i >= 2048; i--) store.Put(indices[i], default);
        Assert.Equal(Layout.Sparse, store.Layout);
        Assert.Equal(4096, store.NextCheck);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void FootprintAndHysteresisAreDataDependent(int edge)
    {
        const int width = 512, height = 384;
        var store = new AdaptiveStore(width, height, edge, 4096, 2048, considerFootprint: true);
        Change value = new(ChangeKind.Set, 0);
        // Initially touch every block equally. The sparse state is cheaper.
        int across = width / edge, total = across * (height / edge);
        int Offset(int n) => n % across * edge + n % total / across * width * edge +
                             n / total % edge + n / total / edge * width;
        for (int i = 0; i < 4096; i++) store.Put(Offset(i), value);
        Assert.Equal(Layout.Sparse, store.Layout);
        for (int i = 4096; i < 40000; i++) store.Put(Offset(i), value);
        Assert.Equal(Layout.Blocks, store.Layout);
        Assert.Equal(40000, store.CountRange(0, 0, width, height));
        for (int i = 39999; i >= 2049; i--) store.Put(Offset(i), default);
        Assert.Equal(Layout.Blocks, store.Layout);
        for (int i = 0; i < 10; i++)
        {
            store.Put(Offset(2049), value);
            store.Put(Offset(2049), default);
        }
        Assert.Equal(1, store.Switches);
        store.Put(Offset(2048), default);
        Assert.Equal(Layout.Sparse, store.Layout);
        for (int i = 0; i < 2048; i++) Assert.Equal(value, store.Get(Offset(i)));
        for (int i = 0; i < 2048; i++) store.Put(Offset(i), default);
        // A new compact population can promote at the first checkpoint.
        for (int i = 0; i < 4096; i++) store.Put(i % 64 + i / 64 * width, value);
        Assert.Equal(Layout.Blocks, store.Layout);
        Assert.Equal(3, store.Switches);
        Assert.Equal(4096, store.CountRange(0, 0, 64, 64));
    }

    [Theory]
    [InlineData(32, 24, 8)]
    [InlineData(30, 21, 3)]
    [InlineData(24, 16, 8)]
    public void EveryCellAndRangeSurvivesRepeatedConversions(int width, int height, int edge)
    {
        var store = new AdaptiveStore(width, height, edge, 30, 8);
        var reference = new Change[width * height];
        var random = new Random(1171);
        for (int cycle = 0; cycle < 4; cycle++)
        {
            var order = Enumerable.Range(0, reference.Length).OrderBy(_ => random.Next()).ToArray();
            foreach (int i in order)
            {
                var value = (i % 4) switch
                {
                    0 => new Change(ChangeKind.Remove, 0),
                    1 => new Change(ChangeKind.Clear, 0),
                    2 => new Change(ChangeKind.Set, 0),
                    _ => new Change(ChangeKind.Set, 255)
                };
                store.Put(i, reference[i] = value);
            }
            Assert.Equal(Layout.Blocks, store.Layout);
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Put(-1, default));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Get(reference.Length));
            Assert.Throws<ArgumentException>(() => store.Put(0, new(ChangeKind.Clear, 42)));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.CountRange(1, 0, width, height));
            foreach (int i in order.Take(reference.Length / 2)) store.Put(i, reference[i] = default);
            int expected = Enumerable.Range(0, reference.Length).Count(i =>
                i % width >= 2 && i / width >= 3 && reference[i].Kind != ChangeKind.Missing);
            Assert.Equal(expected, store.CountRange(2, 3, width - 2, height - 3));
            foreach (var layout in Enum.GetValues<Layout>())
            {
                var copy = store.CopyTo(layout);
                for (int i = 0; i < reference.Length; i++) Assert.Equal(reference[i], copy.Get(i));
            }
            foreach (int i in order.Skip(reference.Length / 2).SkipLast(8)) store.Put(i, reference[i] = default);
            Assert.Equal(Layout.Sparse, store.Layout);
            for (int i = 0; i < reference.Length; i++) Assert.Equal(reference[i], store.Get(i));
            foreach (int i in order.TakeLast(8)) store.Put(i, reference[i] = default);
            Assert.Equal(0, store.Count);
            Assert.Equal(2 * (cycle + 1), store.Switches);
        }
    }
}
