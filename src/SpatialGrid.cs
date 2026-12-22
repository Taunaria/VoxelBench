namespace VoxelBench.Spatial;

// M1 laboratory coordinates. All grids and layers share the origin (0, 0, 0).
internal readonly record struct WorldPosition(decimal X, decimal Y, decimal Z)
{
    internal FineCell ToFine() => new(Index(X), Index(Y), Index(Z));

    private static long Index(decimal metres)
    {
        const decimal limit = 4611686018427387904m; // 2^62 metres
        if (metres < -limit || metres >= limit)
            throw new OverflowException("World position exceeds the signed 64-bit half-metre grid.");

        // Doubling a high-precision decimal first can round up across a boundary.
        decimal whole = decimal.Floor(metres);
        return checked((long)whole * 2 + (metres >= whole + 0.5m ? 1 : 0));
    }
}

internal readonly record struct FineCell(long X, long Y, long Z)
{
    internal WorldPosition WorldOrigin => new(X / 2m, Y / 2m, Z / 2m);
}

internal readonly record struct ChunkIndex(long X, long Y, long Z);
internal readonly record struct LocalCell(long X, long Y, long Z);

/// <summary>Chunk spans and cell step are counts of half-metre units.</summary>
internal sealed record SpatialGrid
{
    internal long SpanX { get; }
    internal long SpanY { get; }
    internal long SpanZ { get; }
    internal int Step { get; }

    internal SpatialGrid(long spanX, long spanY, long spanZ, int step = 1)
    {
        if (step is not (1 or 2 or 4 or 8))
            throw new ArgumentOutOfRangeException(nameof(step), "Supported steps are 1, 2, 4 and 8.");
        if (spanX <= 0 || spanY <= 0 || spanZ <= 0 ||
            spanX % step != 0 || spanY % step != 0 || spanZ % step != 0)
            throw new ArgumentException("Every chunk span must be a positive multiple of the cell step.");
        (SpanX, SpanY, SpanZ, Step) = (spanX, spanY, spanZ, step);
    }

    // A fixed cell count can cover different physical spans as the resolution changes.
    internal static SpatialGrid FromCellCounts(long x, long y, long z, int step)
        => new(checked(x * step), checked(y * step), checked(z * step), step);

    internal CellAddress Locate(FineCell point, int layer = 0)
    {
        var (cx, x) = Split(point.X, SpanX);
        var (cy, y) = Split(point.Y, SpanY);
        var (cz, z) = Split(point.Z, SpanZ);
        return new(this, layer, new(cx, cy, cz), new(x, y, z));
    }

    internal CellAddress ChunkStart(FineCell origin, int layer)
    {
        var address = Locate(origin, layer);
        if (address.Local != default || address.Origin != origin)
            throw new ArgumentException("Expected an aligned chunk origin.", nameof(origin));

        // The entire chunk, including its last half-metre position, must be addressable.
        checked
        {
            _ = origin.X + (SpanX - 1);
            _ = origin.Y + (SpanY - 1);
            _ = origin.Z + (SpanZ - 1);
        }
        return address;
    }

    private (long Chunk, long Local) Split(long value, long span)
    {
        // LandscapeGridChunk's floor division, extended to all three axes.
        long chunk = Math.DivRem(value, span, out long remainder);
        if (remainder < 0)
        {
            --chunk;
            remainder += span;
        }
        return (chunk, remainder / Step);
    }
}

/// <summary>Value key for one cell. The inverse always returns the cell's minimum corner.</summary>
internal sealed record CellAddress
{
    internal SpatialGrid Grid { get; }
    internal int Layer { get; }
    internal ChunkIndex Chunk { get; }
    internal LocalCell Local { get; }
    internal FineCell Origin { get; }

    internal CellAddress(SpatialGrid grid, int layer, ChunkIndex chunk, LocalCell local)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        (Grid, Layer, Chunk, Local) = (grid, layer, chunk, local);
        Origin = new(Join(chunk.X, local.X, grid.SpanX),
                     Join(chunk.Y, local.Y, grid.SpanY),
                     Join(chunk.Z, local.Z, grid.SpanZ));
    }

    private long Join(long chunk, long local, long span)
    {
        if (local < 0 || local >= span / Grid.Step)
            throw new ArgumentOutOfRangeException(nameof(local));
        // At long.MinValue the chunk start alone may lie outside Int64.
        return checked((long)((Int128)chunk * span + local * Grid.Step));
    }
}
