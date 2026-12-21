using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Deterministic Afghan intent detection: maps the words a user actually
    /// types (Dari terms, common synonyms, transliterations, English) to a
    /// database template BEFORE the model improvises. Pure logic, no model
    /// call: «تانگ تیل» / "tang tel" / "fuel station" all resolve to
    /// fuel_station, and even wrong-but-common terms a user may type
    /// (بنزین فروشی, داروخانه, رستوران) resolve to the correct local domain
    /// so the output can use the correct Dari term (تانگ تیل, دواخانه,
    /// رستورانت). See docs/AFGHAN-SKILL.md for the term table.
    /// </summary>
    public sealed class AfghanIntentResult
    {
        public string Template;          // canonical template name, or null
        public string MatchedAlias;      // lexicon entry that matched
        public string DomainFa;          // Dari domain label, e.g. تانگ تیل
        public string FallbackTemplate;  // for known domains without a template
        public bool IsKnownDomain { get { return DomainFa != null; } }
    }

    /// <summary>One lexicon domain, exposed read-only so skill routing,
    /// slice keywords and prompt text derive from this single source
    /// instead of hand-copied alias lists drifting apart.</summary>
    public sealed class AfghanDomain
    {
        public string Template;
        public string DomainFa;
        public string FallbackTemplate;
        public string[] Aliases;
    }

    public static class AfghanIntent
    {
        private sealed class Entry
        {
            public string Template;   // null = known domain, no template yet
            public string DomainFa;
            public string Fallback;
            public string[] Aliases;
        }

        // Order matters only on exact-length ties: specific domains first,
        // generic shop/school last, so «دکان طلا فروشی» is gold, not shop.
        private static readonly Entry[] Lexicon =
        {
            E("fuel_station", "تانگ تیل", null,
                "تانگ تیل", "تانک تیل", "تیل فروشی", "پمپ تیل", "ایستگاه تیل",
                "فروش تیل", "پترول فروشی", "بنزین فروشی", "پمپ بنزین",
                "گاز مایع", "پترول", "دیزل", "روغنیات", "د تیلو ټانک",
                "tang tel", "tangtel", "tank tel", "tank e tel", "tel foroshi",
                "petrol pump", "fuel station", "gas station", "filling station",
                "petrol", "diesel", "lpg"),
            E("gold_shop", "طلا فروشی", null,
                "طلا فروشی", "طلافروشی", "دکان طلا", "فروش طلا", "خرید طلا",
                "زرگری", "اجرت ساخت", "عیار طلا", "مثقال", "طلا", "زرګري",
                "tala foroshi", "talaforoshi", "zargari", "gold shop",
                "goldsmith", "jewellery shop", "jewelry shop", "gold"),
            E("grocery", "خوراکه فروشی", null,
                "خوراکه فروشی", "مواد خوراکه", "خوراکه", "مواد غذایی فروشی",
                "سوپر مارکت", "سوپرمارکت", "بقالی",
                "khoraka foroshi", "khoraka", "grocery", "supermarket",
                "food shop"),
            E("pharmacy", "دواخانه", null,
                "دواخانه", "دوا فروشی", "داروخانه", "فارمسی", "درملتون", "دوا",
                "dawakhana", "dawa khana", "pharmacy", "drugstore",
                "chemist shop"),
            E("mobile_shop", "موبایل فروشی", null,
                "موبایل فروشی", "فروش موبایل", "دکان موبایل", "ترمیم موبایل",
                "موبایل", "mobile shop", "phone shop", "cell phone shop",
                "mobile", "imei"),
            E("restaurant", "رستورانت", null,
                "رستورانت", "رستوران", "هوتل", "چایخانه", "غذا فروشی",
                "restaurant", "hotel", "restorant", "hotl"),
            // Known Afghan domains without a dedicated template yet: detected
            // so the model gets a domain + a safe fallback instead of guessing.
            E(null, "لباس فروشی", "shop",
                "لباس فروشی", "پوشاک فروشی", "lebaz foroshi", "clothing shop",
                "clothes shop"),
            E(null, "مواد تعمیراتی", "shop",
                "مواد تعمیراتی", "سمنت فروشی", "building materials",
                "construction materials"),
            E(null, "کتاب فروشی", "shop",
                "کتاب فروشی", "قرطاسیه فروشی", "book shop", "stationery shop"),
            E(null, "قالین فروشی", "shop",
                "قالین فروشی", "carpet shop"),
            E(null, "ورکشاپ", null,
                "ورکشاپ", "ترمیم موتر", "مستری", "workshop", "car repair",
                "mechanic"),
            E(null, "ترانسپورت", null,
                "ترانسپورت", "باربری", "transport", "trucking"),
            E(null, "نانوایی", null,
                "نانوایی", "bakery", "nanwai"),
            E(null, "قصابی", null,
                "قصابی", "گوشت فروشی", "butcher"),
            E(null, "صرافی", null,
                "صرافی", "حواله", "sarafi", "money exchange", "hawala"),
            E(null, "سلمانی", null,
                "سلمانی", "آرایشگاه", "barber", "salon"),
            E("gov_payroll", "حاضری و معاش دولتی", null,
                "معاش دولتی", "حاضری و معاش دولتی", "دفتر دولتی", "دفاتر دولتی",
                "شعبه دولتی", "ریاست", "وزارت", "بست و قدم", "بست", "قدم",
                "کارمندان دولتی", "government payroll", "civil service",
                "ministry office", "directorate"),
            E("correspondence", "وارده و صادره", null,
                "وارده و صادره", "وارده", "صادره", "مکتوب", "مکاتبات",
                "correspondence register", "incoming outgoing"),
            E("warehouse", "تحویلخانه", null,
                "تحویلخانه", "تحویل خانه", "گدام", "warehouse register",
                "store register", "tahwilkhana"),
            E("attendance_payroll", "حاضری و معاشات", null,
                "حاضری و معاش", "لیست معاش", "معاش کارمندان", "معاشات", "حاضری",
                "payroll", "attendance", "hazeri", "maash"),
            E("clinic", "کلینیک", null,
                "کلینیک", "شفاخانه", "مریضان", "داکتر",
                "clinic", "hospital", "shifakhana", "daaktar"),
            E("school", "مکتب", null,
                "مکتب", "لیسه", "شاگردان", "مدرسه",
                "school", "maktab", "madrasa"),
            E("shop", "دکان", null,
                "دکان", "فروشگاه", "مغازه",
                "shop", "store", "dokan", "dukaan"),
        };

        private static Entry E(string template, string domainFa, string fallback,
            params string[] aliases)
        {
            return new Entry
            {
                Template = template,
                DomainFa = domainFa,
                Fallback = fallback,
                Aliases = aliases
            };
        }

        public static int AliasCount
        {
            get { return Lexicon.Sum(e => e.Aliases.Length); }
        }

        public static IEnumerable<string> AllAliases
        {
            get { return Lexicon.SelectMany(e => e.Aliases); }
        }

        /// <summary>All domains (template + known-no-template), lexicon order.</summary>
        public static List<AfghanDomain> Domains
        {
            get
            {
                return Lexicon.Select(e => new AfghanDomain
                {
                    Template = e.Template,
                    DomainFa = e.DomainFa,
                    FallbackTemplate = e.Fallback,
                    Aliases = e.Aliases.ToArray()
                }).ToList();
            }
        }

        /// <summary>Aliases of the domain detected in text (empty if none):
        /// skill-slice keyword expansion derives from here.</summary>
        public static List<string> KeywordsForText(string text)
        {
            var detected = Detect(text);
            if (detected.MatchedAlias == null) return new List<string>();
            var entry = Lexicon.FirstOrDefault(e =>
                e.DomainFa == detected.DomainFa && e.Template == detected.Template);
            var keywords = new List<string>();
            if (entry == null) return keywords;
            keywords.Add(entry.DomainFa);
            keywords.AddRange(entry.Aliases);
            return keywords;
        }

        /// <summary>"تانگ تیل=fuel_station, طلا فروشی=gold_shop, …" for the
        /// model-facing template contract, generated from the lexicon.</summary>
        public static string TemplatePromptList()
        {
            return string.Join(", ", Lexicon
                .Where(e => e.Template != null)
                .Select(e => e.DomainFa + "=" + e.Template).ToArray());
        }

        /// <summary>Template for a lexicon alias, or null when the alias is a
        /// known domain without a template / unknown. Used by tests to prove
        /// every alias resolves deterministically.</summary>
        public static string TemplateForAlias(string alias)
        {
            string n = Normalize(alias);
            foreach (var entry in Lexicon)
                foreach (string a in entry.Aliases)
                    if (Normalize(a) == n) return entry.Template;
            return null;
        }

        /// <summary>
        /// Detects the Afghan business domain in free text. Longest alias
        /// wins (so خوراکه فروشی beats دکان), ties keep lexicon order.
        /// Returns a result with Template=null when nothing matches or the
        /// domain is known but has no template (see FallbackTemplate).
        /// </summary>
        public static AfghanIntentResult Detect(string text)
        {
            var result = new AfghanIntentResult();
            if (string.IsNullOrWhiteSpace(text)) return result;
            string hay = " " + Normalize(text) + " ";
            string hayJoined = hay.Replace(" ", "");
            int bestScore = 0;
            foreach (var entry in Lexicon)
            {
                foreach (string alias in entry.Aliases)
                {
                    string a = Normalize(alias);
                    if (a.Length == 0) continue;
                    bool ascii = a.All(c => c < 128);
                    bool hit = ascii
                        ? hay.Contains(" " + a + " ")
                        : hay.Contains(a) || hayJoined.Contains(a.Replace(" ", ""));
                    int score = a.Replace(" ", "").Length;
                    if (hit && score > bestScore)
                    {
                        bestScore = score;
                        result.Template = entry.Template;
                        result.MatchedAlias = alias;
                        result.DomainFa = entry.DomainFa;
                        result.FallbackTemplate = entry.Fallback;
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// Resolves a model-supplied template name: canonical name, Dari
        /// term, transliteration or English synonym all map to the canonical
        /// template (e.g. "تانگ تیل", "tang_tel", "gold" -> canonical).
        /// Returns null when nothing known matches.
        /// </summary>
        // Single generic English words (hospital, gold, mobile) detect a
        // domain in a sentence but are too ambiguous as a template name.
        private static readonly HashSet<string> SpecificLatin =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "tangtel", "talaforoshi", "khoraka", "dawakhana", "zargari",
                "maktab", "dokan", "dukaan", "hazeri", "shifakhana",
                "restorant", "hotl", "nanwai", "sarafi", "hawala", "imei"
            };

        public static string ResolveTemplateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string key = name.Trim().ToLowerInvariant();
            if (DatabaseTemplates.IsTemplate(key)) return key;
            string normalized = Normalize(name.Replace('_', ' ').Replace('-', ' '));
            foreach (var entry in Lexicon)
            {
                if (entry.Template == null) continue;
                foreach (string alias in entry.Aliases)
                {
                    string a = Normalize(alias);
                    bool specific = a.Any(c => c >= 128) || a.Contains(" ") ||
                                    SpecificLatin.Contains(a);
                    if (specific && a == normalized) return entry.Template;
                }
            }
            // Free-form Dari/transliterated phrase, e.g. "دیتابیس تانگ تیل".
            if (normalized.Any(c => c >= 128) || normalized.Contains(" "))
                return Detect(name).Template;
            return null;
        }

        /// <summary>
        /// Intent cross-check: code guarantees a well-formed database, but a
        /// weak model can still pick the wrong (valid) template — e.g. shop
        /// for a تانگ تیل request. When the user's own words strongly detect
        /// a different template than the model chose, return a repair error
        /// naming both; otherwise null. Known domains without a template
        /// accept their documented fallback. Generic/undetected requests
        /// never block (the model may know context code cannot see).
        /// </summary>
        public static string TemplateMismatch(string requestText, string chosenTemplate)
        {
            if (string.IsNullOrWhiteSpace(requestText) ||
                string.IsNullOrWhiteSpace(chosenTemplate)) return null;
            string chosen = ResolveTemplateName(chosenTemplate) ??
                            chosenTemplate.Trim().ToLowerInvariant();
            var detected = Detect(requestText);
            string expected = detected.Template ?? detected.FallbackTemplate;
            if (expected == null || expected == chosen) return null;
            // Only block on a specific match, not a lone generic word:
            // «دکان» alone must not veto a gold_shop the user described.
            string alias = Normalize(detected.MatchedAlias ?? "");
            if (alias.Replace(" ", "").Length < 4) return null;
            return "template '" + chosen + "' does not match the user's request, " +
                   "which is about " + (detected.DomainFa ?? expected) +
                   " — Fix: call build_database with {\"template\":\"" + expected +
                   "\"} instead, or explain to the user why a different database " +
                   "was requested.";
        }

        /// <summary>
        /// Wrong-but-common terms that must never appear in generated Afghan
        /// output, with the correct Dari replacement. The spec validator
        /// turns these into repair hints; user input containing them still
        /// resolves via Detect above.
        /// </summary>
        public static readonly string[,] ForbiddenTerms =
        {
            { "بنزین فروشی", "تانگ تیل" },
            { "پمپ بنزین", "تانگ تیل" },
            { "داروخانه", "دواخانه" },
            { "رستوران", "رستورانت" },
            { "بیمارستان", "شفاخانه" },
            { "دانشگاه", "پوهنتون" },
            { "خودرو", "موتر" },
            { "تلفن همراه", "موبایل" },
            { "مغازه", "دکان" },
        };

        /// <summary>First forbidden term found in text (normalized), or null.
        /// Word-boundary aware: رستورانت (correct) contains رستوران as a
        /// substring and must NOT be flagged.</summary>
        public static string ForbiddenTermIn(string text, out string replacement)
        {
            replacement = null;
            if (string.IsNullOrEmpty(text)) return null;
            string hay = " " + Normalize(text) + " ";
            for (int i = 0; i < ForbiddenTerms.GetLength(0); i++)
            {
                string term = Normalize(ForbiddenTerms[i, 0]);
                int at = 0;
                while ((at = hay.IndexOf(term, at, StringComparison.Ordinal)) >= 0)
                {
                    int after = at + term.Length;
                    bool beforeOk = at == 0 || !IsDariLetter(hay[at - 1]);
                    bool afterOk = after >= hay.Length || !IsDariLetter(hay[after]);
                    if (beforeOk && afterOk)
                    {
                        replacement = ForbiddenTerms[i, 1];
                        return ForbiddenTerms[i, 0];
                    }
                    at++;
                }
            }
            return null;
        }

        private static bool IsDariLetter(char c)
        {
            return c >= '؀' && c <= 'ۿ' && !char.IsPunctuation(c);
        }

        /// <summary>
        /// Normalizes Dari/Arabic-script and Latin text for matching:
        /// Arabic ي/ك/ة/ى -> Dari ی/ک/ه/ی, ZWNJ and punctuation -> space,
        /// diacritics/tatweel dropped, Persian/Arabic digits -> ASCII,
        /// Latin lowercased, whitespace collapsed.
        /// </summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char raw in text)
            {
                char c = raw;
                if (c >= '۰' && c <= '۹') c = (char)('0' + (c - '۰'));
                else if (c >= '٠' && c <= '٩') c = (char)('0' + (c - '٠'));
                switch (c)
                {
                    case 'ي': c = 'ی'; break;
                    case 'ك': c = 'ک'; break;
                    case 'ة': c = 'ه'; break;
                    case 'ى': c = 'ی'; break;
                    case 'ؤ': c = 'و'; break;
                    case 'إ':
                    case 'أ': c = 'ا'; break;
                }
                if (c == '\u200C' || c == '\u200D' || c == '\uFEFF' ||
                    c == '\u200E' || c == '\u200F' || c == '\u061C' ||
                    c == '\u00A0' || char.IsPunctuation(c) ||
                    char.IsSymbol(c))
                {
                    sb.Append(' ');
                    continue;
                }
                if (c == 'ـ' || (c >= 'ً' && c <= 'ٟ') || c == 'ٰ')
                    continue; // tatweel + Arabic diacritics
                sb.Append(char.ToLowerInvariant(c));
            }
            return string.Join(" ",
                sb.ToString().Split(new[] { ' ' },
                    StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
