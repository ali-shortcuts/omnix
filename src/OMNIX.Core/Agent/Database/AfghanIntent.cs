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
                "گاز مایع", "پترول", "پطرول فروشی", "پطرول", "دیزل", "روغنیات", "د تیلو ټانک",
                "tang tel", "tangtel", "tank tel", "tank e tel", "tel foroshi",
                "petrol pump", "fuel station", "gas station", "filling station",
                "petrol", "diesel", "lpg"),
            E("gold_shop", "طلا فروشی", null,
                "طلا فروشی", "طلافروشی", "دکان طلا", "دوکان طلا", "فروش طلا", "خرید طلا",
                "زرگری", "جواهرات فروشی", "جواهرات", "اجرت ساخت", "عیار طلا", "مثقال", "طلا", "زرګري",
                "tala foroshi", "talaforoshi", "zargari", "gold shop",
                "goldsmith", "jewellery shop", "jewelry shop", "gold"),
            E("grocery", "خوراکه فروشی", null,
                "خوراکه فروشی", "مواد خوراکه", "خوراکه", "دوکان خوراکه", "مواد غذایی فروشی",
                "سوپر مارکت", "سوپرمارکت", "بقالی",
                "khoraka foroshi", "khoraka", "grocery", "supermarket",
                "food shop"),
            E("pharmacy", "دواخانه", null,
                "دواخانه", "دوا فروشی", "داروخانه", "فارمسی", "درملتون", "دوا",
                "dawakhana", "dawa khana", "pharmacy", "drugstore",
                "chemist shop"),
            E("mobile_shop", "موبایل فروشی", null,
                "موبایل فروشی", "فروش موبایل", "دکان موبایل", "دوکان موبایل", "ترمیم موبایل",
                "مبایل فروشی", "فروش مبایل", "دکان مبایل", "موبایل", "مبایل", "mobile shop", "phone shop", "cell phone shop",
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
            // Novel composition domains (no template; compose digits):
            // detected so load_skill/gate route to afghan-business +
            // composition instead of a generic table or wrong template.
            E(null, "خیاطی", null,
                "خیاطی", "tailoring", "tailor shop", "khayat"),
            E(null, "کرایه موتر", null,
                "کرایه موتر", "car rental", "موتر کرایه‌ای"),
            E(null, "کتابخانه", null,
                "کتابخانه", "library"),
            E(null, "کورس آموزشی", null,
                "کورس آموزشی", "آموزشگاه", "training course", "آموزشی"),
            E(null, "لابراتوار", null,
                "لابراتوار", "lab test"),
            E(null, "چاپخانه", null,
                "چاپخانه", "printing press"),
            E(null, "سالون عروسی", null,
                "سالون عروسی", "wedding hall"),
            E(null, "رهنمای معاملات", null,
                "رهنمای معاملات", "real estate"),
            E(null, "زراعت", null,
                "زراعت", "مالداری", "farm records", "livestock"),
            E(null, "عریضه", null,
                "عریضه", "عرایض", "petition register"),
            E(null, "دفتر نقدی", null,
                "دفتر نقدی", "کتاب نقدی", "رسیدات", "cash book"),
            E(null, "دارایی ثابت", null,
                "دارایی ثابت", "ثبت دارایی", "اموال دولتی", "asset register"),
            E(null, "رخصتی‌ها", null,
                "رخصتی", "rukhsati"),
            E(null, "تدارکات", null,
                "تدارکات", "داوطلبی", "procurement register"),
            E(null, "تخصیص بودجه", null,
                "تخصیص بودجه", "تخصیص", "budget allotment"),
            E(null, "دوسیه و آرشیف", null,
                "دوسیه", "آرشیف", "archive register"),
            E("gov_payroll", "حاضری و معاش دولتی", null,
                "معاش دولتی", "حاضری و معاش دولتی", "معاشات دولتی",
                "حاضری دولتی", "حاضری و معاشات دولتی", "معاش دفتر دولتی",
                "حاضری دفتر دولتی", "دفتر دولتی", "دفاتر دولتی",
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
                // Bare معاش is the domain noun users type ("معاش بساز"),
                // like طلا/خوراکه/دوا for their domains; longer معاش دولتی
                // still wins for gov_payroll.
                "معاش", "تنخواه", "تنخوا",
                "payroll", "attendance", "hazeri", "maash"),
            E("clinic", "کلینیک", null,
                "کلینیک", "معاینه خانه", "شفاخانه", "روغتون", "مریضان", "داکتر",
                "clinic", "hospital", "shifakhana", "daaktar"),
            E("school", "مکتب", null,
                "مکتب", "لیسه", "شاگردان", "مدرسه", "ښوونځی",
                "school", "maktab", "madrasa"),
            E("shop", "دکان", null,
                "دکان", "دوکان", "فروشگاه", "مغازه", "هټۍ", "پلورنځی",
                // Bare selling suffixes: تحفه فروشی / د تحفو
                // خرڅلاو name a shop whatever X is; longer
                // specific aliases (طلا فروشی) still win, and
                // the generic-alias guard below keeps فروشی
                // from vetoing a specific template choice.
                "فروشی", "خرڅلاو",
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
            return KeywordsForDetected(Detect(text));
        }

        /// <summary>KeywordsForText for an already-detected result, so
        /// callers that also need the detection do not Detect twice.</summary>
        internal static List<string> KeywordsForDetected(AfghanIntentResult detected)
        {
            var keywords = new List<string>();
            if (detected == null || detected.MatchedAlias == null) return keywords;
            Entry entry;
            if (!EntryByDomain.TryGetValue(
                    (detected.DomainFa ?? "") + "\0" + (detected.Template ?? ""),
                    out entry))
                return keywords;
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
            string template;
            return TemplateByAlias.TryGetValue(Normalize(alias), out template)
                ? template : null;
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
            string normalized = Normalize(text);
            if (normalized.Length == 0) return result;
            // Lexicon collision: مسلمانی (being Muslim) contains
            // the سلمانی barber alias as a joined substring, so a
            // religion request detected the salon domain. Strip
            // the مسلمان word family before scanning; a real
            // سلمانی beside it still matches.
            if (normalized.Contains("مسلمان"))
                normalized = normalized
                    .Replace("مسلمانی", " ")
                    .Replace("مسلمانان", " ")
                    .Replace("مسلمان", " ");
            // Aho-Corasick single pass per script class instead of one
            // substring scan per alias (~200 scans of the request):
            // ASCII aliases match as " alias " (+optional plural) in
            // the padded text, short Dari aliases as whole words there,
            // long Dari aliases as their space-free form in the
            // space-free text (which subsumes the spaced form).
            // Winner selection is unchanged: longest alias, ties keep
            // lexicon order.
            PreparedAlias best = null;
            string hay = " " + normalized + " ";
            AsciiAutomaton.Scan(hay, (index, end) =>
            {
                best = Better(best, AsciiAliases[AsciiPatternAlias[index]]);
            });
            // Short Dari aliases (بست/قدم/دوا/طلا) must be a whole word
            // (or word + ها/های): joined-substring matching read
            // بسته‌بندی as gov بست and مقدمه as قدم. They scan the
            // padded spaced text; long aliases scan joined text.
            ShortAutomaton.Scan(hay, (index, end) =>
            {
                best = Better(best, ShortAliases[ShortPatternAlias[index]]);
            });
            string hayJoined = normalized.Replace(" ", "");
            NonAsciiAutomaton.Scan(hayJoined, (index, end) =>
            {
                best = Better(best, NonAsciiAliases[index]);
            });
            if (best == null) return result;
            result.Template = best.Entry.Template;
            result.MatchedAlias = best.Original;
            result.DomainFa = best.Entry.DomainFa;
            result.FallbackTemplate = best.Entry.Fallback;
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
                "restorant", "hotl", "nanwai", "sarafi", "hawala", "imei",
                // Documented synonyms ("gold" -> canonical) that Detect
                // already resolves uniquely; as a template name they
                // returned null and errored toward the shop fallback.
                // gold/hospital stay ambiguous by design (existing
                // contract); these resolve to exactly one template.
                "attendance", "payroll", "maash", "mobile", "store"
            };

        public static string ResolveTemplateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string key = name.Trim().ToLowerInvariant();
            if (DatabaseTemplates.IsTemplate(key)) return key;
            string normalized = Normalize(name.Replace('_', ' ').Replace('-', ' '));
            // Canonical name with hyphen/space/punctuation wobble
            // ("gov-payroll", "gov payroll", "shop."): resolve to that
            // template before free-text Detect, which read the payroll
            // alias inside "gov payroll" and returned attendance_payroll.
            string canonical = normalized.Replace(" ", "_");
            if (DatabaseTemplates.IsTemplate(canonical)) return canonical;
            string template;
            if (SpecificTemplateByAlias.TryGetValue(normalized, out template))
                return template;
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
        private static readonly HashSet<string> GenericAliases =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "دکان", "دوکان", "فروشگاه", "مغازه", "هټۍ", "پلورنځی",
                "فروشی", "خرڅلاو",
                "shop", "store", "dokan", "dukaan", "معاش",
                // Bare موبایل is usually a phone-number FIELD mention
                // («حاضری بساز، نمبر موبایل هم باشد»), not a mobile
                // shop; «موبایل فروشی» still detects and vetoes.
                "موبایل", "مبایل"
            };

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
            // A length guard cannot express that (دکان=4, دوکان=5,
            // معاش=4 chars all passed "< 4"), so name the generic
            // aliases: bare shop words and bare معاش (attendance vs
            // gov payroll is exactly what context must decide).
            string alias = Normalize(detected.MatchedAlias ?? "");
            if (alias.Replace(" ", "").Length < 4 ||
                GenericAliases.Contains(alias)) return null;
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
            { "بنزین", "پطرول" },
            { "گازوئیل", "دیزل" },
            { "نام خانوادگی", "تخلص" },
            { "داروخانه", "دواخانه" },
            { "رستوران", "رستورانت" },
            { "بیمارستان", "شفاخانه" },
            { "دانشگاه", "پوهنتون" },
            { "خودرو", "موتر" },
            { "تلفن همراه", "موبایل" },
            { "مغازه", "دکان" },
        };

        private static readonly HashSet<string> ForbiddenSuffixes =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "ها", "های", "م", "ش", "مان", "تان", "شان", "ای", "ی",
                "ام", "ات", "اش", "یان", "هایی", "هایم", "هایت", "هایش",
                "هایمان", "هایتان", "هایشان",
                // Glued compounds (no space/ZWNJ): خودروسازی,
                // مغازهدار, بنزینفروشی shipped Iranian terms past
                // the guard because the remainder was no suffix.
                "سازی", "ساز", "دار", "داری", "فروشی", "فروش", "چی",
                "گاه", "خانه"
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
              // Spaced form, plus the glued form of a multiword term
              // (پمپبنزین / بنزینفروشی typed without space or ZWNJ).
              foreach (string term in new[]
              {
                  ForbiddenNormalized[i],
                  ForbiddenNormalized[i].Replace(" ", "")
              }.Distinct())
              {
                int at = 0;
                while ((at = hay.IndexOf(term, at, StringComparison.Ordinal)) >= 0)
                {
                    int after = at + term.Length;
                    bool beforeOk = at == 0 || !IsDariLetter(hay[at - 1]);
                    // Attached plural/possessive suffixes still carry the
                    // forbidden term (خودروها, تلفن همراهم, بنزینی); the
                    // remainder of the word must be exactly a suffix, so
                    // رستورانت (remainder ت) stays unflagged.
                    int wordEnd = after;
                    while (wordEnd < hay.Length && IsDariLetter(hay[wordEnd]))
                        wordEnd++;
                    string remainder = hay.Substring(after, wordEnd - after);
                    bool afterOk = remainder.Length == 0 ||
                        ForbiddenSuffixes.Contains(remainder);
                    if (beforeOk && afterOk)
                    {
                        replacement = ForbiddenTerms[i, 1];
                        return ForbiddenTerms[i, 0];
                    }
                    at++;
                }
              }
            }
            return null;
        }


        // ---- precomputed lexicon indexes (built once, static ctor) ----
        // The lexicon is a compile-time constant, so normalizing every
        // alias on every Detect/Resolve/Forbidden call (~200 Normalize
        // calls, each allocating) was pure repeated work on the request
        // path. Indexes preserve exact semantics: first lexicon entry
        // wins a duplicate normalized alias, longest alias wins Detect,
        // ties keep lexicon order.
        private sealed class PreparedAlias
        {
            public Entry Entry;
            public string Original;
            public string Normalized;
            public string Joined;
            public string Padded;     // " alias " for ASCII boundary match
            public bool Ascii;
            public int Score;
            public int Order;
        }

        private static readonly PreparedAlias[] AsciiAliases;
        private static readonly int[] AsciiPatternAlias;
        private static readonly PreparedAlias[] ShortAliases;
        private static readonly int[] ShortPatternAlias;
        private static readonly PreparedAlias[] NonAsciiAliases;
        private static readonly AhoCorasick AsciiAutomaton;
        private static readonly AhoCorasick ShortAutomaton;
        private static readonly AhoCorasick NonAsciiAutomaton;

        private static PreparedAlias Better(PreparedAlias best, PreparedAlias alias)
        {
            return best == null || alias.Score > best.Score ||
                   (alias.Score == best.Score && alias.Order < best.Order)
                ? alias : best;
        }
        private static readonly Dictionary<string, string> TemplateByAlias;
        private static readonly Dictionary<string, string> SpecificTemplateByAlias;
        private static readonly Dictionary<string, Entry> EntryByDomain;
        private static readonly string[] ForbiddenNormalized;

        static AfghanIntent()
        {
            var prepared = new List<PreparedAlias>();
            TemplateByAlias = new Dictionary<string, string>(StringComparer.Ordinal);
            SpecificTemplateByAlias =
                new Dictionary<string, string>(StringComparer.Ordinal);
            EntryByDomain = new Dictionary<string, Entry>(StringComparer.Ordinal);
            int order = 0;
            foreach (var entry in Lexicon)
            {
                string domainKey = (entry.DomainFa ?? "") + "\0" +
                                   (entry.Template ?? "");
                if (!EntryByDomain.ContainsKey(domainKey))
                    EntryByDomain[domainKey] = entry;
                foreach (string alias in entry.Aliases)
                {
                    string a = Normalize(alias);
                    if (!TemplateByAlias.ContainsKey(a))
                        TemplateByAlias[a] = entry.Template;
                    bool specific = a.Any(c => c >= 128) || a.Contains(" ") ||
                                    SpecificLatin.Contains(a);
                    if (entry.Template != null && specific &&
                        !SpecificTemplateByAlias.ContainsKey(a))
                        SpecificTemplateByAlias[a] = entry.Template;
                    if (a.Length == 0) continue;
                    string joined = a.Replace(" ", "");
                    prepared.Add(new PreparedAlias
                    {
                        Entry = entry,
                        Original = alias,
                        Normalized = a,
                        Joined = joined,
                        Padded = " " + a + " ",
                        Ascii = a.All(c => c < 128),
                        Score = joined.Length,
                        Order = order++
                    });
                }
            }
            AsciiAliases = prepared.Where(a => a.Ascii).ToArray();
            ShortAliases = prepared.Where(a => !a.Ascii && a.Score <= 3).ToArray();
            NonAsciiAliases = prepared.Where(a => !a.Ascii && a.Score > 3).ToArray();
            // ASCII patterns include optional plural ("gold shops" is
            // gold): " alias ", " alias"+"s ", " alias"+"es ".
            var asciiPatterns = new List<string>();
            var asciiMap = new List<int>();
            for (int i = 0; i < AsciiAliases.Length; i++)
            {
                string a = AsciiAliases[i].Normalized;
                asciiPatterns.Add(" " + a + " "); asciiMap.Add(i);
                asciiPatterns.Add(" " + a + "s "); asciiMap.Add(i);
                asciiPatterns.Add(" " + a + "es "); asciiMap.Add(i);
            }
            AsciiPatternAlias = asciiMap.ToArray();
            AsciiAutomaton = new AhoCorasick(asciiPatterns.ToArray());
            var shortPatterns = new List<string>();
            var shortMap = new List<int>();
            for (int i = 0; i < ShortAliases.Length; i++)
            {
                string a = ShortAliases[i].Normalized;
                shortPatterns.Add(" " + a + " "); shortMap.Add(i);
                shortPatterns.Add(" " + a + "ها "); shortMap.Add(i);
                shortPatterns.Add(" " + a + "های "); shortMap.Add(i);
            }
            ShortPatternAlias = shortMap.ToArray();
            ShortAutomaton = new AhoCorasick(shortPatterns.ToArray());
            NonAsciiAutomaton = new AhoCorasick(
                NonAsciiAliases.Select(a => a.Joined).ToArray());
            ForbiddenNormalized = new string[ForbiddenTerms.GetLength(0)];
            for (int i = 0; i < ForbiddenNormalized.Length; i++)
                ForbiddenNormalized[i] = Normalize(ForbiddenTerms[i, 0]);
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
            bool pendingSpace = false;
            foreach (char raw in text)
            {
                char c = raw;
                // ASCII fast path: exact IsPunctuation/IsSymbol sets for
                // c < 128, no Unicode-category lookup per character
                // (Normalize runs over the full request text).
                if (c < 128)
                {
                    // Tab/CR/LF/VT/FF are whitespace too: keeping
                    // them verbatim broke space-padded intent,
                    // heading and forbidden-term matching on text
                    // pasted with tabs/newlines.
                    if (c == ' ' || c == '\t' || c == '\r' ||
                        c == '\n' || c == '\v' || c == '\f' ||
                        AsciiSeparator[c])
                    {
                        pendingSpace = sb.Length > 0;
                        continue;
                    }
                    if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                    sb.Append(c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
                    continue;
                }
                if (c >= '۰' && c <= '۹') c = (char)('0' + (c - '۰'));
                else if (c >= '٠' && c <= '٩') c = (char)('0' + (c - '٠'));
                switch (c)
                {
                    case 'ي': c = 'ی'; break;
                    case 'ك': c = 'ک'; break;
                    case 'ة': c = 'ه'; break;
                    case 'ى': c = 'ی'; break;
                    case 'ؤ': c = 'و'; break;
                    // آ/ئ fold like SkillSelector.NormalizeText: users
                    // type اموزشگاه/ارایشگاه/ارشیف without the madda and
                    // matched no lexicon alias (آموزشگاه/آرایشگاه/آرشیف).
                    case 'ئ': c = 'ی'; break;
                    case 'آ':
                    case 'إ':
                    case 'أ': c = 'ا'; break;
                }
                if (c < 128)
                {
                    // Persian/Arabic digit folded to ASCII above.
                    if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                    sb.Append(c);
                    continue;
                }
                // Arabic-script letter fast path (the Dari alphabet
                // lives in these ranges; punctuation/diacritics in the
                // block fall through to the exact checks below).
                if ((c >= '\u0621' && c <= '\u064A' && c != '\u0640') ||
                    (c >= '\u066E' && c <= '\u06D3' && c != '\u0670'))
                {
                    if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                    sb.Append(c);
                    continue;
                }
                if (c == '\u200B' ||
                    c == '\u200C' || c == '\u200D' || c == '\uFEFF' ||
                    c == '\u200E' || c == '\u200F' || c == '\u061C' ||
                    c == '\u00A0' || char.IsPunctuation(c) ||
                    char.IsSymbol(c))
                {
                    // Collapse separator runs inline (the old Split+Join
                    // allocated an array + a second string per call, and
                    // Normalize sits on every intent/lexicon path).
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (c == 'ـ' || (c >= 'ً' && c <= 'ٟ') || c == 'ٰ')
                    continue; // tatweel + Arabic diacritics
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // ASCII punctuation + symbols (char.IsPunctuation/IsSymbol for
        // c < 128): !"#$%&'()*+,-./:;<=>?@[\]^_`{|}~
        private static readonly bool[] AsciiSeparator = BuildAsciiSeparator();

        private static bool[] BuildAsciiSeparator()
        {
            var table = new bool[128];
            foreach (char c in "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~")
                table[c] = true;
            return table;
        }
    }

    /// <summary>
    /// Aho-Corasick multi-pattern matcher: one pass over the text finds
    /// every pattern occurrence in O(text + matches), replacing one
    /// substring scan per pattern. Patterns are identified by index;
    /// empty patterns never match. Built once over compile-time
    /// lexicons (intent aliases, composition keywords).
    /// </summary>
    internal sealed class AhoCorasick
    {
        private sealed class Node
        {
            public readonly Dictionary<char, int> Next =
                new Dictionary<char, int>();
            public int Fail;
            public List<int> Output;
        }

        private readonly List<Node> _nodes = new List<Node> { new Node() };
        private readonly int[] _patternLengths;

        public AhoCorasick(string[] patterns)
        {
            _patternLengths = new int[patterns.Length];
            for (int i = 0; i < patterns.Length; i++)
            {
                string pattern = patterns[i] ?? "";
                _patternLengths[i] = pattern.Length;
                if (pattern.Length == 0) continue;
                int node = 0;
                foreach (char c in pattern)
                {
                    int next;
                    if (!_nodes[node].Next.TryGetValue(c, out next))
                    {
                        next = _nodes.Count;
                        _nodes[node].Next[c] = next;
                        _nodes.Add(new Node());
                    }
                    node = next;
                }
                if (_nodes[node].Output == null)
                    _nodes[node].Output = new List<int>();
                _nodes[node].Output.Add(i);
            }
            // Failure links, breadth-first; each node's output absorbs
            // its failure node's output (patterns that are suffixes).
            var queue = new Queue<int>();
            foreach (var pair in _nodes[0].Next)
            {
                _nodes[pair.Value].Fail = 0;
                queue.Enqueue(pair.Value);
            }
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                foreach (var pair in _nodes[node].Next)
                {
                    char c = pair.Key;
                    int child = pair.Value;
                    int fail = _nodes[node].Fail;
                    int target;
                    while (fail != 0 &&
                           !_nodes[fail].Next.TryGetValue(c, out target))
                        fail = _nodes[fail].Fail;
                    _nodes[child].Fail =
                        _nodes[fail].Next.TryGetValue(c, out target) &&
                        target != child ? target : 0;
                    var failOutput = _nodes[_nodes[child].Fail].Output;
                    if (failOutput != null)
                    {
                        if (_nodes[child].Output == null)
                            _nodes[child].Output = new List<int>();
                        _nodes[child].Output.AddRange(failOutput);
                    }
                    queue.Enqueue(child);
                }
            }
        }

        public int PatternLength(int index)
        {
            return _patternLengths[index];
        }

        /// <summary>Report (patternIndex, endIndexInclusive) per match.</summary>
        public void Scan(string text, Action<int, int> onMatch)
        {
            if (string.IsNullOrEmpty(text) || onMatch == null) return;
            int node = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                int next;
                while (node != 0 &&
                       !_nodes[node].Next.TryGetValue(c, out next))
                    node = _nodes[node].Fail;
                node = _nodes[node].Next.TryGetValue(c, out next) ? next : 0;
                var output = _nodes[node].Output;
                if (output == null) continue;
                for (int k = 0; k < output.Count; k++)
                    onMatch(output[k], i);
            }
        }
    }
}
