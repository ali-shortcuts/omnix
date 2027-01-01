using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Selects the 1-2 skill packs relevant to a request (rendering is
    /// SkillGate.RenderSlice, the single slice renderer). Progressive
    /// disclosure, OMNIX style: unselected skills cost zero tokens.
    /// Selection is deterministic (host + trigger keywords fa/en + optional
    /// task type), not model-decided, so weak/free models get the right
    /// know-how without spending a routing call.
    /// </summary>
    public static class SkillSelector
    {
        public const int DefaultMaxSkills = 2;
        public const int DefaultMaxChars = 2600; // ~650 tokens worst case

        public sealed class Scored
        {
            public SkillPack Pack;
            public int Score;
        }

        public static List<Scored> ScoreAll(
            IEnumerable<SkillPack> packs, SkillHost host, string requestText,
            string taskType = null)
        {
            var request = PrepareRequest(requestText);
            var scored = new List<Scored>();
            foreach (var pack in packs ?? Enumerable.Empty<SkillPack>())
            {
                // A null pack / null arrays (hand-built pack, test double)
                // must score nothing, never throw: callers treat a throw
                // as "skill system failed" and the gate fails open.
                if (pack == null) continue;
                if (pack.Host != SkillHost.Any && pack.Host != host) continue;
                int matched = 0;
                // Duplicate trigger spellings in one pack must not
                // inflate its score past a genuinely better pack.
                foreach (var trigger in PreparedTriggers(pack)
                    .GroupBy(t => t.Normalized ?? "",
                        StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First()))
                    if (TriggerMatchesPrepared(trigger, request)) matched++;
                int score = matched * 10;
                if (!string.IsNullOrEmpty(taskType) &&
                    (pack.TaskTypes ?? new string[0]).Any(t => string.Equals(
                        t, taskType, StringComparison.OrdinalIgnoreCase)))
                    score += 15;
                if (score > 0)
                    scored.Add(new Scored { Pack = pack, Score = score });
            }
            // Duplicate pack ids (bundled + user copy, casing
            // variants) are one skill: keep the best-scored entry
            // so duplicates cannot consume both selection slots
            // and crowd out a distinct relevant pack.
            return scored
                .OrderByDescending(s => s.Score)
                .ThenByDescending(s => s.Pack.Priority)
                .ThenBy(s => s.Pack.Id, StringComparer.Ordinal)
                .GroupBy(s => s.Pack.Id ?? "",
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        public static List<SkillPack> Select(
            IEnumerable<SkillPack> packs, SkillHost host, string requestText,
            string taskType = null, int maxSkills = DefaultMaxSkills)
        {
            // A zero/negative budget means select nothing; clamping
            // it to 1 loaded a skill the caller explicitly capped out.
            if (maxSkills < 1) return new List<SkillPack>();
            var packList = (packs ?? Enumerable.Empty<SkillPack>())
                .Where(p => p != null).ToList();
            var selected = ScoreAll(packList, host, requestText, taskType)
                .Take(maxSkills).Select(s => s.Pack).ToList();
            // A specific concept phrase ("دفتر حساب" = ledger) outranks a
            // weak exact trigger inside it ("حساب" alone routes to
            // excel-formulas): semantic selection used to run only when
            // nothing matched exactly, so the ledger request loaded the
            // formula skill and the build gate then rejected it.
            var concept = ConceptSelect(packList, host, requestText);
            if (concept != null)
            {
                var ordered = new List<SkillPack> { concept };
                ordered.AddRange(selected.Where(p =>
                    !string.Equals(p.Id, concept.Id,
                        StringComparison.OrdinalIgnoreCase)));
                return ordered.Take(maxSkills).ToList();
            }
            if (selected.Count > 0) return selected;
            // Semantic fallback (deterministic, local): concept synonyms +
            // typo-tolerant trigger matching for ambiguous/misspelled
            // requests. Host constraint and code gate unchanged; this only
            // chooses which pack to load, never bypasses load_skill.
            var semantic = SemanticSelect(packList, host, requestText);
            if (semantic != null) { selected.Add(semantic); return selected; }
            // Generic build verb with no domain noun ("یک جدول" is covered
            // by triggers; bare "بساز" / "build it" is not): auto-load the
            // host's default builder skill so the gate is satisfied before
            // the first gated build instead of rejecting weak models into
            // a loop. Suppressed when the request names another host's
            // domain ("اسلاید بساز" typed in Excel is not an Excel build).
            if (!HasBuildVerb(requestText)) return selected;
            var request = PrepareRequest(requestText);
            bool otherHostDomain = packList.Any(p =>
                p.Host != SkillHost.Any && p.Host != host &&
                PreparedTriggers(p).Any(
                    trigger => TriggerMatchesPrepared(trigger, request)));
            if (otherHostDomain) return selected;
            var fallback = HostDefault(packList, host);
            if (fallback != null) selected.Add(fallback);
            return selected;
        }

        // Concept -> trigger-space words. Covers Dari synonyms users type
        // instead of pack trigger nouns, plus English concepts.
        private static readonly string[][] Concepts =
        {
            new[] { "نامه رسمی", "مکتوب رسمی", "درخواست رسمی", "official letter" },
            new[] { "عریضه استخدام", "درخواست بست", "د دندې غوښتنلیک", "job application petition" },
            new[] { "درخواست وظیفه", "درخواست کار", "نامه درخواست کار", "نامه همراه سی وی", "cover letter", "job application" },
            new[] { "تعهدنامه", "تعهد نامه", "ژمنلیک", "commitment letter", "undertaking letter" },
            new[] { "رسید پول", "رسید پرداخت", "د پیسو رسید", "money receipt", "payment receipt" },
            new[] { "ضمانت‌نامه", "ضمانت نامه", "ضمانت‌لیک", "guarantee letter" },
            new[] { "عریضه", "عریضه رسمی", "petition", "formal petition" },
            new[] { "معرفی‌نامه", "معرفی نامه", "پېژندلیک", "introduction letter", "letter of introduction" },
            new[] { "درخواست رخصتی", "فورم رخصتی", "د رخصتۍ غوښتنلیک", "leave request", "leave application" },
            new[] { "دعوت‌نامه", "دعوت نامه", "کارت دعوت", "بلنلیک", "invitation letter" },
            new[] { "اطلاعیه", "اعلان رسمی", "خبرتیا", "notice announcement", "official notice" },
            new[] { "استعفانامه", "استعفا نامه", "د استعفا لیک", "resignation letter" },
            new[] { "صورتجلسه", "فیصله جلسه", "minutes", "meeting record" },
            new[] { "درس", "تدریس", "صنف", "lecture", "lesson", "classroom" },
            new[] { "خلص سوانح", "خلاصه سوانح", "سی وی کاری", "سی وی", "رزومه", "سوانح", "curriculum vitae", "cv", "resume" },
            new[] { "استعلام قیمت", "استعلام نرخ", "نرخ‌گیری", "استعلام", "د نرخ استعلام", "price inquiry", "request for quotation", "rfq", "official inquiry" },
            new[] { "پیشنهاد رسمی", "پیشنهاد منظوری", "پیشنهاد اداری", "وړاندیزلیک", "وړاندیز", "official proposal", "approval proposal" },
            new[] { "تقدیرنامه", "تصدیق‌نامه", "ستاینلیک", "certificate of appreciation", "appreciation certificate" },
            new[] { "قرارداد کرایه", "قرارداد کار", "توافق‌نامه", "قرارداد", "تړون", "rental contract", "employment contract", "contract agreement" },
            new[] { "یادداشت سخنران", "پریزنتیشن", "اسلاید", "سلاید", "speaker notes", "slide deck", "presentation slides" },
            new[] { "حساب کتاب", "دفتر حساب", "ledger", "bookkeeping" },
            new[] { "موجودی جنس", "گدامداری", "warehouse stock" },
            new[] { "قرضداری", "طلب مشتری", "receivables" },
        };
        private static readonly string[] ConceptTargets =
            { "word-document", "job-application", "cover-letter",
              "word-document", "word-document", "word-document",
              "word-document", "word-document",
              "word-document", "invitation-letter",
              "notice-announcement", "word-document",
              "word-document", "powerpoint-deck",
              "cv-resume", "word-document", "word-document",
              "word-document", "word-document", "powerpoint-deck",
              "excel-database", "afghan-business", "afghan-business" };
        // Normalized once: SemanticSelect/HasBuildVerb used to re-normalize
        // every concept/verb string on every request.
        private static readonly string[][] ConceptsJoined = Concepts
            .Select(group => group
                .Select(c => NormalizeText(c).Replace(" ", "")).ToArray())
            .ToArray();

        internal static SkillPack ConceptSelect(
            List<SkillPack> packs, SkillHost host, string requestText)
        {
            string request = NormalizeText(requestText);
            string joined = request.Replace(" ", "");
            if (joined.Length < 3) return null;
            // A concept must start at a word boundary in the joined
            // text: plain substring read درس inside مدرسه and صنف
            // inside مصنف as a lesson (powerpoint-deck), نامه رسمی
            // inside برنامه رسمی as an official letter, and petition
            // inside competition. Suffixes after the concept stay
            // allowed (درس‌ها, دفتر حسابداری, lessons, petitions).
            var wordStarts = WordStarts(request);
            for (int i = 0; i < ConceptsJoined.Length; i++)
                if (ConceptsJoined[i].Any(c => StartsAtWordStart(joined, c, wordStarts)))
                {
                    var target = packs.FirstOrDefault(p =>
                        p.Id == ConceptTargets[i] &&
                        (p.Host == SkillHost.Any || p.Host == host));
                    if (target != null) return target;
                }
            return null;
        }

        // Offsets in the space-free text where a word begins.
        private static HashSet<int> WordStarts(string normalized)
        {
            var starts = new HashSet<int> { 0 };
            int offset = 0;
            foreach (string word in (normalized ?? "").Split(' '))
            {
                starts.Add(offset);
                offset += word.Length;
            }
            return starts;
        }

        private static bool StartsAtWordStart(
            string joined, string needle, HashSet<int> wordStarts)
        {
            int at = 0;
            while ((at = joined.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                if (wordStarts.Contains(at)) return true;
                at++;
            }
            return false;
        }

        internal static SkillPack SemanticSelect(
            List<SkillPack> packs, SkillHost host, string requestText)
        {
            var concept = ConceptSelect(packs, host, requestText);
            if (concept != null) return concept;
            string request = NormalizeText(requestText);
            if (request.Length < 3) return null;
            // Typo tolerance: a request token within edit distance 1 of a
            // trigger token (len>=5) or distance 2 (len>=8). Bounded work.
            // Tokens split on punctuation too: "presentaton," used to
            // carry its comma into the edit distance and miss.
            var tokens = Regex.Split(request, "[^\\p{L}\\p{N}]+")
                .Where(t => t.Length >= 5).Take(24).ToArray();
            if (tokens.Length == 0) return null;
            SkillPack best = null; int bestDist = 3;
            // Two DP rows reused for every comparison (the old code
            // allocated both rows per token pair).
            int maxLen = tokens.Max(token => token.Length);
            var prev = new int[maxLen + 1];
            var cur = new int[maxLen + 1];
            foreach (var pack in packs)
            {
                if (pack.Host != SkillHost.Any && pack.Host != host) continue;
                foreach (var trigger in PreparedTriggers(pack))
                foreach (string tt in trigger.Tokens)
                {
                    if (tt.Length < 5) continue;
                    if (tt.Length + 1 > prev.Length)
                    {
                        prev = new int[tt.Length + 1];
                        cur = new int[tt.Length + 1];
                    }
                    foreach (string token in tokens)
                    {
                        // دیتابیس (7) typed دیتابس is distance 2.
                        int limit = tt.Length >= 7 ? 2 : 1;
                        if (Math.Abs(token.Length - tt.Length) > limit) continue;
                        // Distance-1 is a linear two-pointer check, not
                        // an O(n*m) DP table per token pair.
                        int d = token == tt ? 0
                            : limit == 1
                            ? (WithinOneEdit(token, tt) ? 1 : 2)
                            : EditDistance(token, tt, limit, prev, cur);
                        if (d > 0 && d <= limit && d < bestDist)
                        {
                            bestDist = d; best = pack;
                            // Nothing can beat distance 1, and ties keep
                            // the earlier pack: stop scanning.
                            if (bestDist == 1) return best;
                        }
                    }
                }
            }
            return best;
        }

        /// <summary>True when a and b are within one insertion,
        /// deletion or substitution (Levenshtein distance &lt;= 1;
        /// a transposition is distance 2 and correctly excluded).</summary>
        private static bool WithinOneEdit(string a, string b)
        {
            if (a.Length == b.Length)
            {
                int mismatches = 0;
                for (int i = 0; i < a.Length; i++)
                    if (a[i] != b[i] && ++mismatches > 1) return false;
                return true;
            }
            string shorter = a.Length < b.Length ? a : b;
            string longer = a.Length < b.Length ? b : a;
            if (longer.Length - shorter.Length != 1) return false;
            int s = 0, l = 0;
            bool skipped = false;
            while (s < shorter.Length && l < longer.Length)
            {
                if (shorter[s] == longer[l]) { s++; l++; continue; }
                if (skipped) return false;
                skipped = true;
                l++;
            }
            return true;
        }

        internal static int EditDistance(string a, string b, int limit)
        {
            return EditDistance(a, b, limit,
                new int[b.Length + 1], new int[b.Length + 1]);
        }

        private static int EditDistance(string a, string b, int limit,
            int[] prev, int[] cur)
        {
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i; int rowMin = cur[0];
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1),
                                      prev[j - 1] + cost);
                    rowMin = Math.Min(rowMin, cur[j]);
                }
                if (rowMin > limit) return limit + 1;
                var tmp = prev; prev = cur; cur = tmp;
            }
            return prev[b.Length];
        }

        private static SkillPack HostDefault(List<SkillPack> packs, SkillHost host)
        {
            string preferredId =
                host == SkillHost.Word ? "word-document" :
                host == SkillHost.PowerPoint ? "powerpoint-deck" : "excel-database";
            // Only host-compatible packs may be the fallback: a user
            // override can re-host excel-database to Word, and returning
            // it in Excel auto-loaded a skill the gate cannot accept
            // there, so the first gated build was still rejected.
            // Exact-host packs outrank Any-host packs (afghan-business
            // satisfies the Excel gate when no Excel pack survives).
            var compatible = packs
                .Where(p => p.Host == SkillHost.Any || p.Host == host)
                .ToList();
            // After the preferred builder: exact-host builder packs, then
            // Any-host packs, then other exact-host packs. Plain
            // exact-host-first picked excel-formulas for a bare Excel
            // build verb when excel-database was re-hosted away, and
            // formulas does not satisfy the builder gate; afghan-business
            // (Any) does.
            return compatible.FirstOrDefault(p => p.Id == preferredId) ??
                   compatible.OrderBy(p => FallbackGroup(p, host))
                        .ThenByDescending(p => p.Priority)
                        .ThenBy(p => p.Id, StringComparer.Ordinal)
                        .FirstOrDefault();
        }

        private static int FallbackGroup(SkillPack pack, SkillHost host)
        {
            if (pack.Host == SkillHost.Any) return 1;
            bool builder = (pack.TaskTypes ?? new string[0]).Any(t =>
                t != null &&
                (t.StartsWith("build-", StringComparison.OrdinalIgnoreCase) ||
                 t.StartsWith("create-", StringComparison.OrdinalIgnoreCase) ||
                 t.StartsWith("write-", StringComparison.OrdinalIgnoreCase)));
            return builder ? 0 : 2;
        }

        // Bare build verbs, fa/en. Deliberately NOT pack triggers: a verb
        // alone must not outscore a domain noun, it only triggers the
        // host-default fallback above when nothing else matched.
        private static readonly string[] BuildVerbsFa =
            { "بساز", "ایجاد", "درست کن", "تهیه کن", "آماده کن", "طراحی کن" };
        private static readonly string[] BuildVerbsEn =
            { "build", "create", "make", "generate", "design", "prepare" };
        private static readonly string[] BuildVerbsFaJoined = BuildVerbsFa
            .Select(v => NormalizeText(v).Replace(" ", "")).ToArray();

        internal static bool HasBuildVerb(string requestText)
        {
            string request = NormalizeText(requestText);
            if (request.Length == 0) return false;
            string joined = request.Replace(" ", "");
            // Verbs are pre-normalized (آماده کن folds to اماده کن, so an
            // un-normalized verb list stopped matching its own spelling).
            if (BuildVerbsFaJoined.Any(v => joined.Contains(v)))
                return true;
            var prepared = new PreparedRequest
                { Normalized = request, Joined = joined };
            return BuildVerbsEnPrepared.Any(
                v => TriggerMatchesPrepared(v, prepared));
        }

        /// <summary>ASCII triggers match on word boundaries ("sum" must not
        /// fire on "summary") with an optional plural suffix, so singular
        /// triggers cover "slides"/"tables"/"documents" too. Persian
        /// triggers match from a word start, ignoring spaces/ZWNJ so
        /// "صورت جلسه", "صورت‌جلسه" and "صورتجلسه" all match and Dari
        /// suffixes still count (فروشگاه, مشتریان), but a trigger buried
        /// inside an unrelated word does not fire (نامه inside برنامه,
        /// ورد inside مورد, متن inside متنوع). Callers pass
        /// NormalizeText output; the trigger is normalized here so pack
        /// authors cannot drift.</summary>
        // Bounded cache of per-trigger match forms. TriggerMatches runs
        // for every trigger of every pack on every request (plus tool
        // routing); re-normalizing the trigger, rebuilding its regex and
        // re-stripping spaces from the whole request each time was pure
        // repeated allocation. Cap + clear mirrors ModelCapabilityEvidence.
        private sealed class TriggerForm
        {
            public string Normalized;
            public string Joined;
            public Regex Pattern; // null for non-ASCII (substring match)
        }
        private const int MaxCachedTriggers = 512;
        private static readonly object TriggerCacheGate = new object();
        private static readonly Dictionary<string, TriggerForm> TriggerFormCache =
            new Dictionary<string, TriggerForm>(StringComparer.Ordinal);

        internal static int CachedTriggerCount
        {
            get { lock (TriggerCacheGate) return TriggerFormCache.Count; }
        }

        private static TriggerForm FormFor(string trigger)
        {
            lock (TriggerCacheGate)
            {
                TriggerForm form;
                if (TriggerFormCache.TryGetValue(trigger, out form)) return form;
                string t = NormalizeText(trigger);
                bool ascii = t.All(c => c < 128);
                form = new TriggerForm
                {
                    Normalized = t,
                    Joined = t.Replace(" ", ""),
                    Pattern = ascii
                        ? new Regex("(?<![a-z0-9])" + Regex.Escape(t) +
                                    "(?:e?s)?(?![a-z0-9])",
                                    RegexOptions.Compiled)
                        : null
                };
                if (TriggerFormCache.Count >= MaxCachedTriggers) TriggerFormCache.Clear();
                TriggerFormCache[trigger] = form;
                return form;
            }
        }

        internal static bool TriggerMatches(string trigger, string loweredRequest)
        {
            return TriggerMatches(trigger, loweredRequest, null);
        }

        /// <param name="joinedRequest">loweredRequest with spaces removed,
        /// computed once by the caller when matching many triggers.</param>
        internal static bool TriggerMatches(string trigger, string loweredRequest,
            string joinedRequest)
        {
            if (string.IsNullOrEmpty(trigger) ||
                string.IsNullOrEmpty(loweredRequest)) return false;
            TriggerForm form = FormFor(trigger);
            if (form.Pattern == null)
                return StartsAtWordStart(
                    joinedRequest ?? loweredRequest.Replace(" ", ""),
                    form.Joined, WordStarts(loweredRequest));
            return form.Pattern.IsMatch(loweredRequest);
        }

        // ---- prepared trigger/request matching ----
        // ScoreAll runs per request over every pack trigger. The old
        // path re-normalized each trigger, re-joined the request for
        // every Persian trigger, and compiled a fresh Regex per ASCII
        // trigger (pattern cache churn) — ~144 triggers per call.
        // Prepared forms are cached per trigger-array identity: loader
        // packs are immutable, and replacing pack.Triggers installs a
        // new array, which naturally misses the cache. Weak keys mean
        // retired user packs do not leak.
        internal sealed class PreparedTrigger
        {
            public string Normalized;
            public string Joined;
            public string[] Tokens;
            public bool Ascii;
            public int OriginalLength;
        }

        internal sealed class PreparedRequest
        {
            public string Normalized;
            public string Joined;
            public HashSet<int> WordStarts;
        }

        private static readonly ConditionalWeakTable<string[], PreparedTrigger[]>
            TriggerCache = new ConditionalWeakTable<string[], PreparedTrigger[]>();

        internal static PreparedTrigger[] PreparedTriggers(SkillPack pack)
        {
            if (pack == null || pack.Triggers == null)
                return new PreparedTrigger[0];
            return TriggerCache.GetValue(pack.Triggers, triggers =>
            {
                var prepared = new PreparedTrigger[triggers.Length];
                for (int i = 0; i < triggers.Length; i++)
                    prepared[i] = PrepareTrigger(triggers[i]);
                return prepared;
            });
        }

        internal static PreparedTrigger PrepareTrigger(string trigger)
        {
            string t = NormalizeText(trigger);
            return new PreparedTrigger
            {
                Normalized = t,
                Joined = t.Replace(" ", ""),
                Tokens = Regex.Split(t, "[^\\p{L}\\p{N}]+")
                    .Where(tok => tok.Length > 0).ToArray(),
                Ascii = t.All(c => c < 128),
                OriginalLength = (trigger ?? "").Length
            };
        }

        internal static PreparedRequest PrepareRequest(string requestText)
        {
            string normalized = NormalizeText(requestText);
            return new PreparedRequest
            {
                Normalized = normalized,
                Joined = normalized.Replace(" ", ""),
                WordStarts = WordStarts(normalized)
            };
        }

        internal static bool TriggerMatchesPrepared(
            PreparedTrigger trigger, PreparedRequest request)
        {
            if (trigger == null || request == null ||
                request.Normalized.Length == 0) return false;
            string t = trigger.Normalized;
            if (t.Length == 0)
                // Degenerate whitespace-only trigger: preserve the old
                // regex behaviour exactly (rare, never in shipped packs).
                return Regex.IsMatch(request.Normalized,
                    "(?<![a-z0-9])(?:e?s)?(?![a-z0-9])");
            if (!trigger.Ascii)
                return StartsAtWordStart(request.Joined, trigger.Joined,
                    request.WordStarts ?? WordStarts(request.Normalized));
            // Manual equivalent of (?<![a-z0-9])T(?:e?s)?(?![a-z0-9]):
            // literal scan, no regex compile per trigger.
            string hay = request.Normalized;
            int at = 0;
            while ((at = hay.IndexOf(t, at, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = at == 0 || !IsLowerAlnum(hay[at - 1]);
                if (leftOk)
                {
                    int end = at + t.Length;
                    if (RightOk(hay, end)) return true;
                    if (end < hay.Length && hay[end] == 's' &&
                        RightOk(hay, end + 1)) return true;
                    if (end + 1 < hay.Length && hay[end] == 'e' &&
                        hay[end + 1] == 's' && RightOk(hay, end + 2))
                        return true;
                }
                at++;
            }
            return false;
        }

        private static bool IsLowerAlnum(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        }

        private static bool RightOk(string hay, int end)
        {
            return end >= hay.Length || !IsLowerAlnum(hay[end]);
        }

        // Pre-normalized concept/verb tables (compile-time constants;
        // normalizing them per call was repeated work).
        private static readonly PreparedTrigger[] BuildVerbsEnPrepared =
            BuildVerbsEn.Select(PrepareTrigger).ToArray();

        /// <summary>Lowercases and folds Arabic-keyboard variants onto the
        /// Persian forms used in pack triggers (ي/ك/ى/ة -> ی/ک/ی/ه), drops
        /// tatweel and vowel marks, folds آ/أ/إ to ا and ئ/ؤ to ی/و (users
        /// type "اماده کن" / "اموزش" without the madda), and collapses every
        /// whitespace run (space, tab, newline, NBSP, ZWNJ/ZWJ) to one
        /// space so phrase triggers ("fuel station", "صورت جلسه") match
        /// across double spaces and line breaks. Without this a user on
        /// an Arabic keyboard layout ("ديتابيس", "بنويس") matched nothing.</summary>
        internal static string NormalizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder(text.Length);
            bool pendingSpace = false;
            foreach (char raw in text)
            {
                char c = char.ToLowerInvariant(raw);
                switch (c)
                {
                    case 'ي': case 'ى': case 'ئ': c = 'ی'; break;
                    case 'ك': c = 'ک'; break;
                    case 'ة': c = 'ه'; break;
                    case 'آ': case 'أ': case 'إ': c = 'ا'; break;
                    case 'ؤ': c = 'و'; break;
                }
                // Tatweel, Arabic vowel marks (fatha..sukun, superscript
                // alef): "مُحاسبه" must match the محاسبه trigger.
                if (c == '\u0640' || (c >= '\u064b' && c <= '\u0652') ||
                    c == '\u0670')
                    continue;
                if (char.IsWhiteSpace(c) || c == '\u200c' || c == '\u200d' ||
                    c == '\u00a0')
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                sb.Append(c);
            }
            return sb.ToString();
        }

    }

    /// <summary>
    /// Facade for the gateway/executor. Loads packs (bundled + user
    /// folder) and caches them, reloading when the user folder changes.
    /// </summary>
    public static class Skills
    {
        private static readonly object Gate = new object();
        private static List<SkillPack> _packs;
        private static string _userStamp;
        private static bool _overriddenForTesting;
        private static Action<string> _log;

        /// <summary>Optional diagnostics sink (e.g. Logger.Gateway). Set once
        /// by the gateway/coordinator wiring; safe to leave unset.</summary>
        public static void SetLog(Action<string> log) { _log = log; }

        /// <summary>Cached packs, reloaded automatically when the user
        /// skills folder changes (a pack dropped into %AppData%\OMNIX\skills
        /// takes effect on the next request, no Office restart). The stamp
        /// check is a stat-only scan of the same files UserTexts reads.</summary>
        public static List<SkillPack> Packs
        {
            get
            {
                lock (Gate)
                {
                    // Return a copy: handing out the cached list let any
                    // caller sort/clear it and corrupt the set for every
                    // later request.
                    if (_overriddenForTesting)
                        return _packs == null ? null
                            : new List<SkillPack>(_packs);
                    string stamp = UserFolderStamp();
                    if (_packs == null || stamp != _userStamp)
                    {
                        _packs = SkillLoader.LoadDefault(_log);
                        _userStamp = stamp;
                    }
                    return new List<SkillPack>(_packs);
                }
            }
        }

        private static string UserFolderStamp()
        {
            try
            {
                string dir = SkillLoader.UserSkillsDir;
                if (!System.IO.Directory.Exists(dir)) return "";
                // Path + mtime + length: mtime alone misses an edit that
                // preserves timestamps (copy/extract) or lands in the
                // same tick, leaving a stale pack cached indefinitely.
                var parts = new List<string>();
                foreach (string file in System.IO.Directory.GetFiles(dir, "*.md"))
                    parts.Add(StampPart(file));
                foreach (string sub in System.IO.Directory.GetDirectories(dir))
                {
                    string skill = System.IO.Path.Combine(sub, "SKILL.md");
                    if (System.IO.File.Exists(skill))
                        parts.Add(StampPart(skill));
                    string refDir = System.IO.Path.Combine(sub, "references");
                    if (System.IO.Directory.Exists(refDir))
                        foreach (string rf in System.IO.Directory.GetFiles(refDir, "*.md"))
                            parts.Add(StampPart(rf));
                }
                parts.Sort(StringComparer.Ordinal);
                return string.Join("|", parts.ToArray());
            }
            catch { return _userStamp ?? ""; } // keep cache on scan failure
        }

        private static string StampPart(string file)
        {
            var info = new System.IO.FileInfo(file);
            return file + ":" + info.LastWriteTimeUtc.Ticks +
                   ":" + info.Length;
        }

        /// <summary>Test/diagnostic hook: replace the cached set
        /// (null restores normal loading).</summary>
        public static void UsePacksForTesting(List<SkillPack> packs)
        {
            lock (Gate)
            {
                _packs = packs;
                _overriddenForTesting = packs != null;
                if (packs == null) _userStamp = null;
            }
        }
    }
}
