namespace VoxelBench.Spatial;

internal static class M3Table
{
    internal static void Write(TextWriter output)
    {
        var grid = SpatialGrid.FromCellCounts(32, 32, 32, 4);
        var store = new TypedVoxelStore();
        foreach (var type in Enum.GetValues<Payload>())
            store.AddChunk(grid, default, (int)type, type);

        CellAddress Target(Payload type) => grid.Locate(new(3, 3, 3), (int)type);
        store.Write(Target(Payload.Terrain), (byte)255);
        store.Write(Target(Payload.Building), (ushort)65535);
        store.Write(Target(Payload.Farm8), new Farm8(1, 2, 255));
        store.Write(Target(Payload.Mask), true);
        store.Write(Target(Payload.Farm16), new Farm16(1, 2, 256));

        var image = store.Save();
        var copy = TypedVoxelStore.Load(image);
        if (!image.AsSpan().SequenceEqual(copy.Save())) throw new InvalidDataException("M3 roundtrip failed.");

        int headers = TypedVoxelStore.FileHeaderBytes, data = 0;
        var rows = new List<string>();
        Check(Payload.Terrain, (byte)255);
        Check(Payload.Building, (ushort)65535);
        Check(Payload.Farm8, new Farm8(1, 2, 255));
        Check(Payload.Mask, true);
        Check(Payload.Farm16, new Farm16(1, 2, 256));
        if (headers + data != image.Length) throw new InvalidDataException("M3 size mismatch.");

        output.WriteLine("| Schema v1 | Nutzdaten (B) | Abstand (B/Zelle) | Füllbytes/Zelle | Kopf (B) | Treffer nach Laden |");
        output.WriteLine("| :--- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var row in rows) output.WriteLine(row);
        output.WriteLine($"M3 OK · {data} B Nutzdaten + {headers} B Metadaten = {image.Length} B");
        output.WriteLine($"Feuchte nach Laden · Farm8 {copy.Read<Farm8>(Target(Payload.Farm8)).Moisture}" +
            $" · Farm16 {copy.Read<Farm16>(Target(Payload.Farm16)).Moisture}");

        void Check<T>(Payload type, T expected) where T : unmanaged, IEquatable<T>
        {
            var layout = copy.Layout(Target(type));
            int hits = 0;
            for (int x = 0; x < 4; x++)
            for (int y = 0; y < 4; y++)
            for (int z = 0; z < 4; z++)
                if (copy.Read<T>(grid.Locate(new(x, y, z), (int)type)).Equals(expected)) hits++;
            if (hits != 64 || !copy.Read<T>(grid.Locate(new(4, 0, 0), (int)type)).Equals(default))
                throw new InvalidDataException($"M3 value mismatch in {type}.");
            headers += layout.HeaderBytes;
            data += layout.DataBytes;
            rows.Add($"| {type} | {layout.DataBytes} | {layout.Stride} | {layout.Padding} | {layout.HeaderBytes} | {hits} |");
        }
    }
}
