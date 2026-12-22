using System.Diagnostics;
using static VoxelBench.MemoryReport;

namespace VoxelBench.M7;

internal sealed record Sample(string Operation, int Count, long Ticks, long Allocated);
internal sealed record Replay(Checkpoint[] States, Sample[] Samples, int LoadBytes, int InitialBlocks, int FinalBlocks);
internal sealed record Case(string Name, int Edge, int Step, Storage Heap, Replay[] Replays);
internal sealed record Series(int Number, int Pid, DateTimeOffset Start, DateTimeOffset End, Control Calibration, Case[] Cases);

internal static class Probe
{
    internal const int Roots = 2;

    internal static Replay Execute(Scenario s, int edge, int step)
    {
        var scene = new Scene(s, edge, step);
        var reference = new Reference(s);
        var states = new List<Checkpoint>();
        var samples = new List<Sample>();
        int blocks = scene.Blocks, size = 0;
        void Time(string operation, int count, Action action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            action();
            long ticks = Stopwatch.GetTimestamp() - start;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (ticks <= 0) throw new InvalidDataException($"M7 timer {operation}");
            samples.Add(new(operation, count, ticks, bytes));
        }

        foreach (string name in Scenario.Steps)
        {
            if (name == "Load")
            {
                byte[] snapshot = scene.Save();
                size = snapshot.Length;
                Time(name, 1, () => scene = Scene.Load(snapshot, edge, step));
            }
            else if (name != "Start")
            {
                var edit = s.Edit(name);
                Time(name, 1, () => scene.Apply(name, edit));
            }
            reference.Advance(name);
            states.Add(reference.Check(scene, edge, name));
            if (name is not ("Start" or "Load")) continue;
            foreach (var set in s.Reads)
            {
                var answers = new int[set.Addresses.Length];
                Time(name + "/" + set.Pattern, answers.Length, () =>
                {
                    for (int i = 0; i < answers.Length; i++) answers[i] = scene.Read(set.Addresses[i]);
                });
                for (int i = 0; i < answers.Length; i++)
                    if (answers[i] != reference.Read(set.Addresses[i]))
                        throw new InvalidDataException($"M7 {name} {set.Pattern} address {set.Addresses[i]}");
            }
        }
        return new(states.ToArray(), samples.ToArray(), size, blocks, scene.Blocks);
    }

    internal static IEnumerable<(string Name, int Edge, int Step)> Order(bool full, int number)
    {
        foreach (var name in new[] { "Block48", "Spread48" })
        foreach (int edge in full ? VA2.World.Edges : new[] { 64 })
        foreach (int step in number % 2 == 1 ? new[] { 1, 4 } : new[] { 4, 1 })
            yield return (name, edge, step);
    }

    internal static Series Run(bool full, int number)
    {
        var start = DateTimeOffset.UtcNow;
        var calibration = M6.Probe.Calibrate();
        var cases = new List<Case>();
        foreach (var (name, edge, step) in Order(full, number))
        {
            var s = Scenario.Create(name);
            Execute(s, edge, step); // Verify and warm before recording.
            var replays = Enumerable.Range(0, full ? 3 : 1).Select(_ => Execute(s, edge, step)).ToArray();
            Scene Create()
            {
                var scene = new Scene(s, edge, step);
                foreach (var edit in s.Farm.Actions.Concat(s.House.Actions)) scene.Apply(edit.Name, edit);
                return scene;
            }
            int payload = Create().Payload;
            var heap = M6.Probe.MeasureHeap(Roots, replays[0].FinalBlocks, Scenario.Size + VA2.World.Area +
                3 * VA2.World.Volume, payload, Create);
            cases.Add(new(name, edge, step, heap, replays));
        }
        return new(number, Environment.ProcessId, start, DateTimeOffset.UtcNow, calibration, cases.ToArray());
    }
}
