using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using VoxelBench.Managed;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VoxelBench.Editor.Tests
{
    public sealed class NativeTests
    {
        private static readonly Query[] First = { new Query(0, 0, 0) };

        [TestCase(1)]
        [TestCase(63)]
        [TestCase(64)]
        [TestCase(65)]
        [TestCase(127)]
        [TestCase(128)]
        [TestCase(765)]
        public void ChecksBoundariesAndDirtyTail(int size)
        {
            foreach (int filled in new[] { 0, 1, size })
            {
                var cells = new byte[size];
                var words = new ulong[(size + 63) / 64];
                var queries = new Query[size];
                for (int i = 0; i < size; i++)
                {
                    queries[i] = new Query(i, 0, 0);
                    if (i < size - filled) continue;
                    cells[i] = 1;
                    words[i / 64] |= 1UL << (i % 64);
                }
                using var owner = new NativeChunks(size, 1, 1, cells, words, queries);
                owner.Verify(cells);
                foreach (bool packed in new[] { false, true })
                {
                    Assert.AreEqual(filled, owner.Read(Operation.IsSet, packed, out _));
                    Assert.AreEqual(filled, owner.Read(Operation.CountSetBits, packed, out _));
                    Assert.AreEqual(size - filled, owner.Read(Operation.CountClearBits, packed, out _));
                }
                if (size % 64 == 0) continue;
                words[words.Length - 1] |= ulong.MaxValue << (size % 64);
                Assert.Throws<InvalidDataException>(() => new NativeChunks(size, 1, 1, cells, words, queries));
                using var dirty = new NativeArray<ulong>(words, Allocator.Temp);
                var view = new NativeBinaryChunk(dirty, size);
                Assert.AreEqual(filled, view.CountSetBits());
                Assert.AreEqual(size - filled, view.CountClearBits());
            }
        }

        [Test]
        public void RejectsMalformedBuffers()
        {
            var cells = new byte[1];
            var words = new ulong[1];
            Assert.Throws<ArgumentOutOfRangeException>(() => new NativeChunks(1, 0, 1, cells, words, First));
            Assert.Throws<OverflowException>(() => new NativeChunks(int.MaxValue, 2, 1, cells, words, First));
            Assert.Throws<InvalidDataException>(() => new NativeChunks(1, 1, 1, null, words, First));
            Assert.Throws<InvalidDataException>(() => new NativeChunks(1, 1, 1, cells, null, First));
            Assert.Throws<InvalidDataException>(() => new NativeChunks(1, 1, 1, cells, words, Array.Empty<Query>()));
            Assert.Throws<InvalidDataException>(() => new NativeChunks(1, 1, 1, new byte[] { 2 }, words, First));
            Assert.Throws<InvalidDataException>(() => new NativeChunks(1, 1, 1, cells, words,
                new[] { new Query(0, -1, 0) }));
            Assert.Throws<InvalidDataException>(() => new NativeChunks(1, 1, 1, cells, words,
                new[] { new Query(1, 0, 0) }));
            using var swapped = new NativeChunks(2, 1, 1, new byte[2], words, new[] { new Query(1, 0, 0) });
            Assert.Throws<InvalidDataException>(() => swapped.Verify(cells));
        }

        [Test]
        public void DisposesAfterFailureAndRejectsLateAccess()
        {
            var owner = new NativeChunks(1, 1, 1, new byte[1], new ulong[] { 1 }, First);
            Assert.Throws<InvalidDataException>(() =>
            {
                using (owner) owner.Verify(new byte[1]);
            });
            owner.Dispose();
            Assert.Throws<ObjectDisposedException>(() => owner.Read(Operation.IsSet, true, out _));
            Assert.Throws<ObjectDisposedException>(() => owner.Verify(new byte[1]));
        }

        [Test]
        public void RejectsFallbackMissingSignalAndWrongReturn()
        {
            Assert.Throws<InvalidDataException>(() => NativeSmoke.Check(1, 1, Execution.Unknown, true));
            Assert.Throws<InvalidDataException>(() => NativeSmoke.Check(1, 1, Execution.WithoutBurst, true));
            Assert.Throws<InvalidDataException>(() => NativeSmoke.Check(1, 1, Execution.WithBurst, false));
            Assert.Throws<InvalidDataException>(() => NativeSmoke.Check(0, 1, Execution.WithBurst, true));
        }

        [Test]
        public void B01AndHotPath()
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../.."));
            var data = B01.Verify(root, out var files);
            foreach (var group in data.Cases.GroupBy(c => (c.Edge, c.Pattern)))
            {
                var (edge, pattern) = group.Key;
                var state = new PlayerSmoke.State(files, edge, pattern);
                string name = $"datasets/B01/{edge}-{pattern}";
                using var owner = new NativeChunks(edge, edge, edge, files[name + ".full.bin"],
                    state.Words, state.Queries);
                owner.Verify(files[name + ".answers.bin"]);
                foreach (var c in group)
                foreach (bool packed in new[] { false, true })
                {
                    var op = (Operation)Enum.Parse(typeof(Operation), c.Operation);
                    Assert.AreEqual(c.Expected, owner.Read(op, packed, out _));
                    int count = 0;
                    TestDelegate batch = () =>
                    {
                        for (int i = 0; i < 16; i++) count += owner.Read(op, packed, out _);
                    };
                    batch();
                    Assert.AreEqual(16 * c.Expected, count);
                    count = 0;
                    Assert.That(batch, Is.Not.AllocatingGCMemory(), $"{edge} {pattern} {op} packed={packed}");
                    Assert.AreEqual(16 * c.Expected, count);
                }
            }
        }
    }
}
