using System.Text;
using System.Text.Json;
using VoxelBench.Spatial;
using static VoxelBench.MemoryReport;

namespace VoxelBench.M6;

internal static class Results
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal static ReportRun ForHtml(string dir)
    {
        string path = Path.Combine(dir, "raw.json");
        var run = JsonSerializer.Deserialize<SmokeRun>(File.ReadAllBytes(path), Strict)
            ?? throw new InvalidDataException("Leerer M6-Lauf.");
        var seam = Path.Combine(dir, "seam.json");
        if (Archive.Hash(seam) != run.SeamSha256) throw new InvalidDataException("M6 Nahtfall verändert.");
        M5Seam.Verify(seam);
        var report = Analyze(run, Archive.Hash(path));
        if (!File.ReadAllBytes(Path.Combine(dir, "summary.json")).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(report)))
            throw new InvalidDataException("M6 Zusammenfassung weicht von den Rohdaten ab.");
        return report;
    }

    // Rebuild checkpoints from the dense world without measuring anything on import.
    private static IEnumerable<Sample> Reference()
    {
        foreach (var s in Scenario.All)
        {
            var world = World.Create(Variant.Fine);
            s.Apply(world, s.Points.Length);
            s.Check(world, s.Points.Length);
            string written = s.Fingerprint(world);
            yield return new(s.Name, "Write", 128, 0, 0, written);
            yield return new(s.Name, "Read", 128, 0, 0, written);
            if (s.Name == "Boundary") yield return new(s.Name, "Face", 1, 0, 0, written);
            s.Paint(world);
            s.Check(world, 128, true);
            yield return new(s.Name, "Paint", 128, 0, 0, s.Fingerprint(world));
            s.Remove(world);
            s.Check(world, 0, true);
            yield return new(s.Name, "Remove", 128, 0, 0, s.Fingerprint(world));
        }
    }

    internal static ReportRun Analyze(SmokeRun run, string hash)
    {
        var order = Smoke.Order().ToArray();
        if (run.Profile != "m6-v1" || run.Id == Guid.Empty || run.Seed != Scenario.Seed ||
            run.Start == default || run.Frequency <= 0 || run.Trials.Length != order.Length ||
            run.DllSha256.Length != 64 || run.SeamSha256.Length != 64 ||
            new[] { run.Hardware, run.Runtime, run.Build, run.Load }.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("M6 Kontext oder Anzahl ungültig.");
        var expected = Reference().ToArray();
        var previous = run.Start;
        var models = Enum.GetValues<Variant>().ToDictionary(v => v, v => World.Create(v).Shape);
        for (int i = 0; i < order.Length; i++)
        {
            var (kind, series) = order[i];
            var r = run.Trials[i];
            if (r == null || r.Variant != kind.ToString() || r.Series != series || r.Pid <= 0 ||
                r.Start < previous || r.End <= r.Start || r.End > run.End)
                throw new InvalidDataException($"M6 Prozessfolge bei {series}/{kind} ungültig.");
            if (r.PeakBytes is <= 0 || r.Model != models[kind] || r.Calibration != new Control(263680, 263680))
                throw new InvalidDataException($"M6 {series}/{kind} Speicherbeleg ungültig.");
            if (r.Heaps.Length != Probe.Counts.Length || r.Samples.Length != expected.Length)
                throw new InvalidDataException($"M6 {series}/{kind} unvollständig.");
            previous = r.End;
            for (int j = 0; j < r.Heaps.Length; j++)
            {
                var h = r.Heaps[j];
                if (h == null || h.Occupied != Probe.Counts[j] || h.PayloadBytes != r.Model.Payload ||
                    h.DenseBytes != World.Cells * 10 || h.FirstAllocated < Probe.Roots * h.PayloadBytes ||
                    h.SecondAllocated < Probe.Roots * h.PayloadBytes || h.Empty <= 0 || h.Released <= 0)
                    throw new InvalidDataException($"M6 {kind} Speicherzustand {j} ungültig.");
            }
            for (int j = 0; j < expected.Length; j++)
            {
                var s = r.Samples[j];
                if (s == null || s.Ticks <= 0 || s.Bytes < 0 ||
                    (s with { Ticks = 0, Bytes = 0 }) != expected[j])
                    throw new InvalidDataException($"M6 {kind} Messung oder Prüfsumme {j} ungültig.");
            }
        }

        var rows = new List<Observation>();
        foreach (var group in run.Trials.GroupBy(t => t.Variant))
        {
            var trials = group.ToArray();
            Metric Measure(string name, string unit, Func<Trial, double> read) =>
                HtmlReport.Distribution(name, unit, trials.Select(read).ToArray());
            void Add(string pattern, string op, string detail, Metric[] metrics, params string[] warnings) =>
                rows.Add(new(8, pattern, "128 m³", op, group.Key, run.Seed.ToString(), metrics, detail, warnings));
            var peaks = trials.Select(t => t.PeakBytes).OfType<long>().Select(n => (double)n).ToArray();
            Add("Welt", "Kapazität", "1.024 Adressen · Modellposten getrennt vom Heap", [
                Measure("Gelände", "B/Welt", t => t.Model.TerrainBytes),
                Measure("Basismaske", "B/Welt", t => t.Model.BaseMaskBytes),
                Measure("Landwirtschaft", "B/Welt", t => t.Model.FarmBytes),
                Measure("Feinschichten", "B/Welt", t => t.Model.OverlayBytes),
                Measure("Indexmodell", "B/Welt", t => t.Model.IndexBytes),
                Measure("Freie Werte", "B/Welt", t => t.Model.SpareBytes),
                Measure("Datenpadding", "B/Welt", t => t.Model.PaddingBytes),
                peaks.Length == trials.Length ? HtmlReport.Distribution("Prozessspitze", "B/Prozess", peaks)
                    : new Metric("Prozessspitze", "B/Prozess", peaks.Length, null, null)
            ], peaks.Length == trials.Length ? [] : ["Prozessspitze fehlt."]);
            for (int j = 0; j < Probe.Counts.Length; j++)
            {
                var estimates = trials.Select(t => Retained(t.Heaps[j], Probe.Roots)).OfType<double>().ToArray();
                bool stable = estimates.Length == trials.Length &&
                    estimates.Max() - estimates.Min() <= .05 * Pair.Median(estimates);
                Metric Held(string unit, int divisor) => stable
                    ? HtmlReport.Distribution("Gehalten", unit, estimates.Select(v => v / divisor).ToArray())
                    : new("Gehalten", unit, estimates.Length, null, null);
                Add("Welt", $"Heap · {Probe.Counts[j]} Änderungen", $"N={Probe.Roots} · Aufbau inkl. Änderungen", [
                    Held("B/Welt", 1), Held("B/m³", 128),
                    Measure("Aufbau allokiert", "B/Welt", t =>
                        (t.Heaps[j].FirstAllocated + (double)t.Heaps[j].SecondAllocated) / (2 * Probe.Roots))
                ], stable ? [] : ["Heap-Schätzung unsicher, keine RAM-Wertung."]);
            }
            for (int j = 0; j < expected.Length; j++)
            {
                var s = expected[j];
                double Ns(Trial t) => t.Samples[j].Ticks * 1e9 / run.Frequency / s.Count;
                double Bytes(Trial t) => (double)t.Samples[j].Bytes / s.Count;
                Add(s.Pattern, s.Operation, $"{s.Count} Aufträge · temporär ist Teil der Allokation", [
                    Measure("Zeit", "ns/Auftrag", Ns),
                    Measure("Durchsatz", "Aufträge/s", t => 1e9 / Ns(t)),
                    Measure("Allokation", "B/Auftrag", Bytes),
                    Measure("Temporär", "B/Auftrag", Bytes)
                ]);
            }
        }
        return new("M6 · Smoke", run.Start, run.Build, run.Hardware, run.Runtime,
            $"m6-v1 · Release · Tiering aus · 1 Warm-up · 5 Starts · DLL {run.DllSha256} · {run.Load}",
            hash, run.Id.ToString("N"), rows);
    }

    internal static string Text(ReportRun report)
    {
        var text = new StringBuilder($"M6 Smoke · {report.Id} · raw.json SHA256 {report.Hash}\n");
        text.AppendLine("128 m³ · 1.024 Adressen · 40 Prozesse · Median ± Stichproben-SD · keine Leistungsfreigabe");
        text.AppendLine("Temporär = im Auftrag allokiert und nicht dauerhaft gespeichert. Keine Spitzenmessung.");
        foreach (var row in report.Rows)
        {
            text.Append($"{row.Variant} | {row.Pattern} {row.Operation}");
            foreach (var m in row.Metrics)
                text.Append(m.Median == null ? $" | {m.Name} k.A." : $" | {m.Name} {m.Median:0.###} ± {m.SD:0.###} {m.Unit}");
            text.AppendLine(" " + string.Join(" ", row.Warnings));
        }
        return text.AppendLine("M6 OK · 8 Varianten · vollständige Werte und Prüfsummen gleich").ToString();
    }
}
