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

        /// <summary>Function names used by a formula, upper-case, distinct.
        /// Linear scanner, fail-closed: any letter-led token (Latin or
        /// not, underscore/dot defined names included) followed by
        /// optional whitespace and '(' is a call, so MY_SUM( is never
        /// read as SUM(, a localized name is never invisible, and
        /// _xlfn.XLOOKUP( resolves to XLOOKUP. String literals, quoted
        /// sheet names and structured-reference brackets are stripped
        /// first, so SUM( inside a criteria, sheet or column name is
        /// not a call — and an apostrophe inside a column name cannot
        /// hide the calls after it.</summary>
        public static List<string> FunctionsUsed(string formula)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(formula)) return found;
            string code = StripLiterals(formula).ToUpperInvariant();
            int i = 0;
            while (i < code.Length)
            {
                char c = code[i];
                bool digitStart = c >= '0' && c <= '9' && i + 1 < code.Length &&
                    (char.IsLetter(code[i + 1]) || code[i + 1] == '_');
                if (!char.IsLetter(c) && c != '_' && c != '\\' && !digitStart)
                { i++; continue; }
                int start = i;
                while (i < code.Length &&
                       (char.IsLetterOrDigit(code[i]) || code[i] == '_' ||
                        code[i] == '.' || code[i] == '\\' || code[i] == '?'))
                    i++;
                string name = code.Substring(start, i - start);
                int j = i;
                while (j < code.Length && char.IsWhiteSpace(code[j])) j++;
                if (j >= code.Length || code[j] != '(') continue;
                if (name.StartsWith("_XLFN._XLWS.", StringComparison.Ordinal))
                    name = name.Substring("_XLFN._XLWS.".Length);
                else if (name.StartsWith("_XLFN.", StringComparison.Ordinal))
                    name = name.Substring("_XLFN.".Length);
                if (name.Length > 0 && !found.Contains(name)) found.Add(name);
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

        // Excel grid (Microsoft specifications): 1,048,576 rows by
        // 16,384 columns (XFD). Construction helpers validate against
        // it instead of emitting references Excel rejects as #REF!.
        public const int MaxRow = 1048576;
        public const int MaxColumn = 16384;

        /// <summary>Canonical A1 cell reference or throw: Persian/Arabic
        /// digits and lower-case letters normalise, $ anchors are kept,
        /// off-grid rows/columns (row 0, past XFD/1048576) refuse.</summary>
        public static string ValidateCellReference(string cell, string param)
        {
            if (cell == null)
                throw new ArgumentException(
                    "cell reference like $D5 expected, got null", param);
            string text = JalaliCalendar.NormalizeDigits(cell.Trim())
                .ToUpperInvariant();
            var match = Regex.Match(text, @"^(\$?)([A-Z]{1,3})(\$?)([0-9]+)$");
            if (!match.Success)
                throw new ArgumentException(
                    "cell reference like $D5 expected, got \"" + cell + "\"", param);
            int column = ColumnIndexOf(match.Groups[2].Value);
            string rowText = match.Groups[4].Value.TrimStart('0');
            int row;
            if (column > MaxColumn || rowText.Length == 0 ||
                rowText.Length > 7 ||
                !int.TryParse(rowText, out row) || row < 1 || row > MaxRow)
                throw new ArgumentException(
                    "cell reference is outside the Excel grid: \"" + cell + "\"",
                    param);
            return match.Groups[1].Value + match.Groups[2].Value +
                   match.Groups[3].Value + row;
        }

        internal static int ColumnIndexOf(string letters)
        {
            int index = 0;
            foreach (char c in letters) index = index * 26 + (c - 'A' + 1);
            return index;
        }

        internal static string ValidateColumn(string column, string param)
        {
            string text = (column ?? "").Trim().ToUpperInvariant();
            if (!Regex.IsMatch(text, @"^[A-Z]{1,3}$") ||
                ColumnIndexOf(text) > MaxColumn)
                throw new ArgumentException(
                    "column letters like F (at most XFD) expected, got \"" +
                    column + "\"", param);
            return text;
        }

        internal static void ValidateRows(int start, int end, string param)
        {
            if (start < 1 || end < start || end > MaxRow)
                throw new ArgumentException(
                    "data rows " + start + ".." + end +
                    " are outside the Excel grid.", param);
        }

        internal static string ValidateSheetName(string sheet, string param)
        {
            if (string.IsNullOrWhiteSpace(sheet) || sheet != sheet.Trim() ||
                sheet.Length > 31 ||
                string.Equals(sheet, "History", StringComparison.OrdinalIgnoreCase) ||
                sheet.StartsWith("'") || sheet.EndsWith("'"))
                throw new ArgumentException(
                    "sheet name is not one Excel allows: \"" + sheet + "\"", param);
            foreach (char c in sheet)
                if (c < 0x20 || c == 0x7F || c == '[' || c == ']' || c == ':' ||
                    c == '*' || c == '?' || c == '/' || c == '\\')
                    throw new ArgumentException(
                        "sheet name contains a character Excel forbids: " + sheet,
                        param);
            return sheet;
        }

        /// <summary>Auto sequence id: row 5 -> 1, row 6 -> 2, …</summary>
        public static string SequenceId(int headerRow)
        {
            if (headerRow < 0 || headerRow >= MaxRow)
                throw new ArgumentException(
                    "header row is outside the Excel grid.", "headerRow");
            return "=ROW()-" + headerRow;
        }

        /// <summary>
        /// Guarded arithmetic over same-row cells, e.g. balance = fee - paid,
        /// line total = qty * price. Blank until every input is present, so
        /// empty capacity rows show nothing instead of errors or zeroes.
        /// </summary>
        public static string GuardedArithmetic(string body, IList<string> inputCells)
        {
            return GuardedArithmetic(body, inputCells, inputCells);
        }

        /// <summary>
        /// Guarded arithmetic where only <paramref name="requiredCells"/>
        /// must be present: a purely additive/subtractive operand the
        /// caller knows is optional (پرداخت‌شده, تخفیف, وزن سنگ…) may stay
        /// blank and Excel arithmetic reads it as 0. Requiring every
        /// input blanked the whole balance on a full-credit sale (paid
        /// left blank), and SUM/SUMIFS then silently understated
        /// receivables. The caller decides which operands are optional;
        /// multiplicative/division operands, baselines such as a meter
        /// start, and computed cells stay required. A null/empty
        /// required list means every input is required, so an optional
        /// operand can never make empty capacity rows show a value.
        /// </summary>
        public static string GuardedArithmetic(string body, IList<string> inputCells,
            IList<string> requiredCells)
        {
            if (string.IsNullOrWhiteSpace(body))
                throw new ArgumentException(
                    "arithmetic body is required.", "body");
            if (inputCells != null)
                foreach (string cell in inputCells)
                    if (string.IsNullOrWhiteSpace(cell))
                        throw new ArgumentException(
                            "input cells must be cell references.", "inputCells");
            if (requiredCells != null)
                foreach (string cell in requiredCells)
                {
                    if (string.IsNullOrWhiteSpace(cell))
                        throw new ArgumentException(
                            "required cells must be cell references.", "requiredCells");
                    if (inputCells == null || !inputCells.Contains(cell))
                        throw new ArgumentException(
                            "required cells must be among the input cells.",
                            "requiredCells");
                }
            // IFERROR always: division by zero, and overflow of any
            // operator (1e308+1e308 and 1.7e308-(-1.7e308) overflow
            // exactly like a product does) show blank, never
            // #DIV/0!/#NUM! in a finished database.
            string safeBody = "IFERROR(" + body + ",\"\")";
            if (inputCells == null || inputCells.Count == 0) return "=" + safeBody;
            IList<string> required = requiredCells != null && requiredCells.Count > 0
                ? requiredCells : inputCells;
            return "=IF(COUNT(" + string.Join(",", required) + ")<" + required.Count +
                   ",\"\"," + safeBody + ")";
        }

        /// <summary>
        /// A cell's text as an exact MATCH/SUMIFS criteria. Excel treats
        /// * and ? in a text criteria as wildcards even when the criteria
        /// comes from a cell, so a جنس named e.g. "روغن 10*40" would pull
        /// the first "روغن 10…40" row and aggregate other items' stock.
        /// Escaping ~ * ? (in that order) makes the match literal, which
        /// is what the code-side expected-value evaluator assumes.
        /// Only TEXT keys go through SUBSTITUTE: it coerces a numeric key
        /// (item/customer code 123, a date serial) to the text "123", and
        /// MATCH("123", numeric column, 0) is #N/A in Excel because MATCH
        /// is type-sensitive -- every numeric-key lookup silently pulled
        /// blank. Non-text keys pass through with their type intact;
        /// SUMIFS/COUNTIFS accept the same criteria unchanged.
        /// </summary>
        public static string ExactTextCriteria(string cell)
        {
            string cellRef = ValidateCellReference(cell, "cell");
            return "IF(ISTEXT(" + cellRef + ")," + EscapedText(cellRef) +
                   "," + cellRef + ")";
        }

        private static string EscapedText(string cellRef)
        {
            return "SUBSTITUTE(SUBSTITUTE(SUBSTITUTE(" + cellRef +
                   ",\"~\",\"~~\"),\"*\",\"~*\"),\"?\",\"~?\")";
        }

        /// <summary>True-in-Excel condition for a cell key whose MATCH /
        /// *IFS criteria would exceed Excel's 255-char limit. The limit
        /// applies to the ESCAPED criteria string Excel receives, so a
        /// 200-char key of '*' (escaped: 400) must branch exactly like
        /// a 300-char plain key; measuring LEN(key) alone left those
        /// keys on MATCH/SUMIFS, which return #VALUE! / blank.</summary>
        public static string LongTextCriteriaCondition(string cell)
        {
            string cellRef = ValidateCellReference(cell, "cell");
            return "AND(ISTEXT(" + cellRef + "),LEN(" +
                   EscapedText(cellRef) + ")>" + MaxCriteriaChars + ")";
        }

        /// <summary>Compile-time twin for a literal excluded value
        /// ("&lt;&gt;لغو"): true when its escaped criteria exceeds 255,
        /// so no *IFS branch can ever evaluate it.</summary>
        public static bool ExcludedValueTooLong(string value)
        {
            return CriteriaTooLong("<>" + (value ?? ""), true);
        }

        /// <summary>Lookup pull: value from another sheet where match column equals this row's key.
        /// A text key longer than 255 characters makes MATCH return
        /// #VALUE! (Microsoft: the *IF/MATCH criteria engine cannot
        /// match strings over 255 chars), so long keys take an
        /// equality-array MATCH instead: INDEX(--(range=key),0) forces
        /// array evaluation without CSE on Office 2013, "=" is
        /// wildcard-free and case-insensitive like MATCH, and the
        /// first match still wins. Normal keys keep INDEX/MATCH.</summary>
        public static string LookupValue(string keyCell, string targetSheet,
            string matchColumn, string valueColumn, int dataStartRow, int dataEndRow)
        {
            string key = ValidateCellReference(keyCell, "keyCell");
            string valueRange = Range(targetSheet, valueColumn, dataStartRow, dataEndRow);
            string matchRange = Range(targetSheet, matchColumn, dataStartRow, dataEndRow);
            return "=IF(" + key + "=\"\",\"\",IFERROR(IF(" +
                   LongTextCriteriaCondition(key) + ",INDEX(" + valueRange +
                   ",MATCH(1,INDEX(--(" + matchRange + "=" + key + "),0),0)),INDEX(" +
                   valueRange + ",MATCH(" + ExactTextCriteria(key) + "," + matchRange +
                   ",0))),\"\"))";
        }

        /// <summary>Excel's criteria-string limit: COUNTIF/COUNTIFS/
        /// SUMIF/SUMIFS/AVERAGEIFS (and MATCH) return #VALUE! or wrong
        /// results when the criteria string exceeds 255 characters
        /// (Microsoft Support, "How to correct a #VALUE! error in the
        /// COUNTIF/COUNTIFS function": "The string is more than 255
        /// characters"). The escaped form counts: a 200-char metric
        /// criteria of "*" escapes to 400 chars and broke the same way.
        /// Long criteria therefore compile to SUMPRODUCT equality,
        /// which has no 255 limit and treats * ? ~ literally.</summary>
        public const int MaxCriteriaChars = 255;

        /// <summary>A text value as an Excel string literal expression.
        /// A single literal in a formula is itself capped at 255
        /// characters, so long values are chunked (200 raw chars,
        /// never splitting a surrogate pair) and joined with &amp; —
        /// the concatenation Microsoft prescribes, applied to an
        /// equality comparison instead of a criteria argument.</summary>
        public static string TextLiteral(string value)
        {
            value = value ?? "";
            if (value.Length == 0) return "\"\"";
            var parts = new List<string>();
            int i = 0;
            while (i < value.Length)
            {
                int take = Math.Min(200, value.Length - i);
                if (i + take < value.Length &&
                    char.IsHighSurrogate(value[i + take - 1]))
                    take--;
                parts.Add("\"" + value.Substring(i, take)
                    .Replace("\"", "\"\"") + "\"");
                i += take;
            }
            return string.Join("&", parts);
        }

        /// <summary>Distinct (unique) count of the non-blank values in
        /// a column, Office 2013. The textbook
        /// SUMPRODUCT((R&lt;&gt;"")/COUNTIF(R,R&amp;"")) is wrong for
        /// Afghan shop data twice over: COUNTIF treats * ? in a cell
        /// value as wildcards (جنس "روغن 10*40" inflates its own
        /// denominator and the count drops), and a value over 255
        /// chars makes COUNTIF #VALUE!. This form compares with "="
        /// (wildcard-free, case-insensitive, no length limit) through
        /// MMULT: each row's denominator counts the non-blank cells
        /// equal to it — the TRANSPOSE(R)&lt;&gt;"" factor keeps blank
        /// capacity rows out of the denominator, which matters
        /// because a blank cell compares equal to 0 in Excel and
        /// would otherwise dilute a real zero value. Text "123" and
        /// numeric 123 count as two distinct values (type-sensitive,
        /// like MATCH). The comparison matrix is rows^2, so the range
        /// is bounded; larger tables need a helper column.</summary>
        public static string DistinctCount(string sheet, string column,
            int dataStartRow, int dataEndRow)
        {
            string range = Range(sheet, column, dataStartRow, dataEndRow);
            if (dataEndRow - dataStartRow + 1 > 1000)
                throw new ArgumentException(
                    "distinct count range is at most 1000 rows " +
                    "(comparison matrix); use a helper column beyond that.",
                    "dataEndRow");
            // +(range="") in the denominator: a blank capacity row has
            // numerator 0 and MMULT denominator 0 (blank columns are
            // excluded above, text columns do not equal blank), so the
            // bare form was 0/0 = #DIV/0! for the whole count whenever
            // the range held any blank row. Non-blank rows add 0.
            return "=SUMPRODUCT((" + range + "<>\"\")/(MMULT(--((" + range +
                   "=TRANSPOSE(" + range + "))*(TRANSPOSE(" + range +
                   ")<>\"\")),ROW(" + range + ")^0)+(" + range +
                   "=\"\")))";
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
            string range = Range(sheet, column, dataStartRow, dataEndRow);
            if (CriteriaTooLong(criteria, false))
                return "=SUMPRODUCT(--(" + range + "=" + TextLiteral(criteria) + "))";
            return "=COUNTIF(" + range + "," + Quote(criteria) + ")";
        }

        /// <summary>Conditional sum, e.g. total paid where status = پرداخت‌شده.</summary>
        public static string SumIf(string sheet, string criteriaColumn, string sumColumn,
            int dataStartRow, int dataEndRow, string criteria)
        {
            string criteriaRange = Range(sheet, criteriaColumn, dataStartRow, dataEndRow);
            string sumRange = Range(sheet, sumColumn, dataStartRow, dataEndRow);
            if (CriteriaTooLong(criteria, false))
                // Comma form: text in the sum range counts as 0,
                // exactly as SUMIF ignores it.
                return "=SUMPRODUCT(--(" + criteriaRange + "=" +
                       TextLiteral(criteria) + ")," + sumRange + ")";
            return "=SUMIF(" + criteriaRange + "," + Quote(criteria) +
                   "," + sumRange + ")";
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
            RequireCriteria(criteria);
            string sumRange = Range(sheet, sumColumn, dataStartRow, dataEndRow);
            if (AnyCriteriaTooLong(criteria))
                return "=SUMPRODUCT(" + ConditionProduct(sheet, dataStartRow,
                           dataEndRow, criteria) + "," + sumRange + ")";
            return "=SUMIFS(" + sumRange +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria) + ")";
        }

        public static string CountIfs(string sheet,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            RequireCriteria(criteria);
            if (AnyCriteriaTooLong(criteria))
                return "=SUMPRODUCT(" + ConditionProduct(sheet, dataStartRow,
                           dataEndRow, criteria) + ")";
            return "=COUNTIFS(" +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria).TrimStart(',') + ")";
        }

        public static string AverageIfs(string sheet, string averageColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            RequireCriteria(criteria);
            string range = Range(sheet, averageColumn, dataStartRow, dataEndRow);
            // The guard must count numeric cells that meet the criteria,
            // not rows: COUNTIFS(status,"<>لغو") counts the blank capacity
            // rows too, so an emptied table passed the guard and
            // AVERAGEIFS showed #DIV/0! in the finished گزارش. An "="
            // comparison is literal (no wildcards), unlike criteria text.
            // TextLiteral, not a raw quoted value: a criteria full of
            // quotes doubles past the 255-char literal cap in the
            // guard even when the criteria itself is short enough.
            string guard = "SUMPRODUCT(ISNUMBER(" + range + ")*" +
                ConditionFactors(sheet, dataStartRow, dataEndRow, criteria) + ")";
            if (AnyCriteriaTooLong(criteria))
                return "=IF(" + guard + "=0,\"\",SUMPRODUCT(" +
                       ConditionProduct(sheet, dataStartRow, dataEndRow, criteria) +
                       "," + range + ")/" + guard + ")";
            return "=IF(" + guard + "=0,\"\",AVERAGEIFS(" + range +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria) + "))";
        }

        /// <summary>SUMIFS on the same sheet (design-contract totals row):
        /// same accounting criteria as SumIfs, without a sheet prefix.</summary>
        public static string SumIfsLocal(string sumColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            RequireCriteria(criteria);
            string sumRange = LocalRange(sumColumn, dataStartRow, dataEndRow);
            if (AnyCriteriaTooLong(criteria))
                return "=SUMPRODUCT(" + ConditionProduct(null, dataStartRow,
                           dataEndRow, criteria) + "," + sumRange + ")";
            return "=SUMIFS(" + sumRange +
                   CriteriaArgs(null, dataStartRow, dataEndRow, criteria) + ")";
        }

        public static string LocalRange(string column, int dataStartRow, int dataEndRow)
        {
            string col = ValidateColumn(column, "column");
            ValidateRows(dataStartRow, dataEndRow, "dataStartRow");
            return "$" + col + "$" + dataStartRow + ":$" + col + "$" + dataEndRow;
        }

        private static void RequireCriteria(
            IList<KeyValuePair<string, string>> criteria)
        {
            // =SUMIFS(range) / =COUNTIFS() are not valid Excel: the
            // *IFS family needs at least one criteria pair.
            if (criteria == null || criteria.Count == 0)
                throw new ArgumentException(
                    "at least one criteria pair is required.", "criteria");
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

        // The criteria string Excel would receive (prefix + escaped
        // literal); its length is what the 255 limit applies to.
        private static string EscapedCriteria(string criteria, bool exclusionAware)
        {
            criteria = criteria ?? "";
            string prefix = "";
            if (exclusionAware && criteria.StartsWith("<>"))
            { prefix = "<>"; criteria = criteria.Substring(2); }
            string literal = criteria
                .Replace("~", "~~").Replace("*", "~*").Replace("?", "~?");
            if (prefix.Length == 0 && literal.Length > 0 &&
                (literal[0] == '>' || literal[0] == '<' || literal[0] == '='))
                prefix = "=";
            return prefix + literal;
        }

        private static bool CriteriaTooLong(string criteria, bool exclusionAware)
        {
            return EscapedCriteria(criteria, exclusionAware).Length >
                   MaxCriteriaChars;
        }

        private static bool AnyCriteriaTooLong(
            IList<KeyValuePair<string, string>> criteria)
        {
            if (criteria != null)
                foreach (var pair in criteria)
                    if (CriteriaTooLong(pair.Value, true)) return true;
            return false;
        }

        // "(range=\"value\")*(range2<>\"لغو\")" — equality factors
        // for the SUMPRODUCT long-criteria forms. "<>x" excludes,
        // "<>" alone is non-blank, anything else is a literal match
        // (a leading > < = needs no "=" prefix under "=" comparison).
        private static string ConditionFactors(string sheet, int start, int end,
            IList<KeyValuePair<string, string>> criteria)
        {
            var factors = new List<string>();
            if (criteria != null)
                foreach (var pair in criteria)
                {
                    string value = pair.Value ?? "";
                    bool exclude = value.StartsWith("<>");
                    if (exclude) value = value.Substring(2);
                    factors.Add("(" + (sheet == null
                            ? LocalRange(pair.Key, start, end)
                            : Range(sheet, pair.Key, start, end)) +
                        (exclude ? "<>" : "=") + TextLiteral(value) + ")");
                }
            return string.Join("*", factors);
        }

        private static string ConditionProduct(string sheet, int start, int end,
            IList<KeyValuePair<string, string>> criteria)
        {
            string factors = ConditionFactors(sheet, start, end, criteria);
            // A lone boolean array is not coerced by SUMPRODUCT;
            // multiplied factors coerce each other.
            return criteria != null && criteria.Count == 1
                ? "--" + factors : factors;
        }

        private static string QuoteCriteria(string criteria)
        {
            // A literal choice starting with > < = would be parsed by
            // Excel as a comparison operator, not text; EscapedCriteria
            // adds the "=" prefix that forces exact-match.
            return "\"" + EscapedCriteria(criteria, true)
                .Replace("\"", "\"\"") + "\"";
        }

        public static string Range(string sheet, string column, int dataStartRow, int dataEndRow)
        {
            return DatabaseCompiler.SheetRef(ValidateSheetName(sheet, "sheet")) +
                   "!" + LocalRange(column, dataStartRow, dataEndRow);
        }

        // Removes "..." string literals, '...' sheet names (doubled
        // quote escapes) and [...] structured-reference brackets
        // (nested; ' escapes the next character inside) so SUM(
        // inside a criteria/sheet/column name is not read as a call
        // and an apostrophe in a column name hides nothing after it.
        private static string StripLiterals(string formula)
        {
            var chars = formula.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '[')
                {
                    int depth = 0;
                    for (; i < chars.Length; i++)
                    {
                        char c = chars[i];
                        chars[i] = ' ';
                        if (c == '\'' && depth > 0 && i + 1 < chars.Length)
                        { chars[++i] = ' '; continue; }
                        if (c == '[') depth++;
                        else if (c == ']' && --depth == 0) break;
                    }
                    continue;
                }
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
            // containing * ? ~ must be escaped or it matches other rows,
            // and a label starting with < > = (">30 days", "<>") would
            // be read as a comparison operator; the "=" prefix forces
            // an exact literal match including that first character.
            return "\"" + EscapedCriteria(criteria, false)
                .Replace("\"", "\"\"") + "\"";
        }
    }
}
