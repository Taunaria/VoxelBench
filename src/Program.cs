using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoxelBench;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["m1"])
{
    VoxelBench.Spatial.M1Table.Write(Console.Out);
    return 0;
}

if (args is ["m2"])
{
    VoxelBench.Spatial.M2Table.Write(Console.Out);
    return 0;
}

if (args is ["m3"])
{
    VoxelBench.Spatial.M3Table.Write(Console.Out);
    return 0;
}

if (args is ["m4"])
{
    VoxelBench.Spatial.M4Table.Write(Console.Out);
    return 0;
}

bool m7 = args is ["m7"] or ["m7", "smoke" or "matrix"] or ["m7-probe", "smoke" or "matrix", "1" or "2" or "3" or "4" or "5"];
bool d3probe = args is ["d3-probe" or "d3-range-probe", _, _, _] && int.TryParse(args[2], out _) && int.TryParse(args[3], out _);
bool m6 = args is ["m6"] or ["m6-probe", _, _];
bool m5 = args is ["m5"] or ["m5", "verify", _];
bool va2 = args is ["va2", "smoke" or "matrix", _, ..] &&
    int.TryParse(args[2], out int vaSeries) && vaSeries is >= 1 and <= 24 &&
    (args.Length == 3 || (args.Length == 4 && args[1] == "matrix"));
bool player = args is ["player", _];
bool a5 = args is ["a5", _, _, _, _] && long.TryParse(args[2], out _) && long.TryParse(args[3], out _) && int.TryParse(args[4], out _);
bool a4 = args is ["a4", _];
bool a3 = args is ["a3", _];
bool a2 = args is ["a2", "generate" or "verify", _, _, _];
bool a1 = args is ["a1", "generate" or "verify", _, _];
bool b01 = args is ["b01", "generate" or "verify", _];
bool html = args is ["report", _, _];
bool chunks = args is ["chunks", _];
bool memory = args is ["memory", _];
bool matrix = args is ["matrix" or "long-pilot" or "long-matrix", _];
bool conversions = args is ["import", _] ||
    (args is ["import", _, "Release" or "Debug", var value] && long.TryParse(value, out var ram) && ram > 0);
if (!d3probe && !m7 && !m6 && !m5 && !va2 && !chunks && !matrix && !conversions && !memory && !html && !b01 && !a1 && !a2 && !a3 && !a4 && !a5 && !player)
{
    Console.Error.WriteLine("Aufruf: VoxelBench import <datei.jsonl> [Release|Debug RAM-in-Bytes]");
    Console.Error.WriteLine("        VoxelBench m1");
    Console.Error.WriteLine("        VoxelBench m2");
    Console.Error.WriteLine("        VoxelBench m3");
    Console.Error.WriteLine("        VoxelBench m4");
    Console.Error.WriteLine("        VoxelBench m5 [verify <seam.json>]");
    Console.Error.WriteLine("        VoxelBench m6");
    Console.Error.WriteLine("        VoxelBench m7 [smoke|matrix]");
    Console.Error.WriteLine("        VoxelBench d3-probe <D1-Datei> <Wiederholungen> <Serie 1..24>");
    Console.Error.WriteLine("        VoxelBench va2 smoke|matrix <1..24> [Welt bei matrix]");
    Console.Error.WriteLine("        VoxelBench chunks <report-full.json>");
    Console.Error.WriteLine("        VoxelBench memory <memory.jsonl>");
    Console.Error.WriteLine("        VoxelBench matrix|long-pilot|long-matrix <Messverzeichnis>");
    Console.Error.WriteLine("        VoxelBench report <Archivwurzel> <Ausgabe.html>");
    Console.Error.WriteLine("        VoxelBench b01 generate|verify <Wurzel>");
    Console.Error.WriteLine("        VoxelBench a1 generate|verify <B01-Wurzel> <Name>");
    Console.Error.WriteLine("        VoxelBench a2 generate|verify <B01-Wurzel> <A1-Name> <A2-Name>");
    Console.Error.WriteLine("        VoxelBench a3 <a3.jsonl>");
    Console.Error.WriteLine("        VoxelBench a4 <a4.jsonl>");
    Console.Error.WriteLine("        VoxelBench a5 <a5.jsonl> <gehalten-B> <Spitze-B> <erwartete Zugriffe>");
    Console.Error.WriteLine("        VoxelBench player <smoke.json>");
    return 2;
}

try
{
    if (d3probe)
    {
        Console.WriteLine(JsonSerializer.Serialize(VoxelBench.D3.FieldProbe.Measure(args[1], int.Parse(args[2]), int.Parse(args[3]), args[0] == "d3-range-probe")));
        return 0;
    }
    if (m7)
    {
        bool full = args.ElementAtOrDefault(1) == "matrix";
        if (args[0] == "m7-probe")
            Console.WriteLine(JsonSerializer.Serialize(VoxelBench.M7.Probe.Run(full, int.Parse(args[2]))));
        else
        {
            string path = Archive.M7Run(full);
            Console.WriteLine(File.ReadAllText(path));
            Console.WriteLine(Path.GetFullPath(path));
        }
        return 0;
    }
    if (m6)
    {
        if (args.Length == 1)
        {
            string path = Archive.M6Smoke("artifacts/m6");
            Console.WriteLine(File.ReadAllText(path));
            Console.WriteLine(Path.GetFullPath(path));
        }
        else
        {
            if (!Enum.TryParse<VoxelBench.M6.Variant>(args[1], out var kind) || !Enum.IsDefined(kind) ||
                !int.TryParse(args[2], out int series) || series is < 1 or > 5)
                return 2;
            Console.WriteLine(JsonSerializer.Serialize(VoxelBench.M6.Probe.Run(kind, series)));
        }
        return 0;
    }
    if (m5)
    {
        if (args.Length == 1)
        {
            string path = Archive.Seam("artifacts/m5");
            Console.WriteLine(File.ReadAllText(path));
            Console.WriteLine(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "seam.json")));
        }
        else Console.WriteLine(VoxelBench.Spatial.M5Seam.Verify(args[2]));
        return 0;
    }
    if (va2)
    {
        VoxelBench.VA2.Probe.Run(args[1], int.Parse(args[2]), args.ElementAtOrDefault(3));
        return 0;
    }
    if (a2)
    {
        Console.WriteLine(A2.Run(args[2], args[3], args[4], generate: args[1] == "generate"));
        return 0;
    }
    if (a1)
    {
        Console.WriteLine(A1.Run(args[2], args[3], generate: args[1] == "generate"));
        return 0;
    }
    if (b01)
    {
        if (args[1] == "generate") B01.Generate(args[2]);
        B01.Verify(args[2]);
        Console.WriteLine(B01.Provenance(args[2]));
        return 0;
    }
    if (html)
    {
        Console.WriteLine(HtmlReport.Write(args[1], args[2]));
        return 0;
    }
    var report = matrix ? args[0] switch
        {
            "long-pilot" => Archive.Matrix(args[1], "artifacts/long-pilots", "pilot"),
            "long-matrix" => Archive.Matrix(args[1], "artifacts/long-matrices", "long"),
            _ => Archive.Matrix(args[1], "artifacts/matrices")
        }
        : a5 ? Archive.Selection(args[1], "artifacts/a5", new(long.Parse(args[2]), long.Parse(args[3]), int.Parse(args[4])))
        : a4 ? Archive.Conversions(args[1], "artifacts/a4")
        : a3 ? Archive.AdaptiveMemory(args[1], "artifacts/a3")
        : player ? Archive.Player(args[1], "artifacts/players")
        : memory ? Archive.Memory(args[1], "artifacts/memory")
        : chunks ? Archive.Chunks(args[1], "artifacts/chunks")
        : Archive.Import(args[1], "artifacts/runs", args.ElementAtOrDefault(2), args.ElementAtOrDefault(3));
    Console.WriteLine(File.ReadAllText(report));
    Console.WriteLine(Path.GetFullPath(report));
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                          or JsonException or ArgumentException)
{
    Console.Error.WriteLine($"{(m7 ? "M7" : m6 ? "M6" : m5 ? "M5" : va2 ? "VA2" : a2 ? "A2" : a1 ? "A1" : b01 ? "B01" : html ? "Bericht" : "Import")} fehlgeschlagen: {ex.Message}");
    return 1;
}

namespace VoxelBench
{
    internal static class Archive
    {
        internal static string M7Run(bool full) => Publish("artifacts/m7", dir => M7.Results.Export(dir, full));

        internal static string M6Smoke(string root) => Publish(root, M6.Smoke.Export);

        internal static string Seam(string root) => Publish(root, Spatial.M5Seam.Export);

        public static string Import(string input, string root, string? configuration = null, string? ram = null)
            => Publish(root, directory =>
            {
                var raw = Path.Combine(directory, "raw.jsonl");
                File.Copy(input, raw);
                var run = Runner.Read(File.ReadLines(raw, new UTF8Encoding(false, true)));
                return $"JSONL SHA256 {Hash(raw)}\n" +
                    $"Messrechner (angegeben): Konfiguration {configuration ?? "k.A."}, RAM [B] {ram ?? "k.A."}\n" +
                    run.Report();
            });

        public static string Player(string input, string root)
            => Publish(root, directory =>
            {
                var raw = Path.Combine(directory, "smoke.json");
                File.Copy(input, raw);
                return PlayerReport.Read(raw, Hash(raw));
            });

        public static string Selection(string input, string root, A5.Scenario limits)
            => Publish(root, directory =>
            {
                File.Copy(input, Path.Combine(directory, "a5.jsonl"));
                return A5.Export(directory, limits);
            });

        public static string Conversions(string input, string root)
            => Publish(root, directory =>
            {
                File.Copy(input, Path.Combine(directory, "a4.jsonl"));
                return A4.Export(directory);
            });

        public static string AdaptiveMemory(string input, string root)
            => Publish(root, directory =>
            {
                File.Copy(input, Path.Combine(directory, "a3.jsonl"));
                return A3.Export(directory);
            });

        public static string Memory(string input, string root)
            => Publish(root, directory =>
            {
                var raw = Path.Combine(directory, "memory.jsonl");
                File.Copy(input, raw);
                return MemoryReport.Read(raw, Hash(raw), Path.Combine(directory, "summary.json"));
            });

        public static string Chunks(string input, string root)
            => Publish(root, directory =>
            {
                var raw = Path.Combine(directory, "raw.json");
                File.Copy(input, raw);
                File.Copy(input + ".check.json", raw + ".check.json");
                return ChunkReport.Read(raw, Hash(raw));
            });

        public static string Matrix(string input, string root, string? profile = null)
            => Publish(root, directory =>
            {
                var raw = Directory.CreateDirectory(Path.Combine(directory, "raw")).FullName;
                foreach (var file in Directory.EnumerateFiles(input))
                {
                    if (!file.EndsWith(".json", StringComparison.Ordinal) &&
                        !file.EndsWith(".json.log", StringComparison.Ordinal))
                        throw new InvalidDataException($"Unerwartete Matrixdatei: {Path.GetFileName(file)}.");
                    File.Copy(file, Path.Combine(raw, Path.GetFileName(file)));
                }
                return ChunkReport.Matrix(raw, profile);
            });

        internal static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        private static string Publish(string root, Func<string, string> read)
        {
            var id = Guid.NewGuid().ToString("N");
            var directory = Path.Combine(root, id);
            var pending = Directory.CreateDirectory(directory + ".partial");
            try
            {
                var report = read(pending.FullName);
                var version = typeof(Archive).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                using (var writer = new StreamWriter(Path.Combine(pending.FullName, "report.txt")))
                {
                    writer.WriteLine($"Lauf {id} | Import UTC {DateTimeOffset.UtcNow:O}");
                    writer.Write($"VoxelBench {version} | {report}");
                }
                Directory.Move(pending.FullName, directory);
                return Path.Combine(directory, "report.txt");
            }
            finally
            {
                if (Directory.Exists(pending.FullName)) pending.Delete(true);
            }
        }
    }
}
