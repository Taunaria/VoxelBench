using System.Text;

namespace VoxelBench;

internal record Pair(Measurement Optimized, Measurement Naive)
{
    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : sorted[mid - 1] / 2 + sorted[mid] / 2;
    }

    public string Summary(string seed)
    {
        var opt = Optimized;
        double time = Median(opt.Samples.Select(s => s.Nanoseconds));
        double baseline = Median(Naive.Samples.Select(s => s.Nanoseconds));
        string ratio = time == 0 ? "n/a (Nenner 0)" : $"{baseline / time:F3}";
        return $"""
            {opt.Edge}³ {opt.Pattern} {opt.Type} {opt.Mode} | Seed {seed} | {opt.Os ?? "k.A."} {opt.Architecture ?? "k.A."} {opt.Runtime ?? "k.A."}
              optimiert      {Metrics(opt)}
              Indexer naiv   {Metrics(Naive)}
              Zeitverhältnis naiv/optimiert = {ratio}
            """;
    }

    private static string Metrics(Measurement row)
    {
        double M(Func<Sample, double> metric) => Median(row.Samples.Select(metric));
        return $"n={row.Samples.Length} | {M(s => s.Nanoseconds):F3} ns/Chunk | " +
            $"{M(s => s.AllocatedBytes):F3} B/Chunk allokiert | " +
            $"GC 0/1/2 pro Chunk {M(s => s.Gen0):G5}/{M(s => s.Gen1):G5}/{M(s => s.Gen2):G5} | " +
            $"Prozessspitze RSS {row.PeakResidentBytes} B";
    }
}

internal record Run(Header Header, DateTimeOffset End, List<Pair> Pairs, List<Measurement> Accesses)
{
    // ConversionData.Value at the inspected #414 source snapshot. The JSONL has no seed field.
    private const string KnownSource = "7616c26a14af34d4f8ebb73dc1f6411a5685325f702fea5eca3bfa5067294bc7";

    internal string Seed(Measurement row) => row.Seed?.GetRawText() ?? (Header.SourceSha256 != KnownSource ? "k.A." :
                row.Pattern is "Random" or "Organic" or "Destroyed" ? "0x4142026 (Quelle)" : "nicht verwendet");

    public string Report()
    {
        var h = Header;
        var text = new StringBuilder();
        text.AppendLine($"VoxelNexus {h.GitHead ?? "k.A."} | Smoke {h.Smoke} | TieredCompilation {h.TieredCompilation?.ToString() ?? "k.A."}");
        text.AppendLine($"UTC {h.StartedUtc.UtcDateTime:O} – {End.UtcDateTime:O} | Host {h.Host ?? "k.A."} | CPU {h.Cpu ?? "k.A."}");
        text.AppendLine($"SHA256: Diff {h.GitDiffSha256 ?? "k.A."}, Quellen {h.SourceSha256 ?? "k.A."}, DLL {h.DllSha256 ?? "k.A."}");
        text.AppendLine("Diagnose, keine Release-Performance. Mediane für Zeit, Allokation und GC. RSS umfasst den gesamten Prozess.");
        text.AppendLine("Zugriffe nur in raw.jsonl. k.A. = keine Angabe.");
        foreach (var pair in Pairs)
        {
            var row = pair.Optimized;
            string seed = Seed(row);
            text.AppendLine(pair.Summary(seed));
        }
        return text.ToString();
    }
}
