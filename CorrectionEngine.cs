using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace LayoutSwitcher
{
    internal sealed class CorrectionEngine
    {
        private const string English = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>";
        private const string Russian = "ёйцукенгшщзхъфывапролджэячсмитьбюЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ";
        private const string Opening = "(\"'[{«“";
        private const string Closing = ".,!?:;…)]}\"'»”";
        private const string RussianSupplement =
            "ютуб ютуба ютубе ютубу ютубом раскладка раскладки раскладке раскладку раскладкой раскладок раскладках раскладками " +
            "браузер браузера браузере браузеру браузером браузеры браузеров браузерах распознаёт распознает распознают распознавать " +
            "пробел пробела пробелом автозамена автозамены автозамену автоисправление скриншот скриншоты мессенджер видеоролик видеоролики";

        private readonly Dictionary<string, int> english = LoadWords("en.txt");
        private readonly Dictionary<string, int> russian = LoadWords("ru.txt", RussianSupplement);

        public static string ConvertSelection(string text, int currentLayout, out int targetLayout)
        {
            int latin = 0;
            int cyrillic = 0;
            foreach (char character in text)
            {
                if (char.IsLetter(character) && English.IndexOf(character) >= 0)
                    latin++;
                if (Russian.IndexOf(character) >= 0)
                    cyrillic++;
            }

            bool fromRussian = cyrillic > latin || (cyrillic == latin && currentLayout == WindowsInput.RussianLayout);
            targetLayout = fromRussian ? WindowsInput.EnglishLayout : WindowsInput.RussianLayout;
            if (latin == 0 && cyrillic == 0)
                return null;

            const string englishKeys = English + "/?\\|@#$^&";
            const string russianKeys = Russian + ".,\\/\"№;:?";
            string source = fromRussian ? russianKeys : englishKeys;
            string target = fromRussian ? englishKeys : russianKeys;
            var converted = new StringBuilder(text.Length);
            foreach (char character in text)
            {
                int key = source.IndexOf(character);
                converted.Append(key >= 0 ? target[key] : character);
            }
            return converted.ToString();
        }

        public string Correct(string text, bool typingRussian)
        {
            int first = 0;
            int last = text.Length;
            while (first < last && Opening.IndexOf(text[first]) >= 0)
                first++;
            while (last > first && Closing.IndexOf(text[last - 1]) >= 0)
                last--;

            var source = typingRussian ? russian : english;
            var target = typingRussian ? english : russian;
            if (source.ContainsKey(text) || source.ContainsKey(text.Substring(first, last - first)))
                return null;

            string converted = ConvertWord(text, typingRussian, target);
            if (converted != null)
                return converted;

            int trailing = text.Length - last;
            for (int removed = 1; removed <= first + trailing && text.Length - removed >= 2; removed++)
            {
                // Try keeping punctuation keys that may actually be letters in the other layout.
                for (int left = Math.Max(0, removed - trailing); left <= Math.Min(removed, first); left++)
                {
                    int end = left + text.Length - removed;
                    string candidate = text.Substring(left, end - left);
                    if (source.ContainsKey(candidate))
                        continue;

                    converted = ConvertWord(candidate, typingRussian, target);
                    if (converted != null)
                        return text.Substring(0, left) + converted + text.Substring(end);
                }
            }
            return null;
        }

        private static string ConvertWord(string word, bool typingRussian, Dictionary<string, int> targetWords)
        {
            if (word.Length < 2 || (word.Length == 2 && !char.IsLower(word[0]) && !char.IsLower(word[1])))
                return null;

            string source = typingRussian ? Russian : English;
            string target = typingRussian ? English : Russian;
            var letters = new char[word.Length];
            for (int i = 0; i < word.Length; i++)
            {
                int key = source.IndexOf(word[i]);
                if (key < 0 || !char.IsLetter(target[key]))
                    return null;
                letters[i] = target[key];
            }

            string converted = new string(letters);
            int rank;
            int limit = word.Length == 2 ? 400 : (word.Length == 3 ? 10000 : 50000);
            return targetWords.TryGetValue(converted, out rank) && rank <= limit ? converted : null;
        }

        private static Dictionary<string, int> LoadWords(string name, string supplement = "")
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                int rank = 0;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    rank++;
                    int separator = line.IndexOf(' ');
                    if (separator <= 0)
                        continue;

                    string word = line.Substring(0, separator);
                    if (!result.ContainsKey(word))
                        result.Add(word, rank);
                }
            }
            foreach (string word in supplement.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!result.ContainsKey(word))
                    result.Add(word, 50000);
            }
            return result;
        }
    }
}
