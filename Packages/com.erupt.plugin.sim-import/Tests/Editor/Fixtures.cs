using System.IO;
using UnityEditor;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor.Tests
{
    /// <summary>
    /// The bundles these tests read. They are written by the package's own converter
    /// (<c>Python~/scripts/regenerate_test_fixtures.py</c>) from a MuJoCo cell with three arms and
    /// from a USD room, so the tests here check the Unity half against what the Python half
    /// really produces.
    /// </summary>
    internal static class Fixtures
    {
        public const string OutputRoot = "Assets/__SimImportTests";

        /// <summary>Three six-joint arms (one yawed, one wall-mounted), a table of primitives, loose objects, a floor.</summary>
        public static string Cell => Folder("three_robot_cell");
        /// <summary>A Y-up, centimetre USD room: mesh colliders, textures, two-material meshes, one robot.</summary>
        public static string Room => Folder("room");

        private static string Folder(string name)
        {
            UnityEditor.PackageManager.PackageInfo package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Fixtures).Assembly);
            string root = package != null ? package.resolvedPath : Path.GetFullPath("Packages/com.erupt.plugin.sim-import");
            return Path.Combine(root, "Tests", "Fixtures~", name);
        }

        public static EnvironmentImportSettings Settings(string bundle) =>
            new EnvironmentImportSettings { bundlePath = bundle, outputFolder = OutputRoot };

        public static void DeleteOutput()
        {
            AssetDatabase.DeleteAsset(OutputRoot);
        }

        /// <summary>A copy of a bundle in a scratch folder, with its JSON passed through <paramref name="edit"/>.</summary>
        public static string EditedCopy(string bundle, string scratch, System.Action<EnvironmentBundle> edit)
        {
            string target = Path.Combine(scratch, Path.GetFileName(bundle));
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(bundle, "*", SearchOption.AllDirectories))
            {
                string copy = Path.Combine(target, file.Substring(bundle.Length).TrimStart(Path.DirectorySeparatorChar, '/'));
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(file, copy, true);
            }
            var document = new EnvironmentBundle();
            string json = Path.Combine(target, EnvironmentBundle.JsonFile);
            JsonUtility.FromJsonOverwrite(File.ReadAllText(json), document);
            edit(document);
            File.WriteAllText(json, JsonUtility.ToJson(document, true));
            return target;
        }

        // The simulator's side of a pose, as plain quaternion algebra: the product and the
        // rotation of a vector are the same formulas in any handedness.
        public static Quaternion Q(float[] q) => new Quaternion(q[0], q[1], q[2], q[3]);
        public static Vector3 V(float[] p) => new Vector3(p[0], p[1], p[2]);
    }
}
