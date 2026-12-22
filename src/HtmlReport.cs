using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static VoxelBench.MemoryReport;

namespace VoxelBench;

internal record Observation(int Edge, string Pattern, string Type, string Operation, string Variant,
    string Seed, Metric[] Metrics, string Detail, string[] Warnings, bool Excluded = false);

internal record ReportRun(string Profile, DateTimeOffset Utc, string Revision, string Hardware,
    string Runtime, string Method, string Hash, string Id, List<Observation> Rows)
{
    public List<string> Imports { get; } = [];
}

internal record Catalog(List<ReportRun> Runs, List<string> Issues);

internal static class HtmlReport
{
    private static readonly string[] Folders = ["runs", "chunks", "matrices", "long-pilots", "long-matrices", "memory", "a3", "a4", "m6"];

    public static string Write(string root, string output)
    {
        if (!Path.GetExtension(output).Equals(".html", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Ausgabedatei mit Endung .html angeben.");
        var catalog = Scan(root);
        using var resource = typeof(HtmlReport).Assembly.GetManifestResourceStream("VoxelBench.Report.html")!;
        using var reader = new StreamReader(resource);
        // Keep the default JSON encoder: '<' in archive text must never close the script element.
        var data = JsonSerializer.Serialize(catalog, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        var html = reader.ReadToEnd().Replace("/*ARCHIVE*/", data, StringComparison.Ordinal);
        var path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(temporary, html);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
        return path;
    }

    internal static Catalog Scan(string root)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Archivwurzel fehlt.");
        var runs = new Dictionary<string, ReportRun>();
        var issues = new List<string>();
        var conflicts = new HashSet<string>();
        foreach (var folder in Folders)
        {
            var parent = Path.Combine(root, folder);
            if (!Directory.Exists(parent)) continue;
            foreach (var dir in Directory.GetDirectories(parent).Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(dir);
                string origin = $"{folder}/{name}";
                try
                {
                    if (name.EndsWith(".partial", StringComparison.Ordinal) || !File.Exists(Path.Combine(dir, "report.txt")))
                        throw new InvalidDataException("Unvollständiger Import.");
                    var run = folder switch
                    {
                        "runs" => Conversions(dir),
                        "m6" => M6.Results.ForHtml(dir),
                        "a4" => A4.ForHtml(dir),
                        "a3" => A3.ForHtml(dir),
                        "memory" => Memory(dir),
                        _ => ChunkReport.ForHtml(dir, folder)
                    };
                    if (runs.TryGetValue(run.Hash, out var previous))
                    {
                        if (run.Id != previous.Id || run.Utc != previous.Utc || run.Profile != previous.Profile ||
                            run.Method != previous.Method || run.Revision != previous.Revision)
                        {
                            conflicts.Add(previous.Id);
                            conflicts.Add(run.Id);
                            issues.Add($"{origin} · Widersprüchliche Belege für dieselben Rohdaten.");
                        }
                        previous.Imports.Add(origin);
                    }
                    else
                    {
                        run.Imports.Add(origin);
                        runs.Add(run.Hash, run);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or JsonException or ArgumentException or FormatException or OverflowException)
                {
                    issues.Add($"{origin} · {ex.Message}");
                }
            }
        }
        foreach (var group in runs.Values.GroupBy(r => r.Id).Where(g => g.Count() > 1))
        {
            conflicts.Add(group.Key);
            issues.Add($"Lauf {group.Key} · Abweichende Rohdaten unter derselben Lauf-ID.");
        }
        return new(runs.Values.Where(r => !conflicts.Contains(r.Id))
            .OrderBy(r => r.Utc).ThenBy(r => r.Hash, StringComparer.Ordinal).ToList(), issues);
    }

    internal static Metric Distribution(string name, string unit, double[] samples)
    {
        double mean = samples.Average();
        double sd = Math.Sqrt(samples.Sum(v => (v - mean) * (v - mean)) / (samples.Length - 1));
        if (!double.IsFinite(sd)) throw new InvalidDataException("Ungültige Streuung.");
        return new(name, unit, samples.Length, Pair.Median(samples), sd);
    }

    private static ReportRun Conversions(string dir)
    {
        string path = Path.Combine(dir, "raw.jsonl");
        string hash = Archive.Hash(path);
        var metadata = File.ReadLines(Path.Combine(dir, "report.txt")).Take(3).ToArray();
        if (metadata.ElementAtOrDefault(1)
            ?.EndsWith("JSONL SHA256 " + hash, StringComparison.Ordinal) != true)
            throw new InvalidDataException("JSONL-Prüfsumme stimmt nicht.");
        var run = Runner.Read(File.ReadLines(path, new UTF8Encoding(false, true)));
        var h = run.Header;
        var rows = new List<Observation>();
        var runtimes = new HashSet<string>();
        foreach (var row in run.Pairs.SelectMany(p => new[] { p.Optimized, p.Naive }).Concat(run.Accesses))
        {
            string unit = row.Unit == "access" ? "Zugriff" : "Chunk";
            string variant = row.Unit == "access" ? row.Mode[..4] :
                row.Mode.StartsWith("Naive", StringComparison.Ordinal) ? "Naiv" : "Optimiert";
            string op = row.Unit == "access" ? row.Mode[4..] : variant == "Naiv" ? row.Mode[5..] : row.Mode;
            runtimes.Add(row.Runtime ?? "k.A.");
            rows.Add(new(row.Edge, row.Pattern, row.Type, op, variant, run.Seed(row),
                [Distribution("Zeit", "ns/" + unit, row.Samples.Select(s => s.Nanoseconds).ToArray()),
                 Distribution("Allokation", "B/" + unit, row.Samples.Select(s => s.AllocatedBytes).ToArray()),
                 new("PeakRss", "B/Prozess", 1, row.PeakResidentBytes, null)],
                $"{row.Iterations} Iterationen · {row.Os} {row.Architecture} · {row.Runtime}", []));
        }
        return new(h.Smoke ? "P0 · Smoke" : "P0 · Diagnose", h.StartedUtc.ToUniversalTime(),
            h.GitHead ?? "k.A.", $"{h.Cpu ?? "k.A."} · {h.Host ?? "k.A."}", string.Join(", ", runtimes),
            $"JSONL · {metadata.ElementAtOrDefault(2) ?? "k.A."} · Tiered Compilation {h.TieredCompilation?.ToString() ?? "k.A."} · " +
            $"Quelle {h.SourceSha256 ?? "k.A."} · DLL {h.DllSha256 ?? "k.A."} · Diff {h.GitDiffSha256}",
            hash, hash, rows);
    }

    private static ReportRun Memory(string dir)
    {
        string path = Path.Combine(dir, "memory.jsonl");
        string hash = Archive.Hash(path);
        var s = MemoryReport.Analyze(path, hash).Summary;
        if (!File.ReadAllBytes(Path.Combine(dir, "summary.json")).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(s)))
            throw new InvalidDataException("summary.json weicht von den geprüften Rohdaten ab.");
        var h = s.Context;
        var rows = new List<Observation>();
        foreach (var c in s.Cases)
        {
            var groups = c.Metrics.GroupBy(m => m.Name switch
            {
                "Create" => "Aufbau",
                "PeakRss" => "Prozessspitze",
                _ when m.Unit is "B/Chunk" or "B/Zelle" => "Speicher",
                _ => m.Name
            });
            foreach (var group in groups)
            {
                var metrics = group.Select(m => m.Unit != "B/Aufruf" ? m : m with
                {
                    Unit = c.Type == "uint32" ? "B/4096 Zugriffe" : m.Name == "IsSet" ? "B/1024 Abfragen" : "B/Chunk"
                }).ToArray();
                rows.Add(new(c.Edge, c.Pattern, c.Type, group.Key, c.Variant, c.Seed ?? "nicht verwendet", metrics,
                    $"{c.Occupied}/{c.Cells} belegt · N={c.N} Instanzen · {c.Creation}", c.Warnings.ToArray()));
            }
        }
        return new("P5 · Speicher", h.StartedUtc.ToUniversalTime(), h.Revision,
            $"{h.CPU} {h.Architecture} · {h.OS} · {h.RamBytes} B RAM", s.Runtime,
            $"{h.Profile} · {h.Configuration} · Server GC {s.ServerGC} · BenchHead {h.BenchHead} · Runner {h.RunnerSha256}",
            hash, h.RunId.ToString("N"), rows);
    }
}

internal static partial class ChunkReport
{
    internal static ReportRun ForHtml(string dir, string folder)
    {
        var pairs = new List<(Result Pair, bool Stable, string[] Warnings)>();
        string? profile = folder switch { "long-matrices" => "long", "long-pilots" => "pilot", _ => null };
        if (folder == "chunks")
        {
            var raw = Path.Combine(dir, "raw.json");
            pairs.Add((Validate(raw, Archive.Hash(raw)), false, ["Einzelpaar · 11 weitere Fälle fehlen."]));
        }
        else
            ReadMatrix(Path.Combine(dir, "raw"), profile, (r, stable, warnings) => pairs.Add((r, stable, warnings)));

        var first = pairs[0].Pair;
        var host = first.Export.HostEnvironmentInfo;
        var hashes = pairs.Select(p => p.Pair.Check.Sha256).Order(StringComparer.Ordinal);
        string hash = pairs.Count == 1 ? first.Check.Sha256 :
            Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(hashes))));
        var rows = new List<Observation>();
        foreach (var (pair, stable, warnings) in pairs)
        {
            var check = pair.Check;
            bool excluded = profile != null && !stable;
            string unit = check.Access ? "1024 Abfragen" : "Chunk";
            foreach (var row in new[] { pair.Binary, pair.Full })
            {
                var stats = row.Statistics;
                var time = new Metric("Zeit", "ns/" + unit, stats.N, stats.Median, stats.StandardDeviation);
                string detail = !check.Access ? "Ganzer Chunk" :
                    check.CellsChecked == 512 ? "512 Zellen je zweimal" : "Erstes Viertel der 4096 Zellen";
                if (profile != null)
                {
                    var launches = Analyze(row.Measurements);
                    time = HtmlReport.Distribution("Zeit", "ns/" + unit, launches.Select(l => l.Median).ToArray());
                    detail += " · 3 Startmediane aus je 15 Iterationen · " + string.Join(" · ", launches.Select(l =>
                        $"Start {l.Index} ab {l.MinimumMs:F2} ms, Median {l.Median:G6}, SD {l.Deviation:G6} ns/{unit}"));
                }
                long? bytes = row.Memory?.BytesAllocatedPerOperation;
                rows.Add(new(int.Parse(check.SizeLabel.Split('x')[0]), check.Pattern, "bool", check.Operation,
                    row.Method.Split('_')[0], "offset=0",
                    [time, new("Allokation", "B/" + unit, bytes.HasValue ? 1 : 0, bytes, null)],
                    detail, warnings, excluded));
            }
        }
        string label = folder switch
        {
            "chunks" => "P1 · Einzelpaar", "matrices" => "P3 · Kurzdiagnose",
            "long-pilots" => "P4 · Pilot", _ => "P4 · Langmessung"
        };
        return new(label, pairs.Min(p => p.Pair.Check.StartedUtc).ToUniversalTime(), first.Check.Revision,
            $"{host.ProcessorName} {host.Architecture} · {host.OsVersion}", host.RuntimeVersion,
            $"BDN {host.BenchmarkDotNetVersion} · {host.Configuration} · SDK {host.DotNetCliVersion} · {first.Job} · " +
            $"{first.Binary.HardwareIntrinsics} " +
            (first.Check.BenchHead == null && first.Check.RunnerSha256 == null ? "" :
                $"· BenchHead {first.Check.BenchHead ?? "k.A."} · Runner {first.Check.RunnerSha256 ?? "k.A."}"),
            hash, first.Check.RunId?.ToString("N") ?? hash, rows);
    }
}
