using System.Text;
using System.Text.Json;

namespace VoxelBench;

internal static class PlayerReport
{
    internal record Result(int Edge, string Pattern, string Operation, string Type, string Seed,
        string Unit, int Expected, int Actual);
    internal record Row(Result Case, string Variant, int CallsPerSample, long WarmupTicks,
        long[] SampleTicks, int[] ReturnSums, double MedianNs, double SampleSdNs);
    internal record PlayerRun(string Profile, bool PerformanceEligible, string BenchHead, string SourceSha256,
        string UnityBuild, string Configuration, string Architecture, string Hardware, string OS,
        DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc, double LoadBeforeBuild, double LoadBeforeRun,
        long BuildNs, long StartupNs, string RunnerSha256, string RunId, string Backend, string Unity,
        string Dataset, string Revision, string ManifestSha256, bool Development, bool Burst, int CellsChecked,
        int QueriesChecked, int WarmupCalls, long TimerHz, long ValidationTicks, long TransferTicks, Row[] Cases);

    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static bool Hex(string value, int length) => value.Length == length && value.All(char.IsAsciiHexDigit);
    private static bool Close(double actual, double expected) =>
        actual >= 0 && double.IsFinite(actual) && Math.Abs(actual - expected) <= 1e-8 * Math.Max(1, expected);

    public static string Read(string raw, string hash)
    {
        var run = JsonSerializer.Deserialize<PlayerRun>(File.ReadAllBytes(raw), Strict)
            ?? throw new InvalidDataException("Leerer Player-Export.");
        var reference = B01.Reference();
        if (run.Profile != "unity-player-smoke-v1" || run.PerformanceEligible || run.Burst || run.Development ||
            run.Configuration != "Release" || run.Architecture != "arm64" || run.Backend is not ("Mono" or "IL2CPP") ||
            run.Unity != "6000.3.21f1" || run.UnityBuild != "c02631ffc030" ||
            run.Dataset != "B01" || run.ManifestSha256 != reference.Hash || run.Revision != B01.Revision ||
            run.CellsChecked != 9216 || run.QueriesChecked != 4096 || run.Cases.Length != 24 ||
            !Guid.TryParseExact(run.RunId, "N", out var id) || id == Guid.Empty ||
            !Hex(run.BenchHead, 40) || !Hex(run.SourceSha256, 64) || !Hex(run.RunnerSha256, 64) ||
            string.IsNullOrWhiteSpace(run.Hardware) || string.IsNullOrWhiteSpace(run.OS) ||
            run.StartedUtc >= run.FinishedUtc || run.StartedUtc == default ||
            !double.IsFinite(run.LoadBeforeBuild) || !double.IsFinite(run.LoadBeforeRun) ||
            run.LoadBeforeBuild < 0 || run.LoadBeforeRun < 0 || run.WarmupCalls != 3 ||
            run.TimerHz <= 0 || run.BuildNs <= 0 || run.StartupNs <= 0 || run.TransferTicks <= 0 || run.ValidationTicks <= 0)
            throw new InvalidDataException("Ungültiger B01-Player-Lauf.");

        double Ms(long ticks) => ticks * 1e3 / run.TimerHz;
        var report = new StringBuilder();
        report.AppendLine($"B01 Player Smoke {run.RunId} | {run.Backend} arm64 Release | Burst aus | 12/12 × Linear und Words");
        report.AppendLine($"Diagnose ohne Leistungswertung | SHA256 {hash} | HEAD {run.BenchHead}");
        report.AppendLine($"{run.Unity} | {run.Hardware} | {run.OS} | Last vor Build/Lauf {run.LoadBeforeBuild}/{run.LoadBeforeRun}");
        report.AppendLine($"Build {run.BuildNs / 1e6:F2} ms | Start {run.StartupNs / 1e6:F2} ms | B01 {Ms(run.ValidationTicks):F3} ms | Transfer {Ms(run.TransferTicks):F3} ms");
        report.AppendLine("Pro Kern 3 Aufwärmaufrufe und 5 × 16 Aufrufe. Median und Stichprobenstandardabweichung je Aufruf.");
        var seen = new HashSet<(int, string, string, string)>();
        foreach (var row in run.Cases)
        {
            if (row?.Case is not { } c || row.Variant is not ("Linear" or "Words") ||
                !seen.Add((c.Edge, c.Pattern, c.Operation, row.Variant)) ||
                !reference.Cases.Contains(new B01.Case(c.Edge, c.Pattern, c.Operation, c.Unit, c.Expected)) ||
                c.Type != "bool" || c.Seed != "offset=0" || c.Expected != c.Actual ||
                row.CallsPerSample != 16 || row.WarmupTicks < 0 || row.ReturnSums.Length != 5 ||
                row.ReturnSums.Any(s => s != c.Expected * row.CallsPerSample) ||
                row.SampleTicks.Length != 5 || row.SampleTicks.Any(t => t <= 0))
                throw new InvalidDataException("Ungültiger oder doppelter Player-Fall.");

            double[] ns = row.SampleTicks.Select(t => t * 1e9 / run.TimerHz / row.CallsPerSample).Order().ToArray();
            double mean = ns.Average();
            double sd = Math.Sqrt(ns.Sum(t => (t - mean) * (t - mean)) / (ns.Length - 1));
            if (!Close(row.MedianNs, ns[2]) || !Close(row.SampleSdNs, sd))
                throw new InvalidDataException("Player-Statistik stimmt nicht mit Rohzeiten überein.");
            string warmup = row.WarmupTicks == 0 ? "unter Timerauflösung" : $"{Ms(row.WarmupTicks):F4} ms";
            report.AppendLine($"{c.Edge}³ {c.Pattern} {c.Operation} {row.Variant} = {c.Actual} | Warm-up {warmup} | Median {ns[2]:F2} ns/{c.Unit} | SD {sd:F2} ns");
        }
        return report.ToString();
    }
}
