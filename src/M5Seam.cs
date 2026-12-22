using System.Text;
using System.Text.Json;

namespace VoxelBench.Spatial;

// One fixed, replayable smoke fixture. Keep run metadata outside the deterministic payload.
internal static class M5Seam
{
    internal static string Export(string directory)
    {
        var (bytes, table) = Run();
        var file = Path.Combine(directory, "seam.json");
        File.WriteAllBytes(file, bytes);
        return $"M5 Smoke | seam.json SHA256 {Archive.Hash(file)}\n{table}";
    }

    internal static string Verify(string file)
    {
        var (bytes, table) = Run();
        using var input = File.OpenRead(file);
        if (input.Length != bytes.Length)
            throw new InvalidDataException("M5-Dateigröße stimmt nicht überein.");
        var supplied = new byte[bytes.Length];
        input.ReadExactly(supplied);
        if (!supplied.AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Nahtfall weicht von der reproduzierten M5-Referenz ab.");
        return table;
    }

    private static (byte[] Bytes, string Table) Run()
    {
        var coarse = new SpatialGrid(8, 8, 8, 4);
        var fine = new SpatialGrid(8, 8, 8);
        var source = coarse.Locate(new(-12, -4, -4), 1);
        var target = new FineCell(-8, -4, -4);
        var cut = new FineCell(-8, -3, -3);
        var rules = new OverlayRules(new Dictionary<ushort, byte> { [513] = 23 });
        var world = new VoxelOverlay();
        world.AddRegion(source.Origin);
        world.AddRegion(target);
        world.SetTerrain(source.Origin, 7);
        for (int z = -4; z < 0; z++)
        for (int y = -4; y < 0; y++)
            world.SetBuilding(new(-8, y, z), 513);

        var targetChunk = fine.Locate(target).Chunk;
        bool loaded = true;
        VisibleVoxel? Read(FineCell point) => !loaded && fine.Locate(point).Chunk == targetChunk
            ? null : world.ReadIfLoaded(point, rules);

        var table = new StringBuilder("| Schritt | verdeckt m² | frei m² | unbekannt m² |\n");
        var steps = new List<object>();
        Check("Ausgang", "initial", -1);
        world.SetCut(cut, true);
        Check("Aushöhlung", "cut", 5);
        world.SetCut(cut, false);
        Check("Rücknahme", "undo", -1);
        loaded = false;
        Check("Entladen", "unload", -1);
        loaded = true;
        Check("Wiederladen", "reload", -1);
        table.AppendLine("M5 OK · 5 Schritte · je 16 Teilflächen");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Profile = "m5-smoke-v1", UnitMetres = 0.5m, SquareMetres = 0.25m, ChunkSpan = 8,
            Direction = "+X", Source = source.Origin, SourceStep = 4, SourceLayer = source.Layer,
            SourceChunk = source.Chunk, TargetStep = 1, TargetLayer = 2, TargetStart = target,
            Terrain = 7, Building = 513, Rules = rules, Cut = cut, Steps = steps
        }, new JsonSerializerOptions { WriteIndented = true });
        return (bytes, table.ToString());

        void Check(string label, string edit, int hole)
        {
            var patches = VoxelFaces.Query(source, Face.PlusX, fine, Read, 2);
            if (patches.Length != 16) throw new InvalidDataException("M5 contact count.");
            var contacts = new List<object>();
            var expected = new string[16];
            decimal covered = 0, free = 0, unknown = 0;
            for (int i = 0; i < 16; i++)
            {
                // Explicit fine raster, Y fastest. No lookup through the grid or M4 resolver.
                int y = i % 4 - 4, z = i / 4 - 4;
                Exposure state = edit == "unload" ? Exposure.Unknown :
                    i == hole ? Exposure.SourceOnly : Exposure.Covered;
                expected[i] = state.ToString();
                var patch = patches[i];
                var s = patch.Squares.Single();
                if (s.Inside != new FineCell(-9, y, z) || s.Outside != new FineCell(-8, y, z) ||
                    patch.Neighbour.Origin != s.Outside || s.State != state ||
                    patch.AreaM2 != 0.25m || patch.Fraction != 1m / 16)
                    throw new InvalidDataException($"M5 {edit} mismatch at index {i}.");

                var back = VoxelFaces.Query(patch.Neighbour, Face.MinusX, coarse, Read, 1).Single();
                var reverse = back.Squares.Single();
                if (back.Neighbour != source || back.Fraction != 1 || back.AreaM2 != patch.AreaM2 ||
                    reverse != new FaceSquare(s.Outside, s.Inside, s.Neighbour, s.Source))
                    throw new InvalidDataException($"M5 {edit} reverse mismatch at index {i}.");

                if (s.State == Exposure.Covered) covered += patch.AreaM2;
                if (s.State == Exposure.SourceOnly) free += patch.AreaM2;
                if (s.State == Exposure.Unknown) unknown += patch.AreaM2;
                contacts.Add(new
                {
                    s.Inside, s.Outside, patch.Neighbour.Chunk, patch.Neighbour.Local,
                    patch.AreaM2, patch.Fraction, State = s.State.ToString()
                });
            }
            steps.Add(new { Edit = edit, CoveredM2 = covered, FreeM2 = free, UnknownM2 = unknown,
                Reference = expected, Contacts = contacts });
            table.AppendLine(FormattableString.Invariant($"| {label} | {covered:F2} | {free:F2} | {unknown:F2} |"));
        }
    }
}
