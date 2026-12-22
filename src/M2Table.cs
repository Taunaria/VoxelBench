namespace VoxelBench.Spatial;

internal static class M2Table
{
    private enum Material : byte { Erde, Stein, Sand }

    internal static void Write(TextWriter output)
    {
        var store = new VoxelStore<Material>();
        output.WriteLine("| Kante (m) | Basisadressen | Schlüssel | Erde | Stein | Sand | Nachbar nach Stein / Sand |");
        output.WriteLine("| ---: | ---: | ---: | ---: | ---: | ---: | :--- |");
        foreach (int step in new[] { 1, 2, 4, 8 })
        {
            var grid = new SpatialGrid(16, 24, 8, step);
            store.AddChunk(grid, new(-16, 0, 0));
            store.AddChunk(grid, default);
            var neighbour = grid.Locate(new(0, 23, 7));
            var addresses = new List<CellAddress>();
            for (int x = -step; x < 0; x++)
            for (int y = 24 - step; y < 24; y++)
            for (int z = 8 - step; z < 8; z++)
                addresses.Add(grid.Locate(new(x, y, z)));

            int Count(Material expected) => addresses.Count(a => store[a] == expected);
            int earth = Count(Material.Erde);
            store[addresses[^1]] = Material.Stein;
            int stone = Count(Material.Stein);
            var afterStone = store[neighbour];
            store[addresses[0]] = Material.Sand;
            int sand = Count(Material.Sand);
            output.WriteLine($"| {step / 2m:F1} | {addresses.Count} | {addresses.Distinct().Count()} | " +
                $"{earth} | {stone} | {sand} | {afterStone} / {store[neighbour]} |");
        }
    }
}
