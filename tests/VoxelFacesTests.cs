using VoxelBench.Spatial;
using Xunit;

namespace VoxelBench.Tests;

public sealed class VoxelFacesTests
{
    private static readonly int[] Steps = [1, 2, 4, 8];
    private static readonly VisibleVoxel Solid = new(Surface.Terrain, 7, false);
    private static readonly VisibleVoxel Air = new(Surface.Empty, 0, false);

    public static IEnumerable<object[]> Cases =>
        from a in Steps from b in Steps from face in Enum.GetValues<Face>()
        select new object[] { a, b, (int)face };

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesFineRasterInBothDirections(int a, int b, int direction)
    {
        var face = (Face)direction;
        var back = (Face)(direction ^ 1);
        int axis = direction / 2, sign = direction % 2 == 0 ? -1 : 1;
        // Outside, inside and on both sides of zero. Include off-centre
        // subfaces of the coarser target and several one-cell target chunks.
        foreach (int plane in new[] { -16, 0, 16, -8, 8 })
        foreach (int span in new[] { 16, b })
        {
            var left = new SpatialGrid(16, 16, 16, a);
            var right = new SpatialGrid(span, span, span, b);
            int start = sign > 0 ? plane - a : plane;
            var source = left.Locate(Point(start, -a, -8), 3);
            var contacts = VoxelFaces.Query(source, face, right, Sample, 9);
            int count = Math.Max(1, a / b);
            Assert.Equal(count * count, contacts.Length);
            Assert.Equal(contacts.Length, contacts.Select(p => p.Neighbour).Distinct().Count());
            Assert.Equal(1m, contacts.Sum(p => p.Fraction));
            Assert.Equal(a * a * 0.25m, contacts.Sum(p => p.AreaM2));

            // Independently enumerate the plane at half-metre resolution.
            var expected = new HashSet<FaceSquare>();
            for (int u = -a; u < 0; u++)
            for (int v = -8; v < -8 + a; v++)
            {
                var inside = Point(sign > 0 ? plane - 1 : plane, u, v);
                var outside = Point(sign > 0 ? plane : plane - 1, u, v);
                expected.Add(new(inside, outside, Sample(inside), Sample(outside)));
            }
            Assert.True(CoversOnce(contacts, expected));
            foreach (var patch in contacts)
            {
                Assert.Equal(source, patch.Source);
                Assert.Equal(face, patch.Direction);
                Assert.Equal(9, patch.Neighbour.Layer);
                Assert.Equal(Contact.Face, VoxelFaces.Classify(source, patch.Neighbour));
                foreach (var s in patch.Squares)
                {
                    static long Floor(long n, int scale) => (long)Math.Floor((decimal)n / scale);
                    var (x, y, z) = s.Outside;
                    Assert.Equal(new FineCell(Floor(x, b) * b, Floor(y, b) * b, Floor(z, b) * b), patch.Neighbour.Origin);
                    Assert.Equal(new ChunkIndex(Floor(x, span), Floor(y, span), Floor(z, span)), patch.Neighbour.Chunk);
                }

                var reverse = VoxelFaces.Query(patch.Neighbour, back, left, Sample, 3)
                    .Single(p => p.Neighbour == source);
                Assert.Equal(patch.AreaM2, reverse.AreaM2);
                Assert.Equal(patch.AreaM2 / (b * b * 0.25m), reverse.Fraction);
                Assert.Equal(patch.Squares.Select(s => new FaceSquare(s.Outside, s.Inside, s.Neighbour, s.Source)),
                    reverse.Squares);
            }
        }

        FineCell Point(long normal, long u, long v)
        {
            long[] xyz = new long[3];
            xyz[axis] = normal;
            xyz[axis == 0 ? 1 : 0] = u;
            xyz[axis == 2 ? 1 : 2] = v;
            return new(xyz[0], xyz[1], xyz[2]);
        }

        static VisibleVoxel? Sample(FineCell p) => (p.X + p.Y + p.Z) % 2 == 0 ? Solid : Air;
    }

    private static bool CoversOnce(FacePatch[] patches, HashSet<FaceSquare> reference)
    {
        var remaining = new HashSet<FaceSquare>(reference);
        return patches.SelectMany(p => p.Squares).All(remaining.Remove) && remaining.Count == 0;
    }

    [Fact]
    public void PartialMissingChunkKeepsKnownNeighboursAndRefreshesOnlyOneQuarter()
    {
        var source = new SpatialGrid(8, 8, 8, 8).Locate(default);
        var target = new SpatialGrid(4, 4, 4);
        var world = new VoxelOverlay();
        var rules = new OverlayRules(new Dictionary<ushort, byte>());
        var missing = new FineCell(-4, 4, 4);
        for (int y = 0; y < 8; y += 4)
        for (int z = 0; z < 8; z += 4)
        {
            var a = new FineCell(0, y, z);
            world.AddRegion(a);
            world.SetTerrain(a, 7);
            var b = new FineCell(-4, y, z);
            if (b == missing) continue;
            world.AddRegion(b);
            world.SetTerrain(b, 9);
        }
        VisibleVoxel? Read(FineCell p) => world.ReadIfLoaded(p, rules);
        FacePatch[] Build() => VoxelFaces.Query(source, Face.MinusX, target, Read);
        var before = Build();
        Assert.Equal(16, before.Count(p => p.Squares.Single().State == Exposure.Unknown));
        Assert.Equal(48, before.Count(p => p.Squares.Single().State == Exposure.Covered));
        world.AddRegion(missing);
        var change = ChangedRegion.Chunk(target, missing);
        var after = before.Select(p => VoxelFaces.Refresh(p, change, Read)).ToArray();
        Assert.Equal(48, before.Zip(after).Count(pair => ReferenceEquals(pair.First, pair.Second)));
        Assert.Equal(16, after.Count(p => p.Squares.Single().State == Exposure.SourceOnly));
        Assert.Equal(Build().SelectMany(p => p.Squares), after.SelectMany(p => p.Squares));
    }

    [Fact]
    public void EqualTotalDoesNotHideMissingAndRepeatedSquares()
    {
        var grid = new SpatialGrid(4, 4, 4, 4);
        var fine = new SpatialGrid(2, 2, 2);
        var parts = VoxelFaces.Query(grid.Locate(default), Face.PlusZ, fine, _ => Solid);
        Assert.Equal(4, parts.Select(p => p.Neighbour.Chunk).Distinct().Count());
        var reference = parts.SelectMany(p => p.Squares).ToHashSet();
        Assert.Equal(16, reference.Count);
        parts[0] = parts[1];
        Assert.Equal(4m, parts.Sum(p => p.AreaM2));
        Assert.False(CoversOnce(parts, reference));
    }

    [Fact]
    public void DistinguishesEdgeCornerGapAndMisalignment()
    {
        var coarse = new SpatialGrid(4, 4, 4, 4);
        var fine = new SpatialGrid(4, 4, 4);
        var a = coarse.Locate(new(-4, -4, -4));
        Assert.Equal(Contact.Edge, VoxelFaces.Classify(a, fine.Locate(new(0, 0, -1))));
        Assert.Equal(Contact.Corner, VoxelFaces.Classify(a, fine.Locate(default)));
        Assert.Equal(Contact.None, VoxelFaces.Classify(a, fine.Locate(new(1, -1, -1))));
        Assert.Equal(Contact.Overlap, VoxelFaces.Classify(a, fine.Locate(new(-1, -1, -1))));
        Assert.Throws<ArgumentException>(() => VoxelFaces.Query(fine.Locate(default), Face.PlusX, coarse, _ => Solid));
        Assert.Throws<OverflowException>(() => VoxelFaces.Query(fine.Locate(new(long.MinValue, 0, 0)), Face.MinusX, fine, _ => Solid));
        Assert.Throws<OverflowException>(() => VoxelFaces.Query(coarse.Locate(new(0, long.MaxValue, 0)), Face.PlusY, fine, _ => Solid));
    }

    [Fact]
    public void M4PartialCoverAndLocalRefreshMatchRebuildOnAllSixSides()
    {
        var world = new VoxelOverlay();
        var rules = new OverlayRules(new Dictionary<ushort, byte> { [513] = 23 });
        var grid = new SpatialGrid(4, 4, 4, 4);
        var centre = grid.Locate(default);
        world.AddRegion(default);
        world.SetTerrain(default, 7);
        var neighbour = new FineCell(4, 0, 0);
        var cut = new FineCell(4, 1, 2);
        var fine = new SpatialGrid(4, 4, 4);
        var one = ChangedRegion.Cell(fine.Locate(cut));
        bool loaded = true;
        VisibleVoxel? Read(FineCell p) => !loaded && p.X >= 4 ? null : world.ReadIfLoaded(p, rules);
        FacePatch[] Build() => Enum.GetValues<Face>()
            .Select(f => VoxelFaces.Query(centre, f, grid, Read).Single()).ToArray();

        var current = Build();
        Assert.All(current.SelectMany(p => p.Squares), s => Assert.Equal(Exposure.Unknown, s.State));
        world.AddRegion(neighbour);
        world.SetTerrain(neighbour, 9);
        var chunk = ChangedRegion.Chunk(grid, neighbour);
        Update(chunk, 16, Exposure.Covered, 16);
        world.SetBuilding(cut, 513);
        world.SetCut(cut, true);
        Update(one, 1, Exposure.SourceOnly, 1);
        rules = rules with { BuildingRank = 30 };
        Update(one, 1, Exposure.Covered, 16);
        Assert.Contains(current[(int)Face.PlusX].Squares, s => s.Neighbour?.Material == 23);
        world.SetTerrain(default, 0);
        Update(ChangedRegion.Cell(centre), 96, Exposure.NeighbourOnly, 16);
        world.SetTerrain(neighbour, 0);
        Update(chunk, 16, Exposure.Empty, 15);
        loaded = false;
        Update(chunk, 16, Exposure.Unknown, 16);
        loaded = true;
        Update(chunk, 16, Exposure.Empty, 15);

        void Update(ChangedRegion region, int affected, Exposure state, int count)
        {
            int reads = 0;
            VisibleVoxel? Counted(FineCell p) { reads++; return Read(p); }
            var next = current.Select(p => VoxelFaces.Refresh(p, region, Counted)).ToArray();
            Assert.Equal(2 * affected, reads);
            var baseline = Build();
            for (int i = 0; i < next.Length; i++)
            {
                Assert.Equal(baseline[i].Squares, next[i].Squares);
                if (affected < 96 && i != (int)Face.PlusX) Assert.Same(current[i], next[i]);
            }
            Assert.Equal(count, next[(int)Face.PlusX].Squares.Count(s => s.State == state));
            current = next;
        }
    }

    [Fact]
    public void ExportsSeparateRunsAndRejectsChangedReplay()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string Export() => Path.Combine(Path.GetDirectoryName(Archive.Seam(root.FullName))!, "seam.json");
            var first = Export();
            var second = Export();
            Assert.NotEqual(first, second);
            Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
            Assert.Contains("| Aushöhlung | 3.75 | 0.25 | 0.00 |", M5Seam.Verify(first));
            File.WriteAllText(second, File.ReadAllText(second).Replace("3.75", "3.50"));
            Assert.Throws<InvalidDataException>(() => M5Seam.Verify(second));
        }
        finally { root.Delete(true); }
    }
}
