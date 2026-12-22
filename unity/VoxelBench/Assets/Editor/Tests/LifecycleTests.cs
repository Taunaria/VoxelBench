using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VoxelBench.Editor.Tests
{
    public sealed class LifecycleTests
    {
        private static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "../../.."));

        [TestCase(false)]
        [TestCase(true)]
        public void CompareEachB01CaseAndTransferSize(bool packed)
        {
            var data = B01.Verify(Root, out var files);
            foreach (var c in data.Cases)
            {
                var state = new PlayerSmoke.State(files, c.Edge, c.Pattern);
                var original = files[$"datasets/B01/{c.Edge}-{c.Pattern}.full.bin"];
                const int n = 3;
                int bytes = n * original.Length / (packed ? 8 : 1);
                var reference = Lifecycle.Run(c, state, original, packed, Strategy.Managed,
                    Route.Direct, n, 0, true, false, false);
                foreach (var strategy in new[] { Strategy.Fresh, Strategy.Persistent, Strategy.Ranges })
                foreach (Route route in Enum.GetValues(typeof(Route)))
                {
                    var result = Lifecycle.Run(c, state, original, packed, strategy, route, n,
                        route == Route.Parallel ? 2 : 0, true, false, Unity.Burst.BurstCompiler.IsEnabled);
                    CollectionAssert.AreEqual(reference.Steps.Select(s => s.Sum), result.Steps.Select(s => s.Sum));
                    CollectionAssert.AreEqual(new[] { bytes, strategy == Strategy.Fresh ? bytes : 0,
                        strategy == Strategy.Ranges ? n * (packed ? 16 : 2) : bytes, bytes },
                        result.Steps.Select(s => s.CopiedBytes));
                    Assert.AreEqual(0, result.Steps[3].HeldBytes);
                    Assert.AreEqual(n * c.Expected, result.Steps[0].Sum);
                }
            }
        }

        [Test]
        public void AllocationControlAndUnchangedReuse()
        {
            B01.Verify(Root, out var files);
            var state = new PlayerSmoke.State(files, 8, "Sparse");
            var words = new[] { state.Words };
            var output = new ChunkBatch.Result[1];
            TestDelegate fresh = () =>
            {
                using var buffer = new ChunkBatch.Transfer(8, Operation.CountSetBits, 1, true, state.Queries);
                buffer.Sync(0, false, null, words);
                buffer.Read(0, Route.Direct, 0, output);
            };
            fresh();
            Assert.That(fresh, Is.AllocatingGCMemory());
            using var owner = new ChunkBatch.Transfer(8, Operation.CountSetBits, 1, true, state.Queries);
            owner.Sync(0, false, null, words);
            TestDelegate reuse = () =>
            {
                for (int i = 0; i < 16; i++)
                {
                    owner.Sync(0, true, null, words);
                    owner.Read(0, Route.Direct, 0, output);
                }
            };
            reuse();
            Assert.That(reuse, Is.Not.AllocatingGCMemory());
            Assert.AreEqual(27, output[0].Value);
        }

        [Test]
        public void DetectStaleInputsEvenWithEqualTotals()
        {
            B01.Verify(Root, out var files);
            var state = new PlayerSmoke.State(files, 8, "Checkerboard");
            var original = files["datasets/B01/8-Checkerboard.full.bin"];
            using var owner = new ChunkBatch.Transfer(8, Operation.IsSet, 1, true, state.Queries);
            var output = new ChunkBatch.Result[1];
            Assert.Throws<InvalidOperationException>(() => owner.Read(0, Route.Direct, 0, output));
            owner.Sync(0, true, null, new[] { state.Words });
            Assert.Throws<InvalidOperationException>(() => owner.Sync(2, true, null, new[] { state.Words }));
            Assert.Throws<InvalidOperationException>(() => owner.Read(1, Route.Direct, 0, output));
            owner.Sync(1, true, null, new[] { state.Words }); // Deliberately omit both edits.
            Assert.Throws<InvalidOperationException>(() => owner.Sync(0, true, null, new[] { state.Words }));
            owner.Read(1, Route.Direct, 0, output);
            Assert.AreEqual(512, output[0].Value);
            Assert.Throws<InvalidDataException>(() => owner.Verify(Lifecycle.Snapshot(original, 1)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CancellationDrainsJobsBeforeRelease(bool parallel)
        {
            B01.Verify(Root, out var files);
            var state = new PlayerSmoke.State(files, 8, "Sparse");
            var cells = files["datasets/B01/8-Sparse.full.bin"];
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var output = new ChunkBatch.Result[1];
                var owner = new ChunkBatch.Transfer(8, Operation.CountSetBits, 1, false, state.Queries);
                try
                {
                    owner.Sync(0, false, new[] { cells }, null);
                    Assert.Throws<OperationCanceledException>(() =>
                        owner.Read(0, parallel ? Route.Parallel : Route.Serial, parallel ? 1 : 0, output, () =>
                        {
                            Assert.Throws<InvalidOperationException>(() => owner.Dispose());
                            Assert.Throws<InvalidOperationException>(() => owner.Sync(1, true, new[] { cells }, null));
                            throw new OperationCanceledException();
                        }));
                    Assert.AreEqual(0, output[0].Writes);
                    owner.Read(0, Route.Direct, 0, output);
                    Assert.AreEqual(27, output[0].Value);
                }
                finally { owner.Dispose(); }
                owner.Dispose();
                Assert.IsTrue(owner.Released);
                Assert.Throws<ObjectDisposedException>(() => owner.Read(0, Route.Direct, 0, output));
            }
        }
    }
}
