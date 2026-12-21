using System;
using System.IO;
using System.Linq;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using UnityEngine;

namespace VoxelBench.Editor
{
    public static class SelfTest
    {
        [Serializable]
        private class Report
        {
            public string RunId, Profile, Unity, Burst, Collections, Mathematics, Error;
            public B01.Summary Data;
            public int ExitCode;
        }

        private static string Version(string name, string expected)
        {
            var package = PackageInfo.GetAllRegisteredPackages().Single(p => p.name == name);
            if (package.version != expected)
                throw new InvalidDataException($"{name}: {package.version} != {expected}");
            return package.version;
        }

        // Called once by tools/run-unity.py. No timings or player builds in this phase.
        public static void Run()
        {
            if (!Application.isBatchMode)
                throw new InvalidOperationException("Batch mode required");
            var report = new Report
            {
                RunId = Environment.GetEnvironmentVariable("VB_RUN_ID"),
                Profile = Environment.GetEnvironmentVariable("VB_PROFILE"),
                Unity = Application.unityVersion
            };
            try
            {
                if (!Guid.TryParseExact(report.RunId, "N", out _) ||
                    report.Profile is not ("Smoke" or "Development" or "Benchmark"))
                    throw new InvalidDataException("Use tools/run-unity.py");
                if (report.Unity != "6000.3.21f1")
                    throw new InvalidDataException("Unexpected Unity version");
                report.Burst = Version("com.unity.burst", "1.8.30");
                report.Collections = Version("com.unity.collections", "2.6.8");
                report.Mathematics = Version("com.unity.mathematics", "1.3.3");
                report.Data = B01.Verify(Environment.GetEnvironmentVariable("VB_DATA_ROOT"));
            }
            catch (Exception ex)
            {
                report.Error = ex.Message;
                report.ExitCode = 1;
            }

            string path = Environment.GetEnvironmentVariable("VB_RESULT");
            using (var stream = new StreamWriter(new FileStream(path, FileMode.CreateNew)))
                stream.WriteLine(JsonUtility.ToJson(report, true));
            EditorApplication.Exit(report.ExitCode);
        }
    }
}
