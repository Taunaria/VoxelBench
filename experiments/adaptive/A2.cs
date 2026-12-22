using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VoxelBench;

internal static class A2
{
    internal record AxisCounts(int X, int Y, int Z)
    {
        public int Total => X + Y + Z;
    }

    internal record Level(int Edge, int Blocks, int Empty, int HomogeneousMask, int HomogeneousValues);
    internal record Structure(AxisCounts Pairs, AxisCounts MaskChanges, AxisCounts ValueChanges,
        AxisCounts MaterialChanges, List<Level> Levels);
    internal record Variant(string Pattern, List<string> Aliases, A1.Input Mask, A1.Input Materials, Structure Structure);
    internal record Series(string SourceId, int Edge, int? TargetPercent, int Occupied,
        SortedDictionary<uint, int> Histogram, bool MaskCheckerboardApplicable, List<Variant> Variants);

    internal static Structure Measure(int edge, uint[] values)
    {
        if (edge is not (8 or 16 or 32) || values.Length != edge * edge * edge)
            throw new ArgumentException("Ungültiges A2-Volumen.");

        // One positive face per axis. A value change is either a mask boundary or a material boundary.
        int[] mask = new int[3], materials = new int[3];
        void Face(int a, int b, int axis)
        {
            if (values[a] == values[b]) return;
            if (values[a] == 0 || values[b] == 0) mask[axis]++;
            else materials[axis]++;
        }

        int Index(int x, int y, int z) => x + edge * (y + edge * z);
        for (int z = 0; z < edge; z++)
        for (int y = 0; y < edge; y++)
        for (int x = 0; x < edge; x++)
        {
            int j = Index(x, y, z);
            if (x + 1 < edge) Face(j, j + 1, 0);
            if (y + 1 < edge) Face(j, j + edge, 1);
            if (z + 1 < edge) Face(j, j + edge * edge, 2);
        }

        var levels = new List<Level>();
        for (int size = 2; size <= edge; size *= 2)
        {
            int blocks = 0, empty = 0, sameMask = 0, sameValue = 0;
            for (int z = 0; z < edge; z += size)
            for (int y = 0; y < edge; y += size)
            for (int x = 0; x < edge; x += size)
            {
                uint first = values[Index(x, y, z)];
                bool uniformMask = true, uniformValue = true;
                for (int dz = 0; dz < size; dz++)
                for (int dy = 0; dy < size; dy++)
                for (int dx = 0; dx < size; dx++)
                {
                    uint v = values[Index(x + dx, y + dy, z + dz)];
                    uniformMask &= (v == 0) == (first == 0);
                    uniformValue &= v == first;
                }
                blocks++;
                if (uniformMask && first == 0) empty++;
                if (uniformMask) sameMask++;
                if (uniformValue) sameValue++;
            }
            levels.Add(new Level(size, blocks, empty, sameMask, sameValue));
        }

        int pairs = (edge - 1) * edge * edge;
        return new Structure(new(pairs, pairs, pairs), new(mask[0], mask[1], mask[2]),
            new(mask[0] + materials[0], mask[1] + materials[1], mask[2] + materials[2]),
            new(materials[0], materials[1], materials[2]), levels);
    }

    // Octants in xyz order. Compact visits entire subcubes first. Scattered cycles through
    // distant octants before revisiting one, so even the last few holes are spread out.
    internal static int[] Order(int edge, string pattern)
    {
        int[] octants = [0, 7, 3, 4, 5, 2, 6, 1];
        int Rank(int j)
        {
            int x = j % edge, y = j / edge % edge, z = j / (edge * edge);
            if (pattern == "Layers") return j;
            if (pattern == "Checkerboard") return (x + y + z) % 2;
            if (pattern is not ("Compact" or "Scattered")) throw new ArgumentException(nameof(pattern));
            int rank = 0;
            for (int bit = 1; bit < edge; bit *= 2)
            {
                int octant = 4 * (x / bit % 2) + 2 * (y / bit % 2) + z / bit % 2;
                if (pattern == "Compact") rank += octant * bit * bit * bit;
                else rank = rank * 8 + Array.IndexOf(octants, octant);
            }
            return rank;
        }
        return Enumerable.Range(0, edge * edge * edge).OrderBy(Rank).ToArray();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static SortedDictionary<uint, int> Histogram(uint[] values) =>
        new(values.CountBy(v => v).ToDictionary());

    internal static void CheckHistogram(SortedDictionary<uint, int> expected, uint[] values)
    {
        if (!expected.SequenceEqual(Histogram(values)))
            throw new InvalidDataException("A2 verändert die Häufigkeit einzelner Werte.");
    }

    public static string Run(string root, string source, string name, bool generate)
    {
        string directory = A1.DirectoryFor(root, name);
        B01.Verify(root);
        var inputs = A1.Files(out var cases);
        // Use the same immutable snapshot that passed the bytewise check, never reopen input paths.
        A1.Verify(A1.DirectoryFor(root, source), inputs);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var orders = new Dictionary<(int Edge, string Pattern), int[]>();
        var series = new List<Series>();
        foreach (var item in cases)
        {
            var bytes = inputs[item.Materials.Path];
            var original = new uint[item.Cells];
            for (int j = 0; j < original.Length; j++)
            {
                original[j] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(j * 4));
                if (inputs[item.Mask.Path][j] != (original[j] == 0 ? 0 : 1))
                    throw new InvalidDataException("A1-Maske und Material stimmen nicht überein.");
            }

            var row = new Series(item.Id, item.Edge, item.TargetPercent, item.Occupied,
                Histogram(original), item.Occupied * 2 == item.Cells, []);
            series.Add(row);
            uint[] occupied = original.Where(v => v != 0).ToArray();
            AddOrdered(row, "Compact", occupied);
            AddOrdered(row, "Layers", occupied);
            AddOrdered(row, "Scattered", occupied);
            Add(row, "Random", original);
            if (row.MaskCheckerboardApplicable) AddOrdered(row, "Checkerboard", occupied);
        }

        // Separate from the A1 matrix. Even the high bytes matter for material identity.
        uint[] mix = [.. Enumerable.Repeat(1u, 256), .. Enumerable.Repeat(0x01000001u, 256)];
        var control = new Series("control-8", 8, null, mix.Length, Histogram(mix), false, []);
        AddOrdered(control, "Compact", mix);
        AddOrdered(control, "Checkerboard", mix);

        var manifest = new
        {
            Dataset = "A2", Version = 1, A1ManifestSha256 = Hash(inputs["manifest.json"]),
            Index = "j=x+Edge*(y+Edge*z)", EmptyValue = 0,
            Mask = new { Encoding = "uint8", Variants = new[] { "Full", "Binary" } },
            Materials = new { Encoding = "uint32 LE", Variants = new[] { "Full", "Flex" } },
            Cases = series, MaterialControl = control
        };
        var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" };
        byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, options) + "\n");
        files.Add("manifest.json", json);
        files.Add("manifest.json.sha256", Encoding.ASCII.GetBytes(Hash(json) + "  manifest.json\n"));
        A1.PublishOrVerify(directory, files, generate, "A2");

        var example = series.Single(s => s.Edge == 8 && s.TargetPercent == 50);
        return JsonSerializer.Serialize(new
        {
            Dataset = "A2", Cases = series.Count, Variants = series.Sum(s => s.Variants.Count),
            MaskChanges8At50 = example.Variants.Where(v => v.Pattern is "Compact" or "Checkerboard")
                .ToDictionary(v => v.Pattern, v => v.Structure.MaskChanges.Total),
            FullControl = control.Variants.Select(v => new
            {
                v.Pattern, MaskChanges = v.Structure.MaskChanges.Total, ValueChanges = v.Structure.ValueChanges.Total
            }),
            ManifestSha256 = Hash(json), Path = Path.GetFullPath(Path.Combine(directory, "manifest.json"))
        });

        void AddOrdered(Series row, string pattern, uint[] nonzero)
        {
            var key = (row.Edge, pattern);
            if (!orders.TryGetValue(key, out var order))
                orders[key] = order = Order(row.Edge, pattern);
            var values = new uint[order.Length];
            for (int i = 0; i < nonzero.Length; i++) values[order[i]] = nonzero[i];
            Add(row, pattern, values);
        }

        void Add(Series row, string pattern, uint[] values)
        {
            CheckHistogram(row.Histogram, values);
            var mask = new byte[values.Length];
            var materials = new byte[values.Length * 4];
            for (int j = 0; j < values.Length; j++)
            {
                mask[j] = (byte)(values[j] == 0 ? 0 : 1);
                BinaryPrimitives.WriteUInt32LittleEndian(materials.AsSpan(j * 4), values[j]);
            }
            foreach (var previous in row.Variants)
            {
                if (!materials.AsSpan().SequenceEqual(files[previous.Materials.Path])) continue;
                previous.Aliases.Add(pattern);
                return;
            }

            A1.Input Store(string type, byte[] bytes)
            {
                string path = $"{row.SourceId}-{pattern}.{type}.bin";
                files.Add(path, bytes);
                return new(type, path, bytes.Length, Hash(bytes));
            }
            row.Variants.Add(new Variant(pattern, [], Store("bool", mask), Store("uint32", materials),
                Measure(row.Edge, values)));
        }
    }
}
