namespace VoxelBench.D3;

// Laboratory 64³ volume. All layouts hold identical delta states and coordinates.
internal sealed class VolumeStore
{
    private sealed class Block(int size)
    {
        internal readonly Change[] Cells = new Change[size];
        internal int Used;
    }
    private const int Side = 64;
    internal const int Length = Side * Side * Side;
    private readonly int edge, blocksPerAxis;
    private readonly Dictionary<int, Change>? sparse;
    private readonly Dictionary<int, Block>? active;
    private readonly Change[][]? full;
    internal int Count { get; private set; }
    internal int ActiveBlocks => active?.Count ?? 0;

    internal VolumeStore(int edge, Layout layout)
    {
        if (edge is not (16 or 32 or 64)) throw new ArgumentOutOfRangeException(nameof(edge));
        this.edge = edge;
        blocksPerAxis = Side / edge;
        if (layout == Layout.Sparse) sparse = new();
        else if (layout == Layout.Blocks) active = new();
        else if (layout == Layout.Full)
        {
            full = new Change[blocksPerAxis * blocksPerAxis * blocksPerAxis][];
            for (int i = 0; i < full.Length; i++) full[i] = new Change[edge * edge * edge];
        }
        else throw new ArgumentOutOfRangeException(nameof(layout));
    }

    private (int key, int offset) Locate(int index)
    {
        if ((uint)index >= Length) throw new ArgumentOutOfRangeException(nameof(index));
        int x = index % Side, y = index / Side % Side, z = index / (Side * Side);
        int key = x / edge + blocksPerAxis * (y / edge + blocksPerAxis * (z / edge));
        int offset = x % edge + edge * (y % edge + edge * (z % edge));
        return (key, offset);
    }

    internal Change Get(int index)
    {
        var (key, offset) = Locate(index);
        if (sparse != null) return sparse.GetValueOrDefault(index);
        if (full != null) return full[key][offset];
        return active!.TryGetValue(key, out var block) ? block.Cells[offset] : default;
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
            if (change.Kind == ChangeKind.Missing) sparse.Remove(index); else sparse[index] = change;
        }
        else if (full != null) full[key][offset] = change;
        else
        {
            if (!active!.TryGetValue(key, out var block))
            {
                if (change.Kind == ChangeKind.Missing) return;
                active.Add(key, block = new Block(edge * edge * edge));
            }
            if (previous.Kind == ChangeKind.Missing && change.Kind != ChangeKind.Missing) block.Used++;
            if (previous.Kind != ChangeKind.Missing && change.Kind == ChangeKind.Missing) block.Used--;
            block.Cells[offset] = change;
            if (block.Used == 0) active.Remove(key);
        }
    }

    internal VolumeStore ConvertTo(Layout layout)
    {
        var copy = new VolumeStore(edge, layout);
        for (int i = 0; i < Length; i++)
        {
            var value = Get(i);
            if (value.Kind != ChangeKind.Missing) copy.Put(i, value);
        }
        return copy;
    }
}

internal sealed class VolumeFacade(int edge, int variant)
{
    private VolumeStore store = new(edge, variant == 3 ? Layout.Sparse : (Layout)variant);
    internal Layout Layout { get; private set; } = variant == 3 ? Layout.Sparse : (Layout)variant;
    internal int Count => store.Count;
    internal int Switches { get; private set; }
    internal Change Get(int index) => store.Get(index);
    internal void Put(int index, Change change)
    {
        store.Put(index, change);
        if (variant != 3) return;
        Layout? next = Layout == Layout.Sparse && Count >= 4096 ? global::VoxelBench.D3.Layout.Blocks :
            Layout == Layout.Blocks && Count <= 2048 ? global::VoxelBench.D3.Layout.Sparse : null;
        if (next is { } target)
        {
            store = store.ConvertTo(target);
            Layout = target;
            Switches++;
        }
    }
}
