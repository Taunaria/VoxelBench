namespace VoxelBench.D3;

// Explicit thresholds remain available for small fixtures. Field probes also
// require a footprint advantage before promoting into directly indexed blocks.
internal sealed class AdaptiveStore
{
    private readonly int width, height, edge, promote, demote;
    private readonly bool considerFootprint;
    private ChangeStore? sparse;
    private AdaptiveBlocks? blocks;
    private int nextCheck;

    internal AdaptiveStore(int width, int height, int edge, int promote, int demote,
                           bool considerFootprint = false)
    {
        if (promote <= demote || demote < 0) throw new ArgumentOutOfRangeException(nameof(promote));
        sparse = new ChangeStore(width, height, edge, Layout.Sparse);
        this.width = width;
        this.height = height;
        this.edge = edge;
        this.promote = nextCheck = promote;
        this.demote = demote;
        this.considerFootprint = considerFootprint;
    }

    internal int NextCheck => nextCheck;
    internal Layout Layout => blocks == null ? Layout.Sparse : Layout.Blocks;
    internal int Switches { get; private set; }
    internal int Count => sparse?.Count ?? blocks!.Count;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal Change Get(int index) => sparse is { } source ? source.Get(index) : blocks!.Get(index);
    internal int CountRange(int x, int y, int w, int h) =>
        sparse != null ? sparse.CountRange(x, y, w, h) : blocks!.CountRange(x, y, w, h);
    internal ChangeStore CopyTo(Layout layout) => sparse != null ? sparse.ConvertTo(layout) : blocks!.CopyTo(layout);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal void Put(int index, Change change)
    {
        if (sparse is { } source)
        {
            // Replacing an existing entry cannot change block coverage or
            // cross a threshold. Keep the sparse lookup and validation shared.
            int before = source.Count;
            source.Put(index, change);
            int after = source.Count;
            if (after == before) return;
            if (after >= nextCheck) TryPromote(source);
            else if (after == demote) nextCheck = promote;
            return;
        }
        var active = blocks!;
        active.Put(index, change);
        if (active.Count <= demote) Demote(active);
    }

    private void Demote(AdaptiveBlocks source)
    {
        sparse = source.CopyTo(Layout.Sparse);
        blocks = null;
        nextCheck = promote;
        Switches++;
    }

    private void TryPromote(ChangeStore source)
    {
        var next = AdaptiveBlocks.TryCreate(source, width, height, edge, considerFootprint);
        if (next == null)
        {
            // Rejected transitions must not re-scan the dictionary on every write.
            // Re-evaluate immediately before a resize, and once after, if
            // even the premium would not cover the occupied blocks.
            int capacity = source.SparseCapacity;
            nextCheck = source.Count < capacity ? capacity : (int)Math.Min(int.MaxValue, capacity + 1L);
            return;
        }
        blocks = next;
        sparse = null;
        Switches++;
    }
}
