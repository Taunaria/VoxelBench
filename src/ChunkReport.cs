using System.Text;
using System.Text.Json;

namespace VoxelBench;

// One original BenchmarkDotNet Full export and its untimed, hash-bound preflight.
internal static partial class ChunkReport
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
        int Binary, int Full, string Sha256, Guid? RunId = null, string? LogSha256 = null,
        string? Profile = null, string? BenchHead = null, string? RunnerSha256 = null)
    {
        public bool Access => Operation == "IsSet";
        public string Key => $"{SizeLabel} {Pattern} bool {Operation}";
    }

    private record Result(Export Export, Check Check, Row Binary, Row Full, string Job);
    private record Export(string Title, Host HostEnvironmentInfo, Row[] Benchmarks);
    private record Host(string BenchmarkDotNetVersion, string OsVersion, string ProcessorName,
        string RuntimeVersion, string Architecture, string Configuration, string DotNetCliVersion);
    private record Row(string Namespace, string Type, string Method, string Parameters, string DisplayInfo,
        string HardwareIntrinsics, Stats Statistics, SampleTime[] Measurements, Allocation? Memory = null);
    private record Allocation(long? BytesAllocatedPerOperation);
    private record Stats(int N, double Median, double StandardDeviation);
    internal record SampleTime(string IterationMode, string IterationStage, long Operations, double Nanoseconds,
        int LaunchIndex = 0, int IterationIndex = 0);

    private static T Load<T>(string file) where T : class
    {
        using var stream = File.OpenRead(file);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException("Leere JSON-Daten.");
    }

    public static string Read(string raw, string hash) => Render(Validate(raw, hash));

    public static string Matrix(string directory, string? profile = null) =>
        ReadMatrix(directory, profile, null);

    private static string ReadMatrix(string directory, string? profile, Action<Result, bool, string[]>? collect)
    {
        var files = Directory.GetFiles(directory);
        var pairs = new Dictionary<string, (Result Result, string File)>();
        foreach (var raw in files.Where(p => p.EndsWith(".json", StringComparison.Ordinal)
            && !p.EndsWith(".check.json", StringComparison.Ordinal)))
        {
            try
            {
                var result = Validate(raw, Archive.Hash(raw), profile);
                var check = result.Check;
                if (!pairs.TryAdd(check.Key, (result, raw)))
                    throw new InvalidDataException($"Doppeltes Paar: {check.Key}.");
                if (check.RunId is null || check.RunId == Guid.Empty || check.LogSha256 != Archive.Hash(raw + ".log"))
                    throw new InvalidDataException("Lauf-ID oder Lognachweis fehlt oder stimmt nicht überein.");
                if (check.Full != Expected(check))
                    throw new InvalidDataException($"Unerwartete Rückgabe für {check.Key}.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            {
                throw new InvalidDataException($"{Path.GetFileName(raw)}: {ex.Message} Keine Wertung.", ex);
            }
        }

        string[] required = profile == "pilot" ? ["8x8x8 Sparse bool CountSetBits"] : Cases().ToArray();
        var missing = required.Except(pairs.Keys).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException($"Fehlende Paare: {string.Join(", ", missing)}. Keine Wertung.");
        if (files.Length != 3 * pairs.Count || pairs.Count != required.Length)
            throw new InvalidDataException("Überzählige Prüfbelege oder Logs. Keine Wertung.");

        var first = pairs.Values.First().Result;
        DateTimeOffset previousEnd = default;
        foreach (var (result, _) in pairs.Values.OrderBy(p => p.Result.Check.StartedUtc))
        {
            if (result.Check.RunId != first.Check.RunId || result.Export.HostEnvironmentInfo != first.Export.HostEnvironmentInfo ||
                result.Check.BenchHead != first.Check.BenchHead || result.Check.RunnerSha256 != first.Check.RunnerSha256 ||
                result.Job != first.Job || result.Binary.HardwareIntrinsics != first.Binary.HardwareIntrinsics ||
                result.Check.StartedUtc < previousEnd || result.Check.StartedUtc == result.Check.FinishedUtc)
                throw new InvalidDataException($"{result.Check.Key}: gemischter Laufkontext oder Zeitüberschneidung. Keine Wertung.");
            previousEnd = result.Check.FinishedUtc;
        }

        var text = new StringBuilder();
        string label = profile == null ? "gültige Paare" : "erfasste Paare";
        text.AppendLine($"Matrix {first.Check.RunId:N} | {required.Length}/{required.Length} {label} | vollständig");
        if (profile == null)
            text.AppendLine("Diagnose (ShortRun) auf diesem Rechner. Keine allgemeine Leistungsaussage.");
        else
        {
            text.AppendLine($"Langprofil {profile} | VoxelBench HEAD {first.Check.BenchHead} | Runner SHA256 {first.Check.RunnerSha256}");
            text.AppendLine("Alle Messwerte einschließlich Ausreißern. Nur dieser Rechner, wiederholte Lesezugriffe.");
        }
        foreach (var key in required)
        {
            var (result, raw) = pairs[key];
            text.AppendLine();
            text.AppendLine($"Rohdaten: raw/{Path.GetFileName(raw)} (+ .check.json und .log)");
            text.Append(Render(result, single: false));
            bool stable = profile != null && AppendLaunches(text, result, raw + ".log");
            var warnings = Warnings(raw + ".log").Distinct().ToArray();
            collect?.Invoke(result, stable, warnings);
            text.AppendLine("Warnungen: " + string.Join(" | ", warnings.DefaultIfEmpty("keine erkannt")));
        }
        return text.ToString();
    }

    // Independent reference values for the pinned offset-0 patterns and coordinate order.
    private static int Expected(Check check)
    {
        bool sparse = check.Pattern == "Sparse";
        if (check.Access) return sparse ? 54 : 512;
        int set = sparse ? (check.CellsChecked == 512 ? 27 : 215) : check.CellsChecked / 2;
        return check.Operation == "CountSetBits" ? set : check.CellsChecked - set;
    }

    private static IEnumerable<string> Cases() =>
        from size in Sizes from pattern in Patterns from operation in Operations
        select $"{size} {pattern} bool {operation}";

    private static IEnumerable<string> Warnings(string log)
    {
        bool warnings = false;
        foreach (var line in File.ReadLines(log))
        {
            if (line.StartsWith("// * ", StringComparison.Ordinal))
                warnings = line == "// * Warnings *";
            else if ((warnings && !string.IsNullOrWhiteSpace(line)) ||
                line.StartsWith("// Failed", StringComparison.Ordinal) ||
                line.Contains("warning", StringComparison.OrdinalIgnoreCase))
                yield return line.Trim();
        }
    }

    private static Result Validate(string raw, string hash, string? profile = null)
    {
        var check = Load<Check>(raw + ".check.json");
        ValidateCheck(check, hash);
        if (check.Profile != profile || (profile != null &&
            (check.BenchHead?.Length != 40 || !check.BenchHead.All(char.IsAsciiHexDigit) ||
             check.RunnerSha256?.Length != 64 || !check.RunnerSha256.All(char.IsAsciiHexDigit))))
            throw new InvalidDataException("Profil oder Runner-Revision stimmt nicht.");
        var export = Load<Export>(raw);
        var host = export.HostEnvironmentInfo;
        if (host.BenchmarkDotNetVersion != "0.15.6" || host.Configuration != "RELEASE")
            throw new InvalidDataException("Unbekannte BenchmarkDotNet-Version oder Konfiguration.");
        var (binary, full, job) = Match(export.Benchmarks, check);
        return new Result(export, check, binary, full, job);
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
        bool extended = check.Profile != null;
        if (extended) type = "LongReads";
        string binary = "Binary_" + check.Operation, full = "Full_" + check.Operation;
        string? job = null, hardware = null;
        foreach (var row in benchmarks)
        {
            if (row is null || row.Namespace != (extended ? "VoxelBench.Benchmarks" : "VoxelNexus.Benchmarks") || row.Type != type ||
                (row.Method != binary && row.Method != full) || !rows.TryAdd(row.Method, row))
                throw new InvalidDataException("Falsche Suite, unbekannte oder doppelte Methode.");
            var parameters = row.Parameters.Split('&');
            if (parameters.Length != 2 || !parameters.Contains("SizeLabel=" + check.SizeLabel) ||
                !parameters.Contains("Pattern=" + check.Pattern))
                throw new InvalidDataException($"Abweichende Parameter für {row.Method}.");

            // 0.15.6 only provides the job in DisplayInfo. Compare it without method and parameters.
            string prefix = $"{type}.{row.Method}: ";
            int end = row.DisplayInfo.IndexOf(" [", StringComparison.Ordinal);
            if (!row.DisplayInfo.StartsWith(prefix + (extended ? "LongReads(" : "ShortRun("), StringComparison.Ordinal) || end <= prefix.Length ||
                row.DisplayInfo[end..] != $" [{string.Join(", ", parameters)}]")
                throw new InvalidDataException("Unbekannter Benchmark-Job.");
            string current = row.DisplayInfo[prefix.Length..end];
            if (extended && current != LongJob)
                throw new InvalidDataException("Abweichende Einstellungen des Langprofils.");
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

    private static string Render(Result result, bool single = true)
    {
        var (export, check, binary, full, job) = result;
        var host = export.HostEnvironmentInfo;
        var text = new StringBuilder();
        text.AppendLine($"BenchmarkDotNet {host.BenchmarkDotNetVersion} | JSON SHA256 {check.Sha256}");
        text.AppendLine($"VoxelNexus {check.Revision} | {export.Title} | {host.Configuration}");
        text.AppendLine($"UTC {check.StartedUtc.UtcDateTime:O} – {check.FinishedUtc.UtcDateTime:O}");
        text.AppendLine($"{host.OsVersion} | {host.ProcessorName} {host.Architecture} | {host.RuntimeVersion} | SDK {host.DotNetCliVersion}");
        text.AppendLine($"{binary.Type} | {job}");
        text.AppendLine($"Geprüft: {check.CellsChecked} Zellen, {check.QueriesChecked} Abfragen, beide Rückgaben = {check.Full}.");
        if (single) text.AppendLine("Kurzer Probelauf auf diesem Rechner. Keine allgemeine Leistungsaussage.");
        if (check.Access)
            text.AppendLine(check.CellsChecked == 512
                ? "IsSet: 512/512 Zellen (100 %), je zweimal."
                : "IsSet: 1024/4096 Zellen (25 %), erstes Viertel (z=0–3).");
        string unit = check.Access ? "1024 Abfragen" : "Chunk";
        foreach (var key in single ? Cases() : new[] { check.Key })
        {
            if (key != check.Key)
            {
                text.AppendLine($"{key} | Lücke: in diesem Lauf nicht gemessen");
                continue;
            }
            text.AppendLine(key);
            if (check.Profile != null) continue;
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
