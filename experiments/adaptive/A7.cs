namespace VoxelBench;

// Deliberately artificial controls. No timing observation feeds back into the policy.
internal static class A7
{
    internal const int Dwell = 3, Reserve = 12, Analysis = 1, Copy = 2;
    internal static readonly string[] Modes = ["Fest", "A5", "Sofort", "S", "D", "N", "SD", "SN", "DN", "SDN"];

    internal static A6.Edit[] Sequence(int edge, bool mask, string scenario)
    {
        if (edge is not (8 or 16)) throw new ArgumentOutOfRangeException(nameof(edge));
        int[] counts = scenario switch
        {
            "Pendel" => [3,5,3,5,3,5,3,5,3],
            "Grenze" => [2,6,2,6,2,6,2,6,2],
            "Vielfalt" => [8,8,8,8,8,8,8,8,8],
            "Stabil" => [0,0,0,0,0,0,0,0,0],
            "Sprung" => [0,0,8,8,8,8,0,0,0],
            _ => throw new ArgumentException(nameof(scenario))
        };
        // For materials all cells remain occupied. The first eight cells carry
        // the signal. Only the strong negative phase also builds a checkerboard.
        var edits = new List<A6.Edit>();
        int cells = edge * edge * edge;
        bool Marked(int i, int count) => i < 8 ? i < count :
            count == 8 && (i%edge + i/edge%edge + i/(edge*edge)) % 2 == 0;
        for (int step = 0; step < counts.Length; step++)
        {
            var writes = new List<Trace.Step>();
            for (int i = 0; i < cells; i++)
            {
                bool marked = Marked(i, counts[step]);
                if (step > 0 && marked == Marked(i, counts[step-1])) continue;
                uint value = mask ? (marked ? 1u : 0u) : (marked ? uint.MaxValue : 1u);
                writes.Add(new(i, true, value));
            }
            // Maintain a small, independent stream of edits during stable phases.
            writes.Add(new(cells-1, true, mask ? (uint)(step%2) : (uint)(1+step%2)));
            edits.Add(new($"{scenario}-{step+1}", writes.ToArray()));
        }
        return edits.ToArray();
    }

    // Only the current eight cells are visible. Positive spread favours Binary/Flex.
    internal static int Spread(A6.IStore store)
    {
        uint marker = store.Format is "Binary" or "FullBool" ? 1 : uint.MaxValue;
        int marked = 0;
        for (int i = 0; i < 8; i++) if (store[i] == marker) marked++;
        return (4 - marked) * 10;
    }

    internal static int AccessCost(bool full, int spread) => full ? 100 + spread : 100;

    internal static string? Hold(string mode, bool full, int spread, int age)
    {
        if (mode is "Fest" or "A5" || !Modes.Contains(mode)) throw new ArgumentException(nameof(mode));
        int stay = AccessCost(full, spread);
        // Include a potential return in the prediction, charge only actual copies in scoring.
        int gain = stay - AccessCost(!full, spread) - Analysis - 2*Copy;
        return Filter(mode, full, stay, gain, age);
    }

    internal static string? Filter(string mode, bool full, int stay, int gain, int age)
    {
        if (gain <= 0) return "Kein Vorteil";
        if (mode == "Sofort") return null;
        if (mode.Contains('S') && gain*100 <= stay*(full ? 10 : 18)) return "Schwelle";
        if (mode.Contains('D') && age < Dwell) return "Verweildauer";
        if (mode.Contains('N') && gain <= Reserve) return "Reserve";
        return null;
    }
}
