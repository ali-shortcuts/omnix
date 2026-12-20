using System;
using System.Collections.Generic;
using System.Linq;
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
            string request = NormalizeText(requestText);
            var scored = new List<Scored>();
            foreach (var pack in packs ?? Enumerable.Empty<SkillPack>())
            {
                // A null pack / null arrays (hand-built pack, test double)
                // must score nothing, never throw: callers treat a throw
                // as "skill system failed" and the gate fails open.
                if (pack == null) continue;
                if (pack.Host != SkillHost.Any && pack.Host != host) continue;
                var matched = (pack.Triggers ?? new string[0])
                    .Where(t => TriggerMatches(t, request)).ToArray();
                int score = matched.Length * 10;
                if (!string.IsNullOrEmpty(taskType) &&
                    (pack.TaskTypes ?? new string[0]).Any(t => string.Equals(
                        t, taskType, StringComparison.OrdinalIgnoreCase)))
                    score += 15;
                if (score > 0)
                    scored.Add(new Scored { Pack = pack, Score = score });
            }
            return scored
                .OrderByDescending(s => s.Score)
                .ThenByDescending(s => s.Pack.Priority)
                .ThenBy(s => s.Pack.Id, StringComparer.Ordinal)
                .ToList();
        }

        public static List<SkillPack> Select(
            IEnumerable<SkillPack> packs, SkillHost host, string requestText,
            string taskType = null, int maxSkills = DefaultMaxSkills)
        {
            if (maxSkills < 1) maxSkills = 1;
            var packList = (packs ?? Enumerable.Empty<SkillPack>())
                .Where(p => p != null).ToList();
            var selected = ScoreAll(packList, host, requestText, taskType)
                .Take(maxSkills).Select(s => s.Pack).ToList();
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
            string request = NormalizeText(requestText);
            bool otherHostDomain = packList.Any(p =>
                p.Host != SkillHost.Any && p.Host != host &&
                (p.Triggers ?? new string[0])
                    .Any(t => TriggerMatches(t, request)));
            if (otherHostDomain) return selected;
            var fallback = HostDefault(packList, host);
            if (fallback != null) selected.Add(fallback);
            return selected;
        }

        // Concept -> trigger-space words. Covers Dari synonyms users type
        // instead of pack trigger nouns, plus English concepts.
        private static readonly string[][] Concepts =
        {
            new[] { "نامه رسمی", "مکتوب رسمی", "عریضه", "درخواست رسمی", "official letter", "petition" },
            new[] { "صورتجلسه", "فیصله جلسه", "minutes", "meeting record" },
            new[] { "درس", "تدریس", "صنف", "lecture", "lesson", "classroom" },
            new[] { "حساب کتاب", "دفتر حساب", "ledger", "bookkeeping" },
            new[] { "موجودی جنس", "گدامداری", "warehouse stock" },
            new[] { "قرضداری", "طلب مشتری", "receivables" },
        };
        private static readonly string[] ConceptTargets =
            { "word-document", "word-document", "powerpoint-deck",
              "excel-database", "afghan-business", "afghan-business" };

        internal static SkillPack SemanticSelect(
            List<SkillPack> packs, SkillHost host, string requestText)
        {
            string request = NormalizeText(requestText);
            if (request.Length < 3) return null;
            string joined = request.Replace(" ", "");
            for (int i = 0; i < Concepts.Length; i++)
                if (Concepts[i].Any(c => joined.Contains(
                        NormalizeText(c).Replace(" ", ""))))
                {
                    var target = packs.FirstOrDefault(p =>
                        p.Id == ConceptTargets[i] &&
                        (p.Host == SkillHost.Any || p.Host == host));
                    if (target != null) return target;
                }
            // Typo tolerance: a request token within edit distance 1 of a
            // trigger token (len>=5) or distance 2 (len>=8). Bounded work.
            var tokens = request.Split(' ')
                .Where(t => t.Length >= 5).Take(24).ToArray();
            if (tokens.Length == 0) return null;
            SkillPack best = null; int bestDist = 3;
            foreach (var pack in packs)
            {
                if (pack.Host != SkillHost.Any && pack.Host != host) continue;
                foreach (string trigger in pack.Triggers ?? new string[0])
                foreach (string tt in NormalizeText(trigger).Split(' '))
                {
                    if (tt.Length < 5) continue;
                    foreach (string token in tokens)
                    {
                        int limit = tt.Length >= 8 ? 2 : 1;
                        if (Math.Abs(token.Length - tt.Length) > limit) continue;
                        int d = EditDistance(token, tt, limit);
                        if (d > 0 && d <= limit && d < bestDist)
                        { bestDist = d; best = pack; }
                    }
                }
            }
            return best;
        }

        internal static int EditDistance(string a, string b, int limit)
        {
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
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

        internal static bool HasBuildVerb(string requestText)
        {
            string request = NormalizeText(requestText);
            if (request.Length == 0) return false;
            string joined = request.Replace(" ", "");
            // Normalize the verbs too: آماده کن folds to اماده کن, so an
            // un-normalized verb list stopped matching its own spelling.
            if (BuildVerbsFa.Any(v => joined.Contains(
                    NormalizeText(v).Replace(" ", ""))))
                return true;
            return BuildVerbsEn.Any(v => TriggerMatches(v, request));
        }

        /// <summary>ASCII triggers match on word boundaries ("sum" must not
        /// fire on "summary") with an optional plural suffix, so singular
        /// triggers cover "slides"/"tables"/"documents" too. Persian
        /// triggers match as substrings (Dari words join with ZWNJ and
        /// suffixes), ignoring spaces/ZWNJ so "صورت جلسه", "صورت‌جلسه" and
        /// "صورتجلسه" all match. Callers pass NormalizeText output; the
        /// trigger is normalized here so pack authors cannot drift.</summary>
        internal static bool TriggerMatches(string trigger, string loweredRequest)
        {
            if (string.IsNullOrEmpty(trigger) ||
                string.IsNullOrEmpty(loweredRequest)) return false;
            string t = NormalizeText(trigger);
            bool ascii = t.All(c => c < 128);
            if (!ascii)
                return loweredRequest.Replace(" ", "")
                    .Contains(t.Replace(" ", ""));
            return Regex.IsMatch(loweredRequest,
                "(?<![a-z0-9])" + Regex.Escape(t) + "(?:e?s)?(?![a-z0-9])");
        }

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
