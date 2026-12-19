using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Xml;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Embedded fa/en string sources, usable before WPF starts and from worker
    /// threads. Language is selected, never mixed: one dictionary at a time.
    /// </summary>
    public static class Strings
    {
        public const string English = "en";
        public const string Persian = "fa";

        private static readonly Lazy<Dictionary<string, string>> ValuesEn =
            new Lazy<Dictionary<string, string>>(() => LoadValues("OMNIX.Core.Localization.Strings.source.xaml"), true);
        private static readonly Lazy<Dictionary<string, string>> ValuesFa =
            new Lazy<Dictionary<string, string>>(() => LoadValues("OMNIX.Core.Localization.Strings.fa.source.xaml"), true);
        [ThreadStatic]
        private static ResourceDictionary _dictEn;
        [ThreadStatic]
        private static ResourceDictionary _dictFa;

        public static string Normalize(string language)
        {
            return string.Equals(language, Persian, StringComparison.OrdinalIgnoreCase) ? Persian : English;
        }

        public static bool IsPersian(string language)
        {
            return Normalize(language) == Persian;
        }

        // The one selected UI language (fa OR en, never both). Set by
        // WorkspaceController.ApplyLanguage on pane creation and on every
        // switch, so code that asks for a string without naming a language
        // (errors, dialogs, status lines) follows the selection instead of
        // silently staying English in a Persian UI. Defaults to English
        // before any pane exists; no settings/file access from here.
        private static volatile string _currentLanguage = English;

        public static string CurrentLanguage { get { return _currentLanguage; } }

        public static void SetCurrentLanguage(string language)
        {
            _currentLanguage = Normalize(language);
        }

        private static Dictionary<string, string> LoadValues(string resourceName)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var stream = typeof(Strings).Assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null) throw new InvalidOperationException("Embedded localization source is missing.");
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using (var reader = XmlReader.Create(stream, settings))
                {
                    var document = new XmlDocument { XmlResolver = null };
                    document.Load(reader);
                    foreach (XmlNode node in document.DocumentElement.ChildNodes)
                    {
                        var element = node as XmlElement;
                        if (element == null || element.LocalName != "String") continue;
                        var key = element.GetAttribute("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
                        if (!string.IsNullOrEmpty(key)) result.Add(key, element.InnerText);
                    }
                }
            }
            return result;
        }

        public static ResourceDictionary Dictionary
        {
            get { return DictionaryFor(English); }
        }

        public static ResourceDictionary DictionaryFor(string language)
        {
            bool fa = IsPersian(language);
            ResourceDictionary cached = fa ? _dictFa : _dictEn;
            if (cached != null) return cached;
            var dictionary = new ResourceDictionary();
            foreach (var item in (fa ? ValuesFa.Value : ValuesEn.Value))
                dictionary.Add(item.Key, item.Value);
            if (fa) _dictFa = dictionary; else _dictEn = dictionary;
            return dictionary;
        }

        public static string T(string key)
        {
            return T(key, _currentLanguage);
        }

        public static string T(string key, string language)
        {
            string value;
            var values = IsPersian(language) ? ValuesFa.Value : ValuesEn.Value;
            if (values.TryGetValue(key, out value) && !string.IsNullOrEmpty(value)) return value;
            // Missing translation falls back to English, never to the raw key alone.
            return ValuesEn.Value.TryGetValue(key, out value) ? value : key;
        }

        /// <summary>Keys present in one language but missing/empty in the other (test gate).</summary>
        public static List<string> MissingKeys()
        {
            var missing = new List<string>();
            foreach (var pair in ValuesEn.Value)
            {
                string fa;
                if (!ValuesFa.Value.TryGetValue(pair.Key, out fa) || string.IsNullOrWhiteSpace(fa))
                    missing.Add("fa:" + pair.Key);
                if (string.IsNullOrWhiteSpace(pair.Value)) missing.Add("en:" + pair.Key);
            }
            foreach (var pair in ValuesFa.Value)
                if (!ValuesEn.Value.ContainsKey(pair.Key)) missing.Add("en:" + pair.Key);
            return missing;
        }
    }
}
