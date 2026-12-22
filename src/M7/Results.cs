using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using static VoxelBench.M6.Smoke;

namespace VoxelBench.M7;

internal static class Results
{
    internal static void Validate(Series[] runs, bool full)
    {
        if (runs.Length != (full ? 5 : 1)) throw new InvalidDataException("M7 incomplete series");
        var expected = new Dictionary<string, Checkpoint[]>();
        for (int i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            if (run.Number != i + 1 || run.Start > run.End || i > 0 && run.Start < runs[i-1].End ||
                run.Calibration.Allocated != 64 * 4120 || run.Calibration.Held != run.Calibration.Allocated ||
                !run.Cases.Select(c => (c.Name, c.Edge, c.Step)).SequenceEqual(Probe.Order(full, i + 1)))
                throw new InvalidDataException("M7 series order or heap calibration");
            foreach (var c in run.Cases)
            {
                if (c.Replays.Length != (full ? 3 : 1)) throw new InvalidDataException("M7 incomplete replay");
                foreach (var r in c.Replays)
                {
                    expected.TryAdd(c.Name, r.States);
                    if (!r.States.Select(h => h.Step).SequenceEqual(Scenario.Steps) ||
                        !r.States.SequenceEqual(expected[c.Name]) || r.States.Any(h => h.SeamErrors != 0 || h.Squares != 32) ||
                        r.InitialBlocks != (c.Name == "Block48" ? 1 : 48) || r.LoadBytes <= 0 ||
                        r.Samples.Length != 12 || r.Samples.Any(m => m.Ticks <= 0 || m.Count <= 0))
                        throw new InvalidDataException($"M7 mismatch {c.Name} {c.Edge} {c.Step}");
                }
            }
        }
    }

    private static string Describe(double[] values)
    {
        if (values.Length == 1) return $"{values[0]:0.###}";
        double mean = values.Average();
        double sd = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1));
        return $"{Pair.Median(values):0.###} ± {sd:0.###}";
    }

    internal static string Report(Series[] runs, bool full)
    {
        Validate(runs, full);
        var text = new StringBuilder();
        text.AppendLine($"M7 OK · {(full ? "Matrix" : "Smoke")} · {runs[0].Cases.Length} Fälle je Serie · 0 Nahtfehler");
        text.AppendLine("Durchbruch nach Laden offen, nach Entfernen wieder Gelände. Alle Schichten gleich.");
        text.AppendLine($"Serien {runs.Length}, Folgen je Fall und Serie {(full ? 3 : 1)}. Median ± Stichproben-SD bei Wiederholung.");
        text.AppendLine("RAM = geschätzter gehaltener Heap vor Laden inkl. Index. Datei = vollständiger Ladezustand.");
        text.AppendLine("Diagnose ohne Leistungsfreigabe. Gleiche Kante und Verteilung paarweise vergleichen.");
        foreach (var group in runs.SelectMany(r => r.Cases).GroupBy(c => (c.Name, c.Edge, c.Step)))
        {
            var (name, edge, step) = group.Key;
            var replays = group.SelectMany(c => c.Replays).ToArray();
            var heap = group.Select(c => MemoryReport.Retained(c.Heap, Probe.Roots)).OfType<double>().ToArray();
            string held = heap.Length == runs.Length && heap.Max() - heap.Min() <= .05 * Pair.Median(heap)
                ? Describe(heap) : "k.A. (Heap instabil)";
            text.AppendLine();
            text.AppendLine($"{name} | Kante {edge} | {(step == 1 ? "Fine 0,5 m" : "Grid2m")} | aktive Bodenblöcke {replays[0].InitialBlocks} → {replays.Select(r => r.FinalBlocks).Distinct().Single()}");
            text.AppendLine($"RAM {held} B | Datei {replays.Select(r => r.LoadBytes).Distinct().Single()} B | Nutzdaten {group.First().Heap.PayloadBytes} B");
            foreach (var op in replays.SelectMany(r => r.Samples).GroupBy(m => m.Operation))
            {
                string unit = op.First().Count == 1 ? "Aktion" : "Zugriff";
                var times = op.Select(m => 1e9 * m.Ticks / Stopwatch.Frequency / m.Count).ToArray();
                var bytes = op.Select(m => (double)m.Allocated / m.Count).ToArray();
                text.AppendLine($"{op.Key} | {Describe(times)} ns/{unit} | {Describe(bytes)} B/{unit} allokiert");
            }
        }
        return text.ToString();
    }

    internal static string Export(string directory, bool full)
    {
#if DEBUG
        throw new InvalidDataException("M7 benötigt Release.");
#else
        if (!BitConverter.IsLittleEndian) throw new InvalidDataException("M7 benötigt Little Endian.");
        var assembly = typeof(Results).Assembly;
        string dll = assembly.Location, hash = Archive.Hash(dll);
        string cpu = OperatingSystem.IsMacOS() ? Output(new("/usr/sbin/sysctl", "-n machdep.cpu.brand_string"))
            : Environment.ProcessorCount.ToString();
        var start = DateTimeOffset.UtcNow;
        var runs = new List<Series>();
        var loads = new List<string>();
        string profile = full ? "matrix" : "smoke";
        for (int n = 1; n <= (full ? 5 : 1); n++)
        {
            loads.Add(OperatingSystem.IsWindows() ? "k.A." : Output(new("uptime")));
            var info = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { dll, "m7-probe", profile, n.ToString() },
                Environment = { ["DOTNET_TieredCompilation"] = "0" }
            };
            runs.Add(JsonSerializer.Deserialize<Series>(Output(info)) ?? throw new InvalidDataException("M7 series missing"));
        }
        if (Archive.Hash(dll) != hash) throw new InvalidDataException("M7 build changed");
        string report = Report(runs.ToArray(), full);
        string Write(string file, object data)
        {
            string path = Path.Combine(directory, file);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(data));
            return Archive.Hash(path);
        }
        string scenarios = Write("scenarios.json", runs[0].Cases.DistinctBy(c => c.Name)
            .Select(c => Scenario.Create(c.Name).Export(c.Replays[0].States)).ToArray());
        var raw = new
        {
            Profile = "m7-v1", Mode = profile, Start = start, End = DateTimeOffset.UtcNow,
            Build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            DllSha256 = hash, ScenariosSha256 = scenarios, Runtime = RuntimeInformation.FrameworkDescription,
            OS = RuntimeInformation.OSDescription, Arch = RuntimeInformation.ProcessArchitecture.ToString(),
            Cpu = cpu,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, Loads = loads, Stopwatch.Frequency,
            Probe.Roots, Warmup = 1, TieredCompilation = false, Runs = runs
        };
        return $"raw.json SHA256 {Write("raw.json", raw)}\nscenarios.json SHA256 {scenarios}\n" + report;
#endif
    }
}
