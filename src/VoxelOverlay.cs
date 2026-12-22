namespace VoxelBench.Spatial;

internal enum Surface { Empty, Terrain, Building, Excavated }

internal readonly record struct VisibleVoxel(Surface Source, byte Material, bool Mask)
{
    internal bool Occupied => Source is Surface.Terrain or Surface.Building;
}

internal readonly record struct OverlayLayers(byte Terrain, ushort Building, bool Cut,
    bool BaseMask, bool? FineMask);

// M4 laboratory policy. Ranks apply only to contributions at the queried position.
internal sealed record OverlayRules(IReadOnlyDictionary<ushort, byte> Materials,
    int TerrainRank = 0, int BuildingRank = 10, int CutRank = 20,
    int BaseMaskRank = 0, int FineMaskRank = 10, bool CutEnabled = true)
{
    internal VisibleVoxel Resolve(FineCell point, OverlayLayers layers)
    {
        byte material = 0;
        if (layers.Building != 0 && (!Materials.TryGetValue(layers.Building, out material) || material == 0))
            throw new InvalidDataException($"No valid material for building {layers.Building} at {point}.");

        // Resolve the highest rank first. A tie hidden by a stronger layer is harmless.
        int top = int.MinValue;
        if (layers.Terrain != 0) top = TerrainRank;
        if (layers.Building != 0) top = Math.Max(top, BuildingRank);
        bool cut = CutEnabled && layers.Cut;
        if (cut) top = Math.Max(top, CutRank);

        bool mask = layers.BaseMask;
        if (layers.FineMask is bool value)
        {
            if (FineMaskRank == BaseMaskRank)
                throw new InvalidDataException($"BaseMask and FineMask share rank {FineMaskRank} at {point}.");
            if (FineMaskRank > BaseMaskRank) mask = value;
        }

        var result = new VisibleVoxel(Surface.Empty, 0, mask);
        if (layers.Terrain != 0 && TerrainRank == top) Select(Surface.Terrain, layers.Terrain);
        if (layers.Building != 0 && BuildingRank == top) Select(Surface.Building, material);
        if (cut && CutRank == top) Select(Surface.Excavated, 0);
        return result;

        void Select(Surface source, byte id)
        {
            if (result.Source != Surface.Empty)
                throw new InvalidDataException($"{result.Source} and {source} share rank {top} at {point}.");
            result = new(source, id, mask);
        }
    }
}

// One 2 m terrain voxel and separate 4³ fine chunks per registered region.
// Reads always use current M3 values. Removing a contribution needs no undo copy.
internal sealed class VoxelOverlay
{
    private static readonly SpatialGrid Coarse = new(4, 4, 4, 4);
    private static readonly SpatialGrid Fine = new(4, 4, 4);
    private const int Terrain = 1, Building = 2, Cut = 3, BaseMask = 4, MaskPresent = 5, MaskValue = 6, Farm = 7;
    private readonly TypedVoxelStore store = new();

    internal int ChunkSlots => store.ChunkSlots;

    internal void AddRegion(FineCell origin)
    {
        store.AddChunk(Coarse, origin, Terrain, Payload.Terrain);
        store.AddChunk(Coarse, origin, BaseMask, Payload.Mask);
        store.AddChunk(Fine, origin, Building, Payload.Building);
        store.AddChunk(Fine, origin, Cut, Payload.Mask);
        store.AddChunk(Fine, origin, MaskPresent, Payload.Mask);
        store.AddChunk(Fine, origin, MaskValue, Payload.Mask);
        store.AddChunk(Fine, origin, Farm, Payload.Farm16);
    }

    internal void SetTerrain(FineCell point, byte value) => store.Write(Coarse.Locate(point, Terrain), value);
    internal void SetBuilding(FineCell point, ushort part) => store.Write(Fine.Locate(point, Building), part);
    internal void SetCut(FineCell point, bool cut) => store.Write(Fine.Locate(point, Cut), cut);
    internal void SetBaseMask(FineCell point, bool value) => store.Write(Coarse.Locate(point, BaseMask), value);

    // Independent domain data never enters the visibility policy.
    internal void SetFarm(FineCell point, Farm16 value) => store.Write(Fine.Locate(point, Farm), value);
    internal Farm16 ReadFarm(FineCell point) => store.Read<Farm16>(Fine.Locate(point, Farm));

    internal void SetFineMask(FineCell point, bool? value)
    {
        store.Write(Fine.Locate(point, MaskValue), value.GetValueOrDefault());
        store.Write(Fine.Locate(point, MaskPresent), value.HasValue);
    }

    internal OverlayLayers ReadLayers(FineCell point) => new(
        store.Read<byte>(Coarse.Locate(point, Terrain)),
        store.Read<ushort>(Fine.Locate(point, Building)),
        store.Read<bool>(Fine.Locate(point, Cut)),
        store.Read<bool>(Coarse.Locate(point, BaseMask)),
        store.Read<bool>(Fine.Locate(point, MaskPresent)) ? store.Read<bool>(Fine.Locate(point, MaskValue)) : null);

    internal VisibleVoxel? ReadIfLoaded(FineCell point, OverlayRules rules) =>
        store.ContainsChunk(Coarse.Locate(point, Terrain)) ? Read(point, rules) : null;

    internal VisibleVoxel Read(FineCell point, OverlayRules rules) => rules.Resolve(point, ReadLayers(point));
}
