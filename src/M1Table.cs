namespace VoxelBench.Spatial;

internal static class M1Table
{
    internal static void Write(TextWriter output)
    {
        var fine = new SpatialGrid(16, 16, 16);
        var coarse = new SpatialGrid(16, 16, 16, 4);
        decimal[] metres = [-8.01m, -8m, -7.99m, -0.5m, -0.01m, 0m, 0.49m, 0.5m, 1.99m,
            2m, 7.99m, 8m, 8.01m, -4611686018427387904m, 4611686018427387903.5m];

        output.WriteLine("| x (m) | Feinindex | Chunk | Lokal (0,5 m) | Zellursprung (2 m) in m |");
        output.WriteLine("| ---: | ---: | ---: | ---: | ---: |");
        foreach (decimal x in metres)
        {
            var point = new WorldPosition(x, 0, 0).ToFine();
            var address = fine.Locate(point);
            decimal origin = coarse.Locate(point).Origin.WorldOrigin.X;
            output.WriteLine($"| {x:F2} | {point.X} | {address.Chunk.X} | {address.Local.X} | {origin} |");
        }
    }
}
