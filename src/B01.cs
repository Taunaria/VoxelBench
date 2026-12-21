using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VoxelBench;

internal static class B01
{
    internal const string Revision = "a65c24eccb1128dd277074d41ad013b059f2ae96";
    private const string Manifest = "reference/B01/manifest.json";
    private const int QueryCount = 1024;
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, NewLine = "\n" };

    private record FileEntry(string Path, int Bytes, string Sha256);
    internal record Case(int Edge, string Pattern, string Operation, string Unit, int Expected)
    {
        public string Type => "bool";
        public string Seed => "offset=0";
        public string[] Variants => ["Binary", "Full"];
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static (int X, int Y, int Z) Point(int j, int edge) =>
        (j % edge, j / edge % edge, j / (edge * edge));

    private static byte[] Coordinates(int edge)
    {
        var bytes = new byte[QueryCount * 12];
        for (int i = 0; i < QueryCount; i++)
        {
            var (x, y, z) = Point(i % (edge * edge * edge), edge);
            var triplet = bytes.AsSpan(i * 12, 12);
            BinaryPrimitives.WriteUInt32LittleEndian(triplet, (uint)x);
            BinaryPrimitives.WriteUInt32LittleEndian(triplet[4..], (uint)y);
            BinaryPrimitives.WriteUInt32LittleEndian(triplet[8..], (uint)z);
        }
        return bytes;
    }

    internal static byte[] Pack(ReadOnlySpan<byte> cells)
    {
        var words = new byte[((cells.Length + 63) / 64) * 8];
        for (int j = 0; j < cells.Length; j++)
            words[j / 8] |= (byte)(cells[j] << (j % 8));
        return words;
    }

    internal static void CheckWords(ReadOnlySpan<byte> bytes, int volume)
    {
        if (bytes.Length != ((volume + 63) / 64) * 8)
            throw new InvalidDataException("Falsche Anzahl gepackter Bytes.");
        int used = volume % 64;
        if (used != 0 && BinaryPrimitives.ReadUInt64LittleEndian(bytes[^8..]) >> used != 0)
            throw new InvalidDataException("Ungültige Füllbits im letzten Wort.");
    }

    // Only the two B01 directories belong to the dataset. Never scan measurement archives.
    private static Dictionary<string, byte[]> Files()
    {
        var files = new Dictionary<string, byte[]>();
        var cases = new List<Case>();
        foreach (int edge in new[] { 8, 16 })
        {
            string prefix = $"datasets/B01/{edge}";
            files.Add($"{prefix}.xyz.bin", Coordinates(edge));
            foreach (string pattern in new[] { "Sparse", "Checkerboard" })
            {
                var cells = new byte[edge * edge * edge];
                for (int j = 0; j < cells.Length; j++)
                {
                    var (x, y, z) = Point(j, edge);
                    bool set = pattern == "Sparse" ? (31*x + 17*y + 13*z) % 19 == 0 : (x+y+z) % 2 == 0;
                    cells[j] = set ? (byte)1 : (byte)0;
                }
                var answers = new byte[QueryCount];
                for (int i = 0; i < answers.Length; i++) answers[i] = cells[i % cells.Length];
                string state = $"{prefix}-{pattern}";
                files.Add($"{state}.full.bin", cells);
                files.Add($"{state}.words.bin", Pack(cells));
                files.Add($"{state}.answers.bin", answers);
                int occupied = cells.Count(v => v == 1);
                cases.Add(new(edge, pattern, "IsSet", "1024 Abfragen", answers.Count(v => v == 1)));
                cases.Add(new(edge, pattern, "CountSetBits", "Chunk", occupied));
                cases.Add(new(edge, pattern, "CountClearBits", "Chunk", cells.Length - occupied));
            }
        }

        var manifest = new
        {
            Dataset = "B01", Revision, DotNet = 10, ReferenceHardware = "Apple M5",
            BenchBase = "bf99a173a14d4d273c1d0dc1aae35feca1aa46a6",
            Unity = new { Patch = (string?)null, Packages = (string[]?)null, Status = "pending P9" },
            Shape = "X=Y=Z=Edge", Index = "j=x+X*(y+Y*z), zero-based, x fastest",
            OffsetSeed = 0, RandomSeed = (int?)null,
            Sparse = "(31*x+17*y+13*z)%19 == 0", Checkerboard = "(x+y+z)%2 == 0",
            QueryCount, Queries = "i=0..1023, j=i%(X*Y*Z), xyz: uint32 LE x,y,z",
            Full = "uint8 0/1 per j", Answers = "uint8 0/1 per i",
            Words = "uint64 LE, word=j/64 (floor), bit=j%64 from LSB, unused high bits zero",
            Cases = cases,
            Files = files.OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => new FileEntry(f.Key, f.Value.Length, Hash(f.Value))).ToArray()
        };
        files.Add(Manifest, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, Format) + "\n"));
        files.Add(Manifest + ".sha256", Encoding.ASCII.GetBytes(Hash(files[Manifest]) + "  manifest.json\n"));
        return files;
    }

    internal static (string Hash, Case[] Cases) Reference()
    {
        byte[] manifest = Files()[Manifest];
        using var doc = JsonDocument.Parse(manifest);
        return (Hash(manifest), doc.RootElement.GetProperty("Cases").Deserialize<Case[]>()!);
    }

    public static void Generate(string root)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Path.Exists(target)) throw new IOException("Ziel existiert bereits. Bitte neues Verzeichnis wählen.");
        string staging = target + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            foreach (var (name, bytes) in Files())
            {
                string path = Path.Combine(staging, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            Directory.Move(staging, target);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    public static void Verify(string root)
    {
        // Regenerate the canonical bytes. Re-signing a reordered stream cannot make it valid.
        var expected = Files();
        foreach (string folder in new[] { "reference/B01", "datasets/B01" })
        foreach (string path in Directory.EnumerateFileSystemEntries(Path.Combine(root, folder)))
            if (!expected.ContainsKey(folder + "/" + Path.GetFileName(path)))
                throw new InvalidDataException($"Unerwarteter Eintrag {path}.");

        foreach (var (name, bytes) in expected)
        {
            string path = Path.Combine(root, name);
            if (new FileInfo(path).Length != bytes.Length)
                throw new InvalidDataException($"Falsche Länge für {name}.");
            byte[] actual = File.ReadAllBytes(path);
            if (name.EndsWith(".words.bin", StringComparison.Ordinal))
                CheckWords(actual, expected[name.Replace(".words.bin", ".full.bin")].Length);
            if (!actual.AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"Abweichung in {name}.");
        }
    }

    // Machine-specific build provenance stays outside the immutable data.
    public static string Provenance(string root)
    {
        var assembly = typeof(B01).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return JsonSerializer.Serialize(new
        {
            Dataset = "B01", Cases = 12, Revision,
            BenchHead = version?.Split('+').ElementAtOrDefault(1),
            RunnerSha256 = Archive.Hash(assembly.Location), ManifestSha256 = Archive.Hash(Path.Combine(root, Manifest)),
            Runtime = RuntimeInformation.FrameworkDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            OS = RuntimeInformation.OSDescription
        });
    }
}
