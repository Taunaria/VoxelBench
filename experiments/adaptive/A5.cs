using System.Text;
using System.Text.Json;
using static VoxelBench.Trace;

namespace VoxelBench;

// Prediction sees only the current features, the scenario and calibration trials.
// The held-out measurements enter only in Score, after the decision.
internal static class A5
{
    internal record Scenario(long HeldBytes, long PeakBytes, int ExpectedOperations);
    internal record Features(string Type, int Edge, int Occupied, int Changes, string From, string Workload);
    internal record Measurement(string Pattern, string InputSha256, string TraceSha256, Features Key,
        A4.Footprint? Forward, A4.Footprint? Back, long Frequency, PairedSample[] Pairs);
    internal record PathCost(string Format, double Ns, double AllocatedBytes, double? HeldBytes, double? PeakBytes,
        bool? Fits);
    internal record Forecast(bool Switch, string Reason, string? CalibrationPattern = null,
        PathCost? Stay = null, PathCost? Change = null);
    internal record Decision(Features Key, string Pattern, string InputSha256, string TraceSha256,
        bool Return, Forecast Prediction, double AnalysisNs, PathCost FixedSource, PathCost FixedTarget,
        PathCost Selected, string? Best, double? ExtraNs, string Verdict);

    internal static uint Seed(string pattern) => pattern switch
    {
        "Compact" or "Random" => 1095,
        "Layers" or "Scattered" or "Checkerboard" => 1096,
        _ => throw new InvalidDataException("Unbekanntes A5-Muster.")
    };

    internal static string Other(Features key) => (key.Type, key.From) switch
    {
        ("bool", "FullBool") => "Binary",
        ("bool", "Binary") => "FullBool",
        ("uint32", "FullUInt32") => "Flex",
        ("uint32", "Flex") => "FullUInt32",
        _ => throw new InvalidDataException("Unzulässiges Format für den Datentyp.")
    };

    private static double Median(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        return (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2;
    }

    private static double Sum(PairedSample p, bool change, bool back, bool analyze, double scale, Func<Cost, double> read)
        => (analyze ? read(p.Analysis) : 0) + (change ? read(p.Forward) + (back ? read(p.Back) : 0) : 0)
           + scale * read(change ? p.Access : p.Control);

    private static PathCost CostOf(Measurement s, Scenario limits, bool change, bool back, bool analyze, double scale)
    {
        var ns = Median(s.Pairs.Select(p => Sum(p, change, back, analyze, scale, c => c.Ticks) * 1e9 / s.Frequency));
        var allocated = Median(s.Pairs.Select(p => Sum(p, change, back, analyze, scale, c => c.Bytes)));
        double? held = null, peak = null;
        if (s.Forward is { } f && (!change || s.Back != null))
        {
            // Access allocations are a conservative bound on growth, not process RSS.
            double start = change ? f.TargetBytes : f.SourceBytes;
            double growth = scale * s.Pairs.Max(p => change ? p.Access.Bytes : p.Control.Bytes);
            held = change ? Math.Max(start, s.Back!.SourceBytes) : start + growth;
            peak = Math.Max(start + growth, f.SourceBytes + (analyze ? s.Pairs.Max(p => p.Analysis.Bytes) : 0));
            if (change) peak = Math.Max(peak.Value, Math.Max(f.PeakBoundBytes,
                back ? s.Back!.PeakBoundBytes : s.Back!.SourceBytes));
        }
        bool? fits = held == null ? null : held <= limits.HeldBytes && peak <= limits.PeakBytes;
        return new(change ? Other(s.Key) : s.Key.From, ns, allocated, held, peak, fits);
    }

    internal static Forecast Choose(Features key, Scenario limits, bool back, bool smoke, IEnumerable<Measurement> training)
    {
        _ = Other(key);
        if (smoke) return new(false, "Smoke liefert keine Entscheidungsgrundlage");
        if (limits.ExpectedOperations == 0) return new(false, "Keine Nutzung erwartet");
        if (key.Workload != "Read" && limits.ExpectedOperations != Length)
            return new(false, "Schreibfolge anderer Länge nicht gemessen");
        var nearest = training.Where(t => t.Key with { Changes = key.Changes } == key)
            .GroupBy(t => Math.Abs(t.Key.Changes - key.Changes)).OrderBy(g => g.Key).FirstOrDefault();
        if (nearest == null || nearest.Count() != 1) return new(false, "Keine eindeutige Kalibrierung");
        var sample = nearest.Single();
        double scale = (double)limits.ExpectedOperations / Length;
        var stay = CostOf(sample, limits, false, false, false, scale);
        var change = CostOf(sample, limits, true, back, true, scale);
        Forecast Pick(bool swap, string why) => new(swap, why, sample.Pattern, stay, change);
        if (stay.Fits == null || change.Fits == null) return Pick(false, "Speicherbeleg fehlt");
        if (!change.Fits.Value) return Pick(false, stay.Fits.Value ? "Wechsel überschreitet Budget" : "Kein Weg im Budget");
        if (!stay.Fits.Value) return Pick(true, "Nur das Ziel passt ins Budget");

        // Require a stable gain across the six matched pairs, not just a fast median.
        var gains = sample.Pairs.Select(p => scale * p.Control.Ticks -
            Sum(p, true, back, true, scale, c => c.Ticks)).ToArray();
        if (gains.Max() <= 0) return Pick(false, "Kein Zeitgewinn");
        if (gains.Min() <= 0 || gains.Max() - gains.Min() > 0.1 * gains.Average())
            return Pick(false, "Zeitgewinn unsicher");
        return Pick(true, "Zeitgewinn nach Analyse und Umbau");
    }

    internal static Decision Score(Measurement s, Scenario limits, bool back, Forecast choice, bool smoke)
    {
        var stay = CostOf(s, limits, false, false, false, 1);
        var change = CostOf(s, limits, true, back, false, 1);
        var selected = CostOf(s, limits, choice.Switch, back, true, 1);
        bool missing = stay.Fits == null || change.Fits == null;
        var best = missing ? null :
            new[] { stay, change }.Where(c => c.Fits == true).MinBy(c => c.Ns);
        var chosen = choice.Switch ? change : stay;
        string verdict = missing ? "Lücke" : best == null ? "Kein Weg im Budget" :
            selected.Fits != true ? "Budgetverletzung" : smoke ? "Smoke · ohne Wertung" :
            chosen.Ns == best.Ns ? "Optimal" : choice.Switch ? "Fehlwechsel" : "Verpasster Wechsel";
        return new(s.Key, s.Pattern, s.InputSha256, s.TraceSha256, back, choice,
            Median(s.Pairs.Select(p => p.Analysis.Ticks * 1e9 / s.Frequency)), stay, change, selected,
            best?.Format, selected.Ns - best?.Ns, verdict);
    }

    internal static Decision[] Simulate(Measurement[] samples, Scenario limits, bool smoke)
    {
        if (limits.HeldBytes <= 0 || limits.PeakBytes <= 0 || limits.ExpectedOperations < 0)
            throw new InvalidDataException("Ungültiges Budget oder negative Nutzungsdauer.");
        var training = samples.Where(s => Seed(s.Pattern) == 1095).ToArray();
        var test = samples.Where(s => Seed(s.Pattern) == 1096).ToArray();
        if (training.Select(s => s.InputSha256).Intersect(test.Select(s => s.InputSha256)).Any() ||
            training.Select(s => s.TraceSha256).Intersect(test.Select(s => s.TraceSha256)).Any())
            throw new InvalidDataException("Kalibrierung und Prüfung überschneiden sich.");
        var rows = new List<Decision>();
        foreach (var sample in test.OrderBy(s => s.InputSha256, StringComparer.Ordinal)
                     .ThenBy(s => s.Key.From, StringComparer.Ordinal).ThenBy(s => s.Key.Workload, StringComparer.Ordinal))
        foreach (bool back in new[] { false, true })
        {
            var choice = Choose(sample.Key, limits, back, smoke, training);
            rows.Add(Score(sample, limits, back, choice, smoke));
        }
        return rows.ToArray();
    }

    internal static (A4.Table Table, Measurement[] Samples) Read(string path)
    {
        var samples = new List<Measurement>();
        var table = A4.Read(path, (trial, result) =>
        {
            var p = trial.Probe;
            var key = new Features(result.Input.Type, p.Edge, p.Occupied, p.Changes!.Value, p.Source, p.Workload);
            samples.Add(new(result.Pattern, p.InputSha256, p.TraceSha256, key, result.Forward, result.Back,
                p.Frequency, p.Samples));
        });
        return (table, samples.ToArray());
    }

    internal static string Export(string directory, Scenario limits)
    {
        var (table, samples) = Read(Path.Combine(directory, "a5.jsonl"));
        bool smoke = table.Context.Profile == "a5-smoke-v1";
        var rows = Simulate(samples, limits, smoke);
        var counts = rows.GroupBy(r => r.Verdict).ToDictionary(g => g.Key, g => g.Count());
        var summary = new
        {
            table.Context, table.Runtime, table.ServerGC, table.EndedUtc, table.Load, table.RawSha256,
            table.A2Sha256, table.DataSeed, Limits = limits, ActualOperations = Length,
            CalibrationSeed = 1095, TestSeed = 1096,
            Calibration = samples.Where(s => Seed(s.Pattern) == 1095).Select(s => new
                { s.Pattern, s.Key, s.InputSha256, s.TraceSha256 }),
            Counts = counts, BudgetViolations = rows.Count(r => r.Selected.Fits == false),
            Gaps = rows.Count(r => r.Verdict == "Lücke"),
            NoFeasiblePath = rows.Count(r => r.Verdict == "Kein Weg im Budget"), Cases = rows
        };
        File.WriteAllBytes(Path.Combine(directory, "summary.json"), JsonSerializer.SerializeToUtf8Bytes(summary));
        var report = new StringBuilder();
        report.AppendLine($"{table.Context.Profile} · {table.Context.RunId} · a5.jsonl SHA256 {table.RawSha256}");
        report.AppendLine($"Kalibrierung 1095 · Prüfung 1096 · erwartet {limits.ExpectedOperations}, geprüft {Length} Zugriffe");
        report.AppendLine($"Budget gehalten {limits.HeldBytes} B · Spitze {limits.PeakBytes} B · " +
            $"{summary.BudgetViolations} Überschreitungen · {summary.Gaps} Lücken");
        report.AppendLine(string.Join(" · ", counts.Select(k => $"{k.Key} {k.Value}")));
        if (smoke) report.AppendLine("Nur Diagnose. Keine Wechselschwelle oder Leistungswertung.");
        static string Budget(bool? fits) => fits switch { true => "eingehalten", false => "überschritten", null => "offen" };
        foreach (var r in rows)
        {
            report.AppendLine($"{r.Key.Edge}³ {r.Key.Type} {r.Key.Occupied} belegt · {r.Pattern} {r.Key.Workload} " +
                $"ab {r.Key.From} {(r.Return ? "mit" : "ohne")} Rückweg → {r.Selected.Format} · {r.Prediction.Reason}");
            report.AppendLine($"  Fest {r.FixedSource.Format} {r.FixedSource.Ns:G7} ns, {r.FixedTarget.Format} {r.FixedTarget.Ns:G7} ns · " +
                $"gewählt {r.Selected.Ns:G7} ns inkl. Analyse {r.AnalysisNs:G7} ns · gehalten/Spitze " +
                $"{r.Selected.HeldBytes?.ToString() ?? "?"}/{r.Selected.PeakBytes?.ToString() ?? "?"} B · " +
                $"Budget {Budget(r.Selected.Fits)} · bestes Format {r.Best ?? "offen"} · {r.Verdict}");
        }
        return report.ToString();
    }
}
