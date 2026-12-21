using System.Text;
using System.Text.Json;

namespace VoxelBench;

internal static class MemoryReport
{
    internal record Context(string Profile, Guid RunId, DateTimeOffset StartedUtc, string Revision,
        string BenchHead, string RunnerSha256, string OS, string CPU, string Architecture, long RamBytes,
        string Configuration, bool TieredCompilation);
    internal record End(Guid RunId, DateTimeOffset EndedUtc);
    internal record Control(long Allocated, long Held);
    internal record Storage(int Occupied, long DenseBytes, long PayloadBytes, int Nodes, int ChildSlots,
        long Empty, long Single, long Both, long Released, long FirstAllocated, long SecondAllocated);
    internal record Row(Guid RunId, int Edge, string Pattern, string Variant, int N, int Series, int ProcessId,
        DateTimeOffset StartedUtc, DateTimeOffset EndedUtc, string Runtime, bool ServerGC, int PointerBytes,
        Storage Storage, Dictionary<string, long> AccessBytes, Control Control, long? PeakRssBytes);
    internal record Metric(string Name, string Unit, int N, double? Median, double? SD);
    internal record MemoryCase(int Edge, string Pattern, string Variant, string Type, string? Seed,
        int Cells, int Occupied, int Nodes, int ChildSlots, int N, string Creation, List<Metric> Metrics, List<string> Warnings);
    internal record Summary(Context Context, DateTimeOffset EndedUtc, string Runtime, bool ServerGC,
        int PointerBytes, string Raw, string Sha256, List<MemoryCase> Cases);
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static T Parse<T>(string line) where T : class =>
        JsonSerializer.Deserialize<T>(line, Options) ?? throw new InvalidDataException("Leere Speicherzeile.");

    internal static long PackedBytes(int cells) => ((long)cells + 63) / 64 * 8;

    // Reject a noisy or impossible heap delta instead of clipping it or dropping one trial.
    internal static double? Retained(Storage s, int n)
    {
        if (n <= 0) throw new InvalidDataException("Ungültige Instanzzahl.");
        double first = s.Single - (double)s.Empty, second = s.Both - (double)s.Single;
        if (first <= 0 || second <= 0 || first > s.FirstAllocated || second > s.SecondAllocated ||
            Math.Min(first, second) < s.PayloadBytes * (double)n ||
            Math.Abs(second - first) > first * .05 || Math.Abs(s.Released - (double)s.Empty) > first * .05)
            return null;
        return (first + second) / (2 * n);
    }

    private static void Validate(Row row)
    {
        int cells = row.Edge * row.Edge * row.Edge;
        bool boolean = row.Variant is "Binary" or "FullBool";
        var s = row.Storage;
        int width = boolean ? 1 : 4;
        long capacity = s.PayloadBytes - (long)width * s.Nodes;
        bool invalidCapacity = row.Variant == "Flex"
            ? capacity % 4 != 0 || s.ChildSlots % 8 != 0 || s.Nodes > s.ChildSlots + 1
            : s.Nodes != 1 || s.ChildSlots != 0 || capacity != (row.Variant == "Binary" ? PackedBytes(cells) : s.DenseBytes);
        string[] operations = boolean ? ["Empty", "IsSet", "CountSetBits", "CountClearBits"] :
            ["Empty", "ReadSequential", "ReadDistributed", "WriteSequential", "WriteDistributed"];
        if (row.N != (row.Edge switch { 8 => 256, 16 => 64, 32 => 8, _ => 2 }) ||
            row.ProcessId <= 0 || row.PeakRssBytes <= 0 || row.PointerBytes != 8 || string.IsNullOrWhiteSpace(row.Runtime) ||
            row.Control.Allocated != 64 * (4096 + 24) || row.Control.Held != row.Control.Allocated ||
            s.Occupied < 0 || s.Occupied > cells || s.DenseBytes != cells * width ||
            s.Nodes < 1 || s.Nodes > cells || s.ChildSlots < 0 || s.ChildSlots > cells ||
            s.PayloadBytes <= 0 || capacity < 0 || capacity > s.DenseBytes ||
            invalidCapacity || row.Pattern == "Air" && s.Occupied != 0 ||
            row.Pattern == "Homogeneous" && s.Occupied != cells ||
            s.Empty <= 0 || s.Single <= 0 || s.Both <= 0 || s.Released <= 0 ||
            s.FirstAllocated < s.PayloadBytes * row.N || s.SecondAllocated < s.PayloadBytes * row.N ||
            row.AccessBytes.Count != operations.Length || operations.Any(k => !row.AccessBytes.TryGetValue(k, out long b) || b < 0) ||
            row.AccessBytes["Empty"] != 0)
            throw new InvalidDataException($"Ungültige Speicherwerte für {row.Edge}/{row.Pattern}/{row.Variant}.");
    }

    internal static string Read(string raw, string hash, string output)
    {
        var (text, summary) = Analyze(raw, hash);
        using var file = File.Open(output, FileMode.CreateNew);
        JsonSerializer.Serialize(file, summary);
        return text;
    }

    internal static (string Text, Summary Summary) Analyze(string raw, string hash)
    {
        var lines = File.ReadLines(raw, new UTF8Encoding(false, true)).Take(363).ToArray();
        if (lines.Length != 362) throw new InvalidDataException("Erwartet werden fünf Reihen mit je 72 Messungen.");
        var h = Parse<Context>(lines[0]);
        var end = Parse<End>(lines[^1]);
        if (h.Profile != "memory-v1" || h.RunId == Guid.Empty || end.RunId != h.RunId || h.StartedUtc == default ||
            h.Revision != "a65c24eccb1128dd277074d41ad013b059f2ae96" || h.Configuration != "Release" || h.TieredCompilation ||
            h.BenchHead.Length != 40 || h.RunnerSha256.Length != 64 || !(h.BenchHead + h.RunnerSha256).All(Uri.IsHexDigit) ||
            h.RamBytes <= 0 || new[] { h.CPU, h.Architecture, h.OS }.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Ungültiger Speicherlauf oder Quellstand.");

        var rows = lines[1..^1].Select(Parse<Row>).ToArray();
        var last = h.StartedUtc;
        var ids = new HashSet<int>();
        var keys = new HashSet<(int, string, string, int)>();
        foreach (var r in rows)
        {
            bool validCase = r.Variant switch
            {
                "Binary" or "FullBool" => r.Edge is 8 or 16 && r.Pattern is "Sparse" or "Checkerboard",
                "FullUInt32" or "Flex" => r.Edge is 8 or 16 or 32 or 64 &&
                    r.Pattern is "Air" or "Homogeneous" or "ThinWalls" or "Opening" or "Destroyed" or "Organic" or "Checkerboard" or "Random",
                _ => false
            };
            if (!validCase || r.Series is < 1 or > 5 || !keys.Add((r.Edge, r.Pattern, r.Variant, r.Series)) ||
                !ids.Add(r.ProcessId) || r.RunId != h.RunId || r.Runtime != rows[0].Runtime || r.ServerGC != rows[0].ServerGC ||
                r.StartedUtc < last || r.EndedUtc <= r.StartedUtc || r.EndedUtc > end.EndedUtc)
                throw new InvalidDataException("Doppelter, unbekannter, paralleler oder fremder Speicherfall.");
            Validate(r);
            last = r.EndedUtc;
        }
        foreach (var pair in rows.GroupBy(r => (r.Edge, r.Pattern, Bool: r.Variant is "Binary" or "FullBool")))
            if (pair.Select(r => r.Storage.Occupied).Distinct().Count() != 1)
                throw new InvalidDataException("Ungleiche Belegung im Speicherpaar.");

        var text = new StringBuilder();
        text.AppendLine($"Speicherprofil {h.Profile} | {h.RunId} | {h.StartedUtc:O} – {end.EndedUtc:O}");
        text.AppendLine($"{h.OS} | {h.CPU} | {h.Architecture} | RAM {h.RamBytes} B | {rows[0].Runtime} | ServerGC {rows[0].ServerGC} | Release");
        text.AppendLine($"VoxelNexus {h.Revision} | VoxelBench HEAD {h.BenchHead} | Runner SHA256 {h.RunnerSha256}");
        text.AppendLine($"memory.jsonl SHA256 {hash} | 360 Prozesse | 5 Reihen | Median ± Stichproben-SD");
        text.AppendLine("Dicht = logische Vergleichsgröße. Payload = Basiswerte + Wertpuffer. Spalten nicht addieren.");
        text.AppendLine("Gehalten geschätzt nach GC. Aufbau inkl. Befüllung bzw. ToFlex aus vorhandenem Full. RSS = Prozessspitze.");
        text.AppendLine("Je Aufruf: IsSet 1024 Abfragen, Count je Chunk, uint32 je 4096 Zugriffe. k.A. = keine Wertung.");
        var summaries = new List<MemoryCase>();
        foreach (var group in rows.GroupBy(r => (r.Edge, r.Pattern, r.Variant)))
        {
            var samples = group.OrderBy(r => r.Series).ToArray();
            var row = samples[0];
            var s = row.Storage;
            if (samples.Any(r => r.Storage.PayloadBytes != s.PayloadBytes || r.Storage.Nodes != s.Nodes ||
                                 r.Storage.ChildSlots != s.ChildSlots))
                throw new InvalidDataException("Inkonsistente Puffergrößen.");
            bool boolean = row.Variant is "Binary" or "FullBool";
            int cells = row.Edge * row.Edge * row.Edge;
            long bases = (boolean ? 1 : 4) * s.Nodes;
            var metrics = new List<Metric>();
            var warnings = new List<string>();
            void Add(string name, string unit, Func<Row, double?> select)
            {
                var values = samples.Select(select).OfType<double>().ToArray();
                if (values.Length != samples.Length ||
                    name == "RetainedEstimate" && values.Max() - values.Min() > .05 * Pair.Median(values))
                {
                    metrics.Add(new(name, unit, values.Length, null, null));
                    if (unit != "B/Zelle")
                        warnings.Add(name + (name == "PeakRss" ? " fehlt" : " instabile oder unplausible Heap-Differenz"));
                    return;
                }
                double mean = values.Average();
                double sd = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1));
                metrics.Add(new(name, unit, values.Length, Pair.Median(values), sd));
            }
            void Chunk(string name, Func<Row, double?> select)
            {
                Add(name, "B/Chunk", select);
                Add(name, "B/Zelle", r => select(r) / cells);
            }
            Chunk("Dense", _ => s.DenseBytes);
            Chunk("Payload", _ => s.PayloadBytes);
            Chunk("ValueBuffer", _ => s.PayloadBytes - bases);
            Chunk("Base", _ => bases);
            Chunk("ChildReferences", _ => s.ChildSlots * row.PointerBytes);
            Chunk("RetainedEstimate", r => Retained(r.Storage, r.N));
            Chunk("Create", r => (r.Storage.FirstAllocated + (double)r.Storage.SecondAllocated) / (2 * r.N));
            foreach (string op in row.AccessBytes.Keys.Where(k => k != "Empty").Order())
            {
                Add(op, "B/Aufruf", r => r.AccessBytes[op]);
                if (!op.StartsWith("Count", StringComparison.Ordinal))
                    Add(op, "B/Zugriff", r => r.AccessBytes[op] / (boolean ? 1024d : 4096d));
            }
            Add("PeakRss", "B/Prozess", r => r.PeakRssBytes);
            string type = boolean ? "bool" : "uint32";
            string? seed = boolean ? "offset=0" : row.Pattern is "Random" or "Organic" or "Destroyed" ? "0x4142026" : null;
            summaries.Add(new(row.Edge, row.Pattern, row.Variant, type, seed, cells, s.Occupied,
                s.Nodes, s.ChildSlots, row.N, row.Variant == "Flex" ? "ToFlex" : "ConstructAndFill", metrics, warnings));
            text.AppendLine($"\n{row.Edge}³ {row.Pattern} {type} {row.Variant} | {s.Occupied}/{cells} belegt | N={row.N} | Seed {seed ?? "–"}");
            foreach (var unit in metrics.GroupBy(m => m.Unit))
                text.AppendLine($"  {unit.Key} | " + string.Join(" | ", unit.Select(m =>
                    m.Median is null ? $"{m.Name} k.A." : $"{m.Name} {m.Median:0.########} ± {m.SD:0.########}")));
            foreach (var warning in warnings) text.AppendLine($"  Warnung: {warning}");
        }
        return (text.ToString(), new Summary(h, end.EndedUtc, rows[0].Runtime, rows[0].ServerGC,
            rows[0].PointerBytes, "memory.jsonl", hash, summaries));
    }
}
