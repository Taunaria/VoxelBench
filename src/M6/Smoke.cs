using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoxelBench.Spatial;

namespace VoxelBench.M6;

internal sealed record SmokeRun(string Profile, Guid Id, DateTimeOffset Start, DateTimeOffset End, string Build,
    string DllSha256, string Hardware, string Runtime, string Load, long Frequency, int Seed,
    string SeamSha256, Trial[] Trials);

internal static class Smoke
{
    internal static IEnumerable<(Variant Kind, int Series)> Order()
    {
        var variants = Enum.GetValues<Variant>();
        for (int series = 1; series <= 5; series++)
            foreach (var v in series % 2 == 1 ? variants : variants.Reverse())
                yield return (v, series);
    }

    internal static string Output(ProcessStartInfo info) => Output(info, out _);

    internal static string Output(ProcessStartInfo info, out string error)
    {
        info.RedirectStandardError = true;
        info.RedirectStandardOutput = true;
        info.UseShellExecute = false;
        using var process = Process.Start(info) ?? throw new IOException("Prozessstart fehlgeschlagen.");
        var errors = process.StandardError.ReadToEndAsync();
        string result = process.StandardOutput.ReadToEnd();
        error = errors.GetAwaiter().GetResult();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidDataException($"{info.FileName} Exit {process.ExitCode} {error}");
        return result.Trim();
    }

    internal static string Export(string directory)
    {
#if DEBUG
        throw new InvalidDataException("M6 benötigt Release.");
#else
        var start = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var assembly = typeof(Smoke).Assembly;
        string dll = assembly.Location;
        string hash = Archive.Hash(dll);
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        string hardware = $"{RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · " +
            $"{Environment.ProcessorCount} CPUs · {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes} B GC limit";
        if (OperatingSystem.IsMacOS())
            hardware += " · " + Output(new("/usr/sbin/sysctl", "-n machdep.cpu.brand_string"));
        string load = OperatingSystem.IsWindows() ? "k.A." : Output(new("uptime"));
        M5Seam.Export(directory);
        string seam = Archive.Hash(Path.Combine(directory, "seam.json"));
        var trials = new List<Trial>();
        foreach (var (kind, series) in Order())
        {
            bool mac = OperatingSystem.IsMacOS();
            var info = new ProcessStartInfo(mac ? "/usr/bin/time" : "dotnet")
            {
                Environment = { ["DOTNET_TieredCompilation"] = "0" }
            };
            if (mac)
            {
                info.ArgumentList.Add("-l");
                info.ArgumentList.Add("dotnet");
                info.Environment["LC_ALL"] = "C";
            }
            foreach (var arg in new[] { dll, "m6-probe", kind.ToString(), series.ToString() })
                info.ArgumentList.Add(arg);
            var trial = JsonSerializer.Deserialize<Trial>(Output(info, out string diagnostics));
            if (trial == null || trial.Series != series || trial.Variant != kind.ToString())
                throw new InvalidDataException($"M6 {series} {kind} fehlt.");
            if (mac)
            {
                var rss = Regex.Match(diagnostics, @"(\d+)\s+maximum resident set size");
                trial = trial with { PeakBytes = long.TryParse(rss.Groups[1].Value, out long peak) && peak > 0 ? peak : null };
            }
            trials.Add(trial);
        }
        if (Archive.Hash(dll) != hash) throw new InvalidDataException("M6 Build während des Laufs geändert.");
        var run = new SmokeRun("m6-v1", id, start, DateTimeOffset.UtcNow, version, hash, hardware,
            RuntimeInformation.FrameworkDescription, load, Stopwatch.Frequency, Scenario.Seed, seam, trials.ToArray());
        var path = Path.Combine(directory, "raw.json");
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(run));
        var report = Results.Analyze(run, Archive.Hash(path));
        File.WriteAllBytes(Path.Combine(directory, "summary.json"), JsonSerializer.SerializeToUtf8Bytes(report));
        return Results.Text(report);
#endif
    }
}
