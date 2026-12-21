using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OMNIX.Core.Diagnostics;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Structured formula knowledge: every Excel formula OMNIX generates comes
    /// from this catalog, parameterized by field definitions — never from
    /// model-invented strings. Each entry is golden-tested.
    /// Compatibility: INDEX/MATCH instead of XLOOKUP so older Office works.
    /// </summary>
    public static class FormulaCatalog
    {
        /// <summary>Oldest Office this catalog targets (2013). Every generated
        /// formula uses only functions available there; see OfficeCompatibility.
        /// Formulas are canonical en-US with comma separators because they are
        /// written through COM Range.Formula, which is locale-independent —
        /// Excel displays them localized. Never write FormulaLocal.</summary>
        public const int MinOfficeMajor = OfficeCompatibility.MinimumSupportedMajor;

        // Name/space bounded: unbounded, a long uppercase token with no
        // '(' retries at every offset and rescans to the token end each
        // time (quadratic). Real Excel names (incl. _xlfn. prefixes)
        // are far under 64 chars; an over-long name still fails closed
        // as unknown in IsCompatibleWith.
        private static readonly Regex FunctionName =
            new Regex(@"([A-Z][A-Z0-9\.]{0,63})\s{0,4}\(", RegexOptions.Compiled);

        /// <summary>Function names used by a formula, upper-case, distinct.</summary>
        public static List<string> FunctionsUsed(string formula)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(formula)) return found;
            foreach (Match match in FunctionName.Matches(
                         StripLiterals(formula).ToUpperInvariant()))
            {
                string name = match.Groups[1].Value;
                if (!found.Contains(name)) found.Add(name);
            }
            return found;
        }

        /// <summary>True when every function in the formula exists in that Office
        /// version. Unknown functions fail closed.</summary>
        public static bool IsCompatibleWith(string formula, int officeMajor)
        {
            foreach (string name in FunctionsUsed(formula))
                if (!OfficeCompatibility.FunctionAvailable(name, officeMajor)) return false;
            return true;
        }

        /// <summary>Auto sequence id: row 5 -> 1, row 6 -> 2, …</summary>
        public static string SequenceId(int headerRow)
        {
            return "=ROW()-" + headerRow;
        }

        /// <summary>
        /// Guarded arithmetic over same-row cells, e.g. balance = fee - paid,
        /// line total = qty * price. Blank until every input is present, so
        /// empty capacity rows show nothing instead of errors or zeroes.
        /// </summary>
        public static string GuardedArithmetic(string body, IList<string> inputCells)
        {
            // Division and multiplication get an IFERROR guard so a zero
            // denominator shows blank (never #DIV/0!) and an overflowing
            // product (chained qty*price*… past Excel's ~1e308) shows
            // blank instead of #NUM! in a finished database. Plain
            // addition/subtraction of bounded inputs cannot overflow.
            string safeBody = body != null &&
                              (body.Contains("/") || body.Contains("*"))
                ? "IFERROR(" + body + ",\"\")" : body;
            if (inputCells == null || inputCells.Count == 0) return "=" + safeBody;
            return "=IF(COUNT(" + string.Join(",", inputCells) + ")<" + inputCells.Count +
                   ",\"\"," + safeBody + ")";
        }

        /// <summary>
        /// A cell's text as an exact MATCH/SUMIFS criteria. Excel treats
        /// * and ? in a text criteria as wildcards even when the criteria
        /// comes from a cell, so a جنس named e.g. "روغن 10*40" would pull
        /// the first "روغن 10…40" row and aggregate other items' stock.
        /// Escaping ~ * ? (in that order) makes the match literal, which
        /// is what the code-side expected-value evaluator assumes.
        /// </summary>
        public static string ExactTextCriteria(string cell)
        {
            return "SUBSTITUTE(SUBSTITUTE(SUBSTITUTE(" + cell +
                   ",\"~\",\"~~\"),\"*\",\"~*\"),\"?\",\"~?\")";
        }

        /// <summary>Lookup pull: value from another sheet where match column equals this row's key.</summary>
        public static string LookupValue(string keyCell, string targetSheet,
            string matchColumn, string valueColumn, int dataStartRow, int dataEndRow)
        {
            string sheet = DatabaseCompiler.SheetRef(targetSheet);
            return "=IF(" + keyCell + "=\"\",\"\",IFERROR(INDEX(" + sheet + "!$" + valueColumn + "$" +
                   dataStartRow + ":$" + valueColumn + "$" + dataEndRow + ",MATCH(" +
                   ExactTextCriteria(keyCell) + "," +
                   sheet + "!$" + matchColumn + "$" + dataStartRow + ":$" + matchColumn + "$" +
                   dataEndRow + ",0)),\"\"))";
        }

        public static string Sum(string sheet, string column, int dataStartRow, int dataEndRow)
        {
            return "=SUM(" + Range(sheet, column, dataStartRow, dataEndRow) + ")";
        }

        /// <summary>Guarded average: blank on an empty range, never #DIV/0!
        /// in a finished database (same shape as FormulaCatalogue.AverageGuarded).</summary>
        public static string Average(string sheet, string column, int dataStartRow, int dataEndRow)
        {
            string range = Range(sheet, column, dataStartRow, dataEndRow);
            return "=IF(COUNT(" + range + ")=0,\"\",AVERAGE(" + range + "))";
        }

        public static string Count(string sheet, string column, int dataStartRow, int dataEndRow)
        {
            return "=COUNTA(" + Range(sheet, column, dataStartRow, dataEndRow) + ")";
        }

        /// <summary>Conditional count, e.g. حاضر count in attendance. Criteria is a quoted literal from code/templates.</summary>
        public static string CountIf(string sheet, string column, int dataStartRow, int dataEndRow, string criteria)
        {
            return "=COUNTIF(" + Range(sheet, column, dataStartRow, dataEndRow) + "," + Quote(criteria) + ")";
        }

        /// <summary>Conditional sum, e.g. total paid where status = پرداخت‌شده.</summary>
        public static string SumIf(string sheet, string criteriaColumn, string sumColumn,
            int dataStartRow, int dataEndRow, string criteria)
        {
            return "=SUMIF(" + Range(sheet, criteriaColumn, dataStartRow, dataEndRow) + "," + Quote(criteria) +
                   "," + Range(sheet, sumColumn, dataStartRow, dataEndRow) + ")";
        }

        /// <summary>
        /// SUMIFS over criteria (column -> literal, "<>لغو" excludes).
        /// Derived stock and accounting totals share this: cancelled rows
        /// and other currencies never enter a sum. Excel 2007+.
        /// </summary>
        public static string SumIfs(string sheet, string sumColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            return "=SUMIFS(" + Range(sheet, sumColumn, dataStartRow, dataEndRow) +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria) + ")";
        }

        public static string CountIfs(string sheet,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            return "=COUNTIFS(" +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria).TrimStart(',') + ")";
        }

        public static string AverageIfs(string sheet, string averageColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            string range = Range(sheet, averageColumn, dataStartRow, dataEndRow);
            // The guard must count numeric cells that meet the criteria,
            // not rows: COUNTIFS(status,"<>لغو") counts the blank capacity
            // rows too, so an emptied table passed the guard and
            // AVERAGEIFS showed #DIV/0! in the finished گزارش. An "="
            // comparison is literal (no wildcards), unlike criteria text.
            var guard = new System.Text.StringBuilder("SUMPRODUCT(ISNUMBER(" + range + ")");
            if (criteria != null)
                foreach (var pair in criteria)
                {
                    string value = pair.Value ?? "";
                    bool exclude = value.StartsWith("<>");
                    if (exclude) value = value.Substring(2);
                    guard.Append("*(").Append(Range(sheet, pair.Key, dataStartRow, dataEndRow))
                         .Append(exclude ? "<>" : "=")
                         .Append("\"").Append(value.Replace("\"", "\"\"")).Append("\")");
                }
            guard.Append(')');
            return "=IF(" + guard + "=0,\"\",AVERAGEIFS(" + range +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria) + "))";
        }

        /// <summary>SUMIFS on the same sheet (design-contract totals row):
        /// same accounting criteria as SumIfs, without a sheet prefix.</summary>
        public static string SumIfsLocal(string sumColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            return "=SUMIFS(" + LocalRange(sumColumn, dataStartRow, dataEndRow) +
                   CriteriaArgs(null, dataStartRow, dataEndRow, criteria) + ")";
        }

        public static string LocalRange(string column, int dataStartRow, int dataEndRow)
        {
            return "$" + column + "$" + dataStartRow + ":$" + column + "$" + dataEndRow;
        }

        private static string CriteriaArgs(string sheet, int start, int end,
            IList<KeyValuePair<string, string>> criteria)
        {
            var sb = new System.Text.StringBuilder();
            if (criteria != null)
                foreach (var pair in criteria)
                    sb.Append(',').Append(sheet == null
                            ? LocalRange(pair.Key, start, end)
                            : Range(sheet, pair.Key, start, end))
                      .Append(',').Append(QuoteCriteria(pair.Value));
            return sb.ToString();
        }

        private static string QuoteCriteria(string criteria)
        {
            criteria = criteria ?? "";
            string prefix = "";
            if (criteria.StartsWith("<>")) { prefix = "<>"; criteria = criteria.Substring(2); }
            string literal = criteria
                .Replace("~", "~~").Replace("*", "~*").Replace("?", "~?");
            return "\"" + prefix + literal.Replace("\"", "\"\"") + "\"";
        }

        public static string Range(string sheet, string column, int dataStartRow, int dataEndRow)
        {
            return DatabaseCompiler.SheetRef(sheet) + "!$" + column + "$" + dataStartRow +
                   ":$" + column + "$" + dataEndRow;
        }

        // Removes "..." string literals and '...' sheet names (with doubled
        // quote escapes) so SUM( inside a criteria/sheet name is not read
        // as a function call.
        private static string StripLiterals(string formula)
        {
            var chars = formula.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] != '"' && chars[i] != '\'') continue;
                char quote = chars[i];
                chars[i] = ' ';
                for (i++; i < chars.Length; i++)
                {
                    if (chars[i] == quote)
                    {
                        chars[i] = ' ';
                        if (i + 1 < chars.Length && chars[i + 1] == quote)
                        { chars[i + 1] = ' '; i++; continue; }
                        break;
                    }
                    chars[i] = ' ';
                }
            }
            return new string(chars);
        }

        private static string Quote(string criteria)
        {
            // COUNTIF/SUMIF criteria are patterns: a literal choice value
            // containing * ? ~ must be escaped or it matches other rows.
            string literal = (criteria ?? "")
                .Replace("~", "~~").Replace("*", "~*").Replace("?", "~?");
            return "\"" + literal.Replace("\"", "\"\"") + "\"";
        }
    }
}
