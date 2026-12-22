using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace VoxelBench.Editor.Tests
{
    public sealed class JobTests
    {
        private static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "../../.."));

        [TestCase(1, 1)]
        [TestCase(16, 8)]
        [TestCase(16, 3)]
        [TestCase(17, 3)]
        [TestCase(256, 3)]
        public void IndependentResultsSurviveReuseAndRemainders(int count, int batch)
        {
            var data = B01.Verify(Root, out var files);
            foreach (var group in data.Cases.GroupBy(c => (c.Edge, c.Operation)))
            {
                var (edge, operation) = group.Key;
                var inputs = group.Select(c =>
                {
                    var state = new PlayerSmoke.State(files, edge, c.Pattern);
                    var cells = files[$"datasets/B01/{edge}-{c.Pattern}.full.bin"];
                    return (cells, state.Words, state.Queries, c.Expected);
                }).ToArray();
                var op = (Operation)Enum.Parse(typeof(Operation), operation);
                using var owner = new ChunkBatch(edge, op, count, inputs[0].Queries, i =>
                {
                    var item = inputs[i % 2];
                    return (item.cells, item.Words, item.Expected);
                });
                int sum = Enumerable.Range(0, count).Sum(i => inputs[i % 2].Expected);
                foreach (bool packed in new[] { false, true })
                foreach (var route in new[] { Route.Parallel, Route.Serial, Route.Direct, Route.Parallel })
                {
                    var sample = owner.Measure(route, packed, route == Route.Parallel ? batch : 0,
                        Unity.Burst.BurstCompiler.IsEnabled);
                    Assert.AreEqual(count, sample.Verified);
                    Assert.AreEqual(sum, sample.Sum);
                    Assert.GreaterOrEqual(sample.TotalTicks, 0);
                    if (route == Route.Direct)
                    {
                        Assert.AreEqual(-1, sample.ScheduleTicks);
                        Assert.AreEqual(-1, sample.CompleteTicks);
                    }
                    else
                    {
                        Assert.GreaterOrEqual(sample.ScheduleTicks, 0);
                        Assert.GreaterOrEqual(sample.CompleteTicks, 0);
                        Assert.LessOrEqual(sample.ScheduleTicks + sample.CompleteTicks, sample.TotalTicks);
                    }
                }
            }
        }

        [Test]
        public void RejectsInvalidRangesWrongChunkAndLateAccess()
        {
            B01.Verify(Root, out var files);
            var state = new PlayerSmoke.State(files, 8, "Sparse");
            var cells = files["datasets/B01/8-Sparse.full.bin"];
            ChunkBatch Create(int count, byte[] full) => new ChunkBatch(8, Operation.CountSetBits, count,
                state.Queries, i => (i == 0 ? cells : full, state.Words, i == 0 ? 27 : 256));
            Assert.Throws<ArgumentException>(() => Create(0, cells));
            Assert.Throws<ArgumentException>(() => Create(257, cells));
            Assert.Throws<InvalidDataException>(() => Create(2, new byte[511]));
            using var owner = Create(2, cells);
            foreach (int batch in new[] { 0, -1, 3 })
                Assert.Throws<ArgumentOutOfRangeException>(() => owner.Measure(Route.Parallel, false, batch, true));
            Assert.Throws<InvalidDataException>(() =>
                owner.Measure(Route.Parallel, false, 1, Unity.Burst.BurstCompiler.IsEnabled));
            owner.Dispose();
            Assert.Throws<ObjectDisposedException>(() => owner.Measure(Route.Direct, true, 0, true));
        }
    }
}
