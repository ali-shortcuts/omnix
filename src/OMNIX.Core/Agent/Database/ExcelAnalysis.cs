using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Excel data-analysis deepening (lane: formulas/math/data): a pure,
    /// whitelist planner for pivot / chart / table / sort / filter /
    /// conditional formatting / data validation / lookup / aggregation.
    ///
    /// Why a planner instead of more COM code: the capability engine
    /// (OfficeCapabilityEngine/Extensions/Media) already executes these
    /// operations in real Excel, but it takes loose arguments. This file
    /// is the deterministic front door the model/UI must go through:
    /// every request is validated against the actual inspected headers
    /// (Afghan Dari headings preserved verbatim), bounded, mapped to one
    /// existing capability id, and returned as a plan carrying a fa/en
    /// preview, an explicit confirmation text, and readback checks to
    /// run after execution. Nothing here touches Office; execution stays
    /// with the capability engine after the user confirms the preview.
    /// Unknown operations/fields/operators fail closed (throw), never
    /// degrade into a guessed range or a model-invented formula.
    ///
    /// Entry point (honest status): library-only for now. The planner
    /// needs the inspected header row, and there is no model tool or UI
    /// panel that supplies it yet, so no live path calls it. The
    /// ExcelAnalysisCapabilityAdapter below converts a plan to the exact
    /// execute_office_capability JSON shape, so wiring a future tool/UI
    /// surface is a thin, already-tested step — until then this must not
    /// be described as model/UI-wired.
    ///
    /// Formulas produced here are canonical en-US, comma separators,
    /// Office 2013 functions only (INDEX/MATCH, never XLOOKUP; SUMIFS /
    /// COUNTIFS / AVERAGEIFS / AGGREGATE instead of MAXIFS/MINIFS, which
    /// need newer Office). Money is currency-separated: AFN (whole) and
    /// USD (cents) are never summed together.
    /// </summary>
    public enum AnalysisOp
    {
        Pivot,
        Chart,
        Table,
        Sort,
        Filter,
        ConditionalFormat,
        DataValidation,
        Lookup,
        Aggregation
    }

    /// <summary>One validated, previewable analysis action.</summary>
    public sealed class AnalysisPlan
    {
        public AnalysisOp Op;
        /// <summary>Existing capability id that executes this plan, or
        /// "formula.write" for lookup/aggregation formula cells.</summary>
        public string CapabilityId;
        public string Sheet;
        /// <summary>Normalised A1 address (no $), e.g. A4:F204.</summary>
        public string Address;
        /// <summary>Canonical Excel formula for Lookup/Aggregation, else null.</summary>
        public string Formula;
        /// <summary>Validated arguments for the capability call, in order.</summary>
        public List<KeyValuePair<string, string>> Args =
            new List<KeyValuePair<string, string>>();
        public string PreviewFa;
        public string PreviewEn;
        /// <summary>Every plan needs explicit user confirmation of the
        /// preview before execution; there is no silent path.</summary>
        public bool RequiresConfirmation = true;
        /// <summary>Checks to run on the readback after execution (fa).</summary>
        public List<string> ReadbackChecksFa = new List<string>();
        public List<string> ReadbackChecksEn = new List<string>();

        public string Arg(string key)
        {
            foreach (var pair in Args)
                if (pair.Key == key) return pair.Value;
            return null;
        }
    }

    public static class ExcelAnalysisPlanner
    {
        /// <summary>Same bound the pivot capability enforces on its source.</summary>
        public const int MaxCells = 200000;
        /// <summary>Bound every non-pivot capability enforces on its
        /// range (ExcelCapabilityPlan.MaxRangeCells): chart/sort/
        /// filter/table/conditional/validation plans above it passed
        /// preview+confirmation, then threw at apply.</summary>
        public const int MaxCapabilityCells = 10000;
        public const int MaxHeaders = 64;
        private const int MaxColumn = 16384;   // XFD
        private const int MaxRow = 1048576;

        private static readonly Regex AddressPattern = new Regex(
            @"^\$?([A-Z]{1,3})\$?([0-9]+)(?::\$?([A-Z]{1,3})\$?([0-9]+))?$",
            RegexOptions.Compiled);
        private static readonly Regex ColumnPattern = new Regex(
            @"^[A-Z]{1,3}$", RegexOptions.Compiled);
        private static readonly Regex ColorPattern = new Regex(
            @"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

        // Fullwidth ASCII (Ａ４：Ｃ２０４, ＄Ａ＄１) is the same address
        // pasted from a CJK Excel; fullwidth digits already
        // normalise via JalaliCalendar.NormalizeDigits.
        private static string NormalizeFullwidth(string text)
        {
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] >= '\uFF01' && chars[i] <= '\uFF5E')
                    chars[i] = (char)(chars[i] - 0xFEE0);
            return new string(chars);
        }

        // ---------- shared validation ----------

        public static string ValidateSheet(string sheet)
        {
            if (string.IsNullOrWhiteSpace(sheet))
                throw new ArgumentException("sheet name is required.", "sheet");
            sheet = sheet.Trim();
            if (sheet.Length > 31)
                throw new ArgumentException("sheet name exceeds Excel's 31 characters.", "sheet");
            if (string.Equals(sheet, "History", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(
                    "sheet name \"History\" is reserved by Excel.", "sheet");
            foreach (char c in sheet)
                // '|' too: legal in Excel, but OMNIX formula safety
                // reads 'a|b'!A1 as a DDE topic and refuses every
                // cross-sheet formula to it (DatabaseSpecParser
                // .IsValidSheetName already refuses it), so a plan
                // built here died at apply instead of at planning.
                if (c < 0x20 || c == 0x7F || c == '[' || c == ']' || c == ':' ||
                    c == '*' || c == '?' || c == '/' || c == '\\' || c == '|')
                    throw new ArgumentException(
                        "sheet name contains a character Excel forbids: " + sheet, "sheet");
            if (sheet.StartsWith("'") || sheet.EndsWith("'"))
                throw new ArgumentException("sheet name must not start/end with '.", "sheet");
            if (DatabaseSpecParser.HasUnsafeText(sheet))
                throw new ArgumentException(
                    "sheet name contains bidi-override or unpaired-surrogate characters.", "sheet");
            return sheet;
        }

        public sealed class RangeBounds
        {
            public int StartColumn, StartRow, EndColumn, EndRow;
            public int Columns { get { return EndColumn - StartColumn + 1; } }
            public int Rows { get { return EndRow - StartRow + 1; } }
            public long Cells { get { return (long)Columns * Rows; } }
            public string Address
            {
                get
                {
                    return DatabaseCompiler.ColumnLetter(StartColumn) + StartRow + ":" +
                           DatabaseCompiler.ColumnLetter(EndColumn) + EndRow;
                }
            }
        }

        /// <summary>Parses and bounds an A1 range. Reversed, whole-column,
        /// external-workbook and oversized ranges fail closed.</summary>
        public static RangeBounds ParseRange(string address, bool needHeaderPlusData)
        {
            return ParseRange(address, needHeaderPlusData, MaxCells);
        }

        public static RangeBounds ParseRange(string address,
            bool needHeaderPlusData, int maxCells)
        {
            if (string.IsNullOrWhiteSpace(address))
                throw new ArgumentException("range address is required.", "address");
            string text = NormalizeFullwidth(
                    JalaliCalendar.NormalizeDigits(address.Trim()))
                .ToUpperInvariant();
            var match = AddressPattern.Match(text);
            if (!match.Success)
                throw new ArgumentException(
                    "address must be one A1 range like A4:F204, got \"" + address + "\".",
                    "address");
            var bounds = new RangeBounds
            {
                StartColumn = ColumnIndex(match.Groups[1].Value),
                StartRow = ParseRow(match.Groups[2].Value)
            };
            if (match.Groups[3].Success)
            {
                bounds.EndColumn = ColumnIndex(match.Groups[3].Value);
                bounds.EndRow = ParseRow(match.Groups[4].Value);
            }
            else
            {
                bounds.EndColumn = bounds.StartColumn;
                bounds.EndRow = bounds.StartRow;
            }
            if (bounds.StartRow < 1 || bounds.EndRow > MaxRow ||
                bounds.StartColumn < 1 || bounds.EndColumn > MaxColumn)
                throw new ArgumentException("address is outside the Excel grid.", "address");
            if (bounds.EndColumn < bounds.StartColumn || bounds.EndRow < bounds.StartRow)
                throw new ArgumentException("address end precedes its start.", "address");
            if (bounds.Cells > maxCells)
                throw new ArgumentException(
                    "range exceeds the " + maxCells + "-cell analysis limit.", "address");
            if (needHeaderPlusData && bounds.Rows < 2)
                throw new ArgumentException(
                    "range needs a header row plus at least one data row.", "address");
            return bounds;
        }

        // Row digits without int.Parse overflow: a 17-digit row is a
        // repairable ArgumentException, never an OverflowException.
        private static int ParseRow(string digits)
        {
            string trimmed = digits.TrimStart('0');
            int row;
            if (trimmed.Length == 0 || trimmed.Length > 7 ||
                !int.TryParse(trimmed, NumberStyles.None,
                    CultureInfo.InvariantCulture, out row))
                throw new ArgumentException(
                    "address row is outside the Excel grid.", "address");
            return row;
        }

        public static int ColumnIndex(string letters)
        {
            string cleanLetters = letters == null ? null
                : NormalizeFullwidth(letters.Trim()).ToUpperInvariant();
            if (cleanLetters == null ||
                !ColumnPattern.IsMatch(cleanLetters))
                throw new ArgumentException("column letters like F expected.", "letters");
            int index = 0;
            foreach (char c in cleanLetters)
                index = index * 26 + (c - 'A' + 1);
            if (index > MaxColumn)
                throw new ArgumentException("column is outside the Excel grid.", "letters");
            return index;
        }

        /// <summary>Inspected headers: non-empty, distinct, count must match
        /// the range width so a field can never point at the wrong column.</summary>
        public static List<string> ValidateHeaders(IList<string> headers, int expectedColumns)
        {
            if (headers == null || headers.Count == 0)
                throw new ArgumentException("inspected headers are required.", "headers");
            if (headers.Count > MaxHeaders)
                throw new ArgumentException("too many columns (max " + MaxHeaders + ").", "headers");
            if (expectedColumns > 0 && headers.Count != expectedColumns)
                throw new ArgumentException(
                    "header count " + headers.Count + " does not match range width " +
                    expectedColumns + "; re-inspect the sheet first.", "headers");
            var clean = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string header in headers)
            {
                if (string.IsNullOrWhiteSpace(header))
                    throw new ArgumentException("a header cell is empty.", "headers");
                string trimmed = header.Trim();
                if (trimmed.Length > 255)
                    throw new ArgumentException("header exceeds 255 characters.", "headers");
                // Same unsafe-text rule sheet/pivot/chart names get:
                // bidi overrides/isolates, BOM, DEL and lone
                // surrogates spoof the visible header (ZWNJ stays).
                if (DatabaseSpecParser.HasUnsafeText(trimmed))
                    throw new ArgumentException("header contains bidi-override or unpaired-surrogate characters.", "headers");
                if (!seen.Add(trimmed))
                    throw new ArgumentException("duplicate header: " + trimmed, "headers");
                clean.Add(trimmed);
            }
            return clean;
        }

        /// <summary>1-based position of a whitelisted header, or throw listing
        /// the real headers so the caller re-inspects instead of guessing.</summary>
        public static int FieldIndex(List<string> headers, string field, string param)
        {
            if (!string.IsNullOrWhiteSpace(field))
                for (int i = 0; i < headers.Count; i++)
                    if (string.Equals(headers[i], field.Trim(),
                            StringComparison.OrdinalIgnoreCase))
                        return i + 1;
            throw new ArgumentException(
                "field \"" + field + "\" is not a header. Headers: " +
                string.Join(", ", headers), param);
        }

        private static AnalysisPlan Plan(AnalysisOp op, string capability,
            string sheet, RangeBounds bounds)
        {
            var plan = new AnalysisPlan
            {
                Op = op,
                CapabilityId = capability,
                Sheet = sheet,
                Address = bounds.Address
            };
            plan.Args.Add(new KeyValuePair<string, string>("sheet", sheet));
            plan.Args.Add(new KeyValuePair<string, string>("address", bounds.Address));
            return plan;
        }

        private static void Arg(AnalysisPlan plan, string key, string value)
        {
            plan.Args.Add(new KeyValuePair<string, string>(key, value));
        }

        private static string Fa(string heading) { return "«" + heading + "»"; }

        // ---------- pivot / chart / table ----------

        private static readonly string[] PivotFunctions =
            { "sum", "average", "count", "min", "max" };

        /// <summary>خلاصه‌سازی (pivot): row fields + one value field with a
        /// whitelisted aggregation. Destination must be outside the source
        /// (checked again against the live sheet by the capability).</summary>
        public static AnalysisPlan Pivot(string sheet, string address,
            IList<string> headers, IList<string> rowFields, string valueField,
            string function, string destinationSheet, string destinationAddress,
            string name)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, true);
            var clean = ValidateHeaders(headers, bounds.Columns);
            if (rowFields == null || rowFields.Count == 0 || rowFields.Count > 4)
                throw new ArgumentException("pivot needs 1..4 row fields.", "rowFields");
            var rows = new List<string>();
            foreach (string field in rowFields)
            {
                // Canonical header spelling: matching is
                // case-insensitive, so Province+province is one
                // field twice, not two row fields.
                string canonical = clean[FieldIndex(clean, field,
                    "rowFields") - 1];
                if (rows.Exists(r => string.Equals(r, canonical,
                        StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("duplicate pivot row field: " + field, "rowFields");
                rows.Add(canonical);
            }
            // Canonical header spelling, like rowFields above: the
            // capability matches the real header, not caller casing.
            string canonicalValue = clean[FieldIndex(clean, valueField,
                "valueField") - 1];
            string fn = (function ?? "").Trim().ToLowerInvariant();
            if (Array.IndexOf(PivotFunctions, fn) < 0)
                throw new ArgumentException(
                    "pivot function must be one of: " + string.Join(", ", PivotFunctions),
                    "function");
            string destSheet = ValidateSheet(destinationSheet ?? sheet);
            var dest = ParseRange(destinationAddress, false);
            if (dest.Rows != 1 || dest.Columns != 1)
                throw new ArgumentException(
                    "pivot destination must be one cell (its top-left).",
                    "destinationAddress");
            if (string.Equals(destSheet, sheet, StringComparison.OrdinalIgnoreCase) &&
                dest.StartColumn <= bounds.EndColumn && dest.EndColumn >= bounds.StartColumn &&
                dest.StartRow <= bounds.EndRow && dest.EndRow >= bounds.StartRow)
                throw new ArgumentException(
                    "pivot destination is inside the source range.", "destinationAddress");
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64 ||
                name.IndexOfAny(new[] { '[', ']', '\'', '!' }) >= 0 ||
                DatabaseSpecParser.HasUnsafeText(name.Trim()))
                throw new ArgumentException(
                    "pivot name (1..64 plain-text chars, no [ ] ' !) is required.", "name");

            var plan = Plan(AnalysisOp.Pivot, "pivot.create", sheet, bounds);
            Arg(plan, "rowFields", new JArray(rows).ToString(
                Newtonsoft.Json.Formatting.None));
            Arg(plan, "valueField", canonicalValue);
            Arg(plan, "function", fn);
            Arg(plan, "destinationSheet", destSheet);
            Arg(plan, "destinationAddress",
                DatabaseCompiler.ColumnLetter(dest.StartColumn) + dest.StartRow);
            Arg(plan, "name", name.Trim());
            plan.PreviewFa = "جدول خلاصه (پیوت) از " + Fa(sheet) + " " + bounds.Address +
                ": سطرها بر اساس " + string.Join(" و ", rows.ConvertAll(Fa)) +
                "، مقدار " + Fa(canonicalValue) + " با " + AggregationNameFa(fn) +
                " در " + Fa(destSheet) + " " + plan.Arg("destinationAddress") + " ساخته می‌شود.";
            plan.PreviewEn = "Create pivot table from '" + sheet + "' " + bounds.Address +
                ": rows by " + string.Join(", ", rows) + ", " + fn + " of '" +
                canonicalValue + "', at '" + destSheet + "' " +
                plan.Arg("destinationAddress") + ".";
            plan.ReadbackChecksFa.Add("مجموع کل پیوت با مجموع منبع برابر است.");
            plan.ReadbackChecksFa.Add("عنوان‌های سطر پیوت با مقدارهای واقعی ستون منبع یکی است.");
            plan.ReadbackChecksEn.Add("Pivot grand total equals the source total.");
            plan.ReadbackChecksEn.Add("Pivot row labels match the distinct source values.");
            return plan;
        }

        private static readonly string[] ChartTypes = { "column", "bar", "line", "pie" };

        /// <summary>نمودار: category field + 1..6 value fields from the
        /// inspected headers. Pie takes exactly one value field (a pie of
        /// several series silently drops data in Excel).</summary>
        public static AnalysisPlan Chart(string sheet, string address,
            IList<string> headers, string categoryField, IList<string> valueFields,
            string chartType, string title, string name)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, true, MaxCapabilityCells);
            var clean = ValidateHeaders(headers, bounds.Columns);
            string canonicalCategory = clean[FieldIndex(clean,
                categoryField, "categoryField") - 1];
            if (valueFields == null || valueFields.Count == 0 || valueFields.Count > 6)
                throw new ArgumentException("chart needs 1..6 value fields.", "valueFields");
            var values = new List<string>();
            foreach (string field in valueFields)
            {
                string canonical = clean[FieldIndex(clean, field,
                    "valueFields") - 1];
                if (values.Exists(v => string.Equals(v, canonical,
                        StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("duplicate chart value field: " + field, "valueFields");
                values.Add(canonical);
            }
            if (values.Exists(v => string.Equals(v, canonicalCategory,
                    StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    "chart categoryField cannot also be a value field.",
                    "valueFields");
            string type = (chartType ?? "").Trim().ToLowerInvariant();
            if (Array.IndexOf(ChartTypes, type) < 0)
                throw new ArgumentException(
                    "chart type must be one of: " + string.Join(", ", ChartTypes), "chartType");
            if (type == "pie" && values.Count != 1)
                throw new ArgumentException(
                    "a pie chart takes exactly one value field.", "valueFields");
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64 ||
                DatabaseSpecParser.HasUnsafeText(name.Trim()))
                throw new ArgumentException("chart name (1..64 plain-text chars) is required.", "name");
            string cleanTitle = (title ?? "").Trim();
            if (cleanTitle.Length > 120 ||
                DatabaseSpecParser.HasUnsafeText(cleanTitle))
                throw new ArgumentException("chart title must be at most 120 plain-text characters.", "title");

            var plan = Plan(AnalysisOp.Chart, "chart.create", sheet, bounds);
            Arg(plan, "categoryField", canonicalCategory);
            Arg(plan, "valueFields", new JArray(values).ToString(
                Newtonsoft.Json.Formatting.None));
            Arg(plan, "type", type);
            Arg(plan, "title", cleanTitle);
            Arg(plan, "name", name.Trim());
            plan.PreviewFa = "نمودار " + ChartTypeFa(type) + " از " + Fa(sheet) + " " +
                bounds.Address + ": دسته‌ها " + Fa(canonicalCategory) + "، مقدارها " +
                string.Join(" و ", values.ConvertAll(Fa)) + " ساخته می‌شود.";
            plan.PreviewEn = "Create " + type + " chart from '" + sheet + "' " +
                bounds.Address + ": categories '" + canonicalCategory + "', values " +
                string.Join(", ", values) + ".";
            plan.ReadbackChecksFa.Add("نمودار با همین نام در ورق وجود دارد و منبعش همین محدوده است.");
            plan.ReadbackChecksFa.Add("تعداد دسته‌های نمودار با تعداد سطرهای داده برابر است.");
            plan.ReadbackChecksEn.Add("Chart exists with this name and this source range.");
            plan.ReadbackChecksEn.Add("Chart category count equals the data row count.");
            return plan;
        }

        private static string ChartTypeFa(string type)
        {
            switch (type)
            {
                case "bar": return "میله‌ای افقی";
                case "line": return "خطی";
                case "pie": return "دایره‌ای";
                default: return "ستونی";
            }
        }

        /// <summary>جدول اکسل (ListObject) روی محدوده موجود، با نام معتبر
        /// اکسل (حرف/زیرخط شروع، بدون فاصله) و سبک از فهرست مجاز.</summary>
        public static AnalysisPlan Table(string sheet, string address,
            IList<string> headers, string name, string style)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, true, MaxCapabilityCells);
            ValidateHeaders(headers, bounds.Columns);
            string cleanName = (name ?? "").Trim();
            // One defined/table-name rule everywhere: the
            // ASCII-only regex here rejected legal Persian
            // names yet allowed R1C1/RC/R/C/Print_Area that
            // Excel refuses at Apply.
            if (!OMNIX.Core.Context.HostGuards
                    .IsValidDefinedName(cleanName))
                throw new ArgumentException(
                    "table name must start with a letter/underscore, contain no spaces, " +
                    "and not look like a cell address (A1/R1C1, C, R, Print_Area).", "name");
            string cleanStyle = string.IsNullOrWhiteSpace(style)
                ? "TableStyleMedium2" : style.Trim();
            if (!Regex.IsMatch(cleanStyle,
                    @"^TableStyle(Light|Medium|Dark)([1-9]|1[0-9]|2[0-8])$"))
                throw new ArgumentException(
                    "style must be a built-in table style such as TableStyleMedium2.", "style");

            var plan = Plan(AnalysisOp.Table, "table.create", sheet, bounds);
            Arg(plan, "name", cleanName);
            Arg(plan, "style", cleanStyle);
            plan.PreviewFa = "محدوده " + Fa(sheet) + " " + bounds.Address +
                " به جدول اکسل " + Fa(cleanName) + " تبدیل می‌شود؛ داده‌ها جابه‌جا نمی‌شوند.";
            plan.PreviewEn = "Convert '" + sheet + "' " + bounds.Address +
                " to Excel table '" + cleanName + "'; no data moves.";
            plan.ReadbackChecksFa.Add("جدول با همین نام و محدوده وجود دارد و عنوان‌ها سر جایشان است.");
            plan.ReadbackChecksEn.Add("Table exists with this name/range and headers intact.");
            return plan;
        }

        // ---------- sort / filter ----------

        /// <summary>مرتب‌سازی: reorders rows, so the preview says so plainly
        /// and confirmation is mandatory. Header row is never sorted.</summary>
        public static AnalysisPlan Sort(string sheet, string address,
            IList<string> headers, string keyField, bool descending)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, true, MaxCapabilityCells);
            var clean = ValidateHeaders(headers, bounds.Columns);
            int key = FieldIndex(clean, keyField, "keyField");
            string canonicalKey = clean[key - 1];

            var plan = Plan(AnalysisOp.Sort, "sort.range", sheet, bounds);
            Arg(plan, "keyColumn", key.ToString(CultureInfo.InvariantCulture));
            Arg(plan, "keyField", canonicalKey);
            Arg(plan, "descending", descending ? "true" : "false");
            Arg(plan, "hasHeader", "true");
            plan.PreviewFa = "سطرهای " + Fa(sheet) + " " + bounds.Address + " بر اساس " +
                Fa(canonicalKey) + (descending ? " از بزرگ به کوچک" : " از کوچک به بزرگ") +
                " مرتب می‌شوند؛ ترتیب سطرها عوض می‌شود و سطر عنوان ثابت می‌ماند.";
            plan.PreviewEn = "Sort rows of '" + sheet + "' " + bounds.Address + " by '" +
                canonicalKey + "' " + (descending ? "descending" : "ascending") +
                "; row order changes, header row stays.";
            plan.ReadbackChecksFa.Add("ستون کلید یکدست مرتب است و خانه‌های خالی در آخرند.");
            plan.ReadbackChecksFa.Add("تعداد سطرها و مجموع ستون‌های عددی پیش و پس از مرتب‌سازی یکی است.");
            plan.ReadbackChecksEn.Add("Key column is monotonic with blanks last.");
            plan.ReadbackChecksEn.Add("Row count and numeric column sums are unchanged.");
            return plan;
        }

        /// <summary>فلتر: AutoFilter on one inspected field. Criteria is a
        /// literal/comparison from the user, bounded, never a formula.</summary>
        public static AnalysisPlan Filter(string sheet, string address,
            IList<string> headers, string field, string criteria)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, true, MaxCapabilityCells);
            var clean = ValidateHeaders(headers, bounds.Columns);
            int index = FieldIndex(clean, field, "field");
            string cleanCriteria = (criteria ?? "").Trim();
            // Cap the ESCAPED criteria Excel receives ("=" prefix,
            // ~* ~? ~~ doubling): 254 chars + one "*" passed the
            // raw cap and emitted a 257-char criteria.
            string escapedCriteria = "=" + cleanCriteria
                .Replace("~", "~~").Replace("*", "~*")
                .Replace("?", "~?");
            if (cleanCriteria.Length == 0 || escapedCriteria.Length > 255)
                throw new ArgumentException("filter criteria (1..255 chars after escaping) is required.", "criteria");
            if (DatabaseSpecParser.HasUnsafeText(cleanCriteria))
                throw new ArgumentException("filter criteria contains bidi-override or unpaired-surrogate characters.", "criteria");
            if (cleanCriteria.StartsWith("="))
                throw new ArgumentException("filter criteria must not be a formula.", "criteria");

            var plan = Plan(AnalysisOp.Filter, "filter.apply", sheet, bounds);
            Arg(plan, "field", index.ToString(CultureInfo.InvariantCulture));
            Arg(plan, "fieldName", clean[index - 1]);
            // Preview promises a LITERAL match; AutoFilter reads
            // * ? ~ as wildcards and a leading > < as comparison.
            // Escape wildcards (~* ~? ~~) and prefix "=" (exact
            // match) so احمد* / >100 filter literally as previewed.
            Arg(plan, "criteria", escapedCriteria);
            plan.PreviewFa = "در " + Fa(sheet) + " " + bounds.Address + " فقط سطرهایی نشان داده " +
                "می‌شوند که " + Fa(clean[index - 1]) + " آن‌ها «" + cleanCriteria +
                "» است؛ هیچ سطری حذف نمی‌شود.";
            plan.PreviewEn = "Filter '" + sheet + "' " + bounds.Address + " to rows where '" +
                clean[index - 1] + "' matches \"" + cleanCriteria + "\"; no rows are deleted.";
            plan.ReadbackChecksFa.Add("همه سطرهای نمایان شرط را دارند و سطر عنوان نمایان است.");
            plan.ReadbackChecksEn.Add("Every visible row matches the criteria; header visible.");
            return plan;
        }

        // ---------- conditional formatting / validation ----------

        /// <summary>قالب‌بندی شرطی روی یک ستون داده (بدون سطر عنوان):
        /// operator + numeric threshold + fill from a hex whitelist shape.</summary>
        public static AnalysisPlan ConditionalFormat(string sheet, string address,
            IList<string> headers, string field, string op, decimal threshold,
            string fillColor)
        {
            sheet = ValidateSheet(sheet);
            // Source may exceed the capability cap: only the emitted
            // data column is written, and that is capped below.
            var bounds = ParseRange(address, true);
            var clean = ValidateHeaders(headers, bounds.Columns);
            int index = FieldIndex(clean, field, "field");
            // Case-insensitive like every function name here
            // (pivot/aggregation fn); canonical spelling emitted.
            string cleanOp = (op ?? "").Trim();
            foreach (string known in new[]
                { "greaterThan", "lessThan", "equal" })
                if (string.Equals(cleanOp, known,
                        StringComparison.OrdinalIgnoreCase))
                    cleanOp = known;
            if (cleanOp != "greaterThan" && cleanOp != "lessThan" && cleanOp != "equal")
                throw new ArgumentException(
                    "operator must be greaterThan, lessThan or equal.", "op");
            if (threshold > 1000000000000000m || threshold < -1000000000000000m)
                throw new ArgumentException("threshold is outside the supported range.", "threshold");
            string color = string.IsNullOrWhiteSpace(fillColor) ? "#FFF2CC" : fillColor.Trim();
            if (!ColorPattern.IsMatch(color))
                throw new ArgumentException("fillColor must be #RRGGBB.", "fillColor");

            int column = bounds.StartColumn + index - 1;
            string dataAddress = DatabaseCompiler.ColumnLetter(column) +
                (bounds.StartRow + 1) + ":" + DatabaseCompiler.ColumnLetter(column) +
                bounds.EndRow;
            var plan = Plan(AnalysisOp.ConditionalFormat, "conditional.cell_value",
                sheet, ParseRange(dataAddress, false, MaxCapabilityCells));
            Arg(plan, "fieldName", clean[index - 1]);
            Arg(plan, "operator", cleanOp);
            Arg(plan, "minOrValue", threshold.ToString(CultureInfo.InvariantCulture));
            Arg(plan, "fillColor", color.ToUpperInvariant());
            string opFa = cleanOp == "greaterThan" ? "بزرگ‌تر از"
                : cleanOp == "lessThan" ? "کوچک‌تر از" : "برابر با";
            plan.PreviewFa = "خانه‌های " + Fa(clean[index - 1]) + " در " + Fa(sheet) + " " +
                dataAddress + " که " + opFa + " " +
                threshold.ToString(CultureInfo.InvariantCulture) +
                " باشند رنگی می‌شوند؛ مقدارها عوض نمی‌شوند.";
            plan.PreviewEn = "Highlight '" + clean[index - 1] + "' cells in '" + sheet + "' " +
                dataAddress + " that are " + cleanOp + " " +
                threshold.ToString(CultureInfo.InvariantCulture) + "; values unchanged.";
            plan.ReadbackChecksFa.Add("یک قاعده قالب‌بندی شرطی روی همین محدوده وجود دارد.");
            plan.ReadbackChecksEn.Add("One conditional-formatting rule exists on this range.");
            return plan;
        }

        /// <summary>اعتبارسنجی داده: list (choices, e.g. واحد پول افغانی/دالر),
        /// whole-number or decimal bounds. Inline list items may not contain
        /// commas/quotes — Excel would silently split them into choices.</summary>
        public static AnalysisPlan DataValidationList(string sheet, string address,
            IList<string> choices)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, false, MaxCapabilityCells);
            if (choices == null || choices.Count == 0 || choices.Count > 50)
                throw new ArgumentException("validation list needs 1..50 choices.", "choices");
            var clean = new List<string>();
            foreach (string choice in choices)
            {
                if (string.IsNullOrWhiteSpace(choice))
                    throw new ArgumentException("a validation choice is empty.", "choices");
                string item = choice.Trim();
                if (item.IndexOf(',') >= 0 || item.IndexOf('"') >= 0)
                    throw new ArgumentException(
                        "validation choice must not contain a comma or quote: " + item, "choices");
                if (DatabaseSpecParser.HasUnsafeText(item))
                    throw new ArgumentException(
                        "validation choice contains bidi-override or unpaired-surrogate characters.", "choices");
                // A choice starting with "=" makes the joined
                // inline source start with "=" (first item) and
                // Excel reads formula1 as a formula, not a list;
                // formula-looking choices are refused everywhere.
                if (item.StartsWith("="))
                    throw new ArgumentException(
                        "validation choice must not look like a formula: " + item, "choices");
                // Capability parity (ValidateValidationListSource):
                // a joined source starting +/@/- or carrying a DDE
                // pipe anywhere is refused at Apply, so the plan
                // must refuse it at planning, not after preview.
                if (item.IndexOf('|') >= 0 ||
                    (clean.Count == 0 &&
                     (item.StartsWith("+") || item.StartsWith("@") ||
                      item.StartsWith("-"))))
                    throw new ArgumentException(
                        "validation choice must not start with +/@/- or contain '|': " + item, "choices");
                // Excel list matching is case-insensitive and
                // افغانی/افغاني are one Dari word: duplicates under
                // folding are ambiguous dropdown entries.
                string folded = AccountingSemantics.FoldFa(item);
                if (clean.Exists(existing => string.Equals(
                        AccountingSemantics.FoldFa(existing), folded,
                        StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("duplicate validation choice: " + item, "choices");
                clean.Add(item);
            }
            string source = string.Join(",", clean);
            if (source.Length > 255)
                throw new ArgumentException(
                    "inline validation list exceeds Excel's 255 characters.", "choices");

            var plan = Plan(AnalysisOp.DataValidation, "validation.list", sheet, bounds);
            Arg(plan, "source", source);
            plan.PreviewFa = "در " + Fa(sheet) + " " + bounds.Address +
                " فقط این مقدارها پذیرفته می‌شوند: " + string.Join("، ", clean) + ".";
            plan.PreviewEn = "Restrict '" + sheet + "' " + bounds.Address +
                " to: " + string.Join(", ", clean) + ".";
            plan.ReadbackChecksFa.Add("فهرست انتخاب در خانه‌های محدوده دیده می‌شود.");
            plan.ReadbackChecksEn.Add("The dropdown list appears on the range.");
            return plan;
        }

        public static AnalysisPlan DataValidationNumber(string sheet, string address,
            bool wholeNumber, decimal min, decimal max)
        {
            sheet = ValidateSheet(sheet);
            var bounds = ParseRange(address, false, MaxCapabilityCells);
            if (min < -1000000000000000m || min > 1000000000000000m ||
                max < -1000000000000000m || max > 1000000000000000m)
                throw new ArgumentException(
                    "validation bounds must be within ±1e15 (capability limit).", "min");
            if (min > max)
                throw new ArgumentException("min must not exceed max.", "min");
            if (wholeNumber && (min != decimal.Truncate(min) || max != decimal.Truncate(max)))
                throw new ArgumentException(
                    "whole-number validation bounds must be whole numbers.", "min");
            // Capability parity: validation.whole_number/decimal
            // reads bounds through D(..., -1e15, 1e15); a decimal
            // extreme planned fine and threw at Apply.
            if (min < -1000000000000000m || max > 1000000000000000m)
                throw new ArgumentException(
                    "validation bounds must be within ±1000000000000000.", "min");

            var plan = Plan(AnalysisOp.DataValidation,
                wholeNumber ? "validation.whole_number" : "validation.decimal",
                sheet, bounds);
            Arg(plan, "min", min.ToString(CultureInfo.InvariantCulture));
            Arg(plan, "max", max.ToString(CultureInfo.InvariantCulture));
            plan.PreviewFa = "در " + Fa(sheet) + " " + bounds.Address + " فقط عدد" +
                (wholeNumber ? " صحیح" : "") + " بین " +
                min.ToString(CultureInfo.InvariantCulture) + " و " +
                max.ToString(CultureInfo.InvariantCulture) + " پذیرفته می‌شود.";
            plan.PreviewEn = "Restrict '" + sheet + "' " + bounds.Address + " to " +
                (wholeNumber ? "whole numbers" : "numbers") + " between " +
                min.ToString(CultureInfo.InvariantCulture) + " and " +
                max.ToString(CultureInfo.InvariantCulture) + ".";
            plan.ReadbackChecksFa.Add("ورود عدد بیرون از بازه رد می‌شود.");
            plan.ReadbackChecksEn.Add("Out-of-range entry is rejected.");
            return plan;
        }

        // ---------- lookup / aggregation formulas ----------

        /// <summary>کشیدن مقدار با INDEX/MATCH (سازگار با آفیس ۲۰۱۳)؛
        /// XLOOKUP هیچ‌وقت ساخته نمی‌شود، حتی در آفیس جدید، تا فایل در
        /// آفیس قدیمی هم باز شود.</summary>
        public static AnalysisPlan Lookup(string keyCell, string targetSheet,
            string matchColumn, string valueColumn, int dataStartRow, int dataEndRow,
            string valueHeadingFa)
        {
            keyCell = FormulaCatalog.ValidateCellReference(keyCell, "keyCell");
            string sheet = ValidateSheet(targetSheet);
            ColumnIndex(matchColumn);
            ColumnIndex(valueColumn);
            matchColumn = matchColumn.Trim().ToUpperInvariant();
            valueColumn = valueColumn.Trim().ToUpperInvariant();
            if (dataStartRow < 1 || dataEndRow < dataStartRow || dataEndRow > MaxRow)
                throw new ArgumentException("lookup data rows are invalid.", "dataStartRow");
            if ((long)(dataEndRow - dataStartRow + 1) > MaxCells)
                throw new ArgumentException("lookup range exceeds the cell limit.", "dataEndRow");

            string formula = FormulaCatalog.LookupValue(keyCell, sheet,
                matchColumn.ToUpperInvariant(), valueColumn.ToUpperInvariant(),
                dataStartRow, dataEndRow);
            var plan = new AnalysisPlan
            {
                Op = AnalysisOp.Lookup,
                CapabilityId = "formula.write",
                Sheet = sheet,
                // Ordered bounds even when the value column sits
                // left of the match column (F..B is not a range).
                Address = (ColumnIndex(matchColumn) <= ColumnIndex(valueColumn)
                        ? matchColumn.ToUpperInvariant()
                        : valueColumn.ToUpperInvariant()) + dataStartRow + ":" +
                    (ColumnIndex(matchColumn) <= ColumnIndex(valueColumn)
                        ? valueColumn.ToUpperInvariant()
                        : matchColumn.ToUpperInvariant()) + dataEndRow,
                Formula = formula
            };
            Arg(plan, "keyCell", keyCell);
            plan.PreviewFa = Fa(valueHeadingFa ?? "مقدار") + " خودکار از " + Fa(sheet) +
                " پیدا می‌شود (INDEX/MATCH)؛ اگر پیدا نشد خانه خالی می‌ماند.";
            plan.PreviewEn = "Look up the value from '" + sheet +
                "' with INDEX/MATCH; blank if not found.";
            plan.ReadbackChecksFa.Add("فرمول خانه INDEX/MATCH است و مقدارش با جستجوی دستی یکی است.");
            plan.ReadbackChecksEn.Add("Cell formula is INDEX/MATCH and matches a manual lookup.");
            return plan;
        }

        private static readonly string[] AggregationFunctions =
            { "sum", "average", "count", "min", "max", "median" };

        public static string AggregationNameFa(string function)
        {
            switch ((function ?? "").Trim().ToLowerInvariant())
            {
                case "sum": return "مجموع";
                case "average": return "میانگین";
                case "count": return "تعداد";
                case "min": return "کم‌ترین";
                case "max": return "بیش‌ترین";
                case "median": return "میانه";
                default: return function ?? "";
            }
        }

        /// <summary>
        /// Aggregation formula over one column, optionally separated by a
        /// currency column so AFN and USD never mix. Empty/no-match shows
        /// blank, never 0 or #DIV/0!. MIN/MAX/MEDIAN with criteria use
        /// AGGREGATE (Office 2010+) because MINIFS/MAXIFS need newer Office.
        /// </summary>
        public static string AggregationFormula(string function, string sheet,
            string column, int dataStartRow, int dataEndRow,
            string currencyColumn, string currency)
        {
            string fn = (function ?? "").Trim().ToLowerInvariant();
            if (Array.IndexOf(AggregationFunctions, fn) < 0)
                throw new ArgumentException(
                    "aggregation must be one of: " +
                    string.Join(", ", AggregationFunctions), "function");
            sheet = ValidateSheet(sheet);
            ColumnIndex(column);
            column = column.Trim().ToUpperInvariant();
            if (dataStartRow < 1 || dataEndRow < dataStartRow || dataEndRow > MaxRow)
                throw new ArgumentException("aggregation data rows are invalid.", "dataStartRow");
            string range = FormulaCatalog.Range(sheet, column.ToUpperInvariant(),
                dataStartRow, dataEndRow);
            bool separated = !string.IsNullOrWhiteSpace(currencyColumn);
            if (separated != !string.IsNullOrWhiteSpace(currency))
                throw new ArgumentException(
                    "currencyColumn and currency must be given together.", "currency");
            if (!separated)
            {
                switch (fn)
                {
                    case "sum": return "=SUM(" + range + ")";
                    case "count": return "=COUNT(" + range + ")";
                    case "average":
                        return "=IF(COUNT(" + range + ")=0,\"\",AVERAGE(" + range + "))";
                    case "min":
                        return "=IF(COUNT(" + range + ")=0,\"\",MIN(" + range + "))";
                    case "max":
                        return "=IF(COUNT(" + range + ")=0,\"\",MAX(" + range + "))";
                    default:
                        return "=IF(COUNT(" + range + ")=0,\"\",MEDIAN(" + range + "))";
                }
            }
            ColumnIndex(currencyColumn);
            currencyColumn = currencyColumn.Trim().ToUpperInvariant();
            // Currency criteria on the amount column itself can
            // never match a number: the separated total would be
            // silently blank/0 instead of a planning error.
            if (currencyColumn == column)
                throw new ArgumentException(
                    "currencyColumn must differ from the value column.",
                    "currencyColumn");
            // Normalise افغانی/دالر to the stored choice label the caller
            // passes; criteria escaping is FormulaCatalog's job.
            string currencyRange = FormulaCatalog.Range(sheet,
                currencyColumn.ToUpperInvariant(), dataStartRow, dataEndRow);
            var criteria = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(
                    currencyColumn.ToUpperInvariant(), currency.Trim())
            };
            switch (fn)
            {
                case "sum":
                    return FormulaCatalog.SumIfs(sheet, column.ToUpperInvariant(),
                        dataStartRow, dataEndRow, criteria, true);
                case "count":
                    // COUNT(range) counts numbers only; the separated
                    // count must not count blank/text amounts either.
                    return "=SUMPRODUCT(ISNUMBER(" + range + ")*(" +
                        currencyRange + "=" +
                        QuoteLiteral(currency.Trim()) + "))";
                case "average":
                    return FormulaCatalog.AverageIfs(sheet, column.ToUpperInvariant(),
                        dataStartRow, dataEndRow, criteria, true);
                default:
                    // AGGREGATE array forms (14=LARGE, 15=SMALL,
                    // 16=PERCENTILE.INC; option 6 ignores the #DIV/0!
                    // produced for non-matching rows). MAX via LARGE k=1,
                    // MIN via SMALL k=1, MEDIAN via percentile 0.5 — the
                    // 1..13 AGGREGATE functions do not process arrays.
                    int aggregateFn = fn == "max" ? 14 : fn == "min" ? 15 : 16;
                    string k = fn == "median" ? "0.5" : "1";
                    // Blank amounts on matching rows must not enter as
                    // 0 (MIN/MEDIAN, and MAX over negatives), and a
                    // currency with rows but no number shows blank,
                    // not AGGREGATE's #NUM!: divide by
                    // (match AND ISNUMBER) so blanks become ignored
                    // #DIV/0!, and guard on the numeric-match count.
                    string match = currencyRange + "=" +
                        QuoteLiteral(currency.Trim());
                    // IFERROR: one error cell in the currency column
                    // poisoned the guard (and with it the whole
                    // min/max/median) though AGGREGATE option 6
                    // already ignores that row in the value array.
                    string guard = "SUMPRODUCT(ISNUMBER(" + range +
                        ")*(IFERROR((" + match + "),0)))";
                    return "=IF(" + guard + "=0,\"\",AGGREGATE(" + aggregateFn +
                        ",6," + range + "/((" + match + ")*ISNUMBER(" + range +
                        "))," + k + "))";
            }
        }

        private static string QuoteLiteral(string value)
        {
            // Chunked: one formula string literal is capped at 255
            // characters, so a long currency label must be joined.
            return FormulaCatalog.TextLiteral(value);
        }

        public static AnalysisPlan Aggregation(string function, string sheet,
            string column, int dataStartRow, int dataEndRow,
            string currencyColumn, string currency, string headingFa)
        {
            string formula = AggregationFormula(function, sheet, column,
                dataStartRow, dataEndRow, currencyColumn, currency);
            var plan = new AnalysisPlan
            {
                Op = AnalysisOp.Aggregation,
                CapabilityId = "formula.write",
                Sheet = ValidateSheet(sheet),
                Address = column.Trim().ToUpperInvariant() + dataStartRow + ":" +
                          column.Trim().ToUpperInvariant() + dataEndRow,
                Formula = formula
            };
            Arg(plan, "function", function.Trim().ToLowerInvariant());
            if (!string.IsNullOrWhiteSpace(currency))
                Arg(plan, "currency", currency.Trim());
            plan.PreviewFa = AggregationNameFa(function) + " " + Fa(headingFa ?? column) +
                (string.IsNullOrWhiteSpace(currency)
                    ? "" : " فقط برای «" + currency.Trim() + "»") +
                " در " + Fa(plan.Sheet) + " " + plan.Address + " حساب می‌شود.";
            plan.PreviewEn = AggregationNameFa(function) == function
                ? function + " over '" + plan.Sheet + "' " + plan.Address + "."
                : "Compute the " + function.Trim().ToLowerInvariant() + " over '" +
                  plan.Sheet + "' " + plan.Address +
                  (string.IsNullOrWhiteSpace(currency)
                      ? "." : " for " + currency.Trim() + " rows only.");
            plan.ReadbackChecksFa.Add("مقدار فرمول با حساب دستی روی چند سطر نمونه یکی است.");
            plan.ReadbackChecksEn.Add("Formula value matches a hand check on sample rows.");
            return plan;
        }

        // ---------- extra catalogue patterns (docs/skills/tests share) ----------

        /// <summary>Patterns beyond FormulaCatalogue.Patterns(): guarded
        /// extremes/median, currency-separated totals, percent-of-total,
        /// running total, rank and distinct count — all Office 2013.</summary>
        public static List<FormulaCatalogue.Pattern> ExtraPatterns()
        {
            return new List<FormulaCatalogue.Pattern>
            {
                Pattern("summary", "Guarded minimum", "کم‌ترین",
                    AggregationFormula("min", "فروش", "F", 5, 204, null, null),
                    "Blank on empty range instead of a misleading 0."),
                Pattern("summary", "Guarded maximum", "بیش‌ترین",
                    AggregationFormula("max", "فروش", "F", 5, 204, null, null),
                    "Blank on empty range instead of a misleading 0."),
                Pattern("summary", "Guarded median", "میانه",
                    AggregationFormula("median", "فروش", "F", 5, 204, null, null),
                    "Median resists one huge sale skewing the average."),
                Pattern("summary", "AFN-only total", "مجموع افغانی",
                    AggregationFormula("sum", "فروش", "F", 5, 204, "G", "افغانی"),
                    "SUMIFS by currency column; USD rows never enter."),
                Pattern("summary", "USD-only total", "مجموع دالر",
                    AggregationFormula("sum", "فروش", "F", 5, 204, "G", "دالر"),
                    "Separate total per currency, never a mixed sum."),
                Pattern("summary", "Currency-separated maximum", "بیش‌ترین افغانی",
                    AggregationFormula("max", "فروش", "F", 5, 204, "G", "افغانی"),
                    "AGGREGATE instead of MAXIFS (newer Office only)."),
                Pattern("shop", "Percent of total", "فیصد از مجموع",
                    FormulaCatalogue.GuardedDivision("$F5", "$F$205"),
                    "Row share of the grand total; zero-guarded, % format."),
                Pattern("shop", "Running total", "مجموع جاری",
                    "=IF(COUNT($F5)=0,\"\",SUM($F$5:$F5))",
                    "Anchored start, relative end: fill-down accumulates."),
                Pattern("shop", "Rank in column", "رتبه",
                    "=IF(COUNT($F5)=0,\"\",RANK.EQ($F5,$F$5:$F$204,0))",
                    "RANK.EQ is Office 2010+; ties share a rank."),
                Pattern("summary", "Distinct count", "تعداد یکتا",
                    FormulaCatalog.DistinctCount("فروش", "B", 5, 204),
                    "Unique customers/items without UNIQUE (newer Office); " +
                    "equality-based, so * ? in names and >255-char values " +
                    "count correctly where COUNTIF would not.")
            };
        }

        private static FormulaCatalogue.Pattern Pattern(string domain, string en,
            string fa, string excel, string note)
        {
            return new FormulaCatalogue.Pattern
            {
                Domain = domain, NameEn = en, NameFa = fa,
                SpecFormula = null, ExcelExample = excel, Note = note
            };
        }

        // ---------- readback verifiers (pure) ----------

        /// <summary>Excel sort order check: non-blank keys monotonic in the
        /// chosen direction, blanks only at the end (both directions).</summary>
        public static bool VerifySorted(IList<decimal?> keys, bool descending)
        {
            if (keys == null) return false;
            bool seenBlank = false;
            decimal? previous = null;
            foreach (decimal? key in keys)
            {
                if (key == null) { seenBlank = true; continue; }
                if (seenBlank) return false;
                if (previous != null &&
                    (descending ? key.Value > previous.Value
                                : key.Value < previous.Value))
                    return false;
                previous = key;
            }
            return true;
        }

        /// <summary>Visible rows after a text filter all match the criteria
        /// (case-insensitive, trimmed — how Excel compares text criteria).</summary>
        public static bool VerifyFilterVisible(IList<string> visibleValues, string criteria)
        {
            if (visibleValues == null || criteria == null) return false;
            foreach (string value in visibleValues)
                if (!string.Equals((value ?? "").Trim(), criteria.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }

        /// <summary>Pivot/aggregation readback: observed total equals the
        /// independently computed source total within currency precision.</summary>
        public static bool VerifyTotal(decimal expected, decimal observed,
            MoneyCurrency currency)
        {
            return MoneyMath.Round(expected, currency) ==
                   MoneyMath.Round(observed, currency);
        }
    }

    public enum MoneyCurrency { Afn, Usd }

    /// <summary>
    /// Pure money math: Excel-ROUND semantics (half away from zero) at
    /// currency precision (AFN whole, USD cents), largest-remainder
    /// allocation so displayed parts sum exactly to the displayed total,
    /// and currency separation so AFN and USD are never added together.
    /// Decimal throughout — binary double is how 0.1+0.2 style drift
    /// enters a ledger.
    /// </summary>
    public static class MoneyMath
    {
        public static int Decimals(MoneyCurrency currency)
        {
            // Fail closed: an out-of-range enum cast must not silently
            // become AFN whole-unit money.
            if (currency == MoneyCurrency.Usd) return 2;
            if (currency == MoneyCurrency.Afn) return 0;
            throw new ArgumentException("unknown currency: " + (int)currency, "currency");
        }

        public static string LabelFa(MoneyCurrency currency)
        {
            if (currency == MoneyCurrency.Usd) return "دالر";
            if (currency == MoneyCurrency.Afn) return "افغانی";
            throw new ArgumentException("unknown currency: " + (int)currency, "currency");
        }

        public static bool TryParseCurrency(string text, out MoneyCurrency currency)
        {
            currency = MoneyCurrency.Afn;
            if (string.IsNullOrWhiteSpace(text)) return false;
            // Arabic-keyboard spellings are the same words
            // (افغانى/دلار امريكايى, ZWNJ-joined دالر‌امریکایی):
            // fold before matching, like status choices do.
            string folded = string.Join(" ",
                AccountingSemantics.FoldFa(text.Trim())
                    .Split(new[] { ' ' },
                        StringSplitOptions.RemoveEmptyEntries));
            switch (folded.ToLowerInvariant())
            {
                case "afn": case "افغانی": case "افغاني": case "afghani":
                case "؋":
                    currency = MoneyCurrency.Afn; return true;
                case "usd": case "دالر": case "دلار": case "dollar":
                case "$": case "دالر امریکایی": case "دلار امریکایی":
                    currency = MoneyCurrency.Usd; return true;
                default: return false;
            }
        }

        /// <summary>Excel ROUND(value, digits): half away from zero.
        /// Negative digits round left of the decimal point
        /// (ROUND(1250,-2)=1300), which Math.Round(decimal,int)
        /// refuses, so scale through a power of ten instead.</summary>
        public static decimal RoundExcel(decimal value, int digits)
        {
            if (digits < -10 || digits > 10)
                throw new ArgumentException("digits must be -10..10.", "digits");
            if (digits >= 0)
                return Math.Round(value, digits, MidpointRounding.AwayFromZero);
            decimal factor = 1m;
            for (int i = 0; i < -digits; i++) factor *= 10m;
            return Math.Round(value / factor, 0,
                MidpointRounding.AwayFromZero) * factor;
        }

        public static decimal Round(decimal value, MoneyCurrency currency)
        {
            return RoundExcel(value, Decimals(currency));
        }

        public sealed class MoneyRow
        {
            public MoneyCurrency Currency;
            public decimal Amount;
        }

        /// <summary>Totals keyed by currency; a mixed ledger yields two
        /// totals, never one meaningless mixed number.</summary>
        public static Dictionary<MoneyCurrency, decimal> SumByCurrency(
            IEnumerable<MoneyRow> rows)
        {
            var totals = new Dictionary<MoneyCurrency, decimal>();
            if (rows == null) return totals;
            foreach (MoneyRow row in rows)
            {
                if (row == null) continue;
                decimal current;
                totals.TryGetValue(row.Currency, out current);
                totals[row.Currency] = current + Round(row.Amount, row.Currency);
            }
            return totals;
        }

        /// <summary>Single-currency total or throw: callers that display
        /// one number must prove the ledger is not mixed.</summary>
        public static decimal RequireSingleCurrencyTotal(IEnumerable<MoneyRow> rows,
            out MoneyCurrency currency)
        {
            var totals = SumByCurrency(rows);
            if (totals.Count != 1)
                throw new InvalidOperationException(
                    "ledger has " + totals.Count + " currencies; " +
                    "show one total per currency instead of mixing AFN and USD.");
            foreach (var pair in totals)
            {
                currency = pair.Key;
                return pair.Value;
            }
            currency = MoneyCurrency.Afn;
            return 0m;
        }

        /// <summary>
        /// Split a total by weights at currency precision (largest
        /// remainder): parts always sum exactly to the rounded total,
        /// e.g. allocating a fuel delivery cost across pumps.
        /// </summary>
        public static decimal[] Allocate(decimal total, IList<decimal> weights,
            MoneyCurrency currency)
        {
            if (weights == null || weights.Count == 0)
                throw new ArgumentException("weights are required.", "weights");
            decimal maxWeight = 0m;
            foreach (decimal weight in weights)
            {
                if (weight < 0m)
                    throw new ArgumentException("weights must not be negative.", "weights");
                if (weight > maxWeight) maxWeight = weight;
            }
            if (maxWeight <= 0m)
                throw new ArgumentException("at least one weight must be positive.", "weights");
            // Normalize by the largest weight first: summing raw
            // weights overflowed decimal for huge-but-equal weights
            // whose allocation is trivially even.
            var normalized = new decimal[weights.Count];
            decimal weightSum = 0m;
            for (int i = 0; i < weights.Count; i++)
            {
                normalized[i] = weights[i] / maxWeight;
                weightSum += normalized[i];
            }
            int decimals = Decimals(currency);
            decimal scale = decimals == 0 ? 1m : 100m;
            decimal roundedTotal = Round(total, currency);
            decimal unitsDecimal = roundedTotal * scale;
            if (unitsDecimal > long.MaxValue || unitsDecimal < long.MinValue)
                throw new ArgumentOutOfRangeException("total",
                    "total is beyond the allocatable unit range.");
            long totalUnits = (long)unitsDecimal;
            int n = weights.Count;
            var units = new long[n];
            var remainders = new decimal[n];
            long assigned = 0;
            for (int i = 0; i < n; i++)
            {
                decimal exact = totalUnits * normalized[i] / weightSum;
                // Floor toward negative infinity so negative totals also
                // distribute their remainder units consistently.
                long floor = (long)Math.Floor(exact);
                units[i] = floor;
                remainders[i] = exact - floor;
                assigned += floor;
            }
            long leftover = totalUnits - assigned; // 0 <= leftover < n
            var order = new List<int>();
            for (int i = 0; i < n; i++) order.Add(i);
            order.Sort(delegate(int a, int b)
            {
                int byRemainder = remainders[b].CompareTo(remainders[a]);
                return byRemainder != 0 ? byRemainder : a.CompareTo(b);
            });
            for (long k = 0; k < leftover; k++) units[order[(int)k]]++;
            var parts = new decimal[n];
            for (int i = 0; i < n; i++) parts[i] = units[i] / scale;
            return parts;
        }

        /// <summary>Convert only with an explicit positive rate (نرخ دالر
        /// is an input cell, never a buried constant). Same-currency
        /// "conversion" returns the rounded amount unchanged.</summary>
        public static decimal Convert(decimal amount, MoneyCurrency from,
            MoneyCurrency to, decimal rate)
        {
            Decimals(from); Decimals(to); // reject invalid enum casts
            if (from == to) return Round(amount, to);
            if (rate <= 0m)
                throw new ArgumentException(
                    "exchange rate must be positive; type the نرخ in an input cell.", "rate");
            // rate = AFN per 1 USD.
            decimal converted = from == MoneyCurrency.Usd
                ? amount * rate
                : amount / rate;
            return Round(converted, to);
        }

        /// <summary>Guarded percent change: null (blank) when the base is
        /// zero, matching the guarded-division formula shape.</summary>
        public static decimal? PercentChange(decimal oldValue, decimal newValue)
        {
            if (oldValue == 0m) return null;
            return (newValue - oldValue) / Math.Abs(oldValue);
        }

        /// <summary>Weighted average (e.g. average نرخ weighted by grams);
        /// null when total weight is zero.</summary>
        public static decimal? WeightedAverage(IList<decimal> values,
            IList<decimal> weights)
        {
            if (values == null || weights == null || values.Count != weights.Count ||
                values.Count == 0)
                throw new ArgumentException("values/weights must be same non-zero length.");
            decimal maxWeight = 0m;
            for (int i = 0; i < weights.Count; i++)
            {
                if (weights[i] < 0m)
                    throw new ArgumentException("weights must not be negative.", "weights");
                if (weights[i] > maxWeight) maxWeight = weights[i];
            }
            if (maxWeight == 0m) return null;
            try
            {
                decimal weighted = 0m, weightSum = 0m;
                for (int i = 0; i < values.Count; i++)
                {
                    weighted += values[i] * weights[i];
                    weightSum += weights[i];
                }
                return weighted / weightSum;
            }
            catch (OverflowException)
            {
                // Huge values/weights overflowed the exact path
                // although the average itself is in range (equal
                // huge values average to themselves). Normalise
                // weights (as Allocate does) and sum value*ratio
                // terms, each bounded by its own value.
                decimal weightSum = 0m;
                for (int i = 0; i < weights.Count; i++)
                    weightSum += weights[i] / maxWeight;
                decimal mean = 0m;
                for (int i = 0; i < values.Count; i++)
                    mean += values[i] *
                        ((weights[i] / maxWeight) / weightSum);
                return mean;
            }
        }
    }

    /// <summary>
    /// Jalali month grouping for reports/pivots (گزارش ماهانه): month keys
    /// that sort chronologically as text, month ranges, and month
    /// arithmetic with day clamping (۳۱ سنبله + ۱ ماه = ۳۰ میزان, never an
    /// invalid ۳۱ میزان). Built on JalaliCalendar's exact conversion.
    /// </summary>
    public static class JalaliGrouping
    {
        /// <summary>"1403/07" — zero-padded so text sort = chronological.</summary>
        public static string MonthKey(int year, int month)
        {
            if (!JalaliCalendar.IsValid(year, month, 1))
                throw new ArgumentException("invalid Jalali year/month: " + year + "/" + month);
            return year.ToString("0000", CultureInfo.InvariantCulture) + "/" +
                   month.ToString("00", CultureInfo.InvariantCulture);
        }

        public static string MonthKeyOf(string jalaliDate)
        {
            int y, m, d;
            if (!JalaliCalendar.TryParse(jalaliDate, out y, out m, out d))
                throw new ArgumentException("invalid Jalali date: " + jalaliDate);
            return MonthKey(y, m);
        }

        public static bool TryParseMonthKey(string key, out int year, out int month)
        {
            year = month = 0;
            if (string.IsNullOrWhiteSpace(key)) return false;
            // Same separators and paste artefacts TryParse accepts
            // for full dates (bidi marks, fullwidth ／－．).
            string[] parts = JalaliCalendar.NormalizeDigits(key
                .Trim('\uFEFF', '\u200C', '\u200B', '\u200D',
                    '\u200E', '\u200F', '\u061C',
                    '\u2066', '\u2067', '\u2068', '\u2069',
                    ' ', '\t')
                .Trim()
                .Replace('／', '/').Replace('－', '-')
                .Replace('．', '.'))
                .Split('/', '-', '.');
            if (parts.Length != 2) return false;
            if (parts[0].Length != 4 || parts[1].Length == 0 ||
                parts[1].Length > 2) return false;
            foreach (string part in parts)
            {
                foreach (char c in part)
                    if (c < '0' || c > '9') return false;
            }
            int parsedYear, parsedMonth;
            if (!int.TryParse(parts[0], out parsedYear) ||
                !int.TryParse(parts[1], out parsedMonth) ||
                !JalaliCalendar.IsValid(parsedYear, parsedMonth, 1))
                return false;
            year = parsedYear; month = parsedMonth;
            return true;
        }

        /// <summary>First/last day of a Jalali month, as Jalali strings.</summary>
        public static void MonthRange(int year, int month,
            out string firstDay, out string lastDay)
        {
            int days = JalaliCalendar.DaysInMonth(year, month); // validates
            firstDay = JalaliCalendar.Format(year, month, 1);
            lastDay = JalaliCalendar.Format(year, month, days);
        }

        /// <summary>Add months with day clamping to the target month's
        /// length; result must stay in the supported 1200..1600 range.</summary>
        public static string AddMonths(string jalaliDate, int months)
        {
            int y, m, d;
            if (!JalaliCalendar.TryParse(jalaliDate, out y, out m, out d))
                throw new ArgumentException("invalid Jalali date: " + jalaliDate);
            long totalMonths = (long)y * 12 + (m - 1) + months;
            long newYear = totalMonths / 12;
            long newMonth = totalMonths % 12;
            if (newMonth < 0) { newMonth += 12; newYear--; }
            if (newYear < 1200 || newYear > 1600)
                throw new ArgumentOutOfRangeException("months",
                    "result leaves the supported Jalali range 1200..1600.");
            int ry = (int)newYear, rm = (int)newMonth + 1;
            int rd = Math.Min(d, JalaliCalendar.DaysInMonth(ry, rm));
            return JalaliCalendar.Format(ry, rm, rd);
        }

        /// <summary>Dari month heading for a report column, e.g.
        /// «میزان ۱۴۰۳» with ASCII digits kept for sortability in keys.</summary>
        public static string MonthHeadingFa(int year, int month)
        {
            if (!JalaliCalendar.IsValid(year, month, 1))
                throw new ArgumentException("invalid Jalali year/month: " + year + "/" + month);
            return JalaliCalendar.MonthNamesFa[month - 1] + " " +
                   year.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Converts a validated AnalysisPlan to the exact
    /// execute_office_capability argument shape ({capability, args}).
    /// Planner Args are preview-oriented strings and do NOT match the
    /// capability descriptors verbatim (pivot rowFields/valueField,
    /// sort keyField, filter fieldName are preview metadata), so this
    /// adapter restructures them: pivot/chart fields become arrays/
    /// objects (chart categoryField/valueFields ARE capability
    /// arguments — dropping them plotted the whole range instead of
    /// the approved selection), preview-only keys are dropped,
    /// numeric/boolean strings become typed JSON values. Field lists
    /// travel JSON-encoded so a header containing a comma survives.
    /// formula.write plans (lookup/aggregation) have no capability id
    /// and no destination cell, so they fail closed here instead of
    /// guessing where the formula belongs. Pure; no Office access.
    /// The caller must still run the normal preview/confirmation path
    /// (plan.RequiresConfirmation) before executing the result.</summary>
    public static class ExcelAnalysisCapabilityAdapter
    {
        public static JObject ToCapabilityJson(AnalysisPlan plan)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            if (plan.CapabilityId == "formula.write" ||
                string.IsNullOrWhiteSpace(plan.CapabilityId))
                throw new InvalidOperationException(
                    "formula.write plans carry a formula with no destination " +
                    "cell; they cannot become a capability call. Route them " +
                    "through insert_formula with an explicit target instead.");
            var args = new JObject();
            foreach (var pair in plan.Args)
            {
                switch (pair.Key)
                {
                    // Preview-only metadata, not capability arguments.
                    case "keyField":
                    case "fieldName":
                    case "valueField":
                    case "function":
                        break;
                    case "categoryField":
                        args["categoryField"] = pair.Value;
                        break;
                    case "valueFields":
                        // Chart selection is a real capability argument;
                        // a pivot plan's valueFields never reaches here
                        // (it is rebuilt from valueField/function below).
                        if (plan.CapabilityId == "chart.create")
                            args["valueFields"] =
                                new JArray(ParseFieldList(pair.Value));
                        break;
                    case "rowFields":
                        args["rowFields"] =
                            new JArray(ParseFieldList(pair.Value));
                        break;
                    case "keyColumn":
                    case "field":
                        args[pair.Key] = int.Parse(pair.Value,
                            CultureInfo.InvariantCulture);
                        break;
                    case "descending":
                    case "hasHeader":
                        args[pair.Key] = pair.Value == "true";
                        break;
                    case "min":
                    case "max":
                    case "minOrValue":
                        args[pair.Key] = decimal.Parse(pair.Value,
                            CultureInfo.InvariantCulture);
                        break;
                    default:
                        args[pair.Key] = pair.Value;
                        break;
                }
            }
            if (plan.CapabilityId == "pivot.create")
            {
                string valueField = plan.Arg("valueField");
                string function = plan.Arg("function");
                if (string.IsNullOrWhiteSpace(valueField) ||
                    string.IsNullOrWhiteSpace(function))
                    throw new InvalidOperationException(
                        "pivot plan is missing valueField/function.");
                args["valueFields"] = new JArray(new JObject
                {
                    { "field", valueField },
                    { "function", function }
                });
            }
            return new JObject
            {
                { "capability", plan.CapabilityId },
                { "args", args }
            };
        }

        // Planner field lists are JSON arrays (a header may contain a
        // comma); a hand-built plan's comma-joined list still parses.
        private static List<string> ParseFieldList(string value)
        {
            string text = (value ?? "").Trim();
            if (text.StartsWith("["))
            {
                var parsed = JArray.Parse(text);
                var fields = new List<string>();
                foreach (var token in parsed)
                    fields.Add(token.ToString());
                return fields;
            }
            var split = new List<string>();
            foreach (string field in text.Split(','))
                if (field.Trim().Length > 0) split.Add(field.Trim());
            return split;
        }
    }
}
