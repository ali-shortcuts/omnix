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
            new Lazy<Dictionary<string, string>>(() => LoadValues("OMNIX.Core.Localization.Strings-en.xml"), true);
        private static readonly Lazy<Dictionary<string, string>> ValuesFa =
            new Lazy<Dictionary<string, string>>(() => LoadValues("OMNIX.Core.Localization.Strings-fa.xml"), true);
        // No cached ResourceDictionary: it is a DispatcherObject owned by
        // its creating thread, so a shared/cached instance merged into a
        // pane on another UI thread throws "The calling thread cannot
        // access this object because a different thread owns it."
        // DictionaryFor therefore builds a fresh instance per call (228
        // entries; negligible) from the thread-safe plain value tables.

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
            var assembly = typeof(Strings).Assembly;
            var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                // Fall back to a suffix match so a manifest-name variation
                // (root-namespace prefix, LogicalName handling) cannot
                // silently break localization; still fail loudly, listing
                // what the assembly actually contains, if truly absent.
                string suffix = resourceName.Substring(resourceName.IndexOf("Strings", StringComparison.Ordinal));
                foreach (string candidate in assembly.GetManifestResourceNames())
                {
                    if (candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        stream = assembly.GetManifestResourceStream(candidate);
                        break;
                    }
                }
            }
            using (stream)
            {
                if (stream == null)
                    throw new InvalidOperationException(
                        "Embedded localization source is missing: " + resourceName +
                        ". Assembly resources: " + string.Join(", ", assembly.GetManifestResourceNames()));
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
            // Fresh instance per call: see the DispatcherObject note above.
            var dictionary = new ResourceDictionary();
            foreach (var item in (IsPersian(language) ? ValuesFa.Value : ValuesEn.Value))
                dictionary.Add(item.Key, item.Value);
            return dictionary;
        }

        /// <summary>True for a dictionary built by DictionaryFor (either
        /// language), so ApplyLanguage can remove the previously merged
        /// instance without holding a cross-thread reference to it.</summary>
        public static bool IsStringsDictionary(ResourceDictionary dictionary)
        {
            return dictionary != null && dictionary.Contains("S.Tab.Chat");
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
