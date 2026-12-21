using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace VoxelBench
{
    public static class B01
    {
        // Pin the original P7 bytes independently of the adjacent checksum file.
        public const string ManifestHash = "c220f97ce909135f2f60903e280afa9e35ab66cdf8b4d3206352efca9b31bac3";

        [Serializable]
        private class Input
        {
            public string Path = null, Sha256 = null;
            public int Bytes = 0;
        }

        [Serializable]
        private class Manifest
        {
            public string Dataset = null, Revision = null;
            public Input[] Files = null;
            public Result[] Cases = null;
        }

        [Serializable]
        public class Result
        {
            public int Edge, Expected, Actual;
            public string Pattern, Operation, Unit, Type, Seed;
        }

        [Serializable]
        public class Summary
        {
            public string Dataset, Revision, ManifestSha256;
            public int Cells, Queries;
            public Result[] Cases = null;
        }

        private static string Hash(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public static Summary Verify(string root) => Verify(root, out _);

        public static Summary Verify(string root, out Dictionary<string, byte[]> files)
        {
            string path = Path.Combine(root, "reference/B01/manifest.json");
            byte[] raw = File.ReadAllBytes(path);
            if (Hash(raw) != ManifestHash ||
                File.ReadAllText(path + ".sha256") != ManifestHash + "  manifest.json\n")
                throw new InvalidDataException("B01 manifest SHA-256 mismatch");

            var manifest = JsonUtility.FromJson<Manifest>(Encoding.UTF8.GetString(raw));
            files = new Dictionary<string, byte[]>();
            foreach (var input in manifest.Files)
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(root, input.Path));
                if (bytes.Length != input.Bytes || Hash(bytes) != input.Sha256)
                    throw new InvalidDataException("B01 length or SHA-256 mismatch: " + input.Path);
                files.Add(input.Path, bytes);
            }

            var summary = new Summary
            {
                Dataset = manifest.Dataset, Revision = manifest.Revision,
                ManifestSha256 = ManifestHash, Cases = manifest.Cases
            };
            foreach (var state in summary.Cases.GroupBy(c => (c.Edge, c.Pattern)))
            {
                var (edge, pattern) = state.Key;
                string prefix = $"datasets/B01/{edge}";
                string name = $"{prefix}-{pattern}";
                var cells = files[name + ".full.bin"];
                var packed = files[name + ".words.bin"];
                var answers = files[name + ".answers.bin"];
                using var xyz = new BinaryReader(new MemoryStream(files[prefix + ".xyz.bin"]));

                int set = 0, hits = 0;
                for (int j = 0; j < cells.Length; j++)
                {
                    int bit = (packed[j / 8] >> (j % 8)) & 1;
                    if (cells[j] != bit)
                        throw new InvalidDataException($"{name} cell {j}");
                    set += bit;
                }
                for (int i = 0; i < answers.Length; i++)
                {
                    int j = i % cells.Length;
                    if (xyz.ReadUInt32() != j % edge || xyz.ReadUInt32() != j / edge % edge ||
                        xyz.ReadUInt32() != j / (edge * edge) || cells[j] != answers[i])
                        throw new InvalidDataException($"{name} query {i}");
                    hits += cells[j];
                }
                summary.Cells += cells.Length;
                summary.Queries += answers.Length;
                foreach (var c in state)
                {
                    c.Actual = c.Operation switch
                    {
                        "IsSet" => hits,
                        "CountSetBits" => set,
                        "CountClearBits" => cells.Length - set,
                        _ => throw new InvalidDataException(c.Operation)
                    };
                    if (c.Actual != c.Expected)
                        throw new InvalidDataException($"{name} {c.Operation}: {c.Actual} != {c.Expected}");
                }
            }
            return summary;
        }
    }
}
