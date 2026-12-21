using System.Text;
using System.Text.Json;

namespace VoxelBench;

// One original BenchmarkDotNet Full export and its untimed, hash-bound preflight.
internal static class ChunkReport
{
    private static readonly string[] Sizes = ["8x8x8", "16x16x16"];
    private static readonly string[] Patterns = ["Sparse", "Checkerboard"];
    private static readonly string[] Operations = ["IsSet", "CountSetBits", "CountClearBits"];
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private record Check(string Revision, DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc,
        string SizeLabel, string Pattern, string Operation, int CellsChecked, int QueriesChecked,
        int Binary, int Full, string Sha256)
    {
        public bool Access => Operation == "IsSet";
    }

    private record Export(string Title, Host HostEnvironmentInfo, Row[] Benchmarks);
    private record Host(string BenchmarkDotNetVersion, string OsVersion, string ProcessorName,
        string RuntimeVersion, string Architecture, string Configuration, string DotNetCliVersion);
    private record Row(string Namespace, string Type, string Method, string Parameters, string DisplayInfo,
        string HardwareIntrinsics, Stats Statistics, SampleTime[] Measurements, Allocation? Memory = null);
    private record Allocation(long? BytesAllocatedPerOperation);
    private record Stats(int N, double Median, double StandardDeviation);
    private record SampleTime(string IterationMode, string IterationStage, long Operations, double Nanoseconds);

    private static T Load<T>(string file) where T : class
    {
        using var stream = File.OpenRead(file);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException("Leere JSON-Daten.");
    }

    public static string Read(string raw, string hash)
    {
        var check = Load<Check>(raw + ".check.json");
        ValidateCheck(check, hash);
        var export = Load<Export>(raw);
        var host = export.HostEnvironmentInfo;
        if (host.BenchmarkDotNetVersion != "0.15.6" || host.Configuration != "RELEASE")
            throw new InvalidDataException("Unbekannte BenchmarkDotNet-Version oder Konfiguration.");
        var (binary, full, job) = Match(export.Benchmarks, check);
        return Render(export, check, binary, full, job);
    }

    private static void ValidateCheck(Check check, string hash)
    {
        if (check.Sha256 != hash || check.Revision != "a65c24eccb1128dd277074d41ad013b059f2ae96" ||
            check.StartedUtc == default || check.FinishedUtc < check.StartedUtc)
            throw new InvalidDataException("Prüfnachweis passt nicht zu Export, Quellstand oder Laufzeit.");
        if (!Sizes.Contains(check.SizeLabel) || !Patterns.Contains(check.Pattern) || !Operations.Contains(check.Operation))
            throw new InvalidDataException("Fall außerhalb der Chunk-Matrix.");
        int volume = check.SizeLabel == Sizes[0] ? 512 : 4096;
        if (check.CellsChecked != volume || check.QueriesChecked != 1024 ||
            check.Binary != check.Full || check.Binary < 0 || check.Binary > (check.Access ? 1024 : volume))
            throw new InvalidDataException("Belegung, Abfragen oder Rückgaben stimmen nicht überein.");
    }

    private static (Row Binary, Row Full, string Job) Match(Row[] benchmarks, Check check)
    {
        var rows = new Dictionary<string, Row>();
        string type = check.Access ? "BinaryChunkAccessBenchmarks" : "BinaryChunkCountingBenchmarks";
        string binary = "Binary_" + check.Operation, full = "Full_" + check.Operation;
        string? job = null, hardware = null;
        foreach (var row in benchmarks)
        {
            if (row is null || row.Namespace != "VoxelNexus.Benchmarks" || row.Type != type ||
                (row.Method != binary && row.Method != full) || !rows.TryAdd(row.Method, row))
                throw new InvalidDataException("Falsche Suite, unbekannte oder doppelte Methode.");
            var parameters = row.Parameters.Split('&');
            if (parameters.Length != 2 || !parameters.Contains("SizeLabel=" + check.SizeLabel) ||
                !parameters.Contains("Pattern=" + check.Pattern))
                throw new InvalidDataException($"Abweichende Parameter für {row.Method}.");

            // 0.15.6 only provides the job in DisplayInfo. Compare it without method and parameters.
            string prefix = $"{type}.{row.Method}: ";
            int end = row.DisplayInfo.IndexOf(" [", StringComparison.Ordinal);
            if (!row.DisplayInfo.StartsWith(prefix + "ShortRun(", StringComparison.Ordinal) || end <= prefix.Length ||
                row.DisplayInfo[end..] != $" [{string.Join(", ", parameters)}]")
                throw new InvalidDataException("Unbekannter Benchmark-Job.");
            string current = row.DisplayInfo[prefix.Length..end];
            job ??= current;
            hardware ??= row.HardwareIntrinsics;
            if (job != current || hardware != row.HardwareIntrinsics)
                throw new InvalidDataException("Abweichender Job oder Prozessorfunktionen.");
            ValidateTimes(row);
        }
        Row Get(string method) => rows.TryGetValue(method, out var row) ? row :
            throw new InvalidDataException($"Lücke: {method} fehlt. Keine Wertung.");
        return (Get(binary), Get(full), job!);
    }

    private static string Render(Export export, Check check, Row binary, Row full, string job)
    {
        var host = export.HostEnvironmentInfo;
        var text = new StringBuilder();
        text.AppendLine($"BenchmarkDotNet {host.BenchmarkDotNetVersion} | JSON SHA256 {check.Sha256}");
        text.AppendLine($"VoxelNexus {check.Revision} | {export.Title} | {host.Configuration}");
        text.AppendLine($"UTC {check.StartedUtc.UtcDateTime:O} – {check.FinishedUtc.UtcDateTime:O}");
        text.AppendLine($"{host.OsVersion} | {host.ProcessorName} {host.Architecture} | {host.RuntimeVersion} | SDK {host.DotNetCliVersion}");
        text.AppendLine($"{binary.Type} | {job}");
        text.AppendLine($"Geprüft: {check.CellsChecked} Zellen, {check.QueriesChecked} Abfragen, beide Rückgaben = {check.Full}.");
        text.AppendLine("Kurzer Probelauf auf diesem Rechner. Keine allgemeine Leistungsaussage.");
        string unit = check.Access ? "1024 Abfragen" : "Chunk";
        foreach (var size in Sizes)
        foreach (var pattern in Patterns)
        foreach (var operation in Operations)
        {
            string key = $"{size} {pattern} bool {operation}";
            if (size != check.SizeLabel || pattern != check.Pattern || operation != check.Operation)
            {
                text.AppendLine($"{key} | Lücke: in diesem Lauf nicht gemessen");
                continue;
            }
            text.AppendLine(key);
            foreach (var row in new[] { binary, full })
            {
                var s = row.Statistics;
                string allocated = row.Memory?.BytesAllocatedPerOperation?.ToString() ?? "k.A.";
                text.AppendLine($"  {row.Method} | {row.Parameters} | n={s.N} | Median {s.Median:F3} ns/{unit} | " +
                    $"Standardabweichung {s.StandardDeviation:F3} ns/{unit} | allokiert {allocated} B/{unit}");
            }
        }
        return text.ToString();
    }

    private static void ValidateTimes(Row row)
    {
        var samples = new List<double>();
        foreach (var m in row.Measurements)
        {
            if (m is null) throw new InvalidDataException("Leere Messung.");
            if (m.IterationMode != "Workload" || m.IterationStage != "Result") continue;
            if (m.Operations <= 0 || !double.IsFinite(m.Nanoseconds) || m.Nanoseconds < 0)
                throw new InvalidDataException("Ungültige Zeit oder Operationszahl.");
            samples.Add(m.Nanoseconds / m.Operations);
        }
        var stats = row.Statistics;
        if (samples.Count == 0 || samples.Count != stats.N || row.Memory?.BytesAllocatedPerOperation < 0)
            throw new InvalidDataException("Fehlende Ergebnisse, falsche Stichprobenzahl oder Allokation.");
        double mean = samples.Average();
        double sd = samples.Count == 1 ? 0 :
            Math.Sqrt(samples.Sum(t => (t - mean) * (t - mean)) / (samples.Count - 1));
        static bool Matches(double value, double expected) => value >= 0 && double.IsFinite(value) &&
            double.IsFinite(expected) && Math.Abs(value - expected) <= 1e-8 * Math.Max(1, expected);
        if (!Matches(stats.Median, Pair.Median(samples)) || !Matches(stats.StandardDeviation, sd))
            throw new InvalidDataException($"Statistik passt nicht zu den Rohzeiten in ns je Aufruf: {row.Method}.");
    }
}
