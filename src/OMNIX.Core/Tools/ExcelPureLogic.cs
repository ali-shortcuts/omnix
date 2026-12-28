using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Excel 1900 date system serial. Excel counts 1900-01-01 as
    /// serial 1 and invents 1900-02-29 at serial 60, while the OLE
    /// Automation epoch (1899-12-30) puts January/February 1900 one
    /// higher (1900-01-01 ToOADate = 2). Shared by typed date cells
    /// (ExcelCellBatch), data-validation date bounds
    /// (OfficeCapabilityExtensions) and Jalali conversion so the
    /// correction can never drift between call sites.
    /// </summary>
    public static class ExcelSerialDate
    {
        public static double ToSerial(DateTime date)
        {
            if (date < new DateTime(1900, 1, 1))
                throw new ArgumentOutOfRangeException("date",
                    "Dates before 1900-01-01 have no Excel serial.");
            double serial = date.ToOADate();
            if (date < new DateTime(1900, 3, 1)) serial -= 1;
            return serial;
        }
    }

    /// <summary>
    /// Typed cell writes (number/boolean/null) must not destroy an
    /// existing percent/currency/date format; only a stale literal
    /// text format ("@") is reset to General, because a typed value
    /// written into a text-formatted cell would be stored/displayed
    /// as text. Pure decision so it is testable without COM.
    /// </summary>
    public static class ExcelCellFormatPolicy
    {
        public static bool ShouldResetToGeneral(string currentFormat)
        {
            return currentFormat == "@";
        }
    }

    /// <summary>
    /// Pure create_data_table plan validation, split from the COM
    /// ExcelTableBuilder so the exact shipping logic is compiled and
    /// behaviorally tested on any OS. Explicit JSON null for an
    /// optional field (uniqueName, startRow, title, design,
    /// design sub-objects, typed-cell numberFormat) means absent.
    /// </summary>
    public static class ExcelTablePlanValidator
    {
        private const int MaxPlanChars = 32000;
        private const int MaxHeaders = 24;
        private const int MaxRows = 50;
        private const int MaxCells = 512;
        private const int MaxFormulaChars = 8192;
        private const int MaxCellTextChars = 500;

        public static JObject ValidatePlan(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > MaxPlanChars)
                throw new ArgumentException("Table plan must be nonempty and at most " + MaxPlanChars + " characters.");

            JObject plan;
            using (var reader = new JsonTextReader(new System.IO.StringReader(json)))
            {
                reader.DateParseHandling = DateParseHandling.None;
                plan = JObject.Load(reader);
            }

            // Type-check before casting: a numeric/object sheet, a string
            // uniqueName or an object design.font previously coerced
            // silently or crashed with InvalidCastException mid-Apply
            // (after the sheet existed) instead of a clean plan error.
            if (plan["sheet"] != null && plan["sheet"].Type != JTokenType.Null && plan["sheet"].Type != JTokenType.String)
                throw new ArgumentException("sheet must be a JSON string.");
            ValidateSheetName((string)plan["sheet"]);
            if (plan["uniqueName"] != null &&
                plan["uniqueName"].Type != JTokenType.Boolean &&
                plan["uniqueName"].Type != JTokenType.Null)
                throw new ArgumentException("uniqueName must be true or false.");
            if (plan["design"] != null && plan["design"].Type != JTokenType.Null && !(plan["design"] is JObject))
                throw new ArgumentException("design must be an object when present.");
            var designObj = plan["design"] as JObject;
            if (designObj != null)
            {
                foreach (string key in new[] { "font", "tabColor" })
                    if (designObj[key] != null &&
                        designObj[key].Type != JTokenType.String &&
                        designObj[key].Type != JTokenType.Null)
                        throw new ArgumentException("design." + key + " must be text.");
                // Consumers are exact (ApplyDesign: columns as JArray,
                // header/print as JObject); the wrong container used to
                // pass validation, be silently dropped in Apply, and
                // still be claimed as applied in the preview.
                foreach (string key in new[] { "print", "header" })
                    if (designObj[key] != null && designObj[key].Type != JTokenType.Null &&
                        !(designObj[key] is JObject))
                        throw new ArgumentException("design." + key + " must be an object.");
                if (designObj["columns"] != null &&
                    designObj["columns"].Type != JTokenType.Null &&
                    !(designObj["columns"] is JArray))
                    throw new ArgumentException("design.columns must be an array.");
                var printObj = designObj["print"] as JObject;
                if (printObj != null)
                    // Canonicalise once (orientation case, repeatRows
                    // shape, footer safety, fit bounds) so preview
                    // and apply see the same print design.
                    designObj["print"] = OMNIX.Core.Agent.Database
                        .DesignSystem.ValidatePrintDesign(printObj);
            }
            if (plan["title"] != null && plan["title"].Type != JTokenType.Null && (plan["title"].Type != JTokenType.String || ((string)plan["title"]).Length > 200))
                throw new ArgumentException("title must be text of at most 200 characters.");
            if (plan["title"] != null && plan["title"].Type == JTokenType.String)
                ValidatePlainText((string)plan["title"], "title", false);
            // Every string inside design (font, footer, column formats,
            // header text) lands in the sheet or its print settings:
            // bidi-override/control spoofing is refused there too, not
            // only in headers/cells.
            if (designObj != null)
                foreach (var prop in designObj.Descendants()
                             .OfType<JProperty>()
                             .Where(pr => pr.Value.Type == JTokenType.String))
                {
                    ValidatePlainText((string)prop.Value,
                        "design text", true);
                    // A hiding format smuggled through design.columns
                    // is the same ";;;" as on a typed cell.
                    if (prop.Name == "numberFormat")
                        ValidateNumberFormat((string)prop.Value);
                }
            int firstRow = HeaderRow(plan);
            if (firstRow < 1 || firstRow > 100) throw new ArgumentException("startRow must be between 1 and 100.");
            if (!string.IsNullOrWhiteSpace((string)plan["title"]) && firstRow < 3)
                throw new ArgumentException("A separate title requires startRow >= 3.");

            var headers = plan["headers"] as JArray;
            var rows = plan["rows"] as JArray;
            if (headers == null || headers.Count < 1 || headers.Count > MaxHeaders || rows == null || rows.Count > MaxRows)
                throw new ArgumentException("Provide 1–" + MaxHeaders + " headers and 0–" + MaxRows + " rows.");

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in headers)
            {
                string text = h.Type == JTokenType.String ? (string)h : null;
                if (string.IsNullOrWhiteSpace(text) || text.Length > 100 || !names.Add(text.Trim()))
                    throw new ArgumentException("Headers must be distinct nonempty text, at most 100 characters.");
                ValidatePlainText(text, "header", true);
            }

            if ((rows.Count + 1) * headers.Count > MaxCells)
                throw new ArgumentException("Create at most " + MaxCells + " cells per table operation; split larger imports into stages.");

            foreach (var token in rows)
            {
                var row = token as JArray;
                if (row == null || row.Count != headers.Count)
                    throw new ArgumentException("Every row must match the headers.");
                foreach (var value in row)
                    ValidateCell(value);
            }

            return plan;
        }

        public static int HeaderRow(JObject plan)
        {
            if (plan["startRow"] != null &&
                plan["startRow"].Type != JTokenType.Null)
            {
                if (plan["startRow"].Type != JTokenType.Integer)
                    throw new ArgumentException("startRow must be an integer.");
                long startRow;
                try { startRow = (long)plan["startRow"]; }
                catch { throw new ArgumentException("startRow must be between 1 and 100."); }
                if (startRow < int.MinValue || startRow > int.MaxValue)
                    throw new ArgumentException("startRow must be between 1 and 100.");
                return (int)startRow;
            }
            string title = plan["title"] != null &&
                           plan["title"].Type == JTokenType.String
                ? (string)plan["title"] : null;
            return string.IsNullOrWhiteSpace(title) ? 1 : 4;
        }

        private static void ValidateCell(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return;

            if (value.Type == JTokenType.String)
            {
                if (value.ToString().Length > MaxCellTextChars)
                    throw new ArgumentException("Cell text exceeds " + MaxCellTextChars + " characters.");
                if (value.ToString().TrimStart().StartsWith("=", StringComparison.Ordinal))
                    throw new ArgumentException("Formula-looking text would not calculate. Use an explicit {formula: ...} cell for calculation, or prefix intentional literal text with an apostrophe.");
                ValidatePlainText(value.ToString(), "cell text", true);
                return;
            }

            if (value.Type == JTokenType.Integer)
            {
                if (Math.Abs(Convert.ToDouble(value, CultureInfo.InvariantCulture)) > 999999999999999d)
                    throw new ArgumentException("Use text for identifiers or integers longer than 15 digits to preserve Excel precision.");
                return;
            }

            if (value.Type == JTokenType.Float)
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(number) || double.IsInfinity(number) ||
                    Math.Abs(number) > 9.99999999999999e307)
                    throw new ArgumentException("Numbers must be finite and within Excel's range.");
                return;
            }

            if (value.Type == JTokenType.Boolean) return;

            var obj = value as JObject;
            if (obj == null)
                throw new ArgumentException("Cells must be text, numbers, booleans, null, or a typed formula/date object.");

            bool hasFormula = obj["formula"] != null &&
                obj["formula"].Type != JTokenType.Null;
            bool hasDate = obj["date"] != null &&
                obj["date"].Type != JTokenType.Null;
            if (hasFormula == hasDate)
                throw new ArgumentException("Typed cells must contain exactly one of 'formula' or 'date'.");

            if (hasFormula)
            {
                if (obj["formula"].Type != JTokenType.String)
                    throw new ArgumentException("Formula cells must be text beginning with '='.");
                string formula = (string)obj["formula"];
                if (string.IsNullOrWhiteSpace(formula) || !formula.TrimStart().StartsWith("=", StringComparison.Ordinal))
                    throw new ArgumentException("Formula cells must begin with '='.");
                if (formula.Length > MaxFormulaChars)
                    throw new ArgumentException("Formula exceeds the Excel formula safety limit.");
                OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(formula);
            }
            else
            {
                if (obj["date"].Type != JTokenType.String)
                    throw new ArgumentException("Date cells must use ISO yyyy-MM-dd text.");
                string date = (string)obj["date"];
                DateTime parsed;
                if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out parsed))
                    throw new ArgumentException("Date cells must use ISO yyyy-MM-dd.");
                // ExcelCellBatch corrects the OLE serial for Jan/Feb
                // 1900 (fake 1900-02-29), so 1900-01-01..02-28 are
                // exact (serials 1..59); only earlier dates have no
                // Excel serial.
                if (parsed < new DateTime(1900, 1, 1))
                    throw new ArgumentException(
                        "Date cells before 1900-01-01 cannot be represented in Excel; use text.");
            }

            var format = obj["numberFormat"];
            if (format != null && format.Type == JTokenType.Null) format = null;
            if (format != null && (format.Type != JTokenType.String || format.ToString().Length > 80))
                throw new ArgumentException("numberFormat must be short text.");
            // "@" is the literal-text format: on a formula cell it can
            // store the formula as inert text, on a date cell it shows
            // the raw serial. Typed cells must use a real format.
            if (format != null && format.ToString().Trim() == "@")
                throw new ArgumentException("numberFormat \"@\" (text) is not allowed on formula/date cells; use a numeric/date format or omit it.");
            if (format != null)
                ValidateNumberFormat(format.ToString());
        }

        /// <summary>Bidi overrides/isolates/marks, BOM and control
        /// characters in create_data_table text: a header or cell
        /// carrying U+202E displays reversed (spoofed labels/amounts)
        /// while every read-back still matches, so the plan is
        /// refused before the sheet exists. DatabaseSpec already
        /// refuses these in compiled builds; the direct tool must
        /// not be the bypass. Newlines/tabs stay legal in cell and
        /// header text (wrapped notes), never in a title.</summary>
        private static void ValidatePlainText(string text, string what,
            bool allowNewline)
        {
            foreach (char c in text ?? "")
            {
                bool bidi = (c >= '\u202A' && c <= '\u202E') ||
                            (c >= '\u2066' && c <= '\u2069') ||
                            c == '\u200E' || c == '\u200F' ||
                            c == '\u061C' || c == '\uFEFF';
                bool control = char.IsControl(c) &&
                    !(allowNewline && (c == '\n' || c == '\r' || c == '\t'));
                if (bidi || control)
                    throw new ArgumentException(what +
                        " must be plain text (no control or bidi-override characters).");
            }
        }

        /// <summary>A number format must display the value: ";;;"
        /// (empty positive/negative/zero sections) hides every
        /// number while read-back still verifies it, and a
        /// quoted-literal-only section ("100") displays a constant
        /// whatever the cell holds. Every section must carry a
        /// digit/date placeholder outside quotes and [brackets]
        /// (or be the "@" text section); bidi/control is refused
        /// as in ValidatePlainText.</summary>
        private static void ValidateNumberFormat(string format)
        {
            ValidatePlainText(format, "numberFormat", false);
            if (string.Equals(format.Trim(), "General",
                    StringComparison.OrdinalIgnoreCase)) return;
            var sections = new List<string>();
            var current = new System.Text.StringBuilder();
            bool quoted = false, bracketed = false;
            foreach (char c in format)
            {
                if (c == '"' && !bracketed) quoted = !quoted;
                if (!quoted && c == '[') bracketed = true;
                if (!quoted && c == ']') bracketed = false;
                if (c == ';' && !quoted && !bracketed)
                { sections.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            sections.Add(current.ToString());
            foreach (string section in sections)
            {
                if (string.IsNullOrWhiteSpace(section))
                    throw new ArgumentException(
                        "numberFormat must not hide values (empty format section); every section must display the number.");
                bool placeholder = false;
                bool inQuote = false, inBracket = false;
                foreach (char c in section)
                {
                    if (c == '"') { inQuote = !inQuote; continue; }
                    if (inQuote) continue;
                    if (c == '[') { inBracket = true; continue; }
                    if (c == ']') { inBracket = false; continue; }
                    if (inBracket) continue;
                    if (c == '0' || c == '#' || c == '?' || c == '@' ||
                        c == 'y' || c == 'm' || c == 'd' ||
                        c == 'h' || c == 's' ||
                        c == 'Y' || c == 'M' || c == 'D' ||
                        c == 'H' || c == 'S')
                        placeholder = true;
                }
                if (!placeholder)
                    throw new ArgumentException(
                        "numberFormat must display the value (a section is only a fixed label); use a numeric/date format.");
            }
        }

        /// <summary>True for control / bidi-override / isolate /
        /// mark characters that spoof visible text. ZWNJ/ZWJ stay
        /// legal Dari. Shared with the Excel host adapter.</summary>
        internal static bool HasBidiSpoof(string text)
        {
            try { ValidatePlainText(text, "text", true); return false; }
            catch (ArgumentException) { return true; }
        }

        /// <summary>True when a number format hides the value:
        /// empty, an empty section (";;;", "0;;"), or a section
        /// that is only a fixed label. Shared with the host
        /// adapter so both entry points refuse the same formats.</summary>
        internal static bool IsHidingNumberFormat(string format)
        {
            if (string.IsNullOrWhiteSpace(format)) return true;
            try { ValidateNumberFormat(format); return false; }
            catch (ArgumentException) { return true; }
        }

        private static bool HasLoneSurrogate(string text)
        {
            for (int i = 0; i < (text ?? "").Length; i++)
            {
                if (char.IsHighSurrogate(text[i]))
                {
                    if (i + 1 >= text.Length ||
                        !char.IsLowSurrogate(text[i + 1])) return true;
                    i++;
                }
                else if (char.IsLowSurrogate(text[i])) return true;
            }
            return false;
        }

        private static void ValidateSheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 31 ||
                name != name.Trim() ||
                string.Equals(name, "History", StringComparison.OrdinalIgnoreCase) ||
                name.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']' }) >= 0 ||
                name.StartsWith("'") || name.EndsWith("'") || name.Any(char.IsControl) ||
                name.Any(c => (c >= '\u202A' && c <= '\u202E') ||
                              (c >= '\u2066' && c <= '\u2069') ||
                              c == '\u200E' || c == '\u200F' ||
                              c == '\u061C' || c == '\uFEFF' || c == '\u00AD') ||
                HasLoneSurrogate(name) ||
                string.Equals(name.Trim(), "History", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use a valid new worksheet name (1–31 characters).");
        }

        /// <summary>uniqueName as a boolean: absent or JSON null is
        /// false. Casting a Null token to bool throws, which is how
        /// uniqueName:null used to crash Prepare after validation
        /// had accepted it.</summary>
        public static bool UniqueNameRequested(JObject plan)
        {
            var token = plan == null ? null : plan["uniqueName"];
            return token != null && token.Type == JTokenType.Boolean &&
                   (bool)token;
        }
    }
}
