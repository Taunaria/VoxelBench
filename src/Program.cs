using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoxelBench;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is not ["import", _, ..] || args.Length is not (2 or 4) ||
    (args.Length == 4 && (args[2] is not ("Release" or "Debug") ||
        !long.TryParse(args[3], out var ram) || ram <= 0)))
{
    Console.Error.WriteLine("Aufruf: VoxelBench import <datei.jsonl> [Release|Debug RAM-in-Bytes]");
    return 2;
}

try
{
    var report = Archive.Import(args[1], "artifacts/runs", args.ElementAtOrDefault(2), args.ElementAtOrDefault(3));
    Console.WriteLine(File.ReadAllText(report));
    Console.WriteLine(Path.GetFullPath(report));
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                          or JsonException or ArgumentException)
{
    Console.Error.WriteLine($"Import fehlgeschlagen: {ex.Message}");
    return 1;
}

namespace VoxelBench
{
    internal static class Archive
    {
        public static string Import(string input, string root, string? configuration = null, string? ram = null)
        {
            var id = Guid.NewGuid().ToString("N");
            var directory = Path.Combine(root, id);
            var pending = Directory.CreateDirectory(directory + ".partial");
            try
            {
                var raw = Path.Combine(pending.FullName, "raw.jsonl");
                File.Copy(input, raw);
                var run = Runner.Read(File.ReadLines(raw, new UTF8Encoding(false, true)));
                string hash;
                using (var stream = File.OpenRead(raw))
                    hash = Convert.ToHexStringLower(SHA256.HashData(stream));
                var version = typeof(Archive).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                var header = $"""
                    Lauf {id} | Import UTC {DateTimeOffset.UtcNow:O}
                    VoxelBench {version} | JSONL SHA256 {hash}
                    Messrechner (angegeben): Konfiguration {configuration ?? "k.A."}, RAM [B] {ram ?? "k.A."}
                    """;
                using (var writer = new StreamWriter(Path.Combine(pending.FullName, "report.txt")))
                {
                    writer.WriteLine(header);
                    writer.Write(run.Report());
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
