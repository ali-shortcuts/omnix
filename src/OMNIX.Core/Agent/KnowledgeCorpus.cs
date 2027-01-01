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
    /// embedded as OMNIX.KnowledgeCorpus.jsonl): 21,022 structured records —
    /// Excel functions/shortcuts/techniques, formula recipes, Word/PowerPoint
    /// techniques, the 324 implemented Office capabilities, 134 composition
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

        // Ingestion validation (bug-hunt 1807): a corrupt, oversized,
        // schema-drifted or duplicate-id record must never be counted
        // or searched. Required fields mirror the generator/collector
        // contract; name stays optional (capabilities/lexicon have none).
        private static readonly string[] RequiredFields =
        {
            "id", "kind", "prompt_en", "prompt_fa", "answer",
            "expected_skill", "expected_tool", "source"
        };

        // Optional fields are cast to string by SearchText,
        // Search and the trainer's FromCorpus: a record whose
        // name/guidance was a JSON object/array passed
        // ingestion (only required fields were checked), then
        // the cast threw inside the SearchText lazy and corpus
        // search died for every query. Validate type/length
        // at ingestion like the required fields; absent or
        // JSON null stays allowed (name/guidance optional).
        private static readonly string[] OptionalFields =
        {
            "name", "guidance"
        };

        internal static string CanonicalHost(string host)
        {
            string h = (host ?? "").Trim();
            if (string.Equals(h, "excel", StringComparison.OrdinalIgnoreCase))
                return "Excel";
            if (string.Equals(h, "word", StringComparison.OrdinalIgnoreCase))
                return "Word";
            if (string.Equals(h, "powerpoint",
                    StringComparison.OrdinalIgnoreCase))
                return "PowerPoint";
            if (string.Equals(h, "any", StringComparison.OrdinalIgnoreCase))
                return "any";
            return null; // unknown host: unreachable record, reject
        }

        private static bool IsValidRecord(JObject r, HashSet<string> ids)
        {
            foreach (string f in RequiredFields)
            {
                string v = r[f] != null && r[f].Type == JTokenType.String
                    ? (string)r[f] : null;
                if (string.IsNullOrWhiteSpace(v) || v.Length > 4000)
                    return false;
            }
            foreach (string f in OptionalFields)
            {
                JToken token = r[f];
                if (token == null || token.Type == JTokenType.Null)
                    continue;
                if (token.Type != JTokenType.String ||
                    ((string)token).Length > 4000)
                    return false;
            }
            string host = CanonicalHost((string)r["host"] ?? "any");
            if (host == null) return false;
            r["host"] = host; // fold schema drift e.g. "Powerpoint"
            return ids.Add((string)r["id"]);
        }

        private static List<JObject> Load()
        {
            var list = new List<JObject>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                Assembly asm = typeof(KnowledgeCorpus).Assembly;
                // Corpus ships as ordered part resources (each small
                // enough to upload); concatenation is byte-identical
                // to the single corpus file, record order preserved.
                for (int part = 1; part <= 8; part++)
                {
                    string name = "OMNIX.KnowledgeCorpus.part" +
                        part.ToString("00") + ".jsonl";
                    using (Stream stream =
                        asm.GetManifestResourceStream(name))
                    {
                        if (stream == null) continue;
                        using (var reader =
                            new StreamReader(stream, Encoding.UTF8))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (line.Trim().Length == 0) continue;
                                if (line.Length > 65536) continue;
                                try
                                {
                                    var r = JObject.Parse(line);
                                    if (IsValidRecord(r, ids)) list.Add(r);
                                }
                                catch { /* one bad line never breaks it */ }
                            }
                        }
                    }
                }
            }
            catch { /* reference search degrades to catalogs only */ }
            return list;
        }

        // Normalized searchable text per record, built once. Search used
        // to re-serialize every record to JSON on every query/token and
        // matched raw substrings, so "SUMIFS," and Arabic-script
        // "مي‌شود" found nothing although the records exist.
        private static readonly Lazy<List<string>> SearchText =
            new Lazy<List<string>>(() => Records.Value.Select(r =>
                TrainingModes.Normalize(string.Join(" ", new[]
                {
                    (string)r["id"] ?? "", (string)r["kind"] ?? "",
                    (string)r["name"] ?? "", (string)r["prompt_en"] ?? "",
                    (string)r["prompt_fa"] ?? "", (string)r["answer"] ?? "",
                    (string)r["guidance"] ?? "",
                    (string)r["expected_skill"] ?? "",
                    (string)r["expected_tool"] ?? "",
                    (string)r["source"] ?? ""
                }))).ToList());

        // Ranking inputs per record, cached on first use: Search
        // re-tokenized the name and re-normalized both prompts
        // for EVERY match on EVERY query (a "SUM" query matches
        // ~2,700 records; Prelude runs three such searches
        // before any gateway phase). On-demand per record, not
        // built for all 21,022 up front -- a narrow first query
        // (DSUM, 2 matches) must not pay for the whole corpus.
        // Concurrent searches may compute the same slot twice;
        // the value is identical and the reference write atomic.
        private static string[] _rankNames;
        private static string[] _rankPrompts;
        private static string RankName(int i)
        {
            if (_rankNames == null)
                _rankNames = new string[Records.Value.Count];
            string value = _rankNames[i];
            if (value == null)
                _rankNames[i] = value = string.Join(" ",
                    TrainingModes.Tokenize(
                        (string)Records.Value[i]["name"] ?? ""));
            return value;
        }
        private static string RankPrompt(int i)
        {
            if (_rankPrompts == null)
                _rankPrompts = new string[Records.Value.Count];
            string value = _rankPrompts[i];
            if (value == null)
                _rankPrompts[i] = value = TrainingModes.Normalize(
                    ((string)Records.Value[i]["prompt_en"] ?? "") +
                    " " +
                    ((string)Records.Value[i]["prompt_fa"] ?? ""));
            return value;
        }
        private static readonly Lazy<List<string>> Hosts =
            new Lazy<List<string>>(() => Records.Value.Select(r =>
                (string)r["host"] ?? "any").ToList());

        /// <summary>Bounded host-filtered search. Query tokens must all
        /// appear (case-insensitive) in the record text; empty query
        /// returns the first page. Offset pages deterministically by id
        /// order as stored.</summary>
        public static string Search(string host, string query, int offset,
                                    int maxResults = 8)
        {
            query = (query ?? "").Trim();
            // fa/en tokenization shared with the trainer: punctuation
            // splits, Arabic ي/ك and ZWNJ fold to Persian, digits fold,
            // duplicate query tokens count once.
            string[] tokens = TrainingModes.Tokenize(query)
                .Distinct(StringComparer.Ordinal).ToArray();
            string wantHost = CanonicalHost(host);
            var texts = SearchText.Value;
            var hosts = Hosts.Value;
            var matchIndexes = new List<int>();
            for (int i = 0; i < texts.Count; i++)
            {
                string h = hosts[i];
                if (!string.IsNullOrWhiteSpace(host) &&
                    !string.Equals(h, "any",
                        StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(h, wantHost,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                bool all = true;
                foreach (string t in tokens)
                    if (texts[i].IndexOf(t,
                            StringComparison.Ordinal) < 0)
                    { all = false; break; }
                if (all) matchIndexes.Add(i);
            }
            var matches = matchIndexes
                .Select(i => Records.Value[i]).ToList();

            // Retrieval ranking (training mode 5): TF-IDF-style token
            // rarity + exact name boost, deterministic id tie-break.
            // Match set and counts are unchanged; only order improves.
            if (tokens.Length > 0 && matches.Count > 1)
            {
                var df = new Dictionary<string, int>(
                    StringComparer.Ordinal);
                foreach (string t in tokens)
                    df[t] = texts.Count(text => text.IndexOf(t,
                        StringComparison.Ordinal) >= 0);
                matches = matchIndexes
                    .OrderByDescending(i =>
                    {
                        string name = RankName(i);
                        string prompt = RankPrompt(i);
                        double score = 0;
                        foreach (string t in tokens)
                        {
                            double idf = Math.Log(1.0 +
                                Records.Value.Count / (double)Math.Max(1, df[t]));
                            if (string.Equals(name, t,
                                    StringComparison.Ordinal))
                                score += 10 * idf;
                            else if (name.IndexOf(t,
                                    StringComparison.Ordinal) >= 0)
                                score += 3 * idf;
                            if (prompt.IndexOf(t,
                                    StringComparison.Ordinal) >= 0)
                                score += idf;
                        }
                        // Whole-query exact name (e.g. Table.SelectRows)
                        // outranks records merely mentioning the tokens.
                        if (name.Length > 0 && string.Equals(name,
                                string.Join(" ", tokens),
                                StringComparison.Ordinal))
                            score += 10;
                        return score;
                    })
                    .ThenBy(i => (string)Records.Value[i]["id"] ?? "",
                        StringComparer.Ordinal)
                    .Select(i => Records.Value[i])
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
