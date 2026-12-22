namespace VoxelBench.Spatial;

internal enum Face { MinusX, PlusX, MinusY, PlusY, MinusZ, PlusZ }
internal enum Contact { None, Corner, Edge, Face, Overlap }
internal enum Exposure { Unknown, Empty, Covered, SourceOnly, NeighbourOnly }

// A fine square is identified by the two half-metre cells straddling its plane.
internal readonly record struct FaceSquare(FineCell Inside, FineCell Outside,
    VisibleVoxel? Source, VisibleVoxel? Neighbour)
{
    internal Exposure State => (Source?.Occupied, Neighbour?.Occupied) switch
    {
        (null, _) or (_, null) => Exposure.Unknown,
        (true, true) => Exposure.Covered,
        (true, false) => Exposure.SourceOnly,
        (false, true) => Exposure.NeighbourOnly,
        _ => Exposure.Empty
    };
}

internal sealed record FacePatch(CellAddress Source, CellAddress Neighbour, Face Direction,
    IReadOnlyList<FaceSquare> Squares)
{
    internal decimal AreaM2 => Squares.Count * 0.25m;
    internal decimal Fraction => (decimal)Squares.Count / (Source.Grid.Step * Source.Grid.Step);
}

// A change covers either a single write or an entire chunk being loaded/unloaded.
internal readonly record struct ChangedRegion(FineCell Origin, long X, long Y, long Z)
{
    internal static ChangedRegion Cell(CellAddress cell)
    {
        int step = cell.Grid.Step;
        return new(cell.Origin, step, step, step);
    }

    internal static ChangedRegion Chunk(SpatialGrid grid, FineCell start)
        => new(grid.ChunkStart(start, 0).Origin, grid.SpanX, grid.SpanY, grid.SpanZ);

    internal bool Contains(FineCell p) =>
        p.X >= Origin.X && (Int128)p.X - Origin.X < X &&
        p.Y >= Origin.Y && (Int128)p.Y - Origin.Y < Y &&
        p.Z >= Origin.Z && (Int128)p.Z - Origin.Z < Z;
}

internal static class VoxelFaces
{
    internal static Contact Classify(CellAddress a, CellAddress b)
    {
        int touching = 0;
        bool Meets(long left, long right)
        {
            Int128 delta = (Int128)right - left;
            if (delta == a.Grid.Step || delta == -b.Grid.Step) touching++;
            return delta <= a.Grid.Step && delta >= -b.Grid.Step;
        }

        if (!Meets(a.Origin.X, b.Origin.X) || !Meets(a.Origin.Y, b.Origin.Y) ||
            !Meets(a.Origin.Z, b.Origin.Z)) return Contact.None;
        return touching switch { 1 => Contact.Face, 2 => Contact.Edge, 3 => Contact.Corner, _ => Contact.Overlap };
    }

    // M1 grids share an origin and power-of-two steps. Each intersection is
    // therefore a square of the smaller step, even across several target chunks.
    internal static FacePatch[] Query(CellAddress source, Face direction, SpatialGrid target,
        Func<FineCell, VisibleVoxel?> read, int targetLayer = 0)
    {
        int size = source.Grid.Step;
        int width = Math.Min(size, target.Step);
        int sign = direction is Face.PlusX or Face.PlusY or Face.PlusZ ? 1 : -1;
        int inner = sign > 0 ? size - 1 : 0;
        var (x, y, z) = source.Origin;
        FineCell Point(int normal, int u, int v)
        {
            checked
            {
                return direction switch
                {
                    Face.MinusX or Face.PlusX => new(x + normal, y + u, z + v),
                    Face.MinusY or Face.PlusY => new(x + u, y + normal, z + v),
                    Face.MinusZ or Face.PlusZ => new(x + u, y + v, z + normal),
                    _ => throw new ArgumentOutOfRangeException(nameof(direction))
                };
            }
        }

        var patches = new FacePatch[size * size / (width * width)];
        int index = 0;
        for (int v = 0; v < size; v += width)
        for (int u = 0; u < size; u += width)
        {
            var neighbour = target.Locate(Point(inner + sign, u, v), targetLayer);
            if (Classify(source, neighbour) != Contact.Face)
                throw new ArgumentException("Target cell crosses the requested face.", nameof(target));

            var squares = new FaceSquare[width * width];
            for (int j = 0; j < width; j++)
            for (int i = 0; i < width; i++)
            {
                var a = Point(inner, u + i, v + j);
                var b = Point(inner + sign, u + i, v + j);
                squares[j * width + i] = new(a, b, read(a), read(b));
            }
            patches[index++] = new(source, neighbour, direction, squares);
        }
        return patches;
    }

    // Fixed geometry only. Checking both endpoints covers edits on either side
    // including the opposite face in the next chunk. Unaffected patches are shared.
    internal static FacePatch Refresh(FacePatch patch, ChangedRegion change, Func<FineCell, VisibleVoxel?> read)
    {
        FaceSquare[]? updated = null;
        for (int i = 0; i < patch.Squares.Count; i++)
        {
            var square = patch.Squares[i];
            if (!change.Contains(square.Inside) && !change.Contains(square.Outside)) continue;
            updated ??= patch.Squares.ToArray();
            updated[i] = square with { Source = read(square.Inside), Neighbour = read(square.Outside) };
        }
        return updated == null ? patch : patch with { Squares = updated };
    }
}
