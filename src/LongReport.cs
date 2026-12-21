using System.Text;
using System.Text.RegularExpressions;

namespace VoxelBench;

internal static partial class ChunkReport
{
    // Full JSON in 0.15.6 serializes the effective job only in DisplayInfo.
    internal const string LongJob = "LongReads(OutlierMode=DontRemove, EnvironmentVariables=DOTNET_TieredCompilation=0, " +
        "IterationCount=15, IterationTime=500ms, LaunchCount=3, WarmupCount=5)";

    internal record Launch(int Index, long Operations, double MinimumMs, double MedianMs, double MaximumMs,
        double Median, double Deviation, double Cv)
    {
        public bool Short => MinimumMs < 100;
        public bool Unstable => Cv > 0.10;
    }

    internal static Launch[] Analyze(SampleTime[] measurements)
    {
        var workload = measurements.Where(m => m.IterationMode == "Workload").ToArray();
        if (workload.Any(m => m.LaunchIndex is < 1 or > 3 || m.Operations <= 0 ||
            !double.IsFinite(m.Nanoseconds) || m.Nanoseconds < 0))
            throw new InvalidDataException("Ungültige Startnummer, Operationszahl oder Dauer.");

        return Enumerable.Range(1, 3).Select(index =>
        {
            var launch = workload.Where(m => m.LaunchIndex == index).ToArray();
            SampleTime[] Stage(string stage, int count)
            {
                var values = launch.Where(m => m.IterationStage == stage).OrderBy(m => m.IterationIndex).ToArray();
                if (!values.Select(m => m.IterationIndex).SequenceEqual(Enumerable.Range(1, count)))
                    throw new InvalidDataException($"Start {index}: {stage} unvollständig oder doppelt.");
                return values;
            }

            var warmup = Stage("Warmup", 5);
            var actual = Stage("Actual", 15);
            var result = Stage("Result", 15);
            long operations = actual[0].Operations;
            if (operations <= 1 || !launch.Any(m => m.IterationStage == "Pilot") ||
                warmup.Concat(actual).Concat(result).Any(m => m.Operations != operations) ||
                result.Where((m, i) => m.Nanoseconds <= 0 || m.Nanoseconds > actual[i].Nanoseconds).Any())
                throw new InvalidDataException($"Start {index}: Aufrufzahl, Kalibrierung oder Nettozeit unplausibel.");

            var times = actual.Select(m => m.Nanoseconds / 1e6).ToList();
            var samples = result.Select(m => m.Nanoseconds / m.Operations).ToList();
            double mean = samples.Average();
            double sd = Math.Sqrt(samples.Sum(t => (t - mean) * (t - mean)) / (samples.Count - 1));
            return new Launch(index, operations, times.Min(), Pair.Median(times), times.Max(),
                Pair.Median(samples), sd, sd / mean);
        }).ToArray();
    }

    internal static double RelativeRange(Launch[] launches)
    {
        var medians = launches.Select(l => l.Median).ToList();
        return (medians.Max() - medians.Min()) / Pair.Median(medians);
    }

    private static bool MatchesLog(string[] block, Row row, int launch)
    {
        var actual = row.Measurements.Where(m => m.IterationMode == "Workload" &&
            m.IterationStage == "Actual" && m.LaunchIndex == launch).OrderBy(m => m.IterationIndex);
        var expected = actual.Select(m => FormattableString.Invariant(
            $"{m.IterationIndex}: {m.Operations} op, {m.Nanoseconds:F2} ns"));
        var logged = block.Where(line => line.StartsWith("WorkloadActual ", StringComparison.Ordinal))
            .Select(line => Regex.Match(line, @"^WorkloadActual +(\d+: \d+ op, \d+\.\d+ ns),").Groups[1].Value);
        return logged.SequenceEqual(expected);
    }

    private static bool AppendLaunches(StringBuilder text, Result result, string log)
    {
        var lines = File.ReadAllLines(log);
        var processes = new HashSet<string>();
        bool valid = true;
        foreach (var row in new[] { result.Binary, result.Full })
        {
            var section = lines.SkipWhile(s => !s.StartsWith("// Benchmark: " + row.DisplayInfo, StringComparison.Ordinal))
                .Skip(1).TakeWhile(s => !s.StartsWith("// Benchmark:", StringComparison.Ordinal)).ToArray();
            var launches = Analyze(row.Measurements);
            string unit = result.Check.Access ? "1024 Abfragen" : "Chunk";
            text.AppendLine($"{row.Method} | ns/{unit} | allokiert {row.Memory?.BytesAllocatedPerOperation?.ToString() ?? "k.A."} B/{unit}");
            foreach (var item in launches)
            {
                var block = section.SkipWhile(s => s != $"// Launch: {item.Index} / 3").Skip(1)
                    .TakeWhile(s => !s.StartsWith("// Launch:", StringComparison.Ordinal)).ToArray();
                var info = block.Where(s => s.StartsWith("VBH pid=", StringComparison.Ordinal)).ToArray();
                var pid = info.Length == 1 ? Regex.Match(info[0], @"^VBH pid=([0-9]+) priority=\w+ qos=\w+ uptime=.+$").Groups[1].Value : "";
                if (pid.Length == 0 || !processes.Add(pid) || !block.Contains($"// Benchmark Process {pid} has exited with code 0.") ||
                    !MatchesLog(block, row, item.Index))
                    throw new InvalidDataException($"{row.Method}: Prozess- oder Aufrufnachweis fehlt.");
                text.AppendLine($"  Start {item.Index} | {info[0]}");
                text.AppendLine($"  n=15 | {item.Operations} Aufrufe/Iteration | ms min/med/max {item.MinimumMs:F3}/{item.MedianMs:F3}/{item.MaximumMs:F3} | " +
                    $"Median {item.Median:F3} | SD {item.Deviation:F3} | CV {item.Cv:P2}" +
                    (item.Short ? " | zu kurz" : "") + (item.Unstable ? " | instabil" : ""));
                valid &= !item.Short && !item.Unstable;
            }
            double range = RelativeRange(launches);
            text.AppendLine($"  Relative Spannweite der Startmediane {range:P2}" + (range > 0.10 ? " | instabil" : ""));
            valid &= range <= 0.10;
        }
        text.AppendLine(valid ? "Paar stabil" : "Paar ausgeschlossen. Keine Leistungswertung.");
        if (!valid && result.Check.Profile == "pilot")
            throw new InvalidDataException($"Pilot zu kurz oder instabil. Keine Matrix.\n{text}");
        return valid;
    }
}
