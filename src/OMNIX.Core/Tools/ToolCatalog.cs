using System;
using System.Collections.Generic;
using System.Linq;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// One row of the graphical Tools catalog: plain data only.
    ///
    /// The capability registry itself (OfficeCapabilityRegistry) depends on
    /// Office COM and is not part of the Linux test compile, so the UI feeds
    /// this catalog by copying descriptor fields into entries:
    /// Host = descriptor.Host.ToString() ("Excel"/"Word"/"PowerPoint"),
    /// Id/Category/Description/DescriptionFa/Arguments verbatim.
    /// Built-in non-capability tools use their own host names the same way
    /// (e.g. Host = "Database", "Formulas", "Skills"); arbitrary host
    /// strings are supported and sort after the three Office hosts.
    /// No Office/COM types here, so grouping/search/icons are unit-tested
    /// on any OS.
    /// </summary>
    public sealed class ToolCatalogEntry
    {
        public ToolCatalogEntry()
        {
        }

        public ToolCatalogEntry(string host, string id, string category,
            string description, string descriptionFa, string arguments)
        {
            Host = host;
            Id = id;
            Category = category;
            Description = description;
            DescriptionFa = descriptionFa;
            Arguments = arguments;
        }

        /// <summary>"Excel", "Word", "PowerPoint", or a built-in section
        /// name such as "Database", "Formulas" or "Skills".</summary>
        public string Host { get; set; }

        /// <summary>Stable capability/tool id, e.g. "worksheet.add".</summary>
        public string Id { get; set; }

        /// <summary>Category within the host, e.g. "Worksheet", "Chart".</summary>
        public string Category { get; set; }

        public string Description { get; set; }

        /// <summary>Persian (Dari) description where provided; may be null
        /// for English-only entries.</summary>
        public string DescriptionFa { get; set; }

        /// <summary>Argument list as shown to the user, e.g. "sheet,address".</summary>
        public string Arguments { get; set; }

        /// <summary>
        /// Description in the selected language: Persian when
        /// <paramref name="language"/> is Persian ("fa", "fa-AF", "persian",
        /// "dari", ...) and a Persian description exists; otherwise the
        /// English description. Never null (empty string when both are).
        /// </summary>
        public string DisplayDescription(string language)
        {
            if (ToolCatalog.IsPersian(language) &&
                !string.IsNullOrWhiteSpace(DescriptionFa))
                return DescriptionFa;
            return Description ?? string.Empty;
        }
    }

    /// <summary>
    /// One graphical card/section of the Tools page: all entries of one
    /// category within one host, already filtered and ordered.
    /// </summary>
    public sealed class ToolCatalogGroup
    {
        private IReadOnlyList<ToolCatalogEntry> _entries;

        public ToolCatalogGroup()
        {
            _entries = new ToolCatalogEntry[0];
            IconGlyph = ToolCatalog.CategoryIcon(null, null);
            AccentKey = ToolCatalog.AccentKeyForHost(null);
        }

        public ToolCatalogGroup(string host, string title,
            IEnumerable<ToolCatalogEntry> entries)
        {
            Host = host;
            Title = title;
            Entries = entries == null
                ? (IReadOnlyList<ToolCatalogEntry>)new ToolCatalogEntry[0]
                : entries.ToList();
            IconGlyph = ToolCatalog.CategoryIcon(title, host);
            AccentKey = ToolCatalog.AccentKeyForHost(host);
        }

        /// <summary>Host/section name, e.g. "Excel" or "Database".</summary>
        public string Host { get; set; }

        /// <summary>Card title: the category name, verbatim.</summary>
        public string Title { get; set; }

        /// <summary>Alias for <see cref="Title"/> (the category).</summary>
        public string Category
        {
            get { return Title; }
            set { Title = value; }
        }

        /// <summary>Entries in this group, ordered by Id. Never null.</summary>
        public IReadOnlyList<ToolCatalogEntry> Entries
        {
            get { return _entries; }
            set { _entries = value ?? new ToolCatalogEntry[0]; }
        }

        public int Count
        {
            get { return _entries.Count; }
        }

        /// <summary>
        /// Simple geometric/dingbat glyph for the card icon (font-safe in
        /// Arial/Tahoma/Segoe UI Symbol), e.g. "▦" for Range, "ƒ" for
        /// Formula, "Σ" for Calculation. Set from category/host by the
        /// constructor and by <see cref="ToolCatalog.Group"/>; the UI may
        /// override it.
        /// </summary>
        public string IconGlyph { get; set; }

        /// <summary>
        /// Stable accent key for card coloring: "excel", "word",
        /// "powerpoint", "database", "formulas", "skills", or a slug of an
        /// arbitrary host name ("other" when empty). The UI maps keys to
        /// its own brushes; unknown keys should fall back to a neutral one.
        /// </summary>
        public string AccentKey { get; set; }
    }

    /// <summary>
    /// Pure grouping/search/icon logic for the Tools page over plain
    /// <see cref="ToolCatalogEntry"/> data fed from the capability registry
    /// (and any built-in sections the UI adds). No Office/COM dependency.
    /// </summary>
    public static class ToolCatalog
    {
        /// <summary>Host/section used when an entry has no host.</summary>
        public const string OtherHost = "Other";

        /// <summary>Category used when an entry has no category.</summary>
        public const string GeneralCategory = "General";

        // Canonical casing for known hosts; lookup is case-insensitive, so
        // "excel"/"EXCEL" entries group under "Excel".
        private static readonly string[] KnownHosts =
        {
            "Excel", "Word", "PowerPoint", "Database", "Formulas", "Skills"
        };

        /// <summary>
        /// True for Persian language tags/names: "fa", "fa-AF", "fa_IR",
        /// "persian", "dari", "farsi" (case-insensitive). Null-safe.
        /// </summary>
        public static bool IsPersian(string language)
        {
            if (string.IsNullOrWhiteSpace(language)) return false;
            string lang = language.Trim().ToLowerInvariant();
            return lang == "fa" || lang.StartsWith("fa-", StringComparison.Ordinal) ||
                   lang.StartsWith("fa_", StringComparison.Ordinal) ||
                   lang == "persian" || lang == "dari" || lang == "farsi";
        }

        /// <summary>
        /// Filter <paramref name="entries"/> by <paramref name="query"/>
        /// and group the matches by Host, then Category.
        ///
        /// Query: trimmed, case-insensitive substring over Id, Category,
        /// Description, DescriptionFa (Persian substring works) and Host.
        /// Empty/null query matches everything.
        ///
        /// Ordering is stable and deterministic: hosts Excel, Word,
        /// PowerPoint first, then any other hosts (built-in sections such
        /// as Database/Formulas/Skills, or arbitrary names) alphabetically;
        /// categories alphabetically within a host; entries by Id within a
        /// category. Host/category grouping is case-insensitive.
        ///
        /// <paramref name="language"/> does not change grouping or titles
        /// (category names stay verbatim); it is accepted so the UI can
        /// pass its picker language through and use
        /// <see cref="ToolCatalogEntry.DisplayDescription"/> per entry.
        /// Null entries list / null items are tolerated.
        /// </summary>
        public static IReadOnlyList<ToolCatalogGroup> Group(
            IEnumerable<ToolCatalogEntry> entries, string query, string language)
        {
            var matches = new List<ToolCatalogEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (entries != null)
            {
                foreach (var entry in entries)
                {
                    if (entry == null || !Matches(entry, query)) continue;
                    // A registry that lists one capability twice must
                    // not render duplicate cards / inflate the count.
                    string key = NormalizeHost(entry.Host) + "\n" +
                        NormalizeCategory(entry.Category) + "\n" +
                        (entry.Id ?? string.Empty).Trim();
                    if (seen.Add(key)) matches.Add(entry);
                }
            }

            // Group manually (case-insensitive keys, first-seen display
            // casing for unknown hosts/categories) instead of relying on
            // LINQ GroupBy key casing.
            var byHost = new Dictionary<string, Dictionary<string, List<ToolCatalogEntry>>>(
                StringComparer.OrdinalIgnoreCase);
            var hostDisplay = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var categoryDisplay = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in matches)
            {
                string host = NormalizeHost(entry.Host);
                string category = NormalizeCategory(entry.Category);

                Dictionary<string, List<ToolCatalogEntry>> byCategory;
                if (!byHost.TryGetValue(host, out byCategory))
                {
                    byCategory = new Dictionary<string, List<ToolCatalogEntry>>(
                        StringComparer.OrdinalIgnoreCase);
                    byHost[host] = byCategory;
                    hostDisplay[host] = host;
                }
                string categoryKey = host + "\n" + category;
                List<ToolCatalogEntry> bucket;
                if (!byCategory.TryGetValue(category, out bucket))
                {
                    bucket = new List<ToolCatalogEntry>();
                    byCategory[category] = bucket;
                    categoryDisplay[categoryKey] = category;
                }
                bucket.Add(entry);
            }

            var groups = new List<ToolCatalogGroup>();
            foreach (string host in byHost.Keys
                         .OrderBy(h => HostRank(h))
                         .ThenBy(h => h, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(h => h, StringComparer.Ordinal))
            {
                var byCategory = byHost[host];
                foreach (string category in byCategory.Keys
                             .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                             .ThenBy(c => c, StringComparer.Ordinal))
                {
                    var ordered = byCategory[category]
                        .OrderBy(e => e.Id ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(e => e.Id ?? string.Empty, StringComparer.Ordinal)
                        .ToList();
                    groups.Add(new ToolCatalogGroup(
                        hostDisplay[host],
                        categoryDisplay[host + "\n" + category],
                        ordered));
                }
            }
            return groups;
        }

        /// <summary>True when the entry matches the (trimmed) query; an
        /// empty/null query matches every non-null entry.</summary>
        public static bool Matches(ToolCatalogEntry entry, string query)
        {
            if (entry == null) return false;
            string q = NormalizeSearch(query);
            if (q.Length == 0) return true;
            string haystack = NormalizeSearch(
                (entry.Id ?? string.Empty) + " " +
                (entry.Category ?? string.Empty) + " " +
                (entry.Description ?? string.Empty) + " " +
                (entry.DescriptionFa ?? string.Empty) + " " +
                (entry.Arguments ?? string.Empty) + " " +
                NormalizeHost(entry.Host) + " " +
                // The labels the user actually sees: in fa the group
                // header reads اکسل · شیت, so searching those words
                // must match even when no description contains them
                // (and the English labels keep matching in fa too).
                LocalizedHost(entry.Host, "fa") + " " +
                LocalizedCategory(entry.Category, "fa") + " " +
                LocalizedCategory(entry.Category, "en"));
            // Every word must match ("add sheet" finds worksheet.add),
            // not only the whole phrase as one substring.
            foreach (string token in q.Split(' '))
                if (token.Length > 0 &&
                    haystack.IndexOf(token,
                        StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            return true;
        }

        /// <summary>Search normalization: Arabic/Persian letter variants
        /// (ي/ی, ك/ک, ة/ه), ZWNJ and punctuation become spaces, so a
        /// Dari query typed on an Arabic keyboard still matches.</summary>
        public static string NormalizeSearch(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var chars = new List<char>();
            bool lastSpace = true;
            foreach (char raw in text)
            {
                char c = raw;
                if (c == '\u064A' || c == '\u0649' || c == '\u0626')
                    c = '\u06CC';
                else if (c == '\u0643') c = '\u06A9';
                else if (c == '\u0629') c = '\u0647';
                else if (c == '\u0622' || c == '\u0623' ||
                         c == '\u0625' || c == '\u0671') c = '\u0627';
                else if (c == '\u0624') c = '\u0648';
                // Arabic-Indic and Persian digits fold to Latin, so
                // ۱۲ / ١٢ / 12 are one query.
                else if (c >= '\u0660' && c <= '\u0669')
                    c = (char)('0' + (c - '\u0660'));
                else if (c >= '\u06F0' && c <= '\u06F9')
                    c = (char)('0' + (c - '\u06F0'));
                // Tatweel and vowel marks carry no search meaning.
                else if (c == '\u0640' ||
                         (c >= '\u064B' && c <= '\u0652') ||
                         c == '\u0670') continue;
                else if (c == '\u200C' || c == '\u200D')
                    c = ' ';
                // '.'/'-' stay: "x.one" is one exact id token, not
                // the loose tokens "x"+"one" (x hides inside Excel).
                if (char.IsWhiteSpace(c))
                {
                    if (!lastSpace) chars.Add(' ');
                    lastSpace = true;
                }
                else { chars.Add(c); lastSpace = false; }
            }
            return new string(chars.ToArray()).Trim();
        }

        /// <summary>Host label in the UI language (fa labels for the
        /// known hosts/sections; verbatim otherwise).</summary>
        public static string LocalizedHost(string host, string language)
        {
            string normalized = NormalizeHost(host);
            if (!IsPersian(language)) return normalized;
            switch (normalized)
            {
                case "Excel": return "اکسل";
                case "Word": return "ورد";
                case "PowerPoint": return "پاورپوینت";
                case "Database": return "دیتابیس";
                case "Formulas": return "فورمول‌ها";
                case "Skills": return "مهارت‌ها";
                case OtherHost: return "دیگر";
                default: return normalized;
            }
        }

        /// <summary>Category label in the UI language; unknown
        /// categories stay verbatim rather than disappearing.</summary>
        public static string LocalizedCategory(string category,
            string language)
        {
            string normalized = NormalizeCategory(category);
            if (!IsPersian(language)) return normalized;
            string fa;
            return CategoryFa.TryGetValue(normalized, out fa)
                ? fa : normalized;
        }

        private static readonly Dictionary<string, string> CategoryFa =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Calculation", "محاسبه" }, { "Chart", "چارت" },
                { "Conditional Formatting", "فورمت شرطی" },
                { "Data", "داده" }, { "Data Validation", "اعتبارسنجی داده" },
                { "Filter", "فلتر" }, { "Formula", "فورمول" },
                { "Layout", "چیدمان" }, { "Names", "نام‌ها" },
                { "Outline", "ساختار" }, { "Range", "محدوده" },
                { "Sort", "مرتب‌سازی" }, { "Table", "جدول" },
                { "Tables", "جدول‌ها" }, { "View", "نمایش" },
                { "What-If Analysis", "تحلیل فرضی" },
                { "Workbook", "کتاب کاری" }, { "Worksheet", "شیت" },
                { "Bookmarks", "نشانک‌ها" },
                { "Content Controls", "کنترول‌های محتوا" },
                { "Document Structure", "ساختار سند" },
                { "Fields", "فیلدها" }, { "Formatting", "فورمت‌بندی" },
                { "Headers/Footers", "سرصفحه/پاصفحه" },
                { "Lists", "فهرست‌ها" }, { "Proofing", "بررسی متن" },
                { "References", "مراجع" }, { "Review", "بازبینی" },
                { "Templates", "قالب‌ها" }, { "Animations", "انیمیشن‌ها" },
                { "Arrange", "تنظیم" }, { "Design", "دیزاین" },
                { "Slides", "اسلایدها" }, { "Text", "متن" },
                { "Transitions", "گذرها" }, { "Editing", "ویرایش" },
                { "Links", "لینک‌ها" }, { "Notes", "یادداشت‌ها" },
                { "Page Layout", "چیدمان صفحه" }, { "Shapes", "شکل‌ها" },
                { "Styles", "سبک‌ها" }, { "Database", "دیتابیس" },
                { "Databases", "دیتابیس‌ها" }, { "Formulas", "فورمول‌ها" },
                { "Skills", "مهارت‌ها" }, { "Skill", "مهارت" },
                { "Tools", "ابزارها" }, { "Search", "جست‌وجو" },
                { "General", "عمومی" },
            };

        /// <summary>Total number of entries (null list/items tolerated).</summary>
        public static int TotalCount(IEnumerable<ToolCatalogEntry> entries)
        {
            if (entries == null) return 0;
            int count = 0;
            foreach (var entry in entries)
                if (entry != null) count++;
            return count;
        }

        /// <summary>Number of entries for one host/section
        /// (case-insensitive; null-safe).</summary>
        public static int CountForHost(IEnumerable<ToolCatalogEntry> entries, string host)
        {
            if (entries == null) return 0;
            string wanted = NormalizeHost(host);
            int count = 0;
            foreach (var entry in entries)
            {
                if (entry != null &&
                    string.Equals(NormalizeHost(entry.Host), wanted,
                        StringComparison.OrdinalIgnoreCase))
                    count++;
            }
            return count;
        }

        /// <summary>Total entries across grouped results (e.g. the match
        /// count to show next to the search box). Null-safe.</summary>
        public static int MatchedCount(IEnumerable<ToolCatalogGroup> groups)
        {
            if (groups == null) return 0;
            int count = 0;
            foreach (var group in groups)
                if (group != null) count += group.Count;
            return count;
        }

        /// <summary>
        /// Distinct hosts/sections present, in catalog order (Excel, Word,
        /// PowerPoint, then others alphabetically) — e.g. for filter chips.
        /// Null-safe.
        /// </summary>
        public static IReadOnlyList<string> Hosts(IEnumerable<ToolCatalogEntry> entries)
        {
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (entries != null)
            {
                foreach (var entry in entries)
                {
                    if (entry == null) continue;
                    string host = NormalizeHost(entry.Host);
                    if (!seen.ContainsKey(host)) seen[host] = host;
                }
            }
            return seen.Values
                .OrderBy(h => HostRank(h))
                .ThenBy(h => h, StringComparer.OrdinalIgnoreCase)
                .ThenBy(h => h, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Card icon glyph for a category (case-insensitive). Covers every
        /// category in the current capability registry (Excel/Word/
        /// PowerPoint) plus built-in section categories; unknown categories
        /// fall back to the host glyph, then to a generic diamond.
        /// Glyphs are single geometric/dingbat characters (a few are short
        /// strings like "▂▄▆" or "Aa") chosen to render in
        /// Arial/Tahoma/Segoe UI Symbol without emoji.
        /// </summary>
        public static string CategoryIcon(string category, string host)
        {
            string glyph;
            if (!string.IsNullOrWhiteSpace(category) &&
                CategoryGlyphs.TryGetValue(category.Trim(), out glyph))
                return glyph;
            return HostIcon(host);
        }

        /// <summary>Default glyph for a host/section. Null-safe.</summary>
        public static string HostIcon(string host)
        {
            switch (NormalizeHost(host))
            {
                case "Excel": return "▦";
                case "Word": return "¶";
                case "PowerPoint": return "▭";
                case "Database": return "⛁";
                case "Formulas": return "ƒ";
                case "Skills": return "★";
                default: return "◆";
            }
        }

        /// <summary>
        /// Stable accent key for a host/section (see
        /// <see cref="ToolCatalogGroup.AccentKey"/>). Null-safe.
        /// </summary>
        public static string AccentKeyForHost(string host)
        {
            string normalized = NormalizeHost(host);
            if (normalized == OtherHost) return "other";
            var chars = new List<char>();
            bool lastWasHyphen = false;
            foreach (char c in normalized.ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    chars.Add(c);
                    lastWasHyphen = false;
                }
                else if (chars.Count > 0 && !lastWasHyphen)
                {
                    chars.Add('-');
                    lastWasHyphen = true;
                }
            }
            while (chars.Count > 0 && chars[chars.Count - 1] == '-')
                chars.RemoveAt(chars.Count - 1);
            return chars.Count == 0 ? "other" : new string(chars.ToArray());
        }

        // Every Category value used by OfficeCapabilityEngine.cs,
        // OfficeCapabilityExtensions.cs and OfficeCapabilityWordLane.cs,
        // plus built-in section categories the UI may add. Lookup is
        // case-insensitive.
        private static readonly Dictionary<string, string> CategoryGlyphs =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Excel
                { "Calculation", "Σ" },
                { "Chart", "▂▄▆" },
                { "Conditional Formatting", "◐" },
                { "Data", "⛁" },
                { "Data Validation", "☑" },
                { "Filter", "▽" },
                { "Formula", "ƒ" },
                { "Layout", "◨" },
                { "Names", "⌖" },
                { "Outline", "▸" },
                { "Range", "▦" },
                { "Sort", "↕" },
                { "Table", "⊞" },
                { "View", "◉" },
                { "What-If Analysis", "?" },
                { "Workbook", "❏" },
                { "Worksheet", "▥" },
                // Word
                { "Bookmarks", "⚑" },
                { "Content Controls", "▣" },
                { "Document Structure", "▤" },
                { "Fields", "⌗" },
                { "Formatting", "Aa" },
                { "Headers/Footers", "▔▁" },
                { "Lists", "≣" },
                { "Proofing", "✓" },
                { "References", "§" },
                { "Review", "◎" },
                { "Tables", "⊞" },
                { "Templates", "▧" },
                // PowerPoint
                { "Animations", "▶" },
                { "Arrange", "⧉" },
                { "Design", "◧" },
                { "Slides", "▭" },
                { "Text", "¶" },
                { "Transitions", "➔" },
                // Shared across hosts
                { "Editing", "✎" },
                { "Links", "∞" },
                { "Notes", "☰" },
                { "Page Layout", "▯" },
                { "Shapes", "◆" },
                { "Styles", "✦" },
                // Built-in (non-capability) sections the UI may add
                { "Database", "⛁" },
                { "Databases", "⛁" },
                { "Formulas", "ƒ" },
                { "Skills", "★" },
                { "Skill", "★" },
                { "Tools", "⚙" },
                { "Search", "⌕" },
                { "General", "◆" },
            };

        private static string NormalizeHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return OtherHost;
            string trimmed = host.Trim();
            foreach (string known in KnownHosts)
            {
                if (string.Equals(trimmed, known, StringComparison.OrdinalIgnoreCase))
                    return known;
            }
            return trimmed;
        }

        private static string NormalizeCategory(string category)
        {
            return string.IsNullOrWhiteSpace(category)
                ? GeneralCategory
                : category.Trim();
        }

        private static int HostRank(string host)
        {
            // Excel, Word, PowerPoint first (in that order); every other
            // host/section after them, alphabetically.
            if (string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(host, "Word", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(host, "PowerPoint", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }
    }
}
