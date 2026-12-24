using System.Numerics;
using System.Runtime.CompilerServices;

namespace VoxelBench.D3;

// Same square blocks as Layout.Blocks, with direct directory slots for the adaptive hot path.
internal sealed class AdaptiveBlocks
{
    private sealed class Block(int size)
    {
        internal readonly Change[] Cells = new Change[size];
        internal int Used;
    }

    private readonly Block?[] directory;
    private readonly int width, height, edge, across, length, widthShift, edgeShift;
    internal int Count { get; private set; }

    private AdaptiveBlocks(int width, int height, int edge)
    {
        this.width = width;
        this.height = height;
        this.edge = edge;
        length = checked(width * height);
        across = width / edge;
        directory = new Block[length / (edge * edge)];
        widthShift = BitOperations.IsPow2(width) ? BitOperations.Log2((uint)width) : -1;
        edgeShift = BitOperations.IsPow2(edge) ? BitOperations.Log2((uint)edge) : -1;
    }

    // Only at a promotion checkpoint. Bound even the directory before allocating it.
    // 20 B per int->Change entry including bucket, 2 B per cell plus estimated
    // object/array overhead. These are policy estimates, never reported heap data.
    internal static AdaptiveBlocks? TryCreate(ChangeStore source, int width, int height, int edge, bool considerFootprint)
    {
        long capacity = source.SparseCapacity;
        long budget = 20L * capacity;
        // Near a resize, accept a bounded premium instead of first allocating
        // a larger dictionary that would immediately be discarded.
        if (source.Count == capacity) budget += budget / 4;
        long estimate = 96L + (long)IntPtr.Size * (source.Length / (edge * edge));
        if (considerFootprint && estimate > budget) return null;
        var target = new AdaptiveBlocks(width, height, edge);
        long perBlock = 56L + 2L * edge * edge;
        if (considerFootprint && estimate + perBlock * target.directory.Length > budget)
        {
            // A rejected attempt allocates no cell arrays, even for scattered edits.
            Span<byte> seen = target.directory.Length <= 1024
                ? stackalloc byte[target.directory.Length] : new byte[target.directory.Length];
            seen.Clear();
            foreach (var entry in source.SparseEntries)
            {
                int key = target.Locate(entry.Key).Key;
                if (seen[key] != 0) continue;
                seen[key] = 1;
                estimate += perBlock;
                if (estimate > budget) return null;
            }
        }
        foreach (var (index, change) in source.SparseEntries)
        {
            var (key, offset) = target.Locate(index);
            var block = target.directory[key] ??= new Block(edge * edge);
            block.Cells[offset] = change;
            block.Used++;
        }
        target.Count = source.Count;
        return target;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (int Key, int Offset) Locate(int index)
    {
        if ((uint)index >= (uint)length) throw new ArgumentOutOfRangeException(nameof(index));
        if (widthShift >= 0 && edgeShift >= 0)
        {
            int col = index & (width - 1), row = index >> widthShift;
            int mask = edge - 1;
            return ((col >> edgeShift) + (row >> edgeShift) * across,
                    (col & mask) + ((row & mask) << edgeShift));
        }
        int x = index % width, y = index / width;
        return (x / edge + y / edge * across, x % edge + y % edge * edge);
    }

    internal Change Get(int index)
    {
        var (key, offset) = Locate(index);
        return directory[key]?.Cells[offset] ?? default;
    }

    internal void Put(int index, Change change)
    {
        if (!Enum.IsDefined(change.Kind) || (change.Kind != ChangeKind.Set && change.Value != 0))
            throw new ArgumentException("Invalid change", nameof(change));
        var (key, offset) = Locate(index);
        var block = directory[key];
        if (block == null)
        {
            if (change.Kind == ChangeKind.Missing) return;
            block = directory[key] = new Block(edge * edge);
        }
        ref Change cell = ref block.Cells[offset];
        int delta = (change.Kind == ChangeKind.Missing ? 0 : 1) - (cell.Kind == ChangeKind.Missing ? 0 : 1);
        cell = change;
        Count += delta;
        block.Used += delta;
        if (block.Used == 0) directory[key] = null;
    }

    internal int CountRange(int x, int y, int w, int h)
    {
        if (x < 0 || y < 0 || w < 0 || h < 0 || x > width - w || y > height - h)
            throw new ArgumentOutOfRangeException(nameof(x));
        int count = 0;
        for (int row = y; row < y + h; row++)
        for (int col = x; col < x + w; col++)
            if (Get(row * width + col).Kind != ChangeKind.Missing) count++;
        return count;
    }

    internal ChangeStore CopyTo(Layout layout)
    {
        var copy = new ChangeStore(width, height, edge, layout);
        if (layout == Layout.Sparse) copy.ReserveSparse(Count);
        for (int key = 0; key < directory.Length; key++)
        {
            if (directory[key] is not { } block) continue;
            int origin = key % across * edge + key / across * edge * width;
            int remaining = block.Used;
            for (int i = 0; remaining > 0; i++)
            {
                Change value = block.Cells[i];
                if (value.Kind == ChangeKind.Missing) continue;
                copy.Put(origin + i % edge + i / edge * width, value);
                remaining--;
            }
        }
        return copy;
    }
}
