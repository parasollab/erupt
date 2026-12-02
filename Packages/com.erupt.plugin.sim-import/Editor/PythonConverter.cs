using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>
    /// Runs the Python converter that ships in this package (<c>Python~/src/erupt_sim_import</c>)
    /// on a USD or MuJoCo file. The interpreter is the user's: any Python 3.10 or newer with
    /// <c>numpy</c>, <c>scipy</c> and <c>usd-core</c> (USD) or <c>mujoco</c> (MuJoCo). The editor
    /// does not inherit a terminal's PATH on every platform, so the interpreter is named by its
    /// full path in the import window and remembered per machine.
    /// </summary>
    public static class PythonConverter
    {
        private const string PythonPreference = "Erupt.SimImport.Python";
        public const string DefaultPython = "python3";
        private const int TimeoutMilliseconds = 30 * 60 * 1000;

        /// <summary>The interpreter to run; a per-machine editor preference.</summary>
        public static string Python
        {
            get => EditorPrefs.GetString(PythonPreference, DefaultPython);
            set => EditorPrefs.SetString(PythonPreference, string.IsNullOrWhiteSpace(value) ? DefaultPython : value.Trim());
        }

        /// <summary>The folder that holds the <c>erupt_sim_import</c> Python package.</summary>
        public static string SourceFolder
        {
            get
            {
                UnityEditor.PackageManager.PackageInfo package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PythonConverter).Assembly);
                string root = package != null ? package.resolvedPath : Path.GetFullPath("Packages/com.erupt.plugin.sim-import");
                return Path.Combine(root, "Python~", "src");
            }
        }

        public static bool IsUsd(string path)
        {
            string extension = Path.GetExtension(path ?? "").ToLowerInvariant();
            return extension == ".usd" || extension == ".usda" || extension == ".usdc" || extension == ".usdz";
        }

        public static bool IsMujoco(string path)
        {
            string extension = Path.GetExtension(path ?? "").ToLowerInvariant();
            return extension == ".xml" || extension == ".mjcf" || extension == ".mjb";
        }

        /// <summary>Where the bundle of an input file is written: a per-machine cache under Library, never an asset.</summary>
        public static string BundleFolderFor(string input) =>
            Path.GetFullPath(Path.Combine("Library", "EruptSimImport", EnvironmentImportSettings.SafeName(Path.GetFileNameWithoutExtension(input))));

        /// <summary>
        /// Converts <paramref name="input"/> and returns the bundle folder, or null when the
        /// converter failed; <paramref name="log"/> holds what it printed either way.
        /// </summary>
        public static string Convert(string input, string python, string extraArguments, out string log)
        {
            if (string.IsNullOrEmpty(input) || !File.Exists(input))
            {
                log = $"No such file: {input}";
                return null;
            }
            string output = BundleFolderFor(input);
            Directory.CreateDirectory(output);
            string arguments = $"-B -m erupt_sim_import \"{Path.GetFullPath(input)}\" \"{output}\" {extraArguments}".TrimEnd();
            int exit = Run(string.IsNullOrWhiteSpace(python) ? Python : python, arguments, out log);
            return exit == 0 && EnvironmentBundle.IsBundle(output) ? output : null;
        }

        /// <summary>
        /// Whether the interpreter has the modules the converter needs for this kind of file.
        /// <paramref name="message"/> says what to install, or why the interpreter did not run.
        /// </summary>
        public static bool Check(string python, string input, out string message)
        {
            string modules = "numpy scipy" + (IsMujoco(input) ? " mujoco" : IsUsd(input) ? " pxr" : " pxr mujoco");
            const string script = "import importlib.util, sys; print(','.join(m for m in sys.argv[1:] if importlib.util.find_spec(m) is None)); " +
                                  "print('.'.join(map(str, sys.version_info[:3])))";
            int exit = Run(string.IsNullOrWhiteSpace(python) ? Python : python, $"-B -c \"{script}\" {modules}", out string log);
            if (exit != 0)
            {
                message = $"'{python}' did not run as a Python interpreter. Give the full path of a Python 3.10 or newer " +
                          $"(in a terminal: `which python3`).\n{log}".TrimEnd();
                return false;
            }
            string[] lines = log.Trim().Split('\n');
            string missing = lines.Length > 0 ? lines[0].Trim() : "";
            string version = lines.Length > 1 ? lines[lines.Length - 1].Trim() : "";
            if (missing.Length == 0)
            {
                message = $"Python {version}: the converter's modules are there.";
                return true;
            }
            string packages = missing.Replace("pxr", "usd-core").Replace(",", " ");
            message = $"Python {version} lacks: {missing}. Install with: \"{python}\" -m pip install {packages}";
            return false;
        }

        private static int Run(string python, string arguments, out string log)
        {
            var output = new StringBuilder();
            var info = new ProcessStartInfo(python, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            string existing = System.Environment.GetEnvironmentVariable("PYTHONPATH");
            info.EnvironmentVariables["PYTHONPATH"] = string.IsNullOrEmpty(existing) ? SourceFolder : SourceFolder + Path.PathSeparator + existing;
            info.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"] = "1";   // the package cache is read-only

            try
            {
                using (var process = new Process { StartInfo = info })
                {
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(TimeoutMilliseconds))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        log = output + "\nThe converter did not finish in 30 minutes and was stopped.";
                        return -1;
                    }
                    process.WaitForExit();   // lets the output handlers drain
                    log = output.ToString();
                    return process.ExitCode;
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException || e is IOException)
            {
                log = $"Could not start '{python}': {e.Message}";
                return -1;
            }
        }
    }
}
