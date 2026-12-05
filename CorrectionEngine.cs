using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private static readonly string[] EnglishRows = { "qwertyuiop", "asdfghjkl", "zxcvbnm" };
        private static readonly string[] RussianRows = { "йцукенгшщзхъ", "фывапролджэ", "ячсмитьбю" };
        private const string RussianSupplement =
            "ютуб ютуба ютубе ютубу ютубом раскладка раскладки раскладке раскладку раскладкой раскладок раскладках раскладками " +
            "браузер браузера браузере браузеру браузером браузеры браузеров браузерах распознаёт распознает распознают распознавать " +
            "пробел пробела пробелом автозамена автозамены автозамену автоисправление скриншот скриншоты мессенджер видеоролик видеоролики " +
            "держатель держателя держателю держателем держателе держатели держателей держателям держателями держателях " +
            "кронштейн кронштейна кронштейну кронштейном кронштейне кронштейны кронштейнов кронштейнам кронштейнами кронштейнах " +
            "крепёж крепеж крепежа крепежу крепежом крепеже " +
            "подставка подставки подставке подставку подставкой подставок подставкам подставками подставках " +
            "фиксатор фиксатора фиксатору фиксатором фиксаторе фиксаторы фиксаторов фиксаторам фиксаторами фиксаторах " +
            "адаптер адаптера адаптеру адаптером адаптере адаптеры адаптеров адаптерам адаптерами адаптерах";

        private readonly Dictionary<string, int> english = LoadWords("en.txt", "en-extra.txt");
        private readonly Dictionary<string, int> russian = LoadWords("ru.txt", "ru-extra.txt", RussianSupplement);
        private readonly PersonalDictionary personal;

        public CorrectionEngine(PersonalDictionary personal)
        {
            this.personal = personal;
        }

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
            string bare = text.Substring(first, last - first);
            if (IsKnown(text, source) || IsKnown(bare, source))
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
                    if (IsKnown(candidate, source))
                        continue;

                    converted = ConvertWord(candidate, typingRussian, target);
                    if (converted != null)
                        return text.Substring(0, left) + converted + text.Substring(end);
                }
            }

            string[] rows = typingRussian ? EnglishRows : RussianRows;
            string typo = FindTypo(MapWord(text, typingRussian), target, rows);
            if (bare == text)
                return typo;

            string bareTypo = FindTypo(MapWord(bare, typingRussian), target, rows);
            string withPunctuation = bareTypo == null ? null : text.Substring(0, first) + bareTypo + text.Substring(last);
            if (typo != null && withPunctuation != null && typo != withPunctuation)
                return null;
            return typo ?? withPunctuation;
        }

        private bool IsKnown(string word, Dictionary<string, int> words)
        {
            return words.ContainsKey(word) || personal.Contains(word);
        }

        private string ConvertWord(string word, bool typingRussian, Dictionary<string, int> targetWords)
        {
            if (word.Length < 2)
                return null;

            string converted = MapWord(word, typingRussian);
            if (converted == null)
                return null;
            if (personal.Contains(converted))
                return converted;
            if (word.Length == 2 && !char.IsLower(word[0]) && !char.IsLower(word[1]))
                return null;

            int rank;
            int limit = word.Length == 2 ? 400 : (word.Length == 3 ? 10000 : int.MaxValue);
            return targetWords.TryGetValue(converted, out rank) && rank <= limit ? converted : null;
        }

        private static string MapWord(string word, bool typingRussian)
        {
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

            return new string(letters);
        }

        private static string FindTypo(string word, Dictionary<string, int> target, string[] rows)
        {
            if (word == null || word.Length < 5 || word.Length > 24)
                return null;

            string lower = word.ToLowerInvariant();
            bool uppercase = word == word.ToUpperInvariant();
            bool titlecase = char.IsUpper(word[0]) && word.Substring(1) == lower.Substring(1);
            if (!uppercase && !titlecase && word != lower)
                return null;

            var matches = new HashSet<string>(StringComparer.Ordinal);
            var letters = lower.ToCharArray();
            for (int i = 0; i < letters.Length - 1; i++)
            {
                char left = letters[i];
                char right = letters[i + 1];
                if (left == right)
                {
                    AddFrequentMatch(lower.Remove(i, 1), target, 10000, matches);
                    continue;
                }
                letters[i] = right;
                letters[i + 1] = left;
                AddFrequentMatch(new string(letters), target, 10000, matches);
                letters[i] = left;
                letters[i + 1] = right;
            }

            // Missing or mistyped keys are less distinctive than a swap or a duplicate.
            if (matches.Count == 0 && lower.Length >= 6)
            {
                for (int i = 0; i < lower.Length && matches.Count < 2; i++)
                {
                    string withoutLetter = lower.Remove(i, 1);
                    AddFrequentMatch(withoutLetter, target, 2000, matches);
                    foreach (string row in rows)
                    {
                        int column = row.IndexOf(lower[i]);
                        if (column < 0)
                            continue;
                        if (column > 0)
                            AddFrequentMatch(withoutLetter.Insert(i, row[column - 1].ToString()), target, 2000, matches);
                        if (column < row.Length - 1)
                            AddFrequentMatch(withoutLetter.Insert(i, row[column + 1].ToString()), target, 2000, matches);
                        break;
                    }
                }

                string alphabet = string.Concat(rows) + (rows == RussianRows ? "ё" : "");
                for (int i = 0; i <= lower.Length && matches.Count < 2; i++)
                    foreach (char letter in alphabet)
                        AddFrequentMatch(lower.Insert(i, letter.ToString()), target, 2000, matches);
            }

            if (matches.Count != 1)
                return null;

            string match = matches.Single();
            if (uppercase)
                return match.ToUpperInvariant();
            return titlecase ? char.ToUpperInvariant(match[0]) + match.Substring(1) : match;
        }

        private static void AddFrequentMatch(string candidate, Dictionary<string, int> target, int limit, HashSet<string> matches)
        {
            int rank;
            if (target.TryGetValue(candidate, out rank) && rank <= limit)
                matches.Add(candidate);
        }

        private static Dictionary<string, int> LoadWords(string name, string extra, string supplement = "")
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

            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(extra))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string word;
                while ((word = reader.ReadLine()) != null)
                {
                    // Extended entries qualify for exact matches and have no rank for typo matching.
                    if (word.Length > 0 && word[0] != '#' && !result.ContainsKey(word))
                        result.Add(word, int.MaxValue);
                }
            }
            return result;
        }
    }
}
