using System.Diagnostics;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using VoxelNexus.Benchmarks;

namespace VoxelBench.Benchmarks;

// Composition deliberately avoids inheriting ShortRun and [IterationSetup].
// Only the read-only methods are safe to repeat on the prepared data.
[MemoryDiagnoser]
public class LongReads
{
    [Params("8x8x8", "16x16x16")]
    public string SizeLabel { get; set; } = null!;

    [Params(OccupancyPattern.Sparse, OccupancyPattern.Checkerboard)]
    public OccupancyPattern Pattern { get; set; }

    private readonly BinaryChunkCountingBenchmarks counting = new();
    private readonly BinaryChunkAccessBenchmarks access = new();

    [DllImport("libSystem.dylib")]
    private static extern int pthread_set_qos_class_self_np(uint qos, int relativePriority);

    [DllImport("libSystem.dylib")]
    private static extern uint qos_class_self();

    [GlobalSetup]
    public void Setup()
    {
        foreach (var suite in new BinaryChunkBenchmarkBase[] { counting, access })
        {
            suite.SizeLabel = SizeLabel;
            suite.Pattern = Pattern;
            suite.GlobalSetup();
        }

        string qos = "default";
        if (OperatingSystem.IsMacOS())
        {
            const uint userInitiated = 0x19; // sys/qos.h, only this benchmark thread
            if (pthread_set_qos_class_self_np(userInitiated, 0) != 0 || qos_class_self() != userInitiated)
                throw new InvalidOperationException("Could not establish USER_INITIATED QoS.");
            qos = "userInitiated";
        }
        using var process = Process.GetCurrentProcess();
        using var uptime = Process.Start(new ProcessStartInfo("uptime") { RedirectStandardOutput = true })!;
        string load = uptime.StandardOutput.ReadToEnd().Trim();
        uptime.WaitForExit();
        if (uptime.ExitCode != 0 || load.Length == 0) throw new InvalidDataException("Missing load average.");
        Console.WriteLine($"VBH pid={process.Id} priority={process.PriorityClass} qos={qos} uptime={load}");
    }

    [Benchmark] public int Binary_IsSet() => access.Binary_IsSet();
    [Benchmark] public int Full_IsSet() => access.Full_IsSet();
    [Benchmark] public int Binary_CountSetBits() => counting.Binary_CountSetBits();
    [Benchmark] public int Full_CountSetBits() => counting.Full_CountSetBits();
    [Benchmark] public int Binary_CountClearBits() => counting.Binary_CountClearBits();
    [Benchmark] public int Full_CountClearBits() => counting.Full_CountClearBits();
}
