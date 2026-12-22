using Xunit;
using static VoxelBench.A6;

namespace VoxelBench.Tests;

public class A6Tests
{
    private static readonly A5.Scenario Limit = new(100, 200, 1024);

    private sealed class Buffer(string format, int edge = 8, long bytes = 100) : IStore
    {
        public string Format => format;
        public int Edge => edge;
        public long Bytes => bytes;
        public int Releases;
        public Action<int>? Writing;
        public Action? Released;
        public uint[] Data = new uint[edge*edge*edge];

        public uint this[int i]
        {
            get { Assert.Equal(0, Releases); return Data[i]; }
            set { Assert.Equal(0, Releases); Data[i] = value; Writing?.Invoke(i); }
        }

        public void Dispose()
        {
            Releases++;
            Released?.Invoke();
        }
    }

    [Theory]
    [InlineData("Binary", "FullBool")]
    [InlineData("FullBool", "Binary")]
    [InlineData("FullUInt32", "Flex")]
    [InlineData("Flex", "FullUInt32")]
    public void PublishesOnlyVerifiedTargetThenReleasesSource(string from, string to)
    {
        var original = new Buffer(from);
        var target = new Buffer(to);
        var back = new Buffer(from);
        var owner = new Owner(original);
        original.Released = () => Assert.Equal(to, owner.Format);
        target.Released = () => Assert.Equal(from, owner.Format);
        var expected = new uint[512];
        foreach (var edit in Terrain(8, from is "FullBool" or "Binary").Take(5))
            foreach (var w in edit.Writes) original[w.Index] = expected[w.Index] = w.Value;
        Assert.Equal(from is "FullBool" or "Binary" ? 1u : uint.MaxValue, expected[^1]);
        Assert.True(owner.TryChange(owner.Version, Limit, 100, _ => target, expected).Changed);
        Assert.Equal(1, original.Releases);
        Assert.Equal(0, target.Releases);
        Assert.Equal(expected, target.Data);
        Assert.True(owner.TryChange(owner.Version, Limit, 100, _ => back, expected).Changed);
        Assert.Equal(expected, back.Data);
        Assert.Equal(1, target.Releases);
        owner.Dispose();
        owner.Dispose();
        Assert.Equal(1, back.Releases);
    }

    [Theory]
    [InlineData("before", "Abbruch")]
    [InlineData("during", "Abbruch")]
    [InlineData("last", "Abbruch")]
    [InlineData("stale", "Veraltet")]
    [InlineData("throw", "Fehler")]
    [InlineData("corrupt", "Fehler")]
    [InlineData("type", "Falsches Ziel")]
    [InlineData("size", "Falsches Ziel")]
    [InlineData("held", "Budget")]
    [InlineData("peak", "Budget")]
    [InlineData("reserve", "Spitzenbudget")]
    public void RejectsWithoutLosingLatestEdit(string fault, string reason)
    {
        var original = new Buffer("FullUInt32");
        using var owner = new Owner(original);
        using var token = new CancellationTokenSource();
        var expected = new uint[512];
        expected[0] = original[0] = uint.MaxValue;
        var target = new Buffer(fault == "type" ? "Binary" : "Flex", fault == "size" ? 16 : 8,
            fault is "held" or "peak" ? 101 : 100);
        target.Writing = i =>
        {
            if (i == 511 && fault == "last") token.Cancel();
            if (i != 64) return;
            if (fault == "during") token.Cancel();
            if (fault == "stale") owner.Access(s => s[0] = expected[0] = 77);
            if (fault == "throw") throw new IOException("copy");
            if (fault == "corrupt") target.Data[0] = 1;
        };
        if (fault == "before") token.Cancel();
        var budget = fault == "peak" ? Limit with { HeldBytes = 101 } : Limit;
        int created = 0;
        var result = owner.TryChange(owner.Version, budget, fault == "reserve" ? 101 : 100,
            _ => { created++; return target; }, expected, token.Token);
        Assert.StartsWith(reason, result.Reason);
        Assert.False(result.Changed);
        Assert.Equal(fault is "before" or "reserve" ? 0 : 1, created);
        Assert.Equal(created, target.Releases);
        Assert.Equal(0, original.Releases);
        owner.Access(s => { Assert.Same(original, s); Owner.Verify(s, expected); s[65] = 9; });
        Assert.Equal(9u, original[65]);
    }

    [Fact]
    public void RejectsActiveAccessOrOutdatedProposal()
    {
        using var owner = new Owner(new Buffer("Binary"));
        long version = owner.Version;
        Result Attempt() => owner.TryChange(version, Limit, 99, _ => throw new Exception(), new uint[512]);
        owner.Access(_ => Assert.Equal("Belegt", Attempt().Reason));
        Assert.Equal("Veraltet", Attempt().Reason);
        Assert.True(owner.TryChange(owner.Version, Limit, 99, _ => new Buffer("FullBool", 8, 99), new uint[512]).Changed);
    }

    [Fact]
    public void DetectsEqualCountAndLastCellCorruptionOutsideB01Queries()
    {
        using var store = new Buffer("Flex", 16);
        var expected = new uint[4096];
        expected[^1] = uint.MaxValue;
        store.Data[^1] = 1;
        Assert.Contains("(15,15,15)", Assert.Throws<InvalidDataException>(() => Owner.Verify(store, expected)).Message);
        using var owner = new Owner(new Buffer("FullUInt32"));
        owner.Access(s => { s[0] = 1; s[1] = uint.MaxValue; });
        Assert.Equal(new A5.Features("uint32", 8, 2, 6, "FullUInt32", "Read"), owner.Analyze());
    }
}
