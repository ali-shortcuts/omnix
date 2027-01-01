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
                // '|' too: formula safety reads 'a|b'!A1 as DDE
                // (see DatabaseSpecParser.IsValidSheetName).
                if (c < 0x20 || c == 0x7F || c == '[' || c == ']' || c == ':' ||
                    c == '*' || c == '?' || c == '/' || c == '\\' || c == '|')
                    throw new ArgumentException(
                        "sheet name contains a character Excel forbids: " + sheet,
                        param);
            if (DatabaseSpecParser.HasUnsafeText(sheet))
                throw new ArgumentException(
                    "sheet name contains bidi-override or unpaired-surrogate characters: " + sheet,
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
        /// keys on MATCH/SUMIFS, which return #VALUE! / blank.
        /// prefixChars: characters the caller prepends to the escaped
        /// key inside the criteria string (SUMIFS exact-match "=",
        /// db0607) — they count toward the 255 cap, so a 255-char
        /// escaped key must already branch when prefixed.</summary>
        public static string LongTextCriteriaCondition(string cell,
            int prefixChars = 0)
        {
            string cellRef = ValidateCellReference(cell, "cell");
            return "AND(ISTEXT(" + cellRef + "),LEN(" +
                   EscapedText(cellRef) + ")>" +
                   (MaxCriteriaChars - prefixChars) + ")";
        }
        /// <summary>Compile-time twin for a literal excluded value
        /// ("&lt;&gt;لغو"): true when its escaped criteria exceeds 255,
        /// so no *IFS branch can ever evaluate it.</summary>
        public static bool ExcludedValueTooLong(string value)
        {
            return CriteriaTooLong(Exclude(value), true);
        }

        /// <summary>ExactTextCriteria for SUMIFS/COUNTIFS, where a text
        /// key starting with &gt; &lt; = is parsed as a comparison
        /// operator, not a literal (item "&gt;30" summed every movement
        /// whose name compared greater). The "=" prefix forces exact
        /// match, as Quote/QuoteCriteria already do for literal
        /// criteria. MATCH must NOT use this: lookup "=برنج" never
        /// matches the cell برنج. The "=" counts toward Excel's
        /// 255-char criteria cap (see LongTextCriteriaCondition
        /// prefixChars).</summary>
        public static string ExactSumIfsCriteria(string cell)
        {
            string cellRef = ValidateCellReference(cell, "cell");
            return "IF(ISTEXT(" + cellRef + "),\"=\"&" +
                   EscapedText(cellRef) + "," + cellRef + ")";
        }

        /// <summary>OR-condition: this key cell must use the exact
        /// SUMPRODUCT twin instead of *IF(S) criteria. Criteria are
        /// type-loose both ways — numeric/date/bool key 123/TRUE also
        /// matches text "123"/"TRUE" rows, and numeric-looking text
        /// "=001" matches 1 — while "=" comparison (and the code
        /// mirror) is type-sensitive. The escaped criteria ("=" +
        /// ~-escapes) must also fit Excel's 255-char limit: LEN>240
        /// alone missed a 200-char asterisk key escaping to 401
        /// chars, whose SUMIFS #VALUE! was swallowed blank.</summary>
        public static string ExactTwinCondition(string cell)
        {
            string c = ValidateCellReference(cell, "cell");
            string escapedLength =
                "LEN(" + c + ")" +
                "+(LEN(" + c + ")-LEN(SUBSTITUTE(" + c + ",\"~\",\"\")))" +
                "+(LEN(" + c + ")-LEN(SUBSTITUTE(" + c + ",\"*\",\"\")))" +
                "+(LEN(" + c + ")-LEN(SUBSTITUTE(" + c + ",\"?\",\"\")))+1";
            // Operator-leading text (">5"): "="&cell criteria reads
            // "=>5", a >= comparison, not literal text. Padded
            // "TRUE " likewise parses as the boolean in criteria.
            return "LEN(" + c + ")>240," + escapedLength + ">255," +
                   "ISNUMBER(" + c + "),ISLOGICAL(" + c + ")," +
                   "IFERROR(ISNUMBER(VALUE(" + c + ")),FALSE)," +
                   "AND(ISTEXT(" + c + "),OR(LEFT(" + c +
                   ",1)=\">\",LEFT(" + c + ",1)=\"<\",LEFT(" + c +
                   ",1)=\"=\"))," +
                   "AND(ISTEXT(" + c + "),OR(TRIM(UPPER(" + c +
                   "))=\"TRUE\",TRIM(UPPER(" + c + "))=\"FALSE\"))," +
                   // Error-shaped key text ("#N/A"): "="&cell
                   // criteria parse as the error value and
                   // match error cells, never the text rows.
                   "AND(ISTEXT(" + c + "),OR(TRIM(UPPER(" + c + "))=\"#N/A\",TRIM(UPPER(" + c + "))=\"#VALUE!\",TRIM(UPPER(" + c + "))=\"#DIV/0!\",TRIM(UPPER(" + c + "))=\"#REF!\",TRIM(UPPER(" + c + "))=\"#NAME?\",TRIM(UPPER(" + c + "))=\"#NUM!\",TRIM(UPPER(" + c + "))=\"#NULL!\",TRIM(UPPER(" + c + "))=\"#GETTING_DATA\",TRIM(UPPER(" + c + "))=\"#SPILL!\",TRIM(UPPER(" + c + "))=\"#CALC!\",TRIM(UPPER(" + c + "))=\"#FIELD!\",TRIM(UPPER(" + c + "))=\"#BLOCKED!\",TRIM(UPPER(" + c + "))=\"#CONNECT!\",TRIM(UPPER(" + c + "))=\"#UNKNOWN!\"))";
        }

        /// <summary>INDEX of an empty matched value cell displays 0,
        /// not blank (a price/stock pull showed 0 for "not entered
        /// yet", and totals/averages then counted a real zero).
        /// INDEX returns a reference, so INDEX(...)="" is true exactly
        /// when the matched cell is empty; wrap it so empty pulls
        /// blank. LET would avoid the repeated MATCH but is not in
        /// old Excel, so the expression repeats.</summary>
        private static string BlankIfEmpty(string indexExpression)
        {
            return "IF(" + indexExpression + "=\"\",\"\"," +
                   indexExpression + ")";
        }


        /// <summary>Excel expression mapping Dari (۰-۹), Arabic-Indic
        /// (٠-٩) and fullwidth (０-９) digits to ASCII, so text
        /// equality sees the canonical stored form (Jalali dates
        /// typed in Persian digits match ASCII catalogue rows).</summary>
        public static string CanonicalDigitsExpr(string rangeExpr)
        {
            string expr = rangeExpr;
            string[] alphabets =
            {
                "۰۱۲۳۴۵۶۷۸۹", "٠١٢٣٤٥٦٧٨٩", "０１２３４５６７８９"
            };
            foreach (string alphabet in alphabets)
                for (int d = 0; d < 10; d++)
                    expr = "SUBSTITUTE(" + expr + ",\"" +
                           alphabet[d] + "\",\"" + d + "\")";
            return expr;
        }

        private static string DimEquals(string range, string key,
            bool canonicalDigits)
        {
            // Blank equals 0/FALSE in Excel comparison: a lookup
            // for key 0 pulled the first blank-key catalogue row.
            // The non-blank factor excludes capacity blanks.
            return canonicalDigits
                ? "((" + range + "<>\"\")*(" +
                  CanonicalDigitsExpr(range) + "=" +
                  CanonicalDigitsExpr(key) + "))"
                : "((" + range + "<>\"\")*(" + range + "=" +
                  key + "))";
        }

        /// <summary>Lookup pull: value from another sheet where match column equals this row's key.
        /// A text key longer than 255 characters makes MATCH return
        /// #VALUE! (Microsoft: the *IF/MATCH criteria engine cannot
        /// match strings over 255 chars), so long keys take an
        /// equality-array MATCH instead: INDEX(--(range=key),0) forces
        /// array evaluation without CSE on Office 2013, "=" is
        /// wildcard-free and case-insensitive like MATCH, and the
        /// first match still wins. Normal keys keep INDEX/MATCH.
        /// IFERROR inside the equality array: one error cell in the
        /// match column made every comparison error and the pull
        /// blank even when a later row matched exactly.</summary>
        public static string LookupValue(string keyCell, string targetSheet,
            string matchColumn, string valueColumn, int dataStartRow, int dataEndRow)
        {
            return LookupValue(keyCell, targetSheet, matchColumn,
                valueColumn, dataStartRow, dataEndRow, false);
        }

        public static string LookupValue(string keyCell, string targetSheet,
            string matchColumn, string valueColumn, int dataStartRow,
            int dataEndRow, bool canonicalDigits)
        {
            string key = ValidateCellReference(keyCell, "keyCell");
            string valueRange = Range(targetSheet, valueColumn, dataStartRow, dataEndRow);
            string matchRange = Range(targetSheet, matchColumn, dataStartRow, dataEndRow);
            string index = canonicalDigits
                ? "INDEX(" + valueRange +
                   ",MATCH(1,INDEX(IFERROR(--(" +
                   DimEquals(matchRange, key, true) +
                   "),0),0),0))"
                : "IF(" + LongTextCriteriaCondition(key) +
                   ",INDEX(" + valueRange +
                   ",MATCH(1,INDEX(IFERROR(--(" +
                   DimEquals(matchRange, key, false) +
                   "),0),0),0)),INDEX(" + valueRange +
                   ",MATCH(" + ExactTextCriteria(key) + "," +
                   matchRange + ",0)))";
            return "=IF(" + key + "=\"\",\"\",IFERROR(" +
                   BlankIfEmpty(index) + ",\"\"))";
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
            // IFERROR on every comparison: one error cell in the
            // column poisoned the whole count (numerator, MMULT
            // matrix and the blank term all propagate errors). An
            // error row is not a distinct value: numerator 0, and
            // the blank term falls back to 1 so 0/1 stays 0.
            return "=SUMPRODUCT(IFERROR((" + range + "<>\"\"),0)/(MMULT(--IFERROR(((" + range +
                   "=TRANSPOSE(" + range + "))*(TRANSPOSE(" + range +
                   ")<>\"\")),0),ROW(" + range + ")^0)+IFERROR((" + range +
                   "=\"\"),1)))";
        }

        /// <summary>Composite-key lookup pull (name+unit): value where
        /// BOTH the match column and the also column equal this row's
        /// keys. MATCH(1,INDEX((range=key)*(range=also),0),0) is the
        /// non-array form that works in old Excel; "=" comparison is
        /// literal (no * ? wildcards) and type-sensitive, matching the
        /// code-side evaluator. Either key blank pulls blank, never
        /// the first same-name row in another unit.</summary>
        public static string LookupValueComposite(string keyCell,
            string alsoCell, string targetSheet, string matchColumn,
            string alsoColumn, string valueColumn, int dataStartRow,
            int dataEndRow)
        {
            return LookupValueComposite(keyCell, alsoCell, targetSheet,
                matchColumn, alsoColumn, valueColumn, dataStartRow,
                dataEndRow, false, false);
        }

        public static string LookupValueComposite(string keyCell,
            string alsoCell, string targetSheet, string matchColumn,
            string alsoColumn, string valueColumn, int dataStartRow,
            int dataEndRow, bool canonicalKey, bool canonicalAlso)
        {
            string key = ValidateCellReference(keyCell, "keyCell");
            string also = ValidateCellReference(alsoCell, "alsoCell");
            string index = "INDEX(" +
                   Range(targetSheet, valueColumn, dataStartRow, dataEndRow) +
                   ",MATCH(1,INDEX(" +
                   DimEquals(Range(targetSheet, matchColumn,
                       dataStartRow, dataEndRow), key, canonicalKey) +
                   "*" +
                   DimEquals(Range(targetSheet, alsoColumn,
                       dataStartRow, dataEndRow), also, canonicalAlso) +
                   ",0),0))";
            return "=IF(OR(" + key + "=\"\"," + also + "=\"\"),\"\",IFERROR(" +
                   BlankIfEmpty(index) + ",\"\"))";
        }

        /// <summary>Three-dimension composite lookup (name+unit+batch):
        /// same medicine+unit in two batches must pull its own batch
        /// rate, never the first name+unit row.</summary>
        public static string LookupValueComposite3(string keyCell,
            string alsoCell, string also2Cell, string targetSheet,
            string matchColumn, string alsoColumn, string also2Column,
            string valueColumn, int dataStartRow, int dataEndRow)
        {
            return LookupValueComposite3(keyCell, alsoCell, also2Cell,
                targetSheet, matchColumn, alsoColumn, also2Column,
                valueColumn, dataStartRow, dataEndRow,
                false, false, false);
        }

        public static string LookupValueComposite3(string keyCell,
            string alsoCell, string also2Cell, string targetSheet,
            string matchColumn, string alsoColumn, string also2Column,
            string valueColumn, int dataStartRow, int dataEndRow,
            bool canonicalKey, bool canonicalAlso, bool canonicalAlso2)
        {
            string key = ValidateCellReference(keyCell, "keyCell");
            string also = ValidateCellReference(alsoCell, "alsoCell");
            string also2 = ValidateCellReference(also2Cell, "also2Cell");
            string index = "INDEX(" +
                   Range(targetSheet, valueColumn, dataStartRow, dataEndRow) +
                   ",MATCH(1,INDEX(" +
                   DimEquals(Range(targetSheet, matchColumn,
                       dataStartRow, dataEndRow), key, canonicalKey) +
                   "*" +
                   DimEquals(Range(targetSheet, alsoColumn,
                       dataStartRow, dataEndRow), also, canonicalAlso) +
                   "*" +
                   DimEquals(Range(targetSheet, also2Column,
                       dataStartRow, dataEndRow), also2, canonicalAlso2) +
                   ",0),0))";
            return "=IF(OR(" + key + "=\"\"," + also + "=\"\"," +
                   also2 + "=\"\"),\"\",IFERROR(" +
                   BlankIfEmpty(index) + ",\"\"))";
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

        /// <summary>Record count for a spec with NO required typed
        /// field: a row is a record when ANY typed (non-computed)
        /// column is filled. Anchoring on the first text/typed column
        /// (the old fallback) undercounted every real row that left
        /// that optional column blank. ISBLANK, not &lt;&gt;"":
        /// an error value typed into a column is still a filled
        /// record, and range&lt;&gt;"" would propagate the error
        /// into the whole summary. Exclusion criteria (لغو/حذف‌شده)
        /// still remove their rows.</summary>
        public static string CountAnyField(string sheet,
            IList<string> columns, int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> exclusions)
        {
            if (columns == null || columns.Count == 0)
                throw new ArgumentException(
                    "at least one typed column is required.", "columns");
            var terms = new List<string>();
            foreach (string column in columns)
                terms.Add("(ISBLANK(" + Range(sheet, column,
                    dataStartRow, dataEndRow) + ")=FALSE)");
            string any = "--((" + string.Join("+", terms) + ")>0)";
            if (exclusions == null || exclusions.Count == 0)
                return "=SUMPRODUCT(" + any + ")";
            return "=SUMPRODUCT(" + any + "*" +
                   ConditionFactors(sheet, dataStartRow, dataEndRow,
                       exclusions) + ")";
        }

        /// <summary>Blank-required guard, counter half. Excel data
        /// validation never fires on a cell the user simply leaves
        /// blank (Microsoft Learn, Validation.Value: validation is
        /// evaluated when a value is entered; paste/Delete bypass it),
        /// so a required column could stay empty forever with no
        /// signal. This counts STARTED rows (any typed column filled)
        /// that still miss a required value; untouched capacity rows
        /// are not "incomplete". TRIM catches space-only text, which
        /// passes text-length validation; IFERROR keeps one error
        /// value from poisoning the whole counter (an error cell is
        /// filled, not missing). Excluded rows (لغو/حذف‌شده) leave
        /// the count like every other summary metric.</summary>
        public static string MissingRequiredCount(string sheet,
            IList<string> typedColumns, IList<string> requiredColumns,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> exclusions)
        {
            if (typedColumns == null || typedColumns.Count == 0)
                throw new ArgumentException(
                    "at least one typed column is required.", "typedColumns");
            if (requiredColumns == null || requiredColumns.Count == 0)
                throw new ArgumentException(
                    "at least one required column is required.",
                    "requiredColumns");
            var started = new List<string>();
            foreach (string column in typedColumns)
                started.Add("(IFERROR(TRIM(" +
                    Range(sheet, column, dataStartRow, dataEndRow) +
                    "&\"\"),\"x\")<>\"\")");
            var missing = new List<string>();
            foreach (string column in requiredColumns)
                missing.Add("(IFERROR(TRIM(" +
                    Range(sheet, column, dataStartRow, dataEndRow) +
                    "&\"\"),\"x\")=\"\")");
            string formula = "=SUMPRODUCT(--((" +
                string.Join("+", started) + ")>0)*--((" +
                string.Join("+", missing) + ")>0)";
            if (exclusions != null && exclusions.Count > 0)
                formula += "*" + ConditionFactors(sheet, dataStartRow,
                    dataEndRow, exclusions);
            return formula + ")";
        }

        /// <summary>Blank-required guard, highlight half: conditional
        /// -format formula for one required column (relative row,
        /// anchored columns) that fires only on a started row whose
        /// required cell is blank/space-only. Without the started-row
        /// term every untouched capacity row would glow red. The
        /// required cell itself is excluded from the started terms:
        /// it is blank by construction when the rule fires.</summary>
        public static string RequiredMissingRule(string requiredColumn,
            IList<string> otherTypedColumns, int dataStartRow,
            bool relativeColumn = false)
        {
            if (otherTypedColumns == null || otherTypedColumns.Count == 0)
                throw new ArgumentException(
                    "at least one other typed column is required.",
                    "otherTypedColumns");
            var started = new List<string>();
            foreach (string column in otherTypedColumns)
                started.Add("(IFERROR(TRIM($" + column + dataStartRow +
                    "&\"\"),\"x\")<>\"\")");
            // relativeColumn: one CF rule over a contiguous run of
            // required columns; Excel shifts the unanchored own-cell
            // reference per column while the started-row anchors
            // stay locked. The own column is excluded from the
            // anchors, so the shifted reference is the only
            // relative term and each column judges itself.
            return "=AND(IFERROR(TRIM(" +
                (relativeColumn ? "" : "$") + requiredColumn +
                dataStartRow +
                "&\"\"),\"x\")=\"\",(" +
                string.Join("+", started) + ")>0)";
        }

        /// <summary>Exact Jalali validity of a canonical yyyy/mm/dd
        /// text expression, as a boolean Excel expression (no '=').
        /// Compact by necessity: Microsoft caps Validation.Add
        /// Formula1 at 255 characters, and the previous readable
        /// form was 2,422 chars, so real Excel rejected the whole
        /// validation stage. Tricks, each pinned in tests:
        /// LEN(SUBSTITUTE(t,"/",""))=8 plus the fixed slices forces
        /// the canonical shape; text comparison bounds the year;
        /// CHOOSE(month,...) errors outside 1..12 (IFERROR -> FALSE);
        /// leap residues {1,5,9,13,17,22,26,30} of the 33-year cycle
        /// are a bitmask (1145184802 = sum of 2^residue, exact in a
        /// double); PersianCalendar's 1502/1503/1535/1536 cycle
        /// shift is exactly ABS(year-1519) in {16,17}, flipped with
        /// &lt;&gt;. Non-digit slices fail coercion -> FALSE.</summary>
        public static string JalaliValidExpression(string t)
        {
            // TEXT round-trip is digit-exact: 14e2/07/15, 1403/+7/15
            // and 1403/07/ 5 never reformat to themselves, while a
            // canonical yyyy/mm/dd always does (VALUE segment checks
            // accepted all three). Compact enough for the 255 cap.
            // Single backslash in the TEXT format: \/ is a literal
            // slash; a doubled backslash renders a backslash, so the
            // round-trip never matched and every date failed. The
            // leap-shift flip is ABS(|year-1519|-16.5)<1, i.e.
            // |year-1519| in {16,17} (1502/1503/1535/1536); "-17)<1"
            // flipped only 1502/1536 and misjudged 1503/1535.
            return "IFERROR(AND(" + t + "=TEXT(--SUBSTITUTE(" + t +
                ",\"/\",\"\"),\"0000\\/00\\/00\")," +
                t + ">=\"1200\"," + t + "<=\"1601\",--RIGHT(" + t +
                ",2)>=1,--RIGHT(" + t + ",2)<=CHOOSE(--MID(" + t +
                ",6,2),31,31,31,31,31,31,30,30,30,30,30,29+" +
                "(MOD(1145184802/2^MOD(LEFT(" + t + ",4),33),2)>=1<>" +
                "ABS(ABS(LEFT(" + t + ",4)-1519)-16.5)<1))),FALSE)";
        }

        /// <summary>Live Jalali-date validation rule for one column
        /// (relative row, anchored column, for validation.custom_formula
        /// over the data range). Must stay within Excel's 255-char
        /// Formula1 cap for any column up to AAA: the year upper
        /// bound is the one term dropped when it would overflow
        /// (the conditional-format twin still flags year &gt; 1600).
        /// Canonical ASCII yyyy/mm/dd only at this layer: Excel
        /// cannot VALUE() Persian/Arabic digits inside 255 chars,
        /// so the compiler pairs this with a WARNING alert (the
        /// user may keep a Persian-digit date) and the highlight
        /// rule below, which normalises digits and gives the exact
        /// verdict. A stop alert rejected every Persian-digit date
        /// outright, valid or not.</summary>
        public static string JalaliDateValidationRule(string column,
            int dataStartRow)
        {
            string col = ValidateColumn(column, "column");
            ValidateRows(dataStartRow, dataStartRow, "dataStartRow");
            string cell = "$" + col + dataStartRow;
            string rule = "=" + JalaliValidExpression(cell);
            // Digit-exact TEXT term pushed wide columns over the
            // cap: year bounds are the droppable terms (warning
            // alert here; the highlight twin keeps exact bounds).
            if (rule.Length > 255)
                rule = rule.Replace("," + cell + "<=\"1601\"", "");
            if (rule.Length > 255)
                rule = rule.Replace("," + cell + ">=\"1200\"", "");
            // Widest columns (AAA) still overflow by 2: the day>=1
            // term is next droppable at this warning layer (the
            // highlight twin stays exact). Compiler columns cap at
            // 64 fields, so this only guards the public API shape.
            if (rule.Length > 255)
                rule = rule.Replace(",--RIGHT(" + cell + ",2)>=1", "");
            return rule;
        }

        /// <summary>Digit/separator normalisation expression:
        /// Persian (۰-۹) and/or Arabic-Indic (٠-٩) digits to ASCII,
        /// optionally '-' and '.' separators to '/'. One SUBSTITUTE
        /// layer per digit; only conditional-format formulas (8192
        /// cap) can afford this, never data validation (255).</summary>
        public static string NormalizeDigitsExpression(string cell,
            bool persian, bool arabic, bool separators)
        {
            string t = "TRIM(" + cell + ")";
            if (separators)
                t = "SUBSTITUTE(SUBSTITUTE(" + t + ",\"-\",\"/\"),\".\",\"/\")";
            if (persian)
                for (int i = 0; i < 10; i++)
                    t = "SUBSTITUTE(" + t + ",\"" + (char)('\u06F0' + i) +
                        "\",\"" + i + "\")";
            if (arabic)
                for (int i = 0; i < 10; i++)
                    t = "SUBSTITUTE(" + t + ",\"" + (char)('\u0660' + i) +
                        "\",\"" + i + "\")";
            return t;
        }

        /// <summary>Conditional-format twin of the Jalali validation:
        /// paste bypasses data validation, so a pasted 1403/13/40
        /// landed silently. Highlights any non-blank cell that is
        /// not an exact Jalali date after digit/separator
        /// normalisation, so a pasted valid Persian-digit date
        /// (۱۴۰۳/۰۷/۱۵) stays clean while an invalid one glows.</summary>
        public static string JalaliInvalidHighlightRule(string column,
            int dataStartRow, bool relativeColumn = false)
        {
            string col = ValidateColumn(column, "column");
            ValidateRows(dataStartRow, dataStartRow, "dataStartRow");
            // relativeColumn: one CF rule over a contiguous run of
            // jalali-date columns; Excel shifts the unanchored
            // own-cell reference per column.
            string cell = (relativeColumn ? "" : "$") + col +
                dataStartRow;
            string t = NormalizeDigitsExpression(cell, true, true, true);
            return "=AND(" + cell + "<>\"\",NOT(" +
                   JalaliValidExpression(t) + "))";
        }

        /// <summary>Jalali day ordinal of a canonical yyyy/mm/dd
        /// expression: 365*(y-1) + leap days before y (33-year
        /// cycles, residue count table, 1502/1535/1503/1536 shift)
        /// + month offset + day. Differences are exact day spans,
        /// leap حوت included (pinned in tests for every year).</summary>
        public static string JalaliOrdinalExpression(string t)
        {
            string y = "LEFT(" + t + ",4)";
            // Leap residues <= r for r = 0..32.
            const string residueCounts =
                "0,1,1,1,1,2,2,2,2,3,3,3,3,4,4,4,4,5,5,5,5,5,6,6,6,6,7,7,7,7,8,8,8";
            return "(365*(" + y + "-1)+INT((" + y + "-1)/33)*8+" +
                "CHOOSE(MOD(" + y + "-1,33)+1," + residueCounts + ")" +
                "-(" + y + ">1502)-(" + y + ">1535)+(" + y + ">1503)+(" +
                y + ">1536)+CHOOSE(--MID(" + t +
                ",6,2),0,31,62,93,124,155,186,216,246,276,306,336)" +
                "+RIGHT(" + t + ",2))";
        }

        /// <summary>Live leave-days mismatch highlight: sample rows
        /// were span-checked at build time, but a typed row could
        /// claim 30 days for 1403/07/01..1403/07/05 and the balance
        /// aggregate believed it. Fires only when both dates are
        /// canonical (after the chosen digit-set normalisation:
        /// 0=ASCII, 1=Persian, 2=Arabic-Indic; one rule per set
        /// keeps each formula under the 8192 CF cap) and days is
        /// numeric and differs from the inclusive span.</summary>
        public static string LeaveDaysMismatchRule(string fromColumn,
            string toColumn, string daysColumn, int dataStartRow,
            int digitSet)
        {
            string from = "$" + ValidateColumn(fromColumn, "fromColumn") +
                          dataStartRow;
            string to = "$" + ValidateColumn(toColumn, "toColumn") +
                        dataStartRow;
            string days = "$" + ValidateColumn(daysColumn, "daysColumn") +
                          dataStartRow;
            ValidateRows(dataStartRow, dataStartRow, "dataStartRow");
            string f = digitSet == 0 ? from
                : NormalizeDigitsExpression(from, digitSet == 1,
                      digitSet == 2, false);
            string t = digitSet == 0 ? to
                : NormalizeDigitsExpression(to, digitSet == 1,
                      digitSet == 2, false);
            return "=IFERROR(AND(ISNUMBER(" + days + "),LEN(" + f +
                   ")=10,LEN(" + t + ")=10," + days + "<>" +
                   JalaliOrdinalExpression(t) + "-" +
                   JalaliOrdinalExpression(f) + "+1),FALSE)";
        }

        /// <summary>Conditional count, e.g. حاضر count in attendance. Criteria is a quoted literal from code/templates.</summary>
        public static string CountIf(string sheet, string column, int dataStartRow, int dataEndRow, string criteria)
        {
            string range = Range(sheet, column, dataStartRow, dataEndRow);
            if (NeedsExactLiteral(criteria))
                return "=SUMPRODUCT(--" +
                       ExactCondition(range, criteria, false) + ")";
            if (CriteriaTooLong(criteria, false))
                return "=SUMPRODUCT(--" + ConditionFactor(range, criteria, false) + ")";
            return "=COUNTIF(" + range + "," + Quote(criteria) + ")";
        }

        // SUMPRODUCT conditional sum that cannot be poisoned by an
        // error in a NON-matching row: the comma form
        // SUMPRODUCT(--cond,sumRange) multiplies 0*error = error,
        // while SUMIFS ignores that row. IF(cond,sumRange,0) never
        // returns the non-matching error; a MATCHING row's error
        // still propagates, exactly as SUMIFS does, and text/blank
        // in matching rows still counts as 0 in SUMPRODUCT.
        private static string ConditionalSum(string product, string sumRange)
        {
            return "SUMPRODUCT(IF(" + product + "," + sumRange + ",0))";
        }

        /// <summary>Conditional sum, e.g. total paid where status = پرداخت‌شده.</summary>
        public static string SumIf(string sheet, string criteriaColumn, string sumColumn,
            int dataStartRow, int dataEndRow, string criteria)
        {
            string criteriaRange = Range(sheet, criteriaColumn, dataStartRow, dataEndRow);
            string sumRange = Range(sheet, sumColumn, dataStartRow, dataEndRow);
            if (NeedsExactLiteral(criteria))
                return "=SUMPRODUCT(--" +
                       ExactCondition(criteriaRange, criteria, false) +
                       "," + sumRange + ")";
            if (CriteriaTooLong(criteria, false))
                return "=" + ConditionalSum("--" +
                       ConditionFactor(criteriaRange, criteria ?? "", false),
                       sumRange);
            return "=SUMIF(" + criteriaRange + "," + Quote(criteria) +
                   "," + sumRange + ")";
        }

        /// <summary>
        /// SUMIFS over criteria (column -> literal; wrap a value in
        /// Exclude(...) to exclude it). A literal choice that itself
        /// starts with "<>" (e.g. "<>30") is data, not an operator:
        /// the old "<>"+value convention inverted such a metric into
        /// not-equal, so exclusions carry a control-char marker no
        /// choice text can contain (spec validation rejects it).
        /// Derived stock and accounting totals share this: cancelled rows
        /// and other currencies never enter a sum. Excel 2007+.
        /// </summary>
        private const string ExcludeMarker = "\u0001<>";

        /// <summary>Criteria value meaning "not equal to this literal"
        /// for the *Ifs family; plain values are exact literals.</summary>
        public static string Exclude(string value)
        {
            return ExcludeMarker + (value ?? "");
        }

        internal static bool IsExclude(string value, out string literal)
        {
            literal = value ?? "";
            // Ordinal: culture-sensitive StartsWith treats the
            // control char as ignorable, so a literal "<>30" would
            // match the marker and lose its first characters.
            if (!literal.StartsWith(ExcludeMarker,
                    StringComparison.Ordinal)) return false;
            literal = literal.Substring(ExcludeMarker.Length);
            return true;
        }

        public static string SumIfs(string sheet, string sumColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
        {
            RequireCriteria(criteria);
            if (AnyExactLiteral(criteria))
                return "=SUMPRODUCT(--" +
                       ExactConditions(sheet, dataStartRow,
                           dataEndRow, criteria) + "," +
                       Range(sheet, sumColumn, dataStartRow,
                           dataEndRow) + ")";
            string sumRange = Range(sheet, sumColumn, dataStartRow, dataEndRow);
            if (AnyCriteriaTooLong(criteria, literalCriteria))
                return "=" + ConditionalSum(ConditionProduct(sheet,
                           dataStartRow, dataEndRow, criteria,
                           literalCriteria), sumRange);
            return "=SUMIFS(" + sumRange +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria,
                       literalCriteria) + ")";
        }

        public static string CountIfs(string sheet,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
        {
            RequireCriteria(criteria);
            if (AnyExactLiteral(criteria))
                return "=SUMPRODUCT(--" +
                       ExactConditions(sheet, dataStartRow,
                           dataEndRow, criteria) + ")";
            if (AnyCriteriaTooLong(criteria, literalCriteria))
                return "=SUMPRODUCT(" + ConditionProduct(sheet, dataStartRow,
                           dataEndRow, criteria, literalCriteria) + ")";
            return "=COUNTIFS(" +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria,
                       literalCriteria).TrimStart(',') + ")";
        }

        public static string AverageIfs(string sheet, string averageColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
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
                ConditionFactors(sheet, dataStartRow, dataEndRow, criteria,
                    literalCriteria) + ")";
            if (AnyExactLiteral(criteria))
                return "=IF(" + guard + "=0,\"\",SUMPRODUCT(--" +
                       ExactConditions(sheet, dataStartRow,
                           dataEndRow, criteria) + "," + range +
                       ")/" + guard + ")";
            if (AnyCriteriaTooLong(criteria, literalCriteria))
                return "=IF(" + guard + "=0,\"\"," +
                       ConditionalSum(ConditionProduct(sheet, dataStartRow,
                           dataEndRow, criteria, literalCriteria), range) +
                       "/" + guard + ")";
            return "=IF(" + guard + "=0,\"\",AVERAGEIFS(" + range +
                   CriteriaArgs(sheet, dataStartRow, dataEndRow, criteria,
                       literalCriteria) + "))";
        }

        /// <summary>SUMIFS on the same sheet (design-contract totals row):
        /// same accounting criteria as SumIfs, without a sheet prefix.</summary>
        public static string SumIfsLocal(string sumColumn,
            int dataStartRow, int dataEndRow,
            IList<KeyValuePair<string, string>> criteria)
        {
            RequireCriteria(criteria);
            if (AnyExactLiteral(criteria))
                return "=SUMPRODUCT(--" +
                       ExactConditions(null, dataStartRow,
                           dataEndRow, criteria) + "," +
                       LocalRange(sumColumn, dataStartRow,
                           dataEndRow) + ")";
            string sumRange = LocalRange(sumColumn, dataStartRow, dataEndRow);
            if (AnyCriteriaTooLong(criteria))
                return "=" + ConditionalSum(ConditionProduct(null,
                           dataStartRow, dataEndRow, criteria), sumRange);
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

        // A literal choice Excel's *IF(S) criteria parser re-reads
        // as something else: operator-leading (">5" with the "="
        // exact prefix reads "=>5", a >= comparison), numeric /
        // date / time / percent text ("001" also matches number 1
        // and text "1"), padded TRUE/FALSE (parses as boolean),
        // and Persian/Arabic/fullwidth-digit numbers (numeric in
        // fa locales). "=" comparison in a SUMPRODUCT twin is
        // literal and type-sensitive, matching the code mirror;
        // over-triggering only costs the twin, never semantics.
        private static bool NeedsExactLiteral(string criteria)
        {
            string literal;
            ParseCriteria(criteria, true, out literal);
            return NeedsExactLiteralCore(literal);
        }

        // Unified criteria convention: Exclude(v) marker always
        // excludes; the legacy plain "<>لغو" also excludes when
        // exclusionAware, unless the remainder is itself a typed
        // literal ("<>30", "<>TRUE", "<>>5") which stays a literal
        // choice. literalCriteria callers pass exclusionAware=false.
        private static bool ParseCriteria(string criteria,
            bool exclusionAware, out string literal)
        {
            if (IsExclude(criteria, out literal)) return true;
            literal = criteria ?? "";
            if (exclusionAware &&
                literal.StartsWith("<>", StringComparison.Ordinal))
            {
                string rest = literal.Substring(2);
                if (rest.Length > 0 && !NeedsExactLiteralCore(rest))
                { literal = rest; return true; }
            }
            return false;
        }

        private static bool NeedsExactLiteralCore(string literal)
        {
            literal = literal ?? "";
            string trimmed = literal.Trim();
            if (trimmed.Length == 0) return false;
            if (trimmed[0] == '>' || trimmed[0] == '<' ||
                trimmed[0] == '=') return true;
            if (IsErrorLiteral(trimmed)) return true;
            string upper = trimmed.ToUpperInvariant();
            if (upper == "TRUE" || upper == "FALSE") return true;
            string canonical = CanonicalDigits(trimmed);
            string probe = canonical.EndsWith("%",
                    StringComparison.Ordinal)
                ? canonical.Substring(0, canonical.Length - 1)
                : canonical;
            double number;
            if (double.TryParse(probe,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out number)) return true;
            DateTime moment;
            return DateTime.TryParse(canonical,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out moment);
        }

        internal static bool IsErrorLiteral(string value)
        {
            string v = (value ?? "").Trim();
            foreach (string error in new[]
                { "#N/A", "#VALUE!", "#DIV/0!", "#REF!", "#NAME?",
                  "#NUM!", "#NULL!", "#GETTING_DATA", "#SPILL!",
                  "#CALC!", "#FIELD!", "#BLOCKED!", "#CONNECT!",
                  "#UNKNOWN!" })
                if (string.Equals(v, error,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static string CanonicalDigits(string text)
        {
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c >= '۰' && c <= '۹')
                    chars[i] = (char)('0' + (c - '۰'));
                else if (c >= '٠' && c <= '٩')
                    chars[i] = (char)('0' + (c - '٠'));
                else if (c >= '０' && c <= '９')
                    chars[i] = (char)('0' + (c - '０'));
            }
            return new string(chars);
        }

        private static bool AnyExactLiteral(
            IList<KeyValuePair<string, string>> criteria)
        {
            if (criteria == null) return false;
            foreach (var pair in criteria)
                if (NeedsExactLiteral(pair.Value)) return true;
            return false;
        }

        /// <summary>Quoted literal for an "=" comparison, chunked
        /// into &lt;=200-char string constants joined by &amp;:
        /// Excel caps each quoted string (and *IF(S) criteria) at
        /// 255 chars, not the concatenated comparison, so a
        /// 300-char choice still matches exactly. Surrogate pairs
        /// are never split across chunks.</summary>
        internal static string QuoteLiteral(string literal)
        {
            literal = literal ?? "";
            if (literal.Length > 3000)
                throw new ArgumentException(
                    "criteria text exceeds 3000 characters; the " +
                    "generated formula would pass Excel's formula " +
                    "length limit. Fix: shorten the criteria value.",
                    "criteria");
            if (literal.Length == 0) return "\"\"";
            var sb = new System.Text.StringBuilder();
            for (int at = 0; at < literal.Length;)
            {
                int take = Math.Min(200, literal.Length - at);
                if (at + take < literal.Length &&
                    char.IsHighSurrogate(literal[at + take - 1]))
                    take--;
                if (sb.Length > 0) sb.Append('&');
                sb.Append('"')
                  .Append(literal.Substring(at, take)
                      .Replace("\"", "\"\""))
                  .Append('"');
                at += take;
            }
            return sb.ToString();
        }

        private static string ExactCondition(string range,
            string criteria, bool exclude)
        {
            return "(" + range + (exclude ? "<>" : "=") +
                   QuoteLiteral(criteria) + ")";
        }

        private static string ExactConditions(string sheet,
            int start, int end,
            IList<KeyValuePair<string, string>> criteria)
        {
            var parts = new List<string>();
            foreach (var pair in criteria)
            {
                string literal;
                bool exclude = ParseCriteria(pair.Value, true,
                    out literal);
                parts.Add(ExactCondition(
                    sheet == null
                        ? LocalRange(pair.Key, start, end)
                        : Range(sheet, pair.Key, start, end),
                    literal, exclude));
            }
            return string.Join("*", parts.ToArray());
        }

        private static string CriteriaArgs(string sheet, int start, int end,
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
        {
            var sb = new System.Text.StringBuilder();
            if (criteria != null)
                foreach (var pair in criteria)
                    sb.Append(',').Append(sheet == null
                            ? LocalRange(pair.Key, start, end)
                            : Range(sheet, pair.Key, start, end))
                      .Append(',').Append(QuoteCriteria(pair.Value, literalCriteria));
            return sb.ToString();
        }

        // The criteria string Excel would receive (prefix + escaped
        // literal); its length is what the 255 limit applies to.
        private static string EscapedCriteria(string criteria, bool exclusionAware)
        {
            string prefix = "";
            string excludedLiteral;
            if (ParseCriteria(criteria, exclusionAware,
                    out excludedLiteral))
            { prefix = "<>"; criteria = excludedLiteral; }
            criteria = criteria ?? "";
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
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
        {
            if (criteria != null)
                foreach (var pair in criteria)
                    if (CriteriaTooLong(pair.Value, !literalCriteria))
                        return true;
            return false;
        }

        // "(range=\"value\")*(range2<>\"لغو\")" — equality factors
        // for the SUMPRODUCT long-criteria forms. "<>x" excludes,
        // "<>" alone is non-blank, anything else is a literal match
        // (a leading > < = needs no "=" prefix under "=" comparison).
        private static string ConditionFactors(string sheet, int start, int end,
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
        {
            var factors = new List<string>();
            if (criteria != null)
                foreach (var pair in criteria)
                {
                    string value;
                    bool exclude = ParseCriteria(pair.Value,
                        !literalCriteria, out value);
                    factors.Add(ConditionFactor(sheet == null
                            ? LocalRange(pair.Key, start, end)
                            : Range(sheet, pair.Key, start, end),
                        value, exclude));
                }
            return string.Join("*", factors);
        }

        // One SUMPRODUCT factor with literal-criteria meaning.
        // Every factor is IFERROR-wrapped: a single error value
        // in a criteria/status column propagated through the
        // comparison array and poisoned the whole SUMPRODUCT
        // summary, while the COUNTIFS/SUMIFS form simply does
        // not match that row (positive or exclusion criteria
        // alike). Criteria here are literal text (db0807/
        // db2307 contract: "001" is a code, "<>30" a choice,
        // Exclude(v) the only exclusion spelling); typed
        // numeric/date summary criteria are routed by the
        // compiler to its exact typed form before reaching
        // this catalogue. The factor must stay literal so the
        // AverageIfs guard counts exactly the rows its exact
        // twin sums — the old numeric-coercion branch made the
        // guard exclude numeric-0 rows the value included,
        // inflating the average.
        private static string ConditionFactor(string range, string value,
            bool exclude)
        {
            return "(IFERROR((" + range + (exclude ? "<>" : "=") +
                   TextLiteral(value) + "),0))";
        }

        private static string ConditionProduct(string sheet, int start, int end,
            IList<KeyValuePair<string, string>> criteria,
            bool literalCriteria = false)
        {
            string factors = ConditionFactors(sheet, start, end, criteria,
                literalCriteria);
            // A lone boolean array is not coerced by SUMPRODUCT;
            // multiplied factors coerce each other.
            return criteria != null && criteria.Count == 1
                ? "--" + factors : factors;
        }

        private static string QuoteCriteria(string criteria,
            bool literalCriteria = false)
        {
            // A literal choice starting with > < = would be parsed by
            // Excel as a comparison operator, not text; EscapedCriteria
            // adds the "=" prefix that forces exact-match. With
            // literalCriteria, a choice that itself starts with <>
            // (aggregation currency "<>افغانی") stays literal
            // ("=<>افغانی") instead of becoming the exclusion
            // convention that sums every non-افغانی row.
            return "\"" + EscapedCriteria(criteria, !literalCriteria)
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
