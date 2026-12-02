using System.Collections.Generic;
using System.Text;

namespace Erupt.Plugins.SimImport.Editor
{
    public enum ImportLevel
    {
        /// <summary>Something that was found or decided.</summary>
        Found,
        /// <summary>Something the user should look at; the environment is usable.</summary>
        Warning,
        /// <summary>Something that stopped the import or part of it.</summary>
        Problem,
    }

    /// <summary>
    /// What an environment import found, decided and could not do. Written next to the
    /// environment as <c>&lt;Name&gt;.import.md</c>.
    /// </summary>
    public sealed class EnvironmentImportReport
    {
        public string Title = "Environment import";
        public readonly List<(ImportLevel level, string text)> Entries = new List<(ImportLevel, string)>();
        /// <summary>Markdown tables and lists that describe the result (bodies, robots).</summary>
        public readonly List<string> Sections = new List<string>();
        /// <summary>Asset paths written by this run.</summary>
        public readonly List<string> Written = new List<string>();

        public void Found(string text) => Entries.Add((ImportLevel.Found, text));
        public void Warn(string text) => Entries.Add((ImportLevel.Warning, text));
        public void Problem(string text) => Entries.Add((ImportLevel.Problem, text));

        public bool HasProblems => Count(ImportLevel.Problem) > 0;

        public int Count(ImportLevel level)
        {
            int count = 0;
            foreach ((ImportLevel entryLevel, _) in Entries)
                if (entryLevel == level) count++;
            return count;
        }

        public List<string> Texts(ImportLevel level)
        {
            var texts = new List<string>();
            foreach ((ImportLevel entryLevel, string text) in Entries)
                if (entryLevel == level) texts.Add(text);
            return texts;
        }

        /// <summary>One line: how many problems and warnings.</summary>
        public string Summary
        {
            get
            {
                int problems = Count(ImportLevel.Problem), warnings = Count(ImportLevel.Warning);
                if (problems == 0 && warnings == 0) return "No problems found.";
                return $"{problems} problem{(problems == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")}.";
            }
        }

        public string ToMarkdown()
        {
            var text = new StringBuilder();
            text.Append("# ").Append(Title).Append("\n\n");
            text.Append("Written by `ERUPT > Environments > Import Simulation Environment…`. Importing again into the same folder rewrites this file.\n\n");
            text.Append(Summary).Append("\n");

            Section(text, "Problems", ImportLevel.Problem, "These stopped the import, or a part of it.");
            Section(text, "Warnings", ImportLevel.Warning, "The environment is usable; check that these are what you want.");
            foreach (string section in Sections) text.Append("\n").Append(section.TrimEnd()).Append("\n");
            Section(text, "Found", ImportLevel.Found, null);

            if (Written.Count > 0)
            {
                text.Append("\n## Written\n\n");
                foreach (string path in Written) text.Append("- `").Append(path).Append("`\n");
            }
            return text.ToString();
        }

        private void Section(StringBuilder text, string heading, ImportLevel level, string lead)
        {
            List<string> lines = Texts(level);
            if (lines.Count == 0) return;
            text.Append("\n## ").Append(heading).Append("\n\n");
            if (lead != null) text.Append(lead).Append("\n\n");
            foreach (string line in lines) text.Append("- ").Append(line).Append("\n");
        }
    }
}
