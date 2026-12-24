using VoxelBench.D3;
using Xunit;
using System.Security.Cryptography;
using System.Text.Json;
using VoxelBench.Spatial;

namespace VoxelBench.Tests;

public sealed class D3Tests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ZeroRemoveClearAndResetRemainDistinct(int variant)
    {
        var store = new ChangeStore(32, 32, 16, (Layout)variant);
        var zero = new Change(ChangeKind.Set, 0);
        store.Put(31, zero);
        store.Put(32, new Change(ChangeKind.Clear, 0));
        Assert.Equal(zero, store.Get(31));
        Assert.Equal(ChangeKind.Clear, store.Get(32).Kind);
        Assert.Equal(2, store.Count);
        store.Put(31, new(ChangeKind.Remove, 0));
        Assert.Equal(ChangeKind.Remove, store.Get(31).Kind);
        Assert.Equal(2, store.Count);
        store.Put(31, default);
        store.Put(32, default);
        Assert.Equal(0, store.Count);
        Assert.Equal(0, store.ActiveBlocks);
        Assert.Equal(default, store.Get(31));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    public void ConversionPreservesStatesAndRange(int source, int destination)
    {
        var store = new ChangeStore(32, 32, 16, (Layout)source);
        store.Put(0, new(ChangeKind.Set, 0));
        store.Put(1, new(ChangeKind.Remove, 0));
        store.Put(33, new(ChangeKind.Clear, 0));
        store.Put(1023, new(ChangeKind.Set, 255));
        var copy = store.ConvertTo((Layout)destination);
        Assert.Equal(4, copy.Count);
        Assert.Equal(3, copy.CountRange(0, 0, 2, 2));
        for (int i = 0; i < store.Length; i++) Assert.Equal(store.Get(i), copy.Get(i));
    }

    [Fact]
    public void AdaptiveSwitchAndReturnPreserveChanges()
    {
        var store = new AdaptiveStore(32, 32, 16, 3, 1);
        store.Put(0, new(ChangeKind.Set, 0));
        store.Put(1, new(ChangeKind.Clear, 0));
        store.Put(2, new(ChangeKind.Remove, 0));
        Assert.Equal(Layout.Blocks, store.Layout);
        Assert.Equal(ChangeKind.Set, store.Get(0).Kind);
        store.Put(1, default);
        store.Put(2, default);
        Assert.Equal(Layout.Sparse, store.Layout);
        Assert.Equal(new Change(ChangeKind.Set, 0), store.Get(0));
        Assert.Equal(2, store.Switches);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void D1CompactFieldAndRange(int variant)
    {
        var store = new ChangeStore(512, 384, 16, (Layout)variant);
        var indices = Enumerable.Range(0, 48).Select(i => i % 8 + 512 * (i / 8)).ToArray();
        foreach (var i in indices) store.Put(i, new(ChangeKind.Set, 1));
        Assert.Equal(48, store.Count);
        Assert.Equal(24, store.CountRange(0, 0, 4, 6));
        foreach (var i in indices.Skip(24).Reverse()) store.Put(i, default);
        Assert.Equal(24, store.Count);
        foreach (var i in indices.Take(24).Reverse()) store.Put(i, default);
        Assert.Equal(0, store.Count);
        Assert.Equal(0, store.ActiveBlocks);
    }

    [Theory]
    [InlineData(0, 16)] [InlineData(1, 16)] [InlineData(2, 16)] [InlineData(3, 16)]
    [InlineData(0, 32)] [InlineData(1, 32)] [InlineData(2, 32)] [InlineData(3, 32)]
    [InlineData(0, 64)] [InlineData(1, 64)] [InlineData(2, 64)] [InlineData(3, 64)]
    public void D1FieldPhasesMatchPublishedHashes(int variant, int edge)
    {
        string root = FindRoot();
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "datasets/d1-1.1.json")));
        var field = fixture.RootElement.GetProperty("field");
        var series = field.GetProperty("series");
        foreach (string name in new[] { "compact", "scatter", "density" })
        {
            var scenario = series.GetProperty(name);
            int[] indices = name == "density"
                ? Enumerable.Range(0, 196608).Select(i => (1092 + 65537 * (long)i) % 196608).Select(i => (int)i).ToArray()
                : scenario.GetProperty("indices").EnumerateArray().Select(i => i.GetInt32()).ToArray();
            var fixedStore = variant < 3 ? new ChangeStore(512, 384, edge, (Layout)variant) : null;
            var adaptive = variant == 3 ? new AdaptiveStore(512, 384, edge, 4096, 2048) : null;
            void Put(int index, Change c) { if (fixedStore != null) fixedStore.Put(index, c); else adaptive!.Put(index, c); }
            Change Get(int index) => fixedStore?.Get(index) ?? adaptive!.Get(index);
            int previous = 0;
            foreach (var phase in scenario.GetProperty("phases").EnumerateArray())
            {
                int count = phase.GetProperty("n").GetInt32();
                for (int i = previous; i < count; i++) Put(indices[i], new(ChangeKind.Set, 1));
                for (int i = previous - 1; i >= count; i--) Put(indices[i], default);
                var bytes = new byte[196608];
                for (int i = 0; i < bytes.Length; i++)
                {
                    var value = Get(i);
                    Assert.True(value.Kind is ChangeKind.Set or ChangeKind.Missing);
                    bytes[i] = value.Kind == ChangeKind.Set ? value.Value : (byte)0;
                }
                Assert.Equal(phase.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
                Assert.Equal(count, fixedStore?.Count ?? adaptive!.Count);
                previous = count;
            }
        }
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "VoxelBench.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("VoxelBench.slnx");
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void D1OverlaySequenceMatchesPublishedRows(int layout)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(FindRoot(), "datasets/d1-1.1.json")));
        var rows = fixture.RootElement.GetProperty("overlay").GetProperty("steps");
        var world = new LayeredChanges(layout);
        foreach (var row in rows.EnumerateArray())
        {
            var cells = row.EnumerateArray().ToArray();
            string op = cells[1].GetString()!;
            Change change = op switch
            {
                "Remove" => new(ChangeKind.Remove, 0),
                "Clear" => new(ChangeKind.Clear, 0),
                "Reset" => default,
                _ when op.StartsWith("Set(") => new(ChangeKind.Set, byte.Parse(op.AsSpan(4, op.Length - 5))),
                _ => throw new InvalidDataException(op)
            };
            world.Apply(cells[0].GetString() == "U", 0, change);
            var actual = world.Resolve(0);
            Assert.Equal(cells[3].GetString() == "U", actual.top);
            Assert.Equal(cells[4].GetString() == "Clear" ? ChangeKind.Clear : ChangeKind.Set, actual.state.Kind);
            if (cells[5].ValueKind != JsonValueKind.Null) Assert.Equal(cells[5].GetByte(), actual.state.Value);
            Assert.Equal(cells[6].GetInt32(), world.Count);
            Assert.Equal(cells[7].GetInt32(), world.Revision);
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void D1SharedTemplateKeepsEightInstancesIsolated(int layout)
    {
        var placements = new InstanceChanges(layout);
        for (byte value = 8; value <= 17; value++)
        {
            placements.Put(3, 1, 0, 0, new(ChangeKind.Set, value));
            Assert.Equal(1, placements.Count(3));
            for (int i = 0; i < 8; i++)
                if (i != 3) Assert.Equal(default, placements.Get(i, 1, 0, 0));
        }
        Assert.Equal(-7, placements.WorldX(3, 1));
        placements.MirrorX(3);
        Assert.Equal(-6, placements.WorldX(3, 1));
        Assert.Equal(new Change(ChangeKind.Set, 17), placements.Get(3, 1, 0, 0));
        placements.Put(3, 1, 0, 0, default);
        Assert.Equal(0, placements.Count(3));
    }

    [Theory]
    [InlineData(0, -4, 20, 4)] [InlineData(1, -4, 20, 4)] [InlineData(2, -4, 20, 4)]
    [InlineData(3, -4, 20, 4)] [InlineData(3, -16, 20, 12)]
    [InlineData(0, -16, 20, 12)] [InlineData(1, -16, 20, 12)] [InlineData(2, -16, 20, 12)]
    public void D1SixtyFourAliasesShareOneEntry(int layout, int x, int y, int z)
    {
        var cell = new CoarseCellChanges(new(x, y, z), layout);
        var points = Enumerable.Range(0, 64).Select(i => new FineCell(x + i % 4, y + i / 4 % 4, z + i / 16)).ToArray();
        for (int i = 0; i < 64; i++)
        {
            cell.Put(points[i], new(ChangeKind.Set, 1));
            Assert.All(points, p => Assert.Equal(new Change(ChangeKind.Set, 1), cell.Get(p)));
            cell.Put(points[(i + 1) % 64], new(ChangeKind.Set, 2));
            Assert.All(points, p => Assert.Equal(new Change(ChangeKind.Set, 2), cell.Get(p)));
            Assert.Equal(1, cell.Count);
            cell.Put(points[i], default);
            Assert.All(points, p => Assert.Equal(default, cell.Get(p)));
            Assert.Equal(0, cell.Count);
        }
        Assert.Equal(default, cell.Get(new(x - 1, y, z)));
        Assert.Equal(default, cell.Get(new(x + 4, y, z)));
        Assert.Equal(default, cell.Get(new(x, y - 1, z)));
        Assert.Equal(default, cell.Get(new(x, y + 4, z)));
        Assert.Equal(default, cell.Get(new(x, y, z - 1)));
        Assert.Equal(default, cell.Get(new(x, y, z + 4)));
    }

    [Fact]
    public void MixedChangesAgreeWithIndependentArrayAcrossSwitches()
    {
        const int length = 32 * 32;
        var stores = Enumerable.Range(0, 4).Select(v => new StoreFacade(32, 32, 16, v, 80, 40)).ToArray();
        var reference = new Change[length];
        var random = new Random(1171);
        for (int step = 0; step < 5000; step++)
        {
            int address = random.Next(length);
            Change value = random.Next(5) switch
            {
                0 => default,
                1 => new(ChangeKind.Remove, 0),
                2 => new(ChangeKind.Clear, 0),
                3 => new(ChangeKind.Set, 0),
                _ => new(ChangeKind.Set, (byte)random.Next(256))
            };
            reference[address] = value;
            foreach (var store in stores) store.Put(address, value);
            if (step % 100 != 0 && step != 4999) continue;
            int expectedCount = reference.Count(c => c.Kind != ChangeKind.Missing);
            foreach (var store in stores)
            {
                Assert.Equal(expectedCount, store.Count);
                for (int i = 0; i < length; i++) Assert.Equal(reference[i], store.Get(i));
            }
        }
        for (int i = 0; i < length; i++) foreach (var store in stores) store.Put(i, default);
        Assert.All(stores, store => Assert.Equal(0, store.Count));
        Assert.Equal(2, stores[3].Switches);
    }

    [Fact]
    public void FieldProbeVerifiesFixtureWithoutRecordingTimings()
    {
        var fixture = Path.Combine(FindRoot(), "datasets/d1-1.1.json");
        var checkedRun = FieldProbe.Measure(fixture, 0, 1);
        Assert.Empty(checkedRun.Cases);
        Assert.Equal(0, checkedRun.Calibration.Allocated);
        Assert.Equal("5a559e70b32f78ef0b8965559672f4effdace8dbd1a236729d5d3e236f2ef804", checkedRun.FixtureSha256);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{}");
            Assert.Throws<InvalidDataException>(() => FieldProbe.Measure(path, 0, 1));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SingleRangeProbeRecordsExactlyOneRangePerInterval()
    {
        var fixture = Path.Combine(FindRoot(), "datasets/d1-1.1.json");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in new[] { typeof(FieldProbe).Assembly.Location, "d3-range-probe", fixture, "1", "1" })
            start.ArgumentList.Add(arg);
        using var child = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Probe did not start");
        var output = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        Assert.Equal(0, child.ExitCode);
        using var run = JsonDocument.Parse(output);
        var cases = run.RootElement.GetProperty("Cases");
        Assert.Equal(108, cases.GetArrayLength());
        foreach (var item in cases.EnumerateArray())
        {
            var sample = Assert.Single(item.GetProperty("Samples").EnumerateArray(),
                s => s.GetProperty("Operation").GetString() == "range64x64");
            Assert.Equal(1, sample.GetProperty("Batch").GetInt32());
        }
    }

    [Theory]
    [InlineData(0, 16)] [InlineData(1, 16)] [InlineData(2, 16)] [InlineData(3, 16)]
    [InlineData(0, 32)] [InlineData(1, 32)] [InlineData(2, 32)] [InlineData(3, 32)]
    [InlineData(0, 64)] [InlineData(1, 64)] [InlineData(2, 64)] [InlineData(3, 64)]
    public void FullDensityTraceEndsEmptyAndSwitchesOnlyForAdaptive(int variant, int edge)
    {
        int[] indices = Enumerable.Range(0, 196608).Select(i => (int)((1092 + 65537L * i) % 196608)).ToArray();
        int[] phases = [48, 12288, 98304, 196608, 98304, 12288, 48, 0];
        var result = FieldProbe.DensityTrace(edge, variant, indices, phases);
        Assert.Equal(0, result.Count);
        Assert.Equal(variant == 3 ? 2 : 0, result.Switches);
    }

    [Theory]
    [InlineData(0, false, -4, 20, 4)] [InlineData(1, false, -4, 20, 4)]
    [InlineData(2, false, -4, 20, 4)] [InlineData(3, false, -4, 20, 4)]
    [InlineData(0, true, -16, 20, 12)] [InlineData(1, true, -16, 20, 12)]
    [InlineData(2, true, -16, 20, 12)] [InlineData(3, true, -16, 20, 12)]
    public void D1RotatedPlacementCanonicalizesAll64(int variant, bool rotated, int x, int y, int z)
    {
        var placement = new RotatedPlacement(variant, rotated);
        var points = Enumerable.Range(0, 64).Select(i => new FineCell(x + i % 4, y + i / 4 % 4, z + i / 16)).ToArray();
        int expectedKey = 3 + 4 * (5 + 6);
        foreach (var point in points)
        {
            Assert.True(placement.TryAddress(point, out int key));
            Assert.Equal(expectedKey, key);
        }
        for (int i = 0; i < 64; i++)
        {
            placement.Put(points[i], new(ChangeKind.Set, 1));
            Assert.All(points, p => Assert.Equal(new Change(ChangeKind.Set, 1), placement.Get(p)));
            placement.Put(points[(i + 1) % 64], new(ChangeKind.Set, 2));
            Assert.All(points, p => Assert.Equal(new Change(ChangeKind.Set, 2), placement.Get(p)));
            Assert.Equal(1, placement.Count);
            placement.Put(points[i], default);
            Assert.All(points, p => Assert.Equal(default, placement.Get(p)));
            Assert.Equal(0, placement.Count);
        }
        Assert.Equal(192, placement.Revision);
        if (rotated)
        {
            Assert.True(placement.TryAddress(new(-12, 20, 12), out int neighbor));
            Assert.NotEqual(expectedKey, neighbor);
        }
        else Assert.False(placement.TryAddress(new(0, 23, 7), out _));
        Assert.Throws<OverflowException>(() => placement.TryAddress(new(long.MaxValue, 0, 0), out _));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void InvalidWritesKeepExistingData(int variant)
    {
        var store = new ChangeStore(32, 32, 16, (Layout)variant);
        store.Put(0, new(ChangeKind.Set, 0));
        Assert.Throws<ArgumentException>(() => store.Put(1, new(ChangeKind.Remove, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Put(-1, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Put(1024, default));
        Assert.Equal(1, store.Count);
        Assert.Equal(new Change(ChangeKind.Set, 0), store.Get(0));
        Assert.Equal(default, store.Get(1));
    }

    [Theory]
    [InlineData(16, 768)] [InlineData(32, 192)] [InlineData(64, 48)]
    public void FullLayoutAllocatesEveryChunk(int edge, int expected)
    {
        var store = new ChangeStore(512, 384, edge, Layout.Full);
        Assert.Equal(expected, store.FullBlocks);
        Assert.Equal((long)expected * edge * edge * edge, store.FullCapacity);
        store.Put(edge - 1, new(ChangeKind.Set, 1));
        store.Put(edge, new(ChangeKind.Set, 2));
        Assert.Equal(new Change(ChangeKind.Set, 1), store.Get(edge - 1));
        Assert.Equal(new Change(ChangeKind.Set, 2), store.Get(edge));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void InstanceTraceEndsWithoutDeltas(int variant)
    {
        var result = FieldProbe.InstanceTrace(variant);
        for (int instance = 0; instance < 8; instance++) Assert.Equal(0, result.Count(instance));
        Assert.Equal(-6, result.WorldX(3, 1));
    }

    [Theory]
    [InlineData(0, 16)] [InlineData(1, 16)] [InlineData(2, 16)] [InlineData(3, 16)]
    [InlineData(0, 32)] [InlineData(1, 32)] [InlineData(2, 32)] [InlineData(3, 32)]
    [InlineData(0, 64)] [InlineData(1, 64)] [InlineData(2, 64)] [InlineData(3, 64)]
    public void VolumeChangesPreserveThreeDimensionalTrace(int variant, int edge)
    {
        var store = new VolumeFacade(edge, variant);
        var expected = new Change[VolumeStore.Length];
        int[] positions = Enumerable.Range(0, 5000).Select(i => (int)((1139 + 8191L * i) % VolumeStore.Length)).ToArray();
        for (int i = 0; i < positions.Length; i++)
        {
            var change = (i % 4) switch { 0 => new Change(ChangeKind.Set, 0), 1 => new Change(ChangeKind.Clear, 0),
                2 => new Change(ChangeKind.Remove, 0), _ => new Change(ChangeKind.Set, 7) };
            expected[positions[i]] = change;
            store.Put(positions[i], change);
        }
        Assert.Equal(5000, store.Count);
        for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], store.Get(i));
        foreach (var position in positions.Reverse()) store.Put(position, default);
        Assert.Equal(0, store.Count);
        Assert.Equal(variant == 3 ? 2 : 0, store.Switches);
    }

    [Theory]
    [InlineData(0, 16, false)] [InlineData(1, 16, false)] [InlineData(2, 16, false)] [InlineData(3, 16, false)]
    [InlineData(0, 32, false)] [InlineData(1, 32, false)] [InlineData(2, 32, false)] [InlineData(3, 32, false)]
    [InlineData(0, 64, false)] [InlineData(1, 64, false)] [InlineData(2, 64, false)] [InlineData(3, 64, false)]
    [InlineData(0, 16, true)] [InlineData(1, 16, true)] [InlineData(2, 16, true)] [InlineData(3, 16, true)]
    [InlineData(0, 32, true)] [InlineData(1, 32, true)] [InlineData(2, 32, true)] [InlineData(3, 32, true)]
    [InlineData(0, 64, true)] [InlineData(1, 64, true)] [InlineData(2, 64, true)] [InlineData(3, 64, true)]
    public void VolumeTraceIsDeterministicAndEndsEmpty(int variant, int edge, bool scattered)
    {
        int[] points = FieldProbe.VolumePositions(scattered);
        Assert.Equal(48, points.Distinct().Count());
        Assert.All(points, point => Assert.InRange(point, 0, VolumeStore.Length - 1));
        var result = FieldProbe.VolumeTrace(edge, variant, points);
        Assert.Equal(0, result.Count);
        Assert.Equal(0, result.Switches);
    }
}
