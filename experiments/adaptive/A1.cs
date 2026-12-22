using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VoxelBench;

internal static class A1
{
    private const uint Seed = 1092;
    private const string Manifest = "manifest.json";
    private static readonly int[] Targets = [0, 1, 5, 10, 25, 50, 75, 90, 95, 99, 100];

    internal static int Occupied(int edge, int percent)
    {
        if (edge is not (8 or 16 or 32)) throw new ArgumentOutOfRangeException(nameof(edge));
        if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent));
        return (edge * edge * edge * percent + 50) / 100;
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // One order per edge. Higher densities always extend the previous set.
    internal static int[] Order(int edge)
    {
        string Key(int index)
        {
            Span<byte> key = stackalloc byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(key, Seed);
            BinaryPrimitives.WriteUInt32LittleEndian(key[4..], (uint)edge);
            BinaryPrimitives.WriteUInt32LittleEndian(key[8..], (uint)index);
            return Hash(key);
        }

        return Enumerable.Range(0, Occupied(edge, 100))
            .OrderBy(Key, StringComparer.Ordinal).ThenBy(i => i).ToArray();
    }

    internal static (byte[] Mask, byte[] Materials) Encode(int[] order, int count)
    {
        if (count < 0 || count > order.Length) throw new ArgumentOutOfRangeException(nameof(count));
        var mask = new byte[order.Length];
        var materials = new byte[order.Length * sizeof(uint)];
        foreach (int j in order.AsSpan(0, count))
        {
            mask[j] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(materials.AsSpan(j * sizeof(uint)), 1);
        }
        return (mask, materials);
    }

    internal record Input(string Type, string Path, int Bytes, string Sha256);
    internal record Case(string Id, int Edge, int Cells, int TargetPercent, int Occupied,
        decimal ActualPercent, int Empty, Input Mask, Input Materials);

    internal static Dictionary<string, byte[]> Files(out List<Case> cases)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        cases = [];
        Input Add(string type, string name, byte[] data)
        {
            files.Add(name, data);
            return new Input(type, name, data.Length, Hash(data));
        }

        foreach (int edge in new[] { 8, 16, 32 })
        {
            int[] order = Order(edge);
            int cells = order.Length;
            foreach (int target in Targets)
            {
                string id = FormattableString.Invariant($"{edge}-{target:D3}");
                int count = Occupied(edge, target);
                var (mask, materials) = Encode(order, count);
                cases.Add(new Case(id, edge, cells, target, count, 100m * count / cells, cells - count,
                    Add("bool", id + ".bool.bin", mask), Add("uint32", id + ".uint32.bin", materials)));
            }
        }

        var manifest = new
        {
            Dataset = "A1", Version = 1, B01ManifestSha256 = B01.Reference().Hash, Seed,
            Index = "j=x+Edge*(y+Edge*z), zero-based, x fastest",
            Order = "First Occupied indices sorted by SHA-256(uint32 LE Seed, Edge, j) ascending, then j",
            Rounding = "floor((Cells * TargetPercent + 50) / 100)",
            Mask = new { Encoding = "uint8", EmptyValue = false, OccupiedValue = true, Variants = new[] { "Full", "Binary" } },
            Materials = new { Encoding = "uint32 LE", EmptyValue = 0, OccupiedValue = 1, Variants = new[] { "Full", "Flex" } },
            Cases = cases
        };
        var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" };
        files.Add(Manifest, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, options) + "\n"));
        files.Add(Manifest + ".sha256", Encoding.ASCII.GetBytes(Hash(files[Manifest]) + "  manifest.json\n"));
        return files;
    }

    internal static void Verify(string directory, IReadOnlyDictionary<string, byte[]> expected, string dataset = "A1")
    {
        // Compare all bytes including the high bytes of each material, even if hashes were updated.
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            if (!expected.ContainsKey(Path.GetFileName(path)))
                throw new InvalidDataException($"Unerwarteter Eintrag {path}.");
        foreach (var (name, bytes) in expected)
        {
            var file = new FileInfo(Path.Combine(directory, name));
            if (!file.Exists || file.Length != bytes.Length ||
                !File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"Fehlende oder abweichende {dataset}-Daten in {name}.");
        }
    }

    internal static string DirectoryFor(string root, string name)
    {
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ArgumentException("Als Name sind nur A-Z, a-z, 0-9, - und _ erlaubt.");
        return Path.Combine(root, "artifacts", "adaptive", name);
    }

    internal static void PublishOrVerify(string directory, Dictionary<string, byte[]> files, bool generate, string dataset)
    {
        if (generate)
        {
            if (Path.Exists(directory)) throw new IOException("Ziel existiert bereits. Bitte neuen Namen wählen.");
            string staging = directory + "." + Guid.NewGuid().ToString("N") + ".partial";
            Directory.CreateDirectory(staging);
            try
            {
                foreach (var (path, data) in files) File.WriteAllBytes(Path.Combine(staging, path), data);
                Verify(staging, files, dataset);
                Directory.Move(staging, directory);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }
        else Verify(directory, files, dataset);
    }

    public static string Run(string root, string name, bool generate)
    {
        string directory = DirectoryFor(root, name);
        B01.Verify(root);
        var files = Files(out var cases);
        PublishOrVerify(directory, files, generate, "A1");

        return JsonSerializer.Serialize(new
        {
            Dataset = "A1", Cases = cases.Count, Inputs = cases.Count * 2, Seed,
            ManifestSha256 = Hash(files[Manifest]), Path = System.IO.Path.GetFullPath(Path.Combine(directory, Manifest))
        });
    }
}
