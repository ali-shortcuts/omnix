using System;
using System.Collections.Generic;
using System.IO;
#if !OMNIX_PURE_TEST
using System.Windows;
#endif
using System.Xml;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Embedded fa/en string sources, usable before WPF starts and from worker
    /// threads. Language is selected, never mixed: one dictionary at a time.
    /// </summary>
    public static class Strings
    {
        public const string English = LanguageTag.English;
        public const string Persian = LanguageTag.Persian;

        private static readonly Lazy<Dictionary<string, string>> ValuesEn =
            new Lazy<Dictionary<string, string>>(() => LoadValues("OMNIX.Core.Localization.Strings-en.xml"), true);
        private static readonly Lazy<Dictionary<string, string>> ValuesFa =
            new Lazy<Dictionary<string, string>>(() => LoadValues("OMNIX.Core.Localization.Strings-fa.xml"), true);
        // No cached ResourceDictionary: it is a DispatcherObject owned by
        // its creating thread, so a shared/cached instance merged into a
        // pane on another UI thread throws "The calling thread cannot
        // access this object because a different thread owns it."
        // DictionaryFor therefore builds a fresh instance per call (every
        // fa/en entry; negligible) from the thread-safe plain value tables.

        public static string Normalize(string language)
        {
            return LanguageTag.Normalize(language);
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

        /// <summary>Raised only on an actual fa/en change, after
        /// CurrentLanguage already holds the new value. Ribbon hosts
        /// subscribe to Invalidate() their cached getLabel values and
        /// every open pane re-applies the language, so a switch in one
        /// document window relabels the ribbon and the other panes
        /// immediately instead of waiting for a restart. Handlers run
        /// on the caller's thread (the Settings UI thread for a user
        /// switch) and are isolated: one faulty handler cannot block
        /// the rest or the switch itself.</summary>
        public static event Action<string> LanguageChanged;

        public static void SetCurrentLanguage(string language)
        {
            string normalized = Normalize(language);
            if (normalized == _currentLanguage) return;
            _currentLanguage = normalized;
            Action<string> handlers = LanguageChanged;
            if (handlers == null) return;
            foreach (Action<string> handler in handlers.GetInvocationList())
            {
                try { handler(normalized); }
                catch (Exception ex)
                {
                    // Isolated, but never silent: a failing ribbon/pane
                    // relabel handler left no monitor particle at all
                    // (ThemeManager already logs its handlers).
                    Logger.Error("ui",
                        "LanguageChanged handler failed", ex);
                }
            }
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
                // Dot-boundary suffix (".Strings-fa.xml") so an unrelated
                // resource merely ending in the same text cannot be picked.
                string suffix = "." + resourceName.Substring(resourceName.IndexOf("Strings", StringComparison.Ordinal));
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
                    if (document.DocumentElement == null)
                        throw new InvalidOperationException(
                            "Embedded localization source is empty: " + resourceName);
                    foreach (XmlNode node in document.DocumentElement.ChildNodes)
                    {
                        var element = node as XmlElement;
                        if (element == null || element.LocalName != "String") continue;
                        var key = element.GetAttribute("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
                        if (string.IsNullOrEmpty(key)) continue;
                        // A duplicate key must fail loudly with its name:
                        // Dictionary.Add's bare ArgumentException (cached by
                        // the Lazy forever) gave no hint which key broke
                        // every localized string in the pane.
                        if (result.ContainsKey(key))
                            throw new InvalidOperationException(
                                "Duplicate localization key '" + key + "' in " + resourceName);
                        result.Add(key, element.InnerText);
                    }
                }
            }
            return result;
        }

#if !OMNIX_PURE_TEST
        public static ResourceDictionary Dictionary
        {
            get { return DictionaryFor(_currentLanguage); }
        }

        public static ResourceDictionary DictionaryFor(string language)
        {
            // Fresh instance per call: see the DispatcherObject note above.
            var dictionary = new ResourceDictionary();
            var selected = IsPersian(language) ? ValuesFa.Value : ValuesEn.Value;
            // Same fallback as T(): iterate the UNION of keys so a key
            // missing in fa still renders its English value instead of
            // a blank DynamicResource, and a blank value everywhere
            // renders the raw key, never an empty label.
            var keys = new HashSet<string>(selected.Keys);
            keys.UnionWith(ValuesEn.Value.Keys);
            foreach (string key in keys)
            {
                string value, english;
                if (!selected.TryGetValue(key, out value) ||
                    string.IsNullOrWhiteSpace(value))
                    value = ValuesEn.Value.TryGetValue(key, out english) &&
                            !string.IsNullOrWhiteSpace(english)
                        ? english : key;
                dictionary.Add(key, value);
            }
            return dictionary;
        }

        /// <summary>True for a dictionary built by DictionaryFor (either
        /// language), so ApplyLanguage can remove the previously merged
        /// instance without holding a cross-thread reference to it.</summary>
        public static bool IsStringsDictionary(ResourceDictionary dictionary)
        {
            return dictionary != null && dictionary.Contains("S.Tab.Chat");
        }
#endif

        public static string T(string key)
        {
            return T(key, _currentLanguage);
        }

        public static string T(string key, string language)
        {
            if (string.IsNullOrEmpty(key)) return key ?? "";
            string value;
            var values = IsPersian(language) ? ValuesFa.Value : ValuesEn.Value;
            if (values.TryGetValue(key, out value) && !string.IsNullOrWhiteSpace(value)) return value;
            // Missing/blank translation falls back to English, and a blank
            // English value to the raw key, never to an empty label.
            return ValuesEn.Value.TryGetValue(key, out value) && !string.IsNullOrWhiteSpace(value)
                ? value : key;
        }

        /// <summary>Copy of one language table for the proactive bug-monitor
        /// audit (missing/placeholder/truncation checks). Copy, so callers
        /// can never mutate the live tables.</summary>
        public static Dictionary<string, string> AllValues(string language)
        {
            return new Dictionary<string, string>(
                IsPersian(language) ? ValuesFa.Value : ValuesEn.Value);
        }
    }
}
