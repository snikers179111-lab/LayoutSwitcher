using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LayoutSwitcher
{
    internal sealed class PersonalDictionary
    {
        private readonly string path;
        private HashSet<string> words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public PersonalDictionary(string path)
        {
            this.path = path;
            if (File.Exists(path))
            {
                foreach (string line in File.ReadLines(path))
                {
                    string word = line.Trim();
                    if (IsValid(word))
                        words.Add(word);
                }
            }
        }

        public bool Contains(string word)
        {
            return words.Contains(word);
        }

        public string[] List()
        {
            return words.OrderBy(word => word, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public void Save(IEnumerable<string> lines)
        {
            var updated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines)
            {
                string word = line.Trim();
                if (word.Length == 0)
                    continue;
                if (!IsValid(word))
                    throw new FormatException("Введите по одному слову из 2–48 русских или английских букв на строку. Проверьте «" + word + "».");
                updated.Add(word);
            }

            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                File.WriteAllLines(temporary, updated.OrderBy(word => word, StringComparer.OrdinalIgnoreCase));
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
            words = updated;
        }

        private static bool IsValid(string word)
        {
            if (word.Length < 2 || word.Length > 48)
                return false;
            string lower = word.ToLowerInvariant();
            return lower.All(letter => letter >= 'a' && letter <= 'z') ||
                lower.All(letter => letter == 'ё' || (letter >= 'а' && letter <= 'я'));
        }
    }
}
