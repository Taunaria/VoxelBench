// Source for reuse by the player. Keep the runner and VoxelNexus out of this file.
namespace VoxelBench.Managed
{
    public readonly struct Query
    {
        public readonly int X, Y, Z;
        public Query(int x, int y, int z) { X = x; Y = y; Z = z; }
        public int Index(int width, int height) => X + width * (Y + height * Z);
    }

    // Callers supply validated coordinates and exactly ceil(volume / 64) words.
    public static class Kernels
    {
        public static bool IsSet(ulong[] words, int index) =>
            (words[index >> 6] & (1UL << (index & 63))) != 0;

        public static int Hits(bool[] cells, Query[] queries, int width, int height)
        {
            int hits = 0;
            foreach (var q in queries)
                if (cells[q.Index(width, height)]) hits++;
            return hits;
        }

        public static int Hits(ulong[] words, Query[] queries, int width, int height)
        {
            int hits = 0;
            foreach (var q in queries)
                if (IsSet(words, q.Index(width, height))) hits++;
            return hits;
        }

        public static int CountSet(bool[] cells)
        {
            int count = 0;
            for (int i = 0; i < cells.Length; i++)
                if (cells[i]) count++;
            return count;
        }

        private static int PopCount(ulong word)
        {
#if UNITY_5_3_OR_NEWER
            return Unity.Mathematics.math.countbits(word);
#else
            return System.Numerics.BitOperations.PopCount(word);
#endif
        }

        public static int CountSet(ulong[] words, int volume)
        {
            int count = 0;
            int whole = volume >> 6;
            for (int i = 0; i < whole; i++)
                count += PopCount(words[i]);
            int tail = volume & 63;
            if (tail != 0)
                count += PopCount(words[whole] & ((1UL << tail) - 1));
            return count;
        }

        public static int CountClear(bool[] cells) => cells.Length - CountSet(cells);
        public static int CountClear(ulong[] words, int volume) => volume - CountSet(words, volume);
    }
}
