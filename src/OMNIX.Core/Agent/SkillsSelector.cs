using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Selects the 1-2 skill packs relevant to a request and renders them as
    /// a token-light prompt section. Progressive disclosure, OMNIX style:
    /// unselected skills cost zero tokens; only the selected packs'
    /// instructions + checks are injected, hard-capped in length.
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
            public string[] MatchedTriggers;
        }

        public static List<Scored> ScoreAll(
            IEnumerable<SkillPack> packs, SkillHost host, string requestText,
            string taskType = null)
        {
            string request = (requestText ?? "").ToLowerInvariant();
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
                    scored.Add(new Scored { Pack = pack, Score = score, MatchedTriggers = matched });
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
            return ScoreAll(packs, host, requestText, taskType)
                .Take(maxSkills).Select(s => s.Pack).ToList();
        }

        /// <summary>ASCII triggers match on word boundaries ("sum" must not
        /// fire on "summary"); Persian triggers match as substrings because
        /// Dari words join with ZWNJ and suffixes.</summary>
        internal static bool TriggerMatches(string trigger, string loweredRequest)
        {
            if (string.IsNullOrEmpty(trigger) || loweredRequest.Length == 0) return false;
            string t = trigger.ToLowerInvariant();
            bool ascii = t.All(c => c < 128);
            if (!ascii) return loweredRequest.Contains(t);
            return Regex.IsMatch(loweredRequest,
                "(?<![a-z0-9])" + Regex.Escape(t) + "(?![a-z0-9])");
        }

        /// <summary>
        /// Renders selected packs. Examples are dropped first when over the
        /// cap, then the last pack's instructions are truncated; the result
        /// never exceeds maxChars.
        /// </summary>
        public static string Render(
            IList<SkillPack> selected, bool persian, int maxChars = DefaultMaxChars)
        {
            if (selected == null || selected.Count == 0 || maxChars < 200) return "";
            string full = Build(selected, persian, true, int.MaxValue);
            if (full.Length <= maxChars) return full;
            string noExamples = Build(selected, persian, false, int.MaxValue);
            if (noExamples.Length <= maxChars) return noExamples;
            // Truncate instructions of the last pack until it fits.
            int overflow = noExamples.Length - maxChars;
            var last = selected[selected.Count - 1];
            int keep = Math.Max(0, last.Instructions.Length - overflow - 4);
            string trimmed = Build(selected, persian, false, keep);
            if (trimmed.Length <= maxChars) return trimmed;
            int cut = trimmed.LastIndexOf(' ', Math.Min(maxChars, trimmed.Length) - 1);
            return trimmed.Substring(0, cut > 200 ? cut : maxChars - 1).TrimEnd() + "…";
        }

        private static string Build(IList<SkillPack> selected, bool persian,
            bool includeExamples, int lastInstructionsKeep)
        {
            var sb = new StringBuilder();
            sb.AppendLine("SKILLS (follow the selected skill instructions; verify every check before reporting done):");
            for (int i = 0; i < selected.Count; i++)
            {
                var pack = selected[i];
                sb.AppendLine("[" + pack.Id + " v" + pack.Version + " — " +
                              pack.Title(persian) + "]");
                string instructions = pack.Instructions;
                if (i == selected.Count - 1 && instructions.Length > lastInstructionsKeep)
                    instructions = instructions.Substring(0, lastInstructionsKeep).TrimEnd() + "…";
                sb.AppendLine(instructions);
                sb.AppendLine("Verify:");
                foreach (string check in pack.Checks) sb.AppendLine("- " + check);
                if (includeExamples && pack.Examples.Length > 0)
                {
                    sb.AppendLine("Examples:");
                    foreach (string example in pack.Examples)
                        sb.AppendLine("- " + example);
                }
            }
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Facade for the gateway. Loads packs once (bundled + user folder),
    /// caches them, and renders the per-request prompt section. Never
    /// throws: any failure yields "" and the request proceeds without
    /// skills, exactly like today.
    /// </summary>
    public static class Skills
    {
        private static readonly object Gate = new object();
        private static List<SkillPack> _packs;
        private static Action<string> _log;

        /// <summary>Optional diagnostics sink (e.g. Logger.Gateway). Set once
        /// by the gateway/coordinator wiring; safe to leave unset.</summary>
        public static void SetLog(Action<string> log) { _log = log; }

        public static List<SkillPack> Packs
        {
            get
            {
                lock (Gate)
                {
                    if (_packs == null) _packs = SkillLoader.LoadDefault(_log);
                    return _packs;
                }
            }
        }

        /// <summary>Force a reload (e.g. after the user drops a pack into
        /// %AppData%\OMNIX\skills).</summary>
        public static void Reload()
        {
            lock (Gate) { _packs = SkillLoader.LoadDefault(_log); }
        }

        /// <summary>Test/diagnostic hook: replace the cached set.</summary>
        public static void UsePacksForTesting(List<SkillPack> packs)
        {
            lock (Gate) { _packs = packs; }
        }

        /// <summary>One line per installed skill (id, host, title) for UI or
        /// diagnostics; not injected into prompts by default.</summary>
        public static string CatalogSummary(bool persian)
        {
            return string.Join("\n", Packs.Select(p =>
                p.Id + " v" + p.Version + " (" + p.Host + ") — " + p.Title(persian)).ToArray());
        }

        /// <summary>
        /// The gateway hook. host is hostAdapter.Host.ToString()
        /// ("Excel"/"Word"/"PowerPoint"); returns "" when no skill matches.
        /// </summary>
        public static string SkillsPromptSection(
            string host, string requestText, bool persian, string taskType = null)
        {
            try
            {
                var selected = SkillSelector.Select(
                    Packs, SkillPackParser.ParseHost(host), requestText, taskType);
                return SkillSelector.Render(selected, persian);
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    try { _log("skills: prompt section failed: " + ex.Message); }
                    catch { }
                }
                return "";
            }
        }
    }
}
