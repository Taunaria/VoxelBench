namespace VoxelBench.D3;

// Experimental delta states. Missing means the value is inherited from the base.
internal enum ChangeKind : byte { Missing, Set, Remove, Clear }
internal readonly record struct Change(ChangeKind Kind, byte Value);
internal enum Layout { Sparse, Blocks, Full }

internal sealed class ChangeStore
{
    private sealed class Block(int size)
    {
        internal readonly Change[] Cells = new Change[size];
        internal int Used;
    }

    private readonly int width, height, edge;
    private readonly Dictionary<int, Change>? sparse;
    private readonly Dictionary<int, Block>? blocks;
    private readonly Change[][]? full;
    internal IEnumerable<KeyValuePair<int, Change>> SparseEntries =>
        sparse ?? throw new InvalidOperationException("Sparse source required");
    internal int SparseCapacity => sparse!.EnsureCapacity(0);
    internal void ReserveSparse(int count) => sparse!.EnsureCapacity(count);
    internal int Count { get; private set; }
    internal int ActiveBlocks => blocks?.Count ?? 0;
    internal int FullBlocks => full?.Length ?? 0;
    internal long FullCapacity => full == null ? 0 : (long)full.Length * edge * edge * edge;
    internal int Length => checked(width * height);

    internal ChangeStore(int width, int height, int edge, Layout layout)
    {
        if (width <= 0 || height <= 0 || edge <= 0 || width % edge != 0 || height % edge != 0)
            throw new ArgumentOutOfRangeException(nameof(edge));
        _ = checked(width * height);
        this.width = width;
        this.height = height;
        this.edge = edge;
        switch (layout)
        {
            case Layout.Sparse: sparse = new(); break;
            case Layout.Blocks: blocks = new(); break;
            case Layout.Full:
                full = new Change[checked(width / edge * (height / edge))][];
                for (int i = 0; i < full.Length; i++) full[i] = new Change[checked(edge * edge * edge)];
                break;
            default: throw new ArgumentOutOfRangeException(nameof(layout));
        }
    }

    private (int key, int offset) Locate(int index)
    {
        if ((uint)index >= (uint)(width * height)) throw new ArgumentOutOfRangeException(nameof(index));
        int x = index % width, y = index / width;
        return (x / edge + y / edge * (width / edge), x % edge + y % edge * edge);
    }

    internal Change Get(int index)
    {
        var (key, offset) = Locate(index);
        if (sparse != null) return sparse.GetValueOrDefault(index);
        if (full != null) return full[key][offset % edge + offset / edge * edge * edge];
        return blocks!.TryGetValue(key, out var block) ? block.Cells[offset] : default;
    }

    internal ChangeStore ConvertTo(Layout layout)
    {
        var target = new ChangeStore(width, height, edge, layout);
        for (int i = 0; i < Length; i++)
        {
            var value = Get(i);
            if (value.Kind != ChangeKind.Missing) target.Put(i, value);
        }
        return target;
    }

    internal int CountRange(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width < 0 || height < 0 || x > this.width - width || y > this.height - height)
            throw new ArgumentOutOfRangeException(nameof(x));
        int count = 0;
        for (int row = y; row < y + height; row++)
        for (int col = x; col < x + width; col++)
            if (Get(row * this.width + col).Kind != ChangeKind.Missing) count++;
        return count;
    }

    internal void Put(int index, Change change)
    {
        if (!Enum.IsDefined(change.Kind) || (change.Kind != ChangeKind.Set && change.Value != 0))
            throw new ArgumentException("Invalid change", nameof(change));
        var (key, offset) = Locate(index);
        var previous = Get(index);
        if (previous.Kind == ChangeKind.Missing && change.Kind != ChangeKind.Missing) Count++;
        if (previous.Kind != ChangeKind.Missing && change.Kind == ChangeKind.Missing) Count--;
        if (sparse != null)
        {
            if (change.Kind == ChangeKind.Missing) sparse.Remove(index);
            else sparse[index] = change;
        }
        else if (full != null) full[key][offset % edge + offset / edge * edge * edge] = change;
        else
        {
            if (!blocks!.TryGetValue(key, out var block))
            {
                if (change.Kind == ChangeKind.Missing) return;
                blocks.Add(key, block = new Block(checked(edge * edge)));
            }
            if (previous.Kind == ChangeKind.Missing && change.Kind != ChangeKind.Missing) block.Used++;
            if (previous.Kind != ChangeKind.Missing && change.Kind == ChangeKind.Missing) block.Used--;
            block.Cells[offset] = change;
            if (block.Used == 0) blocks.Remove(key);
        }
    }
}
