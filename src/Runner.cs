using System.Text.Json;

namespace VoxelBench;

internal record Header(DateTimeOffset StartedUtc, bool Smoke, int Samples, string? GitHead = null,
    string? GitDiffSha256 = null, string? SourceSha256 = null, string? DllSha256 = null, string? Host = null,
    string? Cpu = null, bool? TieredCompilation = null);

internal record Sample(double Nanoseconds, double AllocatedBytes, double Gen0, double Gen1, double Gen2)
{
    public bool Valid => new[] { Nanoseconds, AllocatedBytes, Gen0, Gen1, Gen2 }
        .All(value => value >= 0 && double.IsFinite(value));
}

internal record Measurement(int Edge, string Pattern, string Mode, string Type, string Unit,
    int Iterations, int AccessesPerIteration, Sample[] Samples, long PeakResidentBytes,
    string? Runtime = null, string? Os = null, string? Architecture = null, JsonElement? Seed = null);

internal static class Runner
{
    internal static readonly string[] Operations = ["ToFlex", "ToFull", "FullRoundtrip", "FlexRoundtrip"];
    private static readonly string[] AccessModes = [
        "FullReadSequential", "FullReadDistributed", "FullWriteSequential", "FullWriteDistributed",
        "FlexReadSequential", "FlexReadDistributed", "FlexWriteSequential", "FlexWriteDistributed"
    ];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public static Run Read(IEnumerable<string> lines)
    {
        Header? header = null;
        DateTimeOffset? end = null;
        var rows = new Dictionary<(int Edge, string Pattern, string Mode), Measurement>();
        int lineNumber = 0;
        foreach (var line in lines)
        {
            lineNumber++;
            try
            {
                var json = JsonSerializer.Deserialize<JsonElement>(line, Options);
                var record = json.GetProperty("record").GetString();
                switch (record)
                {
                    case "environment" when lineNumber == 1:
                        header = json.Deserialize<Header>(Options)!;
                        if (header.Samples != 5 || header.StartedUtc == default)
                            throw new InvalidDataException("Ungültiger Laufkopf oder Stichprobenzahl.");
                        break;
                    case "measurement" when header != null && end == null:
                        var row = json.Deserialize<Measurement>(Options)!;
                        bool access = AccessModes.Contains(row.Mode);
                        if (row.Type != "uint32" || row.Iterations <= 0 || row.PeakResidentBytes <= 0 ||
                            row.Unit != (access ? "access" : "chunk") ||
                            row.AccessesPerIteration != (access ? 4096 : 0) ||
                            row.Samples.Length != header.Samples || row.Samples.Any(s => s is null || !s.Valid))
                            throw new InvalidDataException("Ungültige Messung, Einheit oder Stichproben.");
                        if (!rows.TryAdd((row.Edge, row.Pattern, row.Mode), row))
                            throw new InvalidDataException($"Doppelter Fall {row.Edge}/{row.Pattern}/{row.Mode}.");
                        break;
                    case "finished" when header != null && end == null:
                        end = json.GetProperty("endedUtc").GetDateTimeOffset();
                        if (end < header.StartedUtc) throw new InvalidDataException("Laufende vor Start.");
                        break;
                    default:
                        throw new InvalidDataException("Unbekannter oder falsch angeordneter Datensatz.");
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
                                       or FormatException or InvalidDataException)
            {
                throw new InvalidDataException($"Zeile {lineNumber}: {ex.Message}", ex);
            }
        }

        if (header == null || end == null)
            throw new InvalidDataException("Unvollständige Datei (environment oder finished fehlt).");

        int[] edges = header.Smoke ? [8] : [8, 16, 32, 64];
        string[] patterns = header.Smoke ? ["Homogeneous", "Random"] :
            ["Air", "Homogeneous", "ThinWalls", "Opening", "Destroyed", "Organic", "Checkerboard", "Random"];
        var pairs = new List<Pair>();
        var accesses = new List<Measurement>();
        foreach (int edge in edges)
        foreach (string pattern in patterns)
        {
            Measurement Take(string mode) => rows.Remove((edge, pattern, mode), out var row)
                ? row : throw new InvalidDataException($"Fehlender Fall {edge}/{pattern}/{mode}.");

            foreach (var mode in Operations)
            {
                var optimized = Take(mode);
                var naive = Take("Naive" + mode);
                if (optimized.Seed?.GetRawText() != naive.Seed?.GetRawText() ||
                    optimized.Runtime != naive.Runtime || optimized.Os != naive.Os ||
                    optimized.Architecture != naive.Architecture)
                    throw new InvalidDataException($"Abweichende Paarmetadaten {edge}/{pattern}/{mode}.");
                pairs.Add(new Pair(optimized, naive));
            }
            foreach (var mode in AccessModes) accesses.Add(Take(mode));
        }
        if (rows.Count != 0) throw new InvalidDataException("Unerwartete zusätzliche Fälle.");
        return new Run(header, end.Value, pairs, accesses);
    }
}
