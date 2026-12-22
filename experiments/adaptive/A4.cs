using System.Text;
using System.Text.Json;
using static VoxelBench.MemoryReport;
using static VoxelBench.Trace;

namespace VoxelBench;

internal static class A4
{
    internal record Header(Context Context, byte[] Manifest, string Load, long? RssBudgetBytes);
    internal record Probe(int Edge, string Source, string Workload, string InputSha256, string TraceSha256,
        int ProcessId, string Runtime, bool ServerGC, long Frequency, int VerifiedCells, int Occupied,
        long EmptyCallBytes, PairedSample[] Samples, Heap Forward, Heap Back)
    {
        public int? Changes { get; init; }
    }
    internal record Trial(Guid RunId, int Series, string Input, DateTimeOffset StartedUtc,
        DateTimeOffset EndedUtc, long? PeakRssBytes, Probe Probe);
    internal record Payback(long? BreakEven, long? FirstGain, string? Gap);
    internal record Footprint(double SourceBytes, double BothBytes, double TargetBytes, double PeakBoundBytes);
    internal record Result(string SourceId, string Pattern, int Edge, int? TargetPercent, int Occupied,
        A1.Input Input, string From, string To, string Workload, string TraceSha256, int Reads, int Writes,
        Metric[] Metrics, Footprint? Forward, Footprint? Back, long? PeakRssBytes, bool? WithinRssBudget,
        Payback OneWay, Payback Roundtrip, string[] Warnings);
    internal record Table(Context Context, DateTimeOffset EndedUtc, string Load, string Runtime, bool ServerGC,
        string RawSha256, string A2Sha256, int DataSeed, int TraceSeed, long? RssBudgetBytes, List<Result> Cases);

    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static T Parse<T>(string line) where T : class =>
        JsonSerializer.Deserialize<T>(line, Strict) ?? throw new InvalidDataException("Leere A4-Zeile.");

    internal static Payback Amortize(decimal cost, decimal savedPerOperation)
    {
        if (cost < 0) throw new ArgumentOutOfRangeException(nameof(cost));
        if (savedPerOperation <= 0) return new(null, null, "Kein Zeitgewinn");
        decimal ratio = cost / savedPerOperation;
        if (ratio >= long.MaxValue) return new(null, null, "Außerhalb des Zahlenbereichs");
        return new((long)Math.Ceiling(ratio), (long)Math.Floor(ratio) + 1, null);
    }

    internal static Payback Estimate(PairedSample[] samples, bool smoke, bool roundtrip, string workload)
    {
        if (smoke) return new(null, null, "Smoke liefert keine Schwelle");
        if (workload != "Read") return new(null, null, "Veränderlicher Zustand, nur gemessene Folgen vergleichen");
        var savings = samples.Select(s => (decimal)s.Control.Ticks - s.Access.Ticks).ToArray();
        if (savings.All(x => x <= 0)) return new(null, null, "Kein Zeitgewinn");
        var costs = samples.Select(s => (decimal)s.Analysis.Ticks + s.Forward.Ticks +
            (roundtrip ? s.Back.Ticks : 0)).ToArray();
        static bool Unstable(decimal[] a) => a.Min() <= 0 || a.Max() - a.Min() > 0.1m * a.Average();
        if (Unstable(savings) || Unstable(costs)) return new(null, null, "Uneinheitliche Zeitdifferenzen oder Kosten");
        // Both totals use the same number of matched samples and the same timer frequency.
        return Amortize(costs.Sum(), savings.Sum() / Trace.Length);
    }

    internal static Footprint? Held(Heap h, long maxAllocated)
    {
        if (h.Count <= 0 || h.Empty <= 0 || h.Released <= 0 || h.Source <= h.Empty || h.Target <= h.Empty ||
            h.Both <= Math.Max(h.Source, h.Target) ||
            Math.Abs(h.Released - h.Empty) > .05 * (Math.Min(h.Source, h.Target) - h.Empty))
            return null;
        double Delta(long value) => (value - h.Empty) / (double)h.Count;
        // A synchronous copy can retain at most all its new managed allocations.
        // Count the original graph once, including any metadata shared with the target.
        double bound = Delta(h.Source) + maxAllocated;
        if (bound < Delta(h.Both)) return null;
        return new(Delta(h.Source), Delta(h.Both), Delta(h.Target), bound);
    }

    internal static bool? Budget(long? peak, long? budget) =>
        peak.HasValue && budget.HasValue ? peak <= budget : null;

    internal static Result Evaluate(A3.Case item, Trial trial, bool smoke, long? budget, uint seed = 1095)
    {
        var p = trial.Probe;
        int edge = item.Source.Edge, cells = edge * edge * edge;
        int n = edge == 8 ? 64 : edge == 16 ? 16 : 4;
        if (p.Edge != edge || p.VerifiedCells != cells || p.Occupied != item.Source.Occupied ||
            p.InputSha256 != item.Input.Sha256 || p.Source != item.Full && p.Source != item.Alternative ||
            p.ProcessId <= 0 || p.Frequency <= 0 || p.EmptyCallBytes != 0 || string.IsNullOrWhiteSpace(p.Runtime) ||
            p.Forward.Count != n || p.Back.Count != n || p.Samples.Length != 6 || trial.PeakRssBytes <= 0 ||
            trial.Series is < 1 or > 3 || p.Workload != Workloads[trial.Series - 1])
            throw new InvalidDataException("Ungültiger A4-Messbeleg.");
        var steps = Trace.Create(cells, p.Workload, item.Input.Type == "bool", seed);
        if (p.TraceSha256 != Trace.Hash(steps)) throw new InvalidDataException("Falsche Operationsfolge.");
        for (int i = 0; i < p.Samples.Length; i++)
        {
            var s = p.Samples[i];
            if (s == null || s.ControlFirst != (i % 2 == 0) ||
                new[] { s.Control, s.Analysis, s.Forward, s.Access, s.Back }.Any(c => c.Ticks <= 0 || c.Bytes < 0))
                throw new InvalidDataException("Ungültiges Messpaar.");
        }

        var metrics = new List<Metric>();
        void Add(string name, string unit, Func<PairedSample, double> read) =>
            metrics.Add(HtmlReport.Distribution(name, unit, p.Samples.Select(read).ToArray()));
        double ns = 1e9 / p.Frequency;
        void Phase(string name, Func<PairedSample, Cost> read)
        {
            Add(name, "ns/Folge", s => read(s).Ticks * ns);
            Add(name, "B/Folge", s => read(s).Bytes);
        }
        Phase("Ohne Wechsel", s => s.Control);
        Phase("Belegungsprüfung", s => s.Analysis);
        Phase("Hinweg", s => s.Forward);
        Phase("Im Ziel", s => s.Access);
        Phase("Rückweg", s => s.Back);
        Add("Ohne Wechsel", "ns/Zugriff", s => s.Control.Ticks * ns / Trace.Length);
        Add("Im Ziel", "ns/Zugriff", s => s.Access.Ticks * ns / Trace.Length);
        Add("Mit Wechsel", "ns/Folge", s => (s.Analysis.Ticks + (double)s.Forward.Ticks + s.Access.Ticks) * ns);
        Add("Hin und zurück", "ns/Folge", s =>
            (s.Analysis.Ticks + (double)s.Forward.Ticks + s.Access.Ticks + s.Back.Ticks) * ns);

        var forward = Held(p.Forward, p.Samples.Max(s => s.Forward.Bytes));
        var back = Held(p.Back, p.Samples.Max(s => s.Back.Bytes));
        var warnings = new List<string>();
        if (forward == null || back == null) warnings.Add("Unplausible Heap-Differenz");
        if (trial.PeakRssBytes == null) warnings.Add("Prozessspitze fehlt");
        var within = Budget(trial.PeakRssBytes, budget);
        if (within == false) warnings.Add("Prozessbudget überschritten");
        int writes = steps.Count(s => s.Write);
        return new(item.Source.SourceId, item.Layout.Pattern, edge, item.Source.TargetPercent, p.Occupied,
            item.Input, p.Source, p.Source == item.Full ? item.Alternative : item.Full, p.Workload,
            p.TraceSha256, steps.Length - writes, writes, metrics.ToArray(), forward, back, trial.PeakRssBytes,
            within, Estimate(p.Samples, smoke, false, p.Workload), Estimate(p.Samples, smoke, true, p.Workload),
            warnings.ToArray());
    }

    private static readonly string[] Workloads = ["Read", "Write", "Mixed"];

    internal static Table Analyze(string path) => Read(path, null);

    // Both experiments require the same complete, verified paired trials.
    internal static Table Read(string path, Action<Trial, Result>? selection)
    {
        string profile = selection == null ? "a4" : "a5";
        using var lines = File.ReadLines(path, new UTF8Encoding(false, true)).GetEnumerator();
        string Next() => lines.MoveNext() ? lines.Current : throw new InvalidDataException("Unvollständiger A4-Lauf.");
        var header = Parse<Header>(Next());
        var h = header.Context;
        if (h.Profile != profile + "-smoke-v1" && h.Profile != profile + "-benchmark-v1" || h.RunId == Guid.Empty ||
            h.Revision != B01.Revision || h.Configuration != "Release" || h.TieredCompilation ||
            h.BenchHead.Length != 40 || h.RunnerSha256.Length != 64 || !(h.BenchHead + h.RunnerSha256).All(Uri.IsHexDigit) ||
            h.RamBytes <= 0 || new[] { h.CPU, h.Architecture, h.OS, header.Load }.Any(string.IsNullOrWhiteSpace) ||
            h.StartedUtc == default || header.RssBudgetBytes <= 0)
            throw new InvalidDataException("Ungültiger A4-Laufkontext.");
        bool smoke = h.Profile == profile + "-smoke-v1";
        var cases = A3.Cases(header.Manifest, smoke)
            .Where(item => selection == null || item.Source.TargetPercent is not (0 or 100)).ToArray();
        var results = new List<Result>();
        var processes = new HashSet<int>();
        var last = h.StartedUtc;
        Probe? first = null;
        for (int series = 1; series <= Workloads.Length; series++)
        foreach (var item in cases)
        foreach (string source in series % 2 == 1 ? new[] { item.Full, item.Alternative } : new[] { item.Alternative, item.Full })
        {
            var trial = Parse<Trial>(Next());
            var p = trial.Probe;
            first ??= p;
            if (trial.RunId != h.RunId || trial.Series != series || trial.Input != item.Input.Path ||
                trial.StartedUtc < last || trial.EndedUtc <= trial.StartedUtc || p.Source != source ||
                p.Runtime != first.Runtime || p.ServerGC != first.ServerGC || p.Frequency != first.Frequency ||
                !processes.Add(p.ProcessId))
                throw new InvalidDataException("Fehlender, doppelter oder unpassender A4-Prozess.");
            uint seed = 1095;
            if (selection != null)
            {
                var structure = item.Layout.Structure;
                int changes = item.Input.Type == "bool" ? structure.MaskChanges.Total : structure.ValueChanges.Total;
                if (p.Changes != changes || header.RssBudgetBytes != null)
                    throw new InvalidDataException("Ungültige A5-Merkmale oder Budgetart.");
                seed = A5.Seed(item.Layout.Pattern);
            }
            else if (p.Changes != null) throw new InvalidDataException("Unerwartete A5-Merkmale.");
            var result = Evaluate(item, trial, smoke, header.RssBudgetBytes, seed);
            selection?.Invoke(trial, result);
            results.Add(result);
            last = trial.EndedUtc;
        }
        var end = Parse<End>(Next());
        if (end.RunId != h.RunId || end.EndedUtc < last || lines.MoveNext())
            throw new InvalidDataException("Ungültiger Laufabschluss.");
        return new(h, end.EndedUtc, header.Load, first!.Runtime, first.ServerGC, Archive.Hash(path),
            A3.ManifestHash, 1092, 1095, header.RssBudgetBytes, results);
    }

    internal static string Export(string directory)
    {
        var table = Analyze(Path.Combine(directory, "a4.jsonl"));
        File.WriteAllBytes(Path.Combine(directory, "summary.json"), JsonSerializer.SerializeToUtf8Bytes(table));
        var report = new StringBuilder();
        report.AppendLine($"{table.Context.Profile} · {table.Context.RunId} · {table.Cases.Count} Prozesse");
        report.AppendLine($"a4.jsonl SHA256 {table.RawSha256}");
        report.AppendLine("Je 1.024 Zugriffe · Median aus sechs Paaren in ns · keine Schwelle aus Smoke.");
        report.AppendLine("Zeit inklusive Belegungsprüfung beim Wechsel. Prozessspitze und Heap-Schätzung getrennt.");
        foreach (var c in table.Cases)
        {
            double? Time(string name) => c.Metrics.Single(m => m.Name == name && m.Unit == "ns/Folge").Median;
            string Gain(Payback p) => p.FirstGain?.ToString() ?? p.Gap!;
            report.AppendLine($"{c.SourceId} {c.Pattern} {c.From} → {c.To} {c.Workload} | " +
                $"ohne {Time("Ohne Wechsel"):G7} | mit {Time("Mit Wechsel"):G7} | zurück gesamt {Time("Hin und zurück"):G7} | " +
                $"erster Vorteil einfach / zurück {Gain(c.OneWay)} / {Gain(c.Roundtrip)}");
            foreach (var warning in c.Warnings) report.AppendLine("  " + warning);
        }
        return report.ToString();
    }

    internal static ReportRun ForHtml(string dir)
    {
        var table = Analyze(Path.Combine(dir, "a4.jsonl"));
        if (!File.ReadAllBytes(Path.Combine(dir, "summary.json")).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(table)))
            throw new InvalidDataException("A4-Tabelle weicht von den Rohdaten ab.");
        var rows = new List<Observation>();
        foreach (var c in table.Cases)
        {
            string density = c.TargetPercent is null ? "Materialkontrolle" : $"{c.TargetPercent} %";
            string gain = c.Roundtrip.FirstGain?.ToString() ?? c.Roundtrip.Gap!;
            var metrics = c.Metrics.ToList();
            void Single(string name, double? value) => metrics.Add(new(name, "B", value.HasValue ? 1 : 0, value, null));
            Single("Quelle und Ziel beim Hinweg", c.Forward?.BothBytes);
            Single("Quelle und Ziel beim Rückweg", c.Back?.BothBytes);
            Single("Geschätzte Obergrenze Hinweg", c.Forward?.PeakBoundBytes);
            Single("Geschätzte Obergrenze Rückweg", c.Back?.PeakBoundBytes);
            Single("Prozessspitze", c.PeakRssBytes);
            rows.Add(new(c.Edge, c.Pattern, c.Input.Type, $"{density} · {c.Workload}", $"{c.From} → {c.To}",
                "1095", metrics.ToArray(), $"{c.Reads} Lesezugriffe, {c.Writes} Schreibzugriffe · " +
                $"Erster Vorteil mit Rückweg · {gain} · Folge {c.TraceSha256}", c.Warnings));
        }
        var h = table.Context;
        return new(h.Profile == "a4-smoke-v1" ? "A4 · Smoke" : "A4 · Benchmark", h.StartedUtc.ToUniversalTime(),
            h.Revision, $"{h.CPU} {h.Architecture} · {h.OS} · {h.RamBytes} B RAM", table.Runtime,
            $"{h.Profile} · {h.Configuration} · Server GC {table.ServerGC} · BenchHead {h.BenchHead} · Runner {h.RunnerSha256}",
            table.RawSha256, h.RunId.ToString("N"), rows);
    }
}
