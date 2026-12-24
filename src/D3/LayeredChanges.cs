namespace VoxelBench.D3;

// Small synthetic composition used to validate the D1 operation sequence.
internal sealed class LayeredChanges(int variant)
{
    private readonly StoreFacade lower = new(16, 16, 16, variant);
    private readonly StoreFacade upper = new(16, 16, 16, variant);
    internal int Revision { get; private set; }
    internal int Count => lower.Count + upper.Count;

    internal void Apply(bool top, int address, Change change)
    {
        StoreFacade store = top ? upper : lower;
        byte basis = top ? (byte)3 : (byte)7;
        // A Set equal to the bound base is equivalent to removing the delta.
        if (change.Kind == ChangeKind.Set && change.Value == basis) change = default;
        if (store.Get(address) == change) return;
        store.Put(address, change);
        Revision++;
    }

    internal (bool top, Change state) Resolve(int address)
    {
        var top = upper.Get(address);
        if (top.Kind == ChangeKind.Missing) return (true, new(ChangeKind.Set, 3));
        if (top.Kind != ChangeKind.Remove) return (true, top);
        var bottom = lower.Get(address);
        return (false, bottom.Kind == ChangeKind.Missing ? new(ChangeKind.Set, 7) : bottom);
    }
}
