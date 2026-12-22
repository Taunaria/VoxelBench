using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static VoxelBench.MemoryReport;

namespace VoxelBench;

internal static class A3
{
    // The full A2 manifest is embedded so later P6 reads need no external input paths.
    internal const string ManifestHash = "b7fabf820ffae3db2577dd4a7556565959d8dd1ffa4b91ab0c82c2b21e3f577a";
    internal record Header(Context Context, byte[] Manifest, string Load);
    internal record Heap(long Empty, long Single, long Both, long Released, long FirstAllocated, long SecondAllocated);
    internal record Probe(int Edge, string Variant, string InputSha256, bool SharedId, int N, int ProcessId,
        string Runtime, bool ServerGC, int PointerBytes, Control Control, int Occupied, int VerifiedCells,
        long PayloadBytes, long ObjectOverheadBytes, long ArrayOverheadBytes, long PlacementOverheadBytes,
        long TemporaryReadBytes, long EmptyCallBytes, Heap Heap);
    internal record Trial(Guid RunId, int Series, string Input, DateTimeOffset StartedUtc,
        DateTimeOffset EndedUtc, long? PeakRssBytes, Probe Probe);
    internal record Case(A2.Series Source, A2.Variant Layout, A1.Input Input)
    {
        public string Full => Input.Type == "bool" ? "FullBool" : "FullUInt32";
        public string Alternative => Input.Type == "bool" ? "Binary" : "Flex";
    }

    internal record Stats(int N, double? Median, double? SD, double? Range);
    internal record Comparison(string Name, string Unit, Stats Full, Stats Alternative, Stats Ratio,
        double?[] Ratios, string? Gap);
    internal record Result(string SourceId, int Edge, int? TargetPercent, int Occupied, int Cells,
        SortedDictionary<uint, int> Histogram, string Pattern, List<string> Aliases, A2.Structure Structure,
        A1.Input Input, string Full, string Alternative, string Creation, List<Comparison> Metrics);
    internal record Table(Context Context, DateTimeOffset EndedUtc, string Load, string Runtime, bool ServerGC,
        string RawSha256, string A2Sha256, int Seed, int Processes, List<Result> Cases);

    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static T Parse<T>(string line) where T : class =>
        JsonSerializer.Deserialize<T>(line, Strict) ?? throw new InvalidDataException("Leere A3-Zeile.");

    internal static IEnumerable<Case> Cases(byte[] manifest, bool smoke)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != ManifestHash)
            throw new InvalidDataException("Unbekanntes A2-Manifest.");
        using var doc = JsonDocument.Parse(manifest);
        var root = doc.RootElement;
        foreach (var source in root.GetProperty("Cases").Deserialize<A2.Series[]>()!)
        {
            if (smoke && (source.Edge != 8 || source.TargetPercent is not (0 or 50 or 100))) continue;
            foreach (var layout in source.Variants)
            {
                yield return new(source, layout, layout.Mask);
                yield return new(source, layout, layout.Materials);
            }
        }
        var control = root.GetProperty("MaterialControl").Deserialize<A2.Series>()!;
        foreach (var layout in control.Variants)
            yield return new(control, layout, layout.Materials);
    }

    internal static void Validate(Case item, Probe p)
    {
        int edge = item.Source.Edge, cells = edge * edge * edge;
        bool mask = item.Input.Type == "bool";
        long dense = cells * (mask ? 1 : 4);
        var h = p.Heap;
        if (p.Edge != edge || p.SharedId != !mask || p.Variant != item.Full && p.Variant != item.Alternative ||
            p.InputSha256 != item.Input.Sha256 || p.VerifiedCells != cells || p.Occupied != item.Source.Occupied ||
            p.N != (edge switch { 8 => 256, 16 => 64, _ => 8 }) || p.ProcessId <= 0 ||
            p.PointerBytes != 8 || string.IsNullOrWhiteSpace(p.Runtime) ||
            p.Control.Allocated != 64 * (4096 + 24) || p.Control.Held != p.Control.Allocated ||
            p.EmptyCallBytes != 0 || p.TemporaryReadBytes < 0 ||
            p.ObjectOverheadBytes <= 0 || p.ArrayOverheadBytes < 0 || p.PlacementOverheadBytes != 0 ||
            h.Empty <= 0 || h.Single <= 0 || h.Both <= 0 || h.Released <= 0 ||
            h.FirstAllocated < (double)p.PayloadBytes * p.N || h.SecondAllocated < (double)p.PayloadBytes * p.N)
            throw new InvalidDataException($"Ungültiger A3-Beleg für {item.Input.Path}.");
        bool validBuffer = p.Variant switch
        {
            "Binary" => p.PayloadBytes == PackedBytes(cells) + 1,
            "Flex" => p.PayloadBytes >= 4 && p.PayloadBytes <= 2 * dense && p.PayloadBytes % 4 == 0,
            _ => p.PayloadBytes == dense + (mask ? 1 : 4)
        };
        if (!validBuffer) throw new InvalidDataException("Ungültige A3-Puffergröße.");
    }

    private static double? Held(Probe p)
    {
        var h = p.Heap;
        return Retained(new Storage(p.Occupied, p.VerifiedCells * (p.Variant is "Binary" or "FullBool" ? 1 : 4),
            p.PayloadBytes, 0, 0, h.Empty, h.Single, h.Both, h.Released, h.FirstAllocated, h.SecondAllocated), p.N);
    }

    internal static Comparison Compare(string name, string unit, double?[] full, double?[] alternative)
    {
        if (full.Length != 5 || alternative.Length != 5) throw new InvalidDataException("Fünf Reihen erwartet.");
        Stats Summarize(double?[] series)
        {
            var values = series.OfType<double>().ToArray();
            if (values.Length != series.Length) return new(values.Length, null, null, null);
            var metric = HtmlReport.Distribution(name, unit, values);
            return new(metric.N, metric.Median, metric.SD, values.Max() - values.Min());
        }
        var a = Summarize(full);
        var b = Summarize(alternative);
        bool Unstable(Stats s) => name == "RetainedEstimate" && s.Range > .05 * s.Median;
        bool unstable = Unstable(a) || Unstable(b);
        var ratios = full.Zip(alternative, (x, y) => x > 0 ? y / x : null).ToArray();
        string? gap = name == "TemporaryCreate" ? "Temporärer Aufbauanteil nicht isolierbar" :
            a.N < 5 || b.N < 5 ? $"{name} · unvollständiges Messpaar oder unplausibler Wert" :
            unstable ? "Gehaltene Bytes streuen um mehr als 5 % des Medians" :
            full.Contains(0d) ? $"{name} · Verhältnis bei Full = 0 undefiniert" : null;
        if (Unstable(a)) a = new(a.N, null, null, null);
        if (Unstable(b)) b = new(b.N, null, null, null);
        if (unstable) Array.Clear(ratios);
        return new(name, unit, a, b, Summarize(ratios), ratios, gap);
    }

    private static Result Summarize(Case item, Dictionary<(string, string, int), Trial> rows)
    {
        var metrics = new List<Comparison>();
        void Add(string name, string unit, Func<Trial, double?> select)
        {
            double?[] Values(string variant) => Enumerable.Range(1, 5).Select(series =>
                rows.TryGetValue((item.Input.Path, variant, series), out var t) ? select(t) : null).ToArray();
            metrics.Add(Compare(name, unit, Values(item.Full), Values(item.Alternative)));
        }
        Add("RetainedEstimate", "B/Chunk", t => Held(t.Probe));
        Add("Payload", "B/Chunk", t => t.Probe.PayloadBytes);
        Add("MetadataEstimate", "B/Chunk", t => t.Probe.ObjectOverheadBytes + (double)t.Probe.ArrayOverheadBytes);
        Add("Create", "B/Chunk", t =>
            (t.Probe.Heap.FirstAllocated + (double)t.Probe.Heap.SecondAllocated) / (2 * t.Probe.N));
        Add("TemporaryRead", "B/Volumendurchlauf", t => t.Probe.TemporaryReadBytes);
        Add("TemporaryCreate", "B/Chunk", _ => null);
        Add("PeakRss", "B/Prozess", t => t.PeakRssBytes);
        var s = item.Source;
        var v = item.Layout;
        return new(s.SourceId, s.Edge, s.TargetPercent, s.Occupied, s.Edge * s.Edge * s.Edge, s.Histogram,
            v.Pattern, v.Aliases, v.Structure, item.Input, item.Full, item.Alternative,
            item.Alternative == "Flex" ? "ToFlex aus vorhandenem Full" : "Aufbau und Befüllung", metrics);
    }

    internal static Table Analyze(string path)
    {
        var lines = File.ReadLines(path, new UTF8Encoding(false, true)).Take(2363).ToArray();
        if (lines.Length is < 3 or > 2362) throw new InvalidDataException("Leerer oder zu großer A3-Lauf.");
        var header = Parse<Header>(lines[0]);
        var h = header.Context;
        var end = Parse<End>(lines[^1]);
        if (h.Profile is not ("a3-smoke-v1" or "a3-benchmark-v1") || h.RunId == Guid.Empty ||
            h.Revision != B01.Revision || h.Configuration != "Release" || h.TieredCompilation ||
            h.BenchHead.Length != 40 || h.RunnerSha256.Length != 64 || !(h.BenchHead + h.RunnerSha256).All(Uri.IsHexDigit) ||
            h.RamBytes <= 0 || new[] { h.CPU, h.Architecture, h.OS, header.Load }.Any(string.IsNullOrWhiteSpace) ||
            h.StartedUtc == default || end.RunId != h.RunId || end.EndedUtc <= h.StartedUtc)
            throw new InvalidDataException("Ungültiger A3-Laufkontext.");
        var cases = Cases(header.Manifest, h.Profile == "a3-smoke-v1").ToDictionary(c => c.Input.Path);
        var rows = new Dictionary<(string, string, int), Trial>();
        var processes = new HashSet<int>();
        var last = h.StartedUtc;
        Probe? first = null;
        int series = 1;
        foreach (var line in lines[1..^1])
        {
            var r = Parse<Trial>(line);
            var p = r.Probe;
            first ??= p;
            if (r.RunId != h.RunId || r.Series < series || r.Series > 5 || r.PeakRssBytes <= 0 ||
                r.StartedUtc < last || r.EndedUtc <= r.StartedUtc || r.EndedUtc > end.EndedUtc ||
                p.Runtime != first.Runtime || p.ServerGC != first.ServerGC || !processes.Add(p.ProcessId) ||
                !cases.TryGetValue(r.Input, out var item) || !rows.TryAdd((r.Input, p.Variant, r.Series), r))
                throw new InvalidDataException("Fremde, doppelte oder überlappende A3-Messung.");
            Validate(item, p);
            string second = r.Series % 2 == 1 ? item.Alternative : item.Full;
            if (second != p.Variant && rows.ContainsKey((r.Input, second, r.Series)))
                throw new InvalidDataException("Falsche Reihenfolge im A3-Paar.");
            series = r.Series;
            last = r.EndedUtc;
        }
        foreach (var group in rows.Values.GroupBy(r => (r.Input, r.Probe.Variant)))
            if (group.Select(r => (r.Probe.PayloadBytes, r.Probe.ObjectOverheadBytes, r.Probe.ArrayOverheadBytes))
                .Distinct().Count() != 1)
                throw new InvalidDataException("Inkonsistentes A3-Speichermodell.");
        return new(h, end.EndedUtc, header.Load, first!.Runtime, first.ServerGC, Archive.Hash(path),
            ManifestHash, 1092, rows.Count, cases.Values.Select(c => Summarize(c, rows)).ToList());
    }

    internal static string Export(string directory)
    {
        var table = Analyze(Path.Combine(directory, "a3.jsonl"));
        File.WriteAllBytes(Path.Combine(directory, "summary.json"), JsonSerializer.SerializeToUtf8Bytes(table));
        var report = new StringBuilder();
        report.AppendLine($"{table.Context.Profile} · {table.Context.RunId} · {table.Processes}/{10 * table.Cases.Count} Prozesse");
        report.AppendLine($"a3.jsonl SHA256 {table.RawSha256}");
        report.AppendLine("Gehaltene B/Chunk geschätzt · Alternative / Full je Reihe · Median ± Stichproben-SD");
        report.AppendLine("Keine Umschaltschwelle. Kurze Probeläufe dienen nur zur Kontrolle.");
        report.AppendLine("Aufbau inklusive temporärer Anteile. Nur der Lesedurchgang ist separat messbar.");
        report.AppendLine("Nutzdaten und Metadaten sind Modellwerte. RSS umfasst den gesamten Prozess.");
        static string Show(Stats s) => s.Median.HasValue ? $"{s.Median:G7} ± {s.SD:G4}" : "–";
        foreach (var c in table.Cases)
        {
            var m = c.Metrics[0];
            report.AppendLine($"{c.SourceId} {c.Pattern} {c.Input.Type} {c.Occupied}/{c.Cells} | " +
                $"{c.Full} {Show(m.Full)} | {c.Alternative} {Show(m.Alternative)} | {Show(m.Ratio)} (n={m.Ratio.N})");
            foreach (var metric in c.Metrics.Where(x => x.Gap != null && x.Name != "TemporaryCreate"))
                report.AppendLine($"  {metric.Gap}");
        }
        return report.ToString();
    }

    internal static ReportRun ForHtml(string dir)
    {
        var table = Analyze(Path.Combine(dir, "a3.jsonl"));
        if (!File.ReadAllBytes(Path.Combine(dir, "summary.json")).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(table)))
            throw new InvalidDataException("A3-Tabelle weicht von den Rohdaten ab.");
        var rows = new List<Observation>();
        foreach (var c in table.Cases)
        {
            void Add(string label, string creation, Func<Comparison, Stats> select, bool ratio = false)
            {
                var metrics = c.Metrics.Select(m =>
                {
                    var s = select(m);
                    return new Metric(m.Name, ratio ? "Faktor" : m.Unit, s.N, s.Median, s.SD);
                }).ToArray();
                rows.Add(new(c.Edge, c.Pattern, c.Input.Type, c.TargetPercent is null ? "Materialkontrolle" : $"{c.TargetPercent} %",
                    label, "1092", metrics, $"{c.Occupied}/{c.Cells} belegt · {creation} · {c.Input.Sha256}",
                    c.Metrics.Select(m => m.Gap).OfType<string>().ToArray()));
            }
            Add(c.Full, "Aufbau und Befüllung", m => m.Full);
            Add(c.Alternative, c.Creation, m => m.Alternative);
            Add(c.Alternative + " / Full", "Verhältnis je Reihe", m => m.Ratio, true);
        }
        var h = table.Context;
        return new(h.Profile == "a3-smoke-v1" ? "A3 · Smoke" : "A3 · Benchmark", h.StartedUtc.ToUniversalTime(),
            h.Revision, $"{h.CPU} {h.Architecture} · {h.OS} · {h.RamBytes} B RAM", table.Runtime,
            $"{h.Profile} · {h.Configuration} · Server GC {table.ServerGC} · BenchHead {h.BenchHead} · Runner {h.RunnerSha256}",
            table.RawSha256, h.RunId.ToString("N"), rows);
    }
}
