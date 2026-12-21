using System;
using System.Text;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Pure bounds/formatting policy for the read-only search_document tool
    /// (salvaged from audit/feature/office-search-retrieval, where the search
    /// lived in decorator adapters; on main each host adapter implements
    /// IDocumentSearchProvider itself and shares only this policy).
    ///
    /// The caps are a security/token boundary, not a suggestion: the query is
    /// a short literal term, at most 20 locations come back (8 by default),
    /// and the whole result stays inside 6,000 characters before the
    /// executor fences it as untrusted document data. No Office/COM types
    /// here, so the policy is unit-tested on any OS.
    /// </summary>
    public static class DocumentSearchPolicy
    {
        public const int QueryMaxChars = 200;
        public const int ResultMaxCount = 20;
        public const int ResultDefaultCount = 8;
        public const int OutputMaxChars = 6000;

        /// <summary>Trimmed literal query; null becomes empty.</summary>
        public static string NormalizeQuery(string query)
        {
            return (query ?? string.Empty).Trim();
        }

        /// <summary>Model-visible rejection reason, or null when searchable.</summary>
        public static string QueryError(string query)
        {
            string normalized = NormalizeQuery(query);
            if (normalized.Length == 0)
                return "search_document requires a non-empty query.";
            if (normalized.Length > QueryMaxChars)
                return "search_document query is too long (maximum " +
                       QueryMaxChars + " characters).";
            return null;
        }

        /// <summary>Requested result count clamped to 1..20; a missing or
        /// non-positive request keeps the default page of 8.</summary>
        public static int ClampResults(int requested)
        {
            if (requested <= 0) return ResultDefaultCount;
            return Math.Min(ResultMaxCount, requested);
        }

        /// <summary>Output cap: never above 6,000, and never above what the
        /// executor asked for or the host's configured context budget.</summary>
        public static int ClampOutputChars(int requested, int hostMaxChars)
        {
            int cap = OutputMaxChars;
            if (requested > 0) cap = Math.Min(cap, requested);
            if (hostMaxChars > 0) cap = Math.Min(cap, hostMaxChars);
            return Math.Max(1, cap);
        }

        /// <summary>
        /// Excel Range.Find treats * and ? as wildcards and ~ as the escape
        /// character. The model query is a literal term, so escape all three
        /// (tilde first, or the escapes themselves would be re-escaped).
        /// </summary>
        public static string EscapeExcelFindText(string query)
        {
            return (query ?? string.Empty)
                .Replace("~", "~~")
                .Replace("*", "~*")
                .Replace("?", "~?");
        }

        /// <summary>Single-line, length-capped rendering of a document
        /// snippet/label: control whitespace becomes spaces so one result
        /// can never forge extra result lines.</summary>
        public static string NormalizeInline(string value, int maxChars)
        {
            string text = (value ?? string.Empty)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Replace('\t', ' ')
                .Replace('\a', ' ')
                .Replace('\v', ' ')
                .Replace('\f', ' ')
                .Trim();
            if (maxChars > 0 && text.Length > maxChars)
                text = text.Substring(0, maxChars);
            return text;
        }

        /// <summary>Result header naming the searched container kind and the
        /// literal query (itself normalized, so it cannot break the line).</summary>
        public static string Header(string containerKind, string query)
        {
            return containerKind + " search: \"" +
                   NormalizeInline(query, QueryMaxChars) + "\"";
        }

        /// <summary>Append one result line without ever exceeding the cap;
        /// a line that only partly fits is truncated, not dropped whole,
        /// so the caller still counts the location it found.</summary>
        public static void AppendBoundedLine(StringBuilder output, string line, int charCap)
        {
            if (output == null || output.Length >= charCap) return;
            int remaining = charCap - output.Length;
            string text = (line ?? string.Empty) + Environment.NewLine;
            if (text.Length > remaining) text = text.Substring(0, remaining);
            output.Append(text);
        }

        /// <summary>
        /// Close a search result: honest no-match / limit-reached footer,
        /// then a hard truncation to the cap. Search returns locations and
        /// snippets only; it is never proof the whole file was inspected.
        /// </summary>
        public static string Finish(StringBuilder output, int count, int resultCap, int charCap)
        {
            if (output == null) return string.Empty;
            if (count == 0)
                AppendBoundedLine(output, "No matches found.", charCap);
            else if (count >= resultCap)
                AppendBoundedLine(output,
                    "…[result limit reached: " + resultCap +
                    "; more matches may exist]", charCap);
            string text = output.ToString();
            return text.Length <= charCap ? text : text.Substring(0, charCap);
        }
    }
}
