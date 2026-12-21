using System.Text.Json;
using Xunit;
using static VoxelBench.PlayerReport;

namespace VoxelBench.Tests;

public class PlayerTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    public void Dispose() => temp.Delete(true);

    private static PlayerRun Fixture()
    {
        var reference = B01.Reference();
        var rows = (from c in reference.Cases
                    from variant in new[] { "Linear", "Words" }
                    select new Row(new Result(c.Edge, c.Pattern, c.Operation, c.Type, c.Seed,
                        c.Unit, c.Expected, c.Expected), variant, 16, 11,
                        [16, 32, 48, 64, 80], Enumerable.Repeat(16 * c.Expected, 5).ToArray(),
                        3, Math.Sqrt(2.5))).ToArray();
        return new PlayerRun("unity-player-smoke-v1", false, new string('a', 40), new string('b', 64),
            "c02631ffc030", "Release", "arm64", "Apple", "macOS", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(1), 2, 1, 2000000, 1000000, new string('c', 64),
            Guid.NewGuid().ToString("N"), "Mono", "6000.3.21f1", "B01", B01.Revision, reference.Hash,
            false, false, 9216, 4096, 3, 1000000000, 500, 300, rows);
    }

    private string Import(PlayerRun run)
    {
        string input = Path.Combine(temp.FullName, "input.json");
        File.WriteAllBytes(input, JsonSerializer.SerializeToUtf8Bytes(run));
        return Archive.Player(input, temp.FullName);
    }

    [Theory]
    [InlineData("Mono")]
    [InlineData("IL2CPP")]
    public void ImportsOnlyVerifiedPlayerData(string backend)
    {
        var path = Import(Fixture() with { Backend = backend });
        string text = File.ReadAllText(path);
        Assert.Contains(backend + " arm64 Release", text);
        Assert.Contains("16³ Sparse CountSetBits Words = 215", text);
        Assert.Equal(24, text.Split(" | SD ").Length - 1);
        Assert.Equal(File.ReadAllBytes(Path.Combine(temp.FullName, "input.json")),
            File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "smoke.json")));
    }

    [Fact]
    public void FlagsWarmupBelowTimerResolution()
    {
        var run = Fixture();
        run.Cases[0] = run.Cases[0] with { WarmupTicks = 0 };
        Assert.Contains("Warm-up unter Timerauflösung", File.ReadAllText(Import(run)));
    }

    [Theory]
    [InlineData("warmup")]
    [InlineData("editor")]
    [InlineData("burst")]
    [InlineData("development")]
    [InlineData("manifest")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong returns")]
    [InlineData("unit")]
    [InlineData("consumption")]
    [InlineData("transfer")]
    [InlineData("median")]
    [InlineData("sd")]
    [InlineData("ticks")]
    public void RejectsBadExportWithoutPublishing(string error)
    {
        var run = Fixture();
        var rows = run.Cases;
        var first = rows[0];
        switch (error)
        {
            case "editor": run = run with { Backend = "Editor" }; break;
            case "burst": run = run with { Burst = true }; break;
            case "development": run = run with { Development = true }; break;
            case "manifest": run = run with { ManifestSha256 = new string('0', 64) }; break;
            case "missing": run = run with { Cases = rows[1..] }; break;
            case "duplicate": rows[1] = first; break;
            case "wrong returns":
                for (int i = 0; i < 2; i++)
                    rows[i] = rows[i] with { Case = first.Case with { Actual = 0, Expected = 0 }, ReturnSums = new int[5] };
                break;
            case "unit": rows[0] = first with { Case = first.Case with { Unit = "Chunk" } }; break;
            case "consumption": first.ReturnSums[3]++; break;
            case "transfer": run = run with { TransferTicks = 0 }; break;
            case "median": rows[0] = first with { MedianNs = 1 }; break;
            case "sd": rows[0] = first with { SampleSdNs = -1 }; break;
            case "warmup": rows[0] = first with { WarmupTicks = -1 }; break;
            case "ticks": first.SampleTicks[0] = 0; break;
        }
        Assert.Throws<InvalidDataException>(() => Import(run));
        Assert.Empty(temp.GetDirectories());
    }
}
