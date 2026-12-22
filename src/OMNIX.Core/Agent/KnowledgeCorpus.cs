using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Bundled training/knowledge corpus (knowledge/excel-training-corpus.jsonl,
    /// embedded as OMNIX.KnowledgeCorpus.jsonl): 4,072 structured records —
    /// Excel functions/shortcuts/techniques, formula recipes, Word/PowerPoint
    /// techniques, the 323 implemented Office capabilities, 134 composition
    /// primitives, the Dari lexicon, skill routing, template entities,
    /// Afghan provinces, Jalali months, file formats and OMNIX tools. Every
    /// record carries prompt_en/prompt_fa, answer, guidance, source,
    /// expected_skill and expected_tool. Generated deterministically by
    /// tools/generate_skills_knowledge.py from curated specs plus the
    /// program's own catalogs; search_office_reference surfaces matches so
    /// weak models get exact capability ids, formula shapes and Dari terms
    /// instead of improvising. Reference only: a corpus hit never grants
    /// execution power beyond the governed tools.
    /// </summary>
    public static class KnowledgeCorpus
    {
        public const string ResourceName = "OMNIX.KnowledgeCorpus.jsonl";

        private static readonly Lazy<List<JObject>> Records =
            new Lazy<List<JObject>>(Load);

        public static int Count { get { return Records.Value.Count; } }
        /// <summary>Read-only snapshot for the parametric trainer
        /// (TrainingModes). Callers must not mutate the records.</summary>
        public static List<JObject> Snapshot()
        {
            return new List<JObject>(Records.Value);
        }

        private static List<JObject> Load()
        {
            var list = new List<JObject>();
            try
            {
                Assembly asm = typeof(KnowledgeCorpus).Assembly;
                using (Stream stream = asm.GetManifestResourceStream(ResourceName))
                {
                    if (stream == null) return list;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.Trim().Length == 0) continue;
                            try { list.Add(JObject.Parse(line)); }
                            catch { /* one bad line never breaks the corpus */ }
                        }
                    }
                }
            }
            catch { /* reference search degrades to catalogs only */ }
            return list;
        }

        /// <summary>Bounded host-filtered search. Query tokens must all
        /// appear (case-insensitive) in the record text; empty query
        /// returns the first page. Offset pages deterministically by id
        /// order as stored.</summary>
        public static string Search(string host, string query, int offset,
                                    int maxResults = 8)
        {
            query = (query ?? "").Trim();
            string[] tokens = query.Split(
                new[] { ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
            var matches = Records.Value.Where(r =>
            {
                string h = (string)r["host"] ?? "any";
                if (!string.IsNullOrEmpty(host) &&
                    !string.Equals(h, "any", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(h, host, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (tokens.Length == 0) return true;
                string text = r.ToString(Newtonsoft.Json.Formatting.None);
                return tokens.All(t => text.IndexOf(t,
                    StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToList();

            // Retrieval ranking (training mode 5): TF-IDF-style token
            // rarity + exact name boost, deterministic id tie-break.
            // Match set and counts are unchanged; only order improves.
            if (tokens.Length > 0 && matches.Count > 1)
            {
                var df = new Dictionary<string, int>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (string t in tokens)
                    df[t] = Records.Value.Count(r =>
                        r.ToString(Newtonsoft.Json.Formatting.None)
                         .IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
                matches = matches
                    .OrderByDescending(r =>
                    {
                        string name = (string)r["name"] ?? "";
                        string prompt = ((string)r["prompt_en"] ?? "") +
                                        ((string)r["prompt_fa"] ?? "");
                        double score = 0;
                        foreach (string t in tokens)
                        {
                            double idf = Math.Log(1.0 +
                                Records.Value.Count / (double)Math.Max(1, df[t]));
                            if (string.Equals(name, t,
                                    StringComparison.OrdinalIgnoreCase))
                                score += 10 * idf;
                            else if (name.IndexOf(t,
                                    StringComparison.OrdinalIgnoreCase) >= 0)
                                score += 3 * idf;
                            if (prompt.IndexOf(t,
                                    StringComparison.OrdinalIgnoreCase) >= 0)
                                score += idf;
                        }
                        return score;
                    })
                    .ThenBy(r => (string)r["id"] ?? "",
                        StringComparer.Ordinal)
                    .ToList();
            }

            offset = Math.Max(0, offset);
            maxResults = Math.Max(1, Math.Min(20, maxResults));
            var page = matches.Skip(offset).Take(maxResults).ToList();
            var sb = new StringBuilder();
            sb.AppendLine("knowledgeCorpus=" + Records.Value.Count +
                          "; matches=" + matches.Count +
                          "; offset=" + offset);
            foreach (var r in page)
            {
                sb.AppendLine("- [" + (string)r["kind"] + "] " +
                    (string)r["prompt_en"] + " | " + (string)r["answer"] +
                    " | skill=" + (string)r["expected_skill"] +
                    " tool=" + (string)r["expected_tool"] +
                    " | source=" + (string)r["source"]);
                string guidance = (string)r["guidance"];
                if (!string.IsNullOrEmpty(guidance))
                    sb.AppendLine("  " + guidance);
            }
            // Trained routing hint (TrainingModes production model):
            // skill + calibrated confidence. Hint only, never a grant.
            if (query.Length > 0)
            {
                double confidence;
                string hint = TrainingModes.PredictSkill(query,
                    out confidence);
                if (!string.IsNullOrEmpty(hint))
                    sb.AppendLine("trainedSkill=" + hint +
                        " confidence=" + confidence.ToString("0.00",
                            System.Globalization.CultureInfo.InvariantCulture));
            }
            int next = offset + page.Count;
            sb.AppendLine("nextOffset=" +
                (next < matches.Count ? next.ToString() : "none"));
            return sb.ToString();
        }
    }
}
