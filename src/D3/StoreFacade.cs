namespace VoxelBench.D3;

// Test adapter keeps the same operation sequence for the fixed and adaptive stores.
internal sealed class StoreFacade
{
    private readonly ChangeStore? fixedStore;
    private readonly AdaptiveStore? adaptive;
    internal StoreFacade(int width, int height, int edge, int variant, int promote = 3, int demote = 1, bool considerFootprint = false)
    {
        if (variant is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(variant));
        if (variant == 3) adaptive = new(width, height, edge, promote, demote, considerFootprint);
        else fixedStore = new(width, height, edge, (Layout)variant);
    }
    internal int Count => fixedStore?.Count ?? adaptive!.Count;
    internal int Switches => adaptive?.Switches ?? 0;
    internal Change Get(int index) => fixedStore?.Get(index) ?? adaptive!.Get(index);
    internal void Put(int index, Change change)
    {
        if (fixedStore != null) fixedStore.Put(index, change); else adaptive!.Put(index, change);
    }
}
