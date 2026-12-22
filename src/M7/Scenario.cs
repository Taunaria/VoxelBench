using VoxelBench.Spatial;
using VoxelBench.VA2;
using static VoxelBench.VA2.World;

namespace VoxelBench.M7;

internal sealed record ReadSet(string Pattern, int[] Addresses);
internal sealed record Scenario(string Name, World Farm, World House, ReadSet[] Reads)
{
    internal const int Height = 16, Size = Area * Height;
    // VA2's first building straddles both 64-boundaries. Coordinates in half metres.
    internal const int X = 56, Y = 4, Z = 58;
    internal static readonly string[] Steps = ["Start", "Water", "Beam", "Opening", "Repair", "Load", "Remove"];

    private static readonly Lazy<Dictionary<string, World>> Fields = new(() =>
        Matrix().Where(w => w.Name is "Block48" or "Spread48").ToDictionary(w => w.Name));

    internal static Scenario Create(string name)
    {
        if (name is not ("Block48" or "Spread48")) throw new ArgumentException(nameof(name));
        var farm = Fields.Value[name];
        var random = new Random(1150);
        int[] range = Enumerable.Range(0, 1024).ToArray();
        return new(name, farm, Building(6, 1), [
            new("Sequential", range.Select(i => i + 3 * Area).ToArray()),
            new("Random", range.Select(_ => random.Next(Size)).ToArray()),
            new("Boundary", range.Select(i => Index(63 + i % 2, i / 2 % Height, 48 + i / 32)).ToArray())
        ]);
    }

    internal static int Index(int x, int y, int z) => x + z * Width + y * Area;
    internal static FineCell Point(int address) => new(address % Width, address / Area, address / Width % Depth);
    internal static int Address(int local) => Index(X + local % 16, Y + local / 192, Z + local / 16 % 12);

    // Flat base and a rock ledge under the doorway. Each 4³ group has one value.
    internal static byte Terrain(int x, int y, int z) => y < 4 ? (byte)(1 + (x / 4 + z / 4) % 7)
        : x is >= 60 and < 68 && z is >= 56 and < 60 && y < 12 ? (byte)9 : (byte)0;

    internal A6.Edit Edit(string step) => step == "Water" ? Farm.Actions.Single()
        : House.Actions.Single(a => a.Name == (step == "Remove" ? "Opening" : step));

    internal object Export(Checkpoint[] expected) => new
    {
        Profile = "m7-v1", Name, CellMetres = 0.5, Order = "x,z,y", Width, Depth, Height,
        TerrainStep = 4, TerrainBytes = Enumerable.Range(0, Size / 64)
            .Select(i => Terrain(i % 128 * 4, i / (Area / 16) * 4, i / 128 % 96 * 4)).ToArray(),
        BuildingOrigin = new[] { X, Y, Z }, BuildingSize = new[] { 16, 11, 12 }, Building = House.Cells,
        Ground = Farm.Cells.Select((v, i) => new { Index = i, Value = v }).Where(p => p.Value != 0),
        WaterSeed = 1139, ReadSeed = 1150, Reads, Steps,
        Actions = Farm.Actions.Concat(House.Actions).Append(Edit("Remove") with { Name = "Remove" }),
        Expected = expected
    };
}
