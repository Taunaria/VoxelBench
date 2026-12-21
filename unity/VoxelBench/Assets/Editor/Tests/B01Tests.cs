using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace VoxelBench.Editor.Tests
{
    public class B01Tests
    {
        private static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "../../.."));

        [Test]
        public void ChecksEveryCellQueryAndCase()
        {
            var result = B01.Verify(Root);
            Assert.AreEqual("B01", result.Dataset);
            Assert.AreEqual(9216, result.Cells);
            Assert.AreEqual(4096, result.Queries);
            Assert.AreEqual(12, result.Cases.Length);
            Assert.IsTrue(result.Cases.All(c => c.Expected == c.Actual));
            CollectionAssert.AreEquivalent(new[] { 54, 215, 3881 },
                result.Cases.Where(c => c.Edge == 16 && c.Pattern == "Sparse").Select(c => c.Actual));
        }

        [TestCase("reference/B01/manifest.json")]
        [TestCase("reference/B01/manifest.json.sha256")]
        [TestCase("datasets/B01/8.xyz.bin")]
        [TestCase("datasets/B01/16-Sparse.words.bin")]
        public void RejectsWrongHash(string file)
        {
            var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
            try
            {
                foreach (string folder in new[] { "reference/B01", "datasets/B01" })
                {
                    var copy = temp.CreateSubdirectory(folder);
                    foreach (string source in Directory.GetFiles(Path.Combine(Root, folder)))
                        File.Copy(source, Path.Combine(copy.FullName, Path.GetFileName(source)));
                }
                string path = Path.Combine(temp.FullName, file);
                byte[] bytes = File.ReadAllBytes(path);
                bytes[0] ^= 1;
                File.WriteAllBytes(path, bytes);
                var error = Assert.Throws<InvalidDataException>(() => B01.Verify(temp.FullName));
                StringAssert.Contains("SHA-256", error.Message);
            }
            finally
            {
                temp.Delete(true);
            }
        }
    }
}
