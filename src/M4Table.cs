namespace VoxelBench.Spatial;

internal static class M4Table
{
    internal static void Write(TextWriter output)
    {
        var world = new VoxelOverlay();
        var rules = new OverlayRules(new Dictionary<ushort, byte> { [513] = 23 });
        world.AddRegion(default);
        world.AddRegion(new(4, 0, 0));
        world.SetTerrain(default, 7);
        world.SetTerrain(new(4, 0, 0), 9);

        // Independent, fully expanded half-metre reference. X varies fastest.
        // Explicit indices keep the oracle separate from grid addressing and policy.
        var expected = new VisibleVoxel[128];
        var ground = new VisibleVoxel(Surface.Terrain, 7, false);
        var neighbour = new VisibleVoxel(Surface.Terrain, 9, false);
        var foundation = new VisibleVoxel(Surface.Building, 23, false);
        var tunnel = new VisibleVoxel(Surface.Excavated, 0, false);
        Array.Fill(expected, ground, 0, 64);
        Array.Fill(expected, neighbour, 64, 64);
        var rows = new List<string>();
        Check("Gelände", rules);

        SetFoundation(513);
        SetExpectedFoundation(foundation);
        Check("Fundament", rules);

        SetTunnel(true);
        Array.Fill(expected, tunnel, 20, 4);
        Check("Tunnel", rules);

        expected[21] = expected[22] = foundation;
        Check("Bau hat Vorrang", rules with { BuildingRank = 30 });

        SetTunnel(false);
        expected[20] = expected[23] = ground;
        Check("Tunnel entfernt", rules);

        // Change the whole coarse voxel through an address under the foundation.
        world.SetTerrain(new(1, 1, 1), 8);
        ground = ground with { Material = 8 };
        Array.Fill(expected, ground, 0, 64);
        SetExpectedFoundation(foundation);
        Check("Grundwert geändert", rules);

        SetFoundation(0);
        SetExpectedFoundation(ground);
        Check("Fundament entfernt", rules);

        output.WriteLine("| Schritt | Gelände | Bau | Ausgehöhlt | Grundmaterial |");
        output.WriteLine("| :--- | ---: | ---: | ---: | ---: |");
        foreach (var row in rows) output.WriteLine(row);
        output.WriteLine($"M4 OK · {rows.Count} Schritte · je 64 Ziel- und 64 Nachbaradressen");

        void SetFoundation(ushort part)
        {
            for (int z = 1; z <= 2; z++)
            for (int x = 1; x <= 2; x++)
                world.SetBuilding(new(x, 1, z), part);
        }

        void SetExpectedFoundation(VisibleVoxel value)
        {
            expected[21] = expected[22] = expected[37] = expected[38] = value;
        }

        void SetTunnel(bool active)
        {
            for (int x = 0; x < 4; x++) world.SetCut(new(x, 1, 1), active);
        }

        void Check(string label, OverlayRules policy)
        {
            byte baseMaterial = world.ReadLayers(new(1, 1, 1)).Terrain;
            if (baseMaterial != ground.Material) throw new InvalidDataException($"M4 {label} terrain mismatch.");
            int terrain = 0, building = 0, excavated = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                var point = new FineCell(i % 4 + 4 * (i / 64), i / 4 % 4, i / 16 % 4);
                var actual = world.Read(point, policy);
                if (actual != expected[i])
                    throw new InvalidDataException($"M4 {label} at {point}: expected {expected[i]}, got {actual}.");
                if (i >= 64) continue;
                if (actual.Source == Surface.Terrain) terrain++;
                if (actual.Source == Surface.Building) building++;
                if (actual.Source == Surface.Excavated) excavated++;
            }
            rows.Add($"| {label} | {terrain} | {building} | {excavated} | {baseMaterial} |");
        }
    }
}
