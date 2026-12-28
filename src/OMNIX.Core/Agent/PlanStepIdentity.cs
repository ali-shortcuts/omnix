using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Canonical identity for a pending plan step versus the write that
    /// claims to execute it. Compiled stages are authored as JTokens in
    /// code (doubles, null design fields, Persian labels), registered in
    /// the plan, then serialized to JSON and parsed back for execution.
    /// Exact JToken.DeepEquals across that round-trip is brittle: 18.0
    /// vs 18, a null field vs an omitted field, property order, sheet
    /// quoting, $A$1 vs A1 and Arabic/Persian letter variants all made
    /// the first compiled stage (db-lists) reject itself with
    /// "Write differs from the next pending plan step" and 0 writes.
    /// Identity is therefore canonical: same tool, same arguments after
    /// the normalizations below. Array order and string content still
    /// matter; a genuinely different write still differs.
    /// </summary>
    public static class PlanStepIdentity
    {
        public static bool Matches(string planTool, JToken planArgs,
            string callTool, JToken callArgs)
        {
            if (!string.Equals(NormalizeTool(planTool), NormalizeTool(callTool),
                    StringComparison.Ordinal))
                return false;
            return string.Equals(Canonical(planArgs), Canonical(callArgs),
                StringComparison.Ordinal);
        }

        public static string Canonical(JToken token)
        {
            var sb = new StringBuilder();
            Write(sb, token, null);
            return sb.ToString();
        }

        /// <summary>Redacted mismatch detail for the bug monitor: first
        /// differing path and token kinds plus canonical hashes. Never
        /// raw argument values (sheet names, labels, cell content).</summary>
        public static string DifferenceDetail(string planTool, JToken planArgs,
            string callTool, JToken callArgs)
        {
            string expectedHash = Hash(Canonical(planArgs));
            string actualHash = Hash(Canonical(callArgs));
            if (!string.Equals(NormalizeTool(planTool), NormalizeTool(callTool),
                    StringComparison.Ordinal))
                return "reason=tool;expectedTool=" + NormalizeTool(planTool) +
                    ";actualTool=" + NormalizeTool(callTool) +
                    ";expectedHash=" + expectedHash +
                    ";actualHash=" + actualHash;
            string path = FirstDifference(planArgs, callArgs, "args", null);
            return "reason=args;path=" + (path ?? "args") +
                ";expectedHash=" + expectedHash +
                ";actualHash=" + actualHash;
        }

        private static string Hash(string canonical)
        {
            using (var sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(canonical ?? ""));
                var sb = new StringBuilder();
                for (int i = 0; i < 6; i++)
                    sb.Append(bytes[i].ToString("x2",
                        CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string FirstDifference(JToken expected, JToken actual,
            string path, string key)
        {
            string e = Canonical(expected), a = Canonical(actual);
            if (string.Equals(e, a, StringComparison.Ordinal)) return null;
            var eo = expected as JObject; var ao = actual as JObject;
            if (eo != null && ao != null)
            {
                var names = eo.Properties().Select(p => p.Name)
                    .Union(ao.Properties().Select(p => p.Name),
                        StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
                foreach (string name in names)
                {
                    var ev = eo.GetValue(name,
                        StringComparison.OrdinalIgnoreCase);
                    var av = ao.GetValue(name,
                        StringComparison.OrdinalIgnoreCase);
                    if (ev == null || ev.Type == JTokenType.Null) ev = null;
                    if (av == null || av.Type == JTokenType.Null) av = null;
                    string child = FirstDifference(ev, av,
                        path + "." + name.ToLowerInvariant(), name);
                    if (child != null) return child;
                }
                return path + ":object";
            }
            var ea = expected as JArray; var aa = actual as JArray;
            if (ea != null && aa != null)
            {
                int n = Math.Min(ea.Count, aa.Count);
                for (int i = 0; i < n; i++)
                {
                    string child = FirstDifference(ea[i], aa[i],
                        path + "[" + i + "]", key);
                    if (child != null) return child;
                }
                return path + ":length" + ea.Count + "v" + aa.Count;
            }
            return path + ":" + Kind(expected) + "v" + Kind(actual);
        }

        private static string Kind(JToken token)
        {
            return token == null ? "null" :
                token.Type.ToString().ToLowerInvariant();
        }

        private static string NormalizeTool(string tool)
        {
            return (tool ?? "").Trim().ToLowerInvariant();
        }

        private static void Write(StringBuilder sb, JToken token, string key)
        {
            if (token == null || token.Type == JTokenType.Null ||
                token.Type == JTokenType.Undefined)
            {
                sb.Append("null");
                return;
            }
            var obj = token as JObject;
            if (obj != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (var prop in obj.Properties()
                    .Where(p => p.Value != null &&
                                p.Value.Type != JTokenType.Null &&
                                p.Value.Type != JTokenType.Undefined)
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    string k=prop.Name.ToLowerInvariant(); sb.Append("k:").Append(k.Length).Append(':').Append(k).Append(':');
                    Write(sb, prop.Value, prop.Name);
                }
                sb.Append('}');
                return;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                sb.Append('[');
                for (int i = 0; i < arr.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(sb, arr[i], key);
                }
                sb.Append(']');
                return;
            }
            var value = token as JValue;
            if (value == null)
            {
                sb.Append(token.ToString(Newtonsoft.Json.Formatting.None));
                return;
            }
            switch (value.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float:
                    sb.Append("n:").Append(NormalizeNumber(value));
                    break;
                case JTokenType.Boolean:
                    sb.Append((bool)value ? "b:true" : "b:false");
                    break;
                case JTokenType.String:
                    string sv=NormalizeString((string)value, key); sb.Append("s:").Append(sv.Length).Append(':').Append(sv);
                    break;
                default:
                    sb.Append(value.Type).Append(':')
                      .Append(Convert.ToString(value.Value,
                          CultureInfo.InvariantCulture));
                    break;
            }
        }

        private static string NormalizeNumber(JValue value)
        {
            try
            {
                decimal d = Convert.ToDecimal(value.Value,
                    CultureInfo.InvariantCulture);
                // A nonzero float below decimal's smallest scale
                // (1e-29) converts to 0m; it must not identity-match
                // an actual 0 argument.
                if (d == 0m && value.Type == JTokenType.Float)
                {
                    double f = Convert.ToDouble(value.Value,
                        CultureInfo.InvariantCulture);
                    if (f != 0.0)
                        return f.ToString("R",
                            CultureInfo.InvariantCulture);
                }
                // 18, 18.0 and 18.00 are the same argument.
                return d.ToString("0.############################",
                    CultureInfo.InvariantCulture);
            }
            catch
            {
                // Integers beyond decimal range (BigInteger in JSON)
                // keep their exact digits: routing them through
                // double made distinct huge integers identity-match.
                if (value.Type == JTokenType.Integer)
                    return Convert.ToString(value.Value,
                        CultureInfo.InvariantCulture);
                double d = Convert.ToDouble(value.Value,
                    CultureInfo.InvariantCulture);
                return d.ToString("R", CultureInfo.InvariantCulture);
            }
        }

        private static string NormalizeString(string text, string key)
        {
            if (text == null) return "";
            string s = text.Normalize(NormalizationForm.FormC).Trim();
            // Arabic-script letter variants a model or keyboard may emit
            // for the same Persian label/sheet name.
            s = s.Replace('\u064A', '\u06CC')   // ي -> ی
                 .Replace('\u0643', '\u06A9')   // ك -> ک
                 .Replace('\u0629', '\u0647')   // ة -> ه
                 .Replace('\u0640', '\0');      // tatweel dropped below
            s = s.Replace("\0", "");
            s = Regex.Replace(s, @"\s+", " ");
            string k = (key ?? "").ToLowerInvariant();
            if (k == "sheet" || k == "sheetname" || k == "worksheet" ||
                k == "targetsheet")
            {
                // 'فهرست‌ها' vs فهرست‌ها sheet quoting.
                if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
                    s = s.Substring(1, s.Length - 2).Replace("''", "'");
                return s;
            }
            // Range canonicalization ($A$1 vs a1) applies only to
            // address-bearing keys. Applying it to every range-shaped
            // string made genuinely different cell content identity-
            // match: a planned value/title "A1" accepted a write of
            // "$a$1" (and vice versa) as the same step.
            if (k == "address" || k == "range" || k == "cell" ||
                k == "target" || k == "revealaddress" ||
                k == "source" || k == "destination" ||
                k == "destinationaddress" || k == "printarea" ||
                k == "selection" || k == "anchor" ||
                k == "activecell" || k == "freezeaddress")
            {
                return s.Replace("$", "").Replace(" ", "")
                        .ToUpperInvariant();
            }
            if (k == "language" || k == "lang")
                return s.ToLowerInvariant();
            return s;
        }
    }
}
