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
                if (pack.Host != SkillHost.Any && pack.Host != host) continue;
                var matched = pack.Triggers
                    .Where(t => TriggerMatches(t, request)).ToArray();
                int score = matched.Length * 10;
                if (!string.IsNullOrEmpty(taskType) &&
                    pack.TaskTypes.Any(t => string.Equals(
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
            var packList = (packs ?? Enumerable.Empty<SkillPack>()).ToList();
            var selected = ScoreAll(packList, host, requestText, taskType)
                .Take(maxSkills).Select(s => s.Pack).ToList();
            if (selected.Count > 0) return selected;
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
                p.Triggers.Any(t => TriggerMatches(t, request)));
            if (otherHostDomain) return selected;
            var fallback = HostDefault(packList, host);
            if (fallback != null) selected.Add(fallback);
            return selected;
        }

        private static SkillPack HostDefault(List<SkillPack> packs, SkillHost host)
        {
            string preferredId =
                host == SkillHost.Word ? "word-document" :
                host == SkillHost.PowerPoint ? "powerpoint-deck" : "excel-database";
            return packs.FirstOrDefault(p => p.Id == preferredId) ??
                   packs.Where(p => p.Host == host)
                        .OrderByDescending(p => p.Priority)
                        .ThenBy(p => p.Id, StringComparer.Ordinal)
                        .FirstOrDefault();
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
            if (BuildVerbsFa.Any(v => joined.Contains(v.Replace(" ", ""))))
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
        /// tatweel, and turns ZWNJ/ZWJ into spaces. Without this a user on
        /// an Arabic keyboard layout ("ديتابيس", "بنويس") matched nothing.</summary>
        internal static string NormalizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.ToLowerInvariant()
                .Replace('ي', 'ی').Replace('ك', 'ک')
                .Replace('ى', 'ی').Replace('ة', 'ه')
                .Replace("\u0640", "")
                .Replace('\u200c', ' ').Replace('\u200d', ' ');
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
                    if (_overriddenForTesting) return _packs;
                    string stamp = UserFolderStamp();
                    if (_packs == null || stamp != _userStamp)
                    {
                        _packs = SkillLoader.LoadDefault(_log);
                        _userStamp = stamp;
                    }
                    return _packs;
                }
            }
        }

        private static string UserFolderStamp()
        {
            try
            {
                string dir = SkillLoader.UserSkillsDir;
                if (!System.IO.Directory.Exists(dir)) return "";
                var parts = new List<string>();
                foreach (string file in System.IO.Directory.GetFiles(dir, "*.md"))
                    parts.Add(file + ":" +
                        System.IO.File.GetLastWriteTimeUtc(file).Ticks);
                foreach (string sub in System.IO.Directory.GetDirectories(dir))
                {
                    string skill = System.IO.Path.Combine(sub, "SKILL.md");
                    if (System.IO.File.Exists(skill))
                        parts.Add(skill + ":" +
                            System.IO.File.GetLastWriteTimeUtc(skill).Ticks);
                }
                parts.Sort(StringComparer.Ordinal);
                return string.Join("|", parts.ToArray());
            }
            catch { return _userStamp ?? ""; } // keep cache on scan failure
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
