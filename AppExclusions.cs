using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace LayoutSwitcher
{
    internal sealed class AppExclusions
    {
        private readonly string path;
        private HashSet<string> names;
        private WindowsInput.Focus lastFocus;
        private bool lastExcluded;

        public AppExclusions(string path)
        {
            this.path = path;
            names = Parse(File.Exists(path) ? File.ReadAllLines(path) : new string[0]);
        }

        public string[] List()
        {
            return names.Select(name => name + ".exe").OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public bool Contains(WindowsInput.Focus focus)
        {
            if (names.Count == 0)
                return false;
            if (focus.SameTarget(lastFocus))
                return lastExcluded;

            lastFocus = focus;
            try
            {
                using (var process = Process.GetProcessById((int)focus.Process))
                    lastExcluded = names.Contains(process.ProcessName);
            }
            catch (Exception)
            {
                // A window whose process cannot be identified may belong to an excluded application.
                lastExcluded = true;
            }
            return lastExcluded;
        }

        public void Save(IEnumerable<string> lines)
        {
            var updated = Parse(lines);
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                File.WriteAllLines(temporary, updated.Select(name => name + ".exe"));
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            names = updated;
            lastFocus = new WindowsInput.Focus();
        }

        private static HashSet<string> Parse(IEnumerable<string> lines)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines)
            {
                string name = line.Trim();
                if (name.Length == 0)
                    continue;
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - 4);
                if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new FormatException("Введите имя программы, например notepad.exe, без пути к файлу.");
                result.Add(name);
            }
            return result;
        }
    }
}
