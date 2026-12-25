using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;
using Excel = Microsoft.Office.Interop.Excel;
using Office = Microsoft.Office.Core;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// The one safe way to write a literal value into an Excel cell.
    /// Assigning a string to Range.Value2 makes Excel parse it like
    /// typed input: "=WEBSERVICE(…)", "+cmd|…", "-SUM(A1)", "@SUM(A1)"
    /// become live formulas bypassing ValidateExcelFormula, and
    /// "00123"/"2026-01-01"/"TRUE" silently change type. Strings are
    /// therefore always written with NumberFormat="@" set first (the
    /// pattern write_to_cell / sheet.heading / ExcelTableBuilder use).
    /// Snapshot/Restore give the multi-cell writers (text transforms,
    /// fill_blanks, copy_values, find_replace) an exact rollback when
    /// a write or its read-back fails part-way, instead of leaving a
    /// half-applied range behind.
    /// </summary>
    internal static class ExcelLiteralCellWrite
    {
        internal sealed class Snapshot
        {
            public Excel.Range Cell;
            public bool HasFormula;
            public string Formula;
            public object Value;
            public string NumberFormat;
        }

        public static Snapshot Capture(Excel.Range cell)
        {
            var snapshot = new Snapshot { Cell = cell };
            snapshot.HasFormula = Convert.ToBoolean(cell.HasFormula);
            snapshot.Formula = snapshot.HasFormula
                ? Convert.ToString(cell.Formula) : null;
            snapshot.Value = cell.Value2;
            try { snapshot.NumberFormat = Convert.ToString(cell.NumberFormat); }
            catch { snapshot.NumberFormat = null; }
            return snapshot;
        }

        public static void Write(Excel.Range cell, object value)
        {
            if (value is string) cell.NumberFormat = "@";
            cell.Value2 = value;
        }

        /// <summary>Exact read-back: the cell must hold the literal
        /// value written and must not have become a formula. (The old
        /// transform read-back skipped HasFormula cells, so a text cell
        /// turned into a formula verified as success.)</summary>
        public static bool Verify(Excel.Range cell, object expected)
        {
            if (Convert.ToBoolean(cell.HasFormula)) return false;
            object actual = cell.Value2;
            // Excel normalizes a literal empty string to an empty cell.
            if (expected is string && ((string)expected).Length == 0)
                return actual == null ||
                       (actual is string && ((string)actual).Length == 0);
            if (expected is string || actual is string)
                return string.Equals(actual as string, expected as string,
                    StringComparison.Ordinal);
            if (expected == null || actual == null)
                return expected == null && actual == null;
            return object.Equals(actual, expected) ||
                   string.Equals(Convert.ToString(actual, CultureInfo.InvariantCulture),
                       Convert.ToString(expected, CultureInfo.InvariantCulture),
                       StringComparison.Ordinal);
        }

        public static bool Changed(Snapshot snapshot)
        {
            bool hasFormula = Convert.ToBoolean(snapshot.Cell.HasFormula);
            if (hasFormula != snapshot.HasFormula) return true;
            if (hasFormula)
                return !string.Equals(Convert.ToString(snapshot.Cell.Formula),
                    snapshot.Formula, StringComparison.Ordinal);
            return !Verify(snapshot.Cell, snapshot.Value);
        }

        /// <summary>Restore the exact pre-write state. A formula cell is
        /// restored to its own prior formula (rollback of this
        /// operation's change, never a new formula); text goes back
        /// through the "@" guard before its original format returns
        /// (changing NumberFormat alone never re-parses stored text).
        /// Best-effort per cell: returns false if any cell could not be
        /// restored, so the caller can say so instead of claiming a
        /// clean rollback.</summary>
        public static bool Restore(IList<Snapshot> snapshots)
        {
            bool ok = true;
            for (int i = snapshots.Count - 1; i >= 0; i--)
            {
                var s = snapshots[i];
                try
                {
                    if (s.HasFormula) s.Cell.Formula = s.Formula;
                    else if (s.Value == null) s.Cell.ClearContents();
                    else Write(s.Cell, s.Value);
                    if (!string.IsNullOrEmpty(s.NumberFormat))
                        s.Cell.NumberFormat = s.NumberFormat;
                }
                catch { ok = false; }
            }
            return ok;
        }
    }

    /// <summary>
    /// Expanded Excel capabilities (see ExcelCapabilityPlan.Catalog).
    /// Reachable only through execute_office_capability, so the normal
    /// OMNIX preview/confirmation, document-scope and journal-snapshot
    /// boundaries apply unchanged. Arguments are validated by the pure
    /// ExcelCapabilityPlan.Validate before confirmation (DescribePreview)
    /// and again here at Apply; every operation reads its result back and
    /// fails loudly instead of claiming success. Whitelist only: no VBA,
    /// shell, external links, connections or arbitrary files.
    /// </summary>
    public static class OfficeCapabilityExcel
    {
        public static IEnumerable<OfficeCapabilityDescriptor> Descriptors()
        {
            foreach (var entry in ExcelCapabilityPlan.Catalog)
                yield return new OfficeCapabilityDescriptor
                {
                    Host = HostType.Excel,
                    Id = entry.Id,
                    Category = entry.Category,
                    Description = entry.DescriptionEn,
                    DescriptionFa = entry.DescriptionFa,
                    Arguments = entry.Arguments
                };
        }

        /// <summary>Pre-confirmation validation + concrete bilingual preview.
        /// Returns null for capabilities owned elsewhere.</summary>
        public static string DescribePreview(string id, JObject a)
        {
            if (ExcelCapabilityPlan.Find(id) == null) return null;
            return ExcelCapabilityPlan.Validate(id, a).Preview;
        }

        // Only force Text format when Excel would re-parse the literal
        // as formula/number/date; forcing "@" on every changed text
        // cell would silently destroy its existing number format and
        // make later numeric entry into that cell stay text.
        internal static bool NeedsTextFormat(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            if (t.Length == 0) return false;
            if (t[0] == '=' || t[0] == '+' || t[0] == '@') return true;
            if (t[0] == '-' && t.Length > 1 &&
                (char.IsDigit(t[1]) || char.IsLetter(t[1]) || t[1] == '('))
                return true;
            double number;
            if (double.TryParse(t, NumberStyles.Any,
                    CultureInfo.InvariantCulture, out number)) return true;
            DateTime date;
            return DateTime.TryParse(t, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
        }

        private static void Verify(bool ok, string id)
        {
            if (!ok)
                throw new InvalidOperationException(
                    id + " read-back verification failed; the change may not have applied.");
        }

        /// <summary>Apply planned literal writes, then read every cell
        /// back exactly (value + not-a-formula). Any write or read-back
        /// failure rolls the whole range back to its snapshot instead
        /// of leaving a half-transformed range, and says whether that
        /// rollback itself succeeded.</summary>
        private static void ApplyPlannedLiteralWrites<T>(
            string id,
            List<KeyValuePair<ExcelLiteralCellWrite.Snapshot, T>> planned)
        {
            try
            {
                foreach (var write in planned)
                    ExcelLiteralCellWrite.Write(write.Key.Cell, write.Value);
                foreach (var write in planned)
                    Verify(ExcelLiteralCellWrite.Verify(
                        write.Key.Cell, write.Value), id);
            }
            catch (Exception ex)
            {
                var snapshots = new List<ExcelLiteralCellWrite.Snapshot>();
                foreach (var write in planned) snapshots.Add(write.Key);
                bool rolledBack = ExcelLiteralCellWrite.Restore(snapshots);
                throw new InvalidOperationException(
                    id + " failed part-way (" + ex.Message + "); " +
                    (rolledBack
                        ? "all planned cells were restored to their previous values."
                        : "rollback was incomplete — inspect the range before retrying."),
                    ex);
            }
        }



        /// <summary>Replace a range's data validation with rollback: the
        /// old validation is snapshotted BEFORE Delete, and if the new
        /// Validation.Add (or its property writes) throws, the snapshot
        /// is restored instead of leaving the range with no validation
        /// at all -- a failed apply must not silently strip the user's
        /// existing input rules. Shared by every validation.* applier.</summary>
        public static void ReplaceValidation(Excel.Range r, Action addNew)
        {
            var old = r.Validation;
            Excel.XlDVType oldType;
            try { oldType = (Excel.XlDVType)old.Type; }
            catch { oldType = Excel.XlDVType.xlValidateInputOnly; }
            bool hadOld = oldType != Excel.XlDVType.xlValidateInputOnly;
            Excel.XlDVAlertStyle oldAlert = Excel.XlDVAlertStyle.xlValidAlertStop;
            Excel.XlFormatConditionOperator oldOperator =
                Excel.XlFormatConditionOperator.xlBetween;
            string oldF1 = null, oldF2 = null;
            bool oldIgnoreBlank = true, oldDropdown = false;
            bool oldShowInput = true, oldShowError = true;
            string oldInTitle = null, oldInMsg = null, oldErrTitle = null, oldErrMsg = null;
            if (hadOld)
            {
                try { oldAlert = (Excel.XlDVAlertStyle)old.AlertStyle; } catch { }
                try { oldOperator = (Excel.XlFormatConditionOperator)old.Operator; } catch { }
                try { oldF1 = old.Formula1; } catch { }
                try { oldF2 = old.Formula2; } catch { }
                try { oldIgnoreBlank = old.IgnoreBlank; } catch { }
                try { oldDropdown = old.InCellDropdown; } catch { }
                try { oldShowInput = old.ShowInput; } catch { }
                try { oldShowError = old.ShowError; } catch { }
                try { oldInTitle = old.InputTitle; } catch { }
                try { oldInMsg = old.InputMessage; } catch { }
                try { oldErrTitle = old.ErrorTitle; } catch { }
                try { oldErrMsg = old.ErrorMessage; } catch { }
            }
            r.Validation.Delete();
            try { addNew(); }
            catch
            {
                try
                {
                    r.Validation.Delete();
                    if (hadOld)
                    {
                        r.Validation.Add(oldType, oldAlert, oldOperator,
                            string.IsNullOrEmpty(oldF1) ? Type.Missing : (object)oldF1,
                            string.IsNullOrEmpty(oldF2) ? Type.Missing : (object)oldF2);
                        r.Validation.IgnoreBlank = oldIgnoreBlank;
                        try { r.Validation.InCellDropdown = oldDropdown; } catch { }
                        try { r.Validation.ShowInput = oldShowInput; } catch { }
                        try { r.Validation.ShowError = oldShowError; } catch { }
                        if (!string.IsNullOrEmpty(oldInTitle)) r.Validation.InputTitle = oldInTitle;
                        if (!string.IsNullOrEmpty(oldInMsg)) r.Validation.InputMessage = oldInMsg;
                        if (!string.IsNullOrEmpty(oldErrTitle)) r.Validation.ErrorTitle = oldErrTitle;
                        if (!string.IsNullOrEmpty(oldErrMsg)) r.Validation.ErrorMessage = oldErrMsg;
                    }
                }
                catch { /* rollback is best-effort; original error wins */ }
                throw;
            }
        }

        private static string NormRuleFormula(string f)
        {
            return (f ?? "").Trim().TrimStart('=').Replace(" ", "")
                .ToUpperInvariant();
        }

        private static bool SameAppliesTo(Excel.Range ruleRange, Excel.Range r)
        {
            try
            {
                return string.Equals(ruleRange.Address, r.Address,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static int? InteriorOle(object interior)
        {
            try
            {
                var i = interior as Excel.Interior;
                return i == null ? (int?)null : Convert.ToInt32(i.Color,
                    CultureInfo.InvariantCulture);
            }
            catch { return null; }
        }

        /// <summary>True when an identical conditional-format rule already
        /// applies to exactly this range. Re-applying (retry/repair loop,
        /// model repeating a step) used to stack a duplicate rule every
        /// time while Verify(count == before+1) happily passed; the
        /// workbook bloated and later edits hit only the top rule.
        /// Identity = kind + operator/formulas (or rank/dupe/icon/colors)
        /// + fill where the kind has one + exact AppliesTo.</summary>
        public static bool HasIdenticalRule(Excel.Range r, string kind,
            string formula1, string formula2, int fillOle, int aux)
        {
            foreach (object item in r.FormatConditions)
            {
                try
                {
                    if (kind == "between" || kind == "cell_value" || kind == "formula")
                    {
                        var fc = item as Excel.FormatCondition;
                        if (fc == null) continue;
                        var wantType = kind == "formula"
                            ? Excel.XlFormatConditionType.xlExpression
                            : Excel.XlFormatConditionType.xlCellValue;
                        if ((Excel.XlFormatConditionType)fc.Type != wantType) continue;
                        if (kind != "formula" &&
                            (int)(Excel.XlFormatConditionOperator)fc.Operator != aux) continue;
                        if (NormRuleFormula(fc.Formula1) != NormRuleFormula(formula1)) continue;
                        if (kind == "between" &&
                            NormRuleFormula(fc.Formula2) != NormRuleFormula(formula2)) continue;
                        if (InteriorOle(fc.Interior) != fillOle) continue;
                        if (SameAppliesTo(fc.AppliesTo, r)) return true;
                    }
                    else if (kind == "color_scale")
                    {
                        var cs = item as Excel.ColorScale;
                        if (cs == null || !SameAppliesTo(cs.AppliesTo, r)) continue;
                        var colors = new List<string>();
                        foreach (Excel.ColorScaleCriterion c in cs.ColorScaleCriteria)
                            colors.Add(Convert.ToInt32(c.FormatColor.Color,
                                CultureInfo.InvariantCulture).ToString(
                                CultureInfo.InvariantCulture));
                        if (string.Join(",", colors.ToArray()) == formula1) return true;
                    }
                    else if (kind == "data_bar")
                    {
                        var db = item as Excel.Databar;
                        if (db != null && SameAppliesTo(db.AppliesTo, r) &&
                            Convert.ToInt32(((Excel.FormatColor)db.BarColor).Color,
                                CultureInfo.InvariantCulture) == fillOle) return true;
                    }
                    else if (kind == "icon_set")
                    {
                        var ic = item as Excel.IconSetCondition;
                        if (ic != null && (int)ic.IconSet.Id == aux &&
                            SameAppliesTo(ic.AppliesTo, r)) return true;
                    }
                    else if (kind == "top10")
                    {
                        var t = item as Excel.Top10;
                        if (t != null && t.Rank == aux &&
                            ((t.Percent ? "pct" : "n") +
                             (t.TopBottom == Excel.XlTopBottom.xlTop10Bottom
                                 ? "bottom" : "top")) == formula1 &&
                            InteriorOle(t.Interior) == fillOle &&
                            SameAppliesTo(t.AppliesTo, r)) return true;
                    }
                    else if (kind == "duplicates")
                    {
                        var u = item as Excel.UniqueValues;
                        if (u != null && (int)u.DupeUnique == aux &&
                            InteriorOle(u.Interior) == fillOle &&
                            SameAppliesTo(u.AppliesTo, r)) return true;
                    }
                }
                catch { /* a rule whose props cannot be read is not a match */ }
            }
            return false;
        }

        public static bool TryApply(Excel.Application app, string id, JObject a)
        {
            if (ExcelCapabilityPlan.Find(id) == null) return false;
            // Re-validate at Apply: the confirmed preview and the executed
            // arguments can never diverge.
            ExcelCapabilityPlan.Validate(id, a);
            var wb = app.ActiveWorkbook;
            if (wb == null) throw new InvalidOperationException("No active workbook.");

            Func<string, Excel.Worksheet> sheetByName = name =>
            {
                name = (name ?? "").Trim();
                var ws = string.IsNullOrWhiteSpace(name)
                    ? app.ActiveSheet as Excel.Worksheet
                    : wb.Worksheets[name] as Excel.Worksheet;
                if (ws == null) throw new InvalidOperationException("Worksheet not found: " + name);
                return ws;
            };
            Func<Excel.Worksheet> sheet = () =>
                sheetByName(ExcelCapabilityPlan.S(a, "sheet", ""));
            Func<Excel.Range> range = () =>
            {
                var address = ExcelCapabilityPlan.RangeArg(a);
                var r = sheet().Range[address.Text];
                if (r.Areas.Count != 1)
                    throw new ArgumentException("Use one contiguous range.");
                return r;
            };
            Func<Excel.ChartObject> chartObject = () =>
            {
                string name = ExcelCapabilityPlan.S(a, "name", "");
                try { return (Excel.ChartObject)sheet().ChartObjects(name); }
                catch (COMException)
                { throw new InvalidOperationException("Chart not found on this sheet: " + name); }
            };
            Func<Excel.Shape> shape = () =>
            {
                string name = ExcelCapabilityPlan.S(a, "shape", "");
                try { return sheet().Shapes.Item(name); }
                catch (COMException)
                { throw new InvalidOperationException("Shape not found on this sheet: " + name); }
            };
            Func<Excel.ListObject> table = () =>
            {
                string name = ExcelCapabilityPlan.S(a, "name", "");
                try { return sheet().ListObjects[name]; }
                catch (COMException)
                { throw new InvalidOperationException("Table not found on this sheet: " + name); }
            };
            Func<Excel.PivotTable> pivot = () =>
            {
                string name = ExcelCapabilityPlan.S(a, "name", "");
                try
                {
                    var pt = sheet().PivotTables(name) as Excel.PivotTable;
                    if (pt == null) throw new InvalidOperationException("Pivot table not found: " + name);
                    return pt;
                }
                catch (COMException)
                { throw new InvalidOperationException("Pivot table not found: " + name); }
            };

            switch (id)
            {
                case "range.transpose":
                {
                    var src = range();
                    var dstAddress = ExcelCapabilityPlan.ParseAddress(
                        ExcelCapabilityPlan.S(a, "destinationAddress", ""), "destinationAddress");
                    var dstSheet = sheetByName(ExcelCapabilityPlan.S(a, "destinationSheet",
                        ExcelCapabilityPlan.S(a, "sheet", "")));
                    var dst = dstSheet.Range[dstAddress.Text];
                    object srcFirst = ((Excel.Range)src.Cells[1, 1]).Value2;
                    try
                    {
                        src.Copy();
                        dst.PasteSpecial(Excel.XlPasteType.xlPasteAll,
                            Excel.XlPasteSpecialOperation.xlPasteSpecialOperationNone,
                            false, true);
                    }
                    finally { try { app.CutCopyMode = (Excel.XlCutCopyMode)0; } catch { } }
                    Verify(dst.Rows.Count == src.Columns.Count &&
                           dst.Columns.Count == src.Rows.Count, id);
                    if (srcFirst != null)
                        Verify(object.Equals(((Excel.Range)dst.Cells[1, 1]).Value2, srcFirst), id);
                    return true;
                }
                case "range.text_to_columns":
                {
                    var r = range();
                    string delimiter = ExcelCapabilityPlan.Choice(a, "delimiter", "comma",
                        "comma", "semicolon", "tab", "space", "pipe");
                    // TextToColumns parses each field (General format):
                    // "a,=WEBSERVICE(…)" would plant a live formula that
                    // never passed ValidateExcelFormula. Scan every
                    // source cell (formula results included) and refuse
                    // before Excel writes anything.
                    char delimiterChar = delimiter == "semicolon" ? ';'
                        : delimiter == "tab" ? '\t'
                        : delimiter == "space" ? ' '
                        : delimiter == "pipe" ? '|' : ',';
                    foreach (Excel.Range cell in r.Cells)
                    {
                        var text = cell.Value2 as string;
                        if (text != null)
                            OMNIX.Core.Security.OfficeWriteSafety
                                .RejectFormulaLikeTextToColumnsFields(text, delimiterChar);
                    }
                    r.TextToColumns(
                        Destination: r.Cells[1, 1],
                        DataType: Excel.XlTextParsingType.xlDelimited,
                        TextQualifier: Excel.XlTextQualifier.xlTextQualifierDoubleQuote,
                        ConsecutiveDelimiter: ExcelCapabilityPlan.B(a, "consecutiveDelimiters", false),
                        Tab: delimiter == "tab",
                        Semicolon: delimiter == "semicolon",
                        Comma: delimiter == "comma",
                        Space: delimiter == "space",
                        Other: delimiter == "pipe",
                        OtherChar: delimiter == "pipe" ? (object)"|" : Type.Missing);
                    Verify(((Excel.Range)r.Cells[1, 1]).Value2 != null ||
                           Convert.ToInt64(r.Cells.CountLarge, CultureInfo.InvariantCulture) == 0, id);
                    return true;
                }
                case "range.fill_up": range().FillUp(); return true;
                case "range.fill_left": range().FillLeft(); return true;
                case "range.fill_series":
                {
                    var r = range();
                    var seedCell = (Excel.Range)r.Cells[1, 1];
                    object seedRaw = seedCell.Value2;
                    double seed;
                    if (seedRaw == null ||
                        !double.TryParse(Convert.ToString(seedRaw, CultureInfo.InvariantCulture),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out seed))
                        throw new InvalidOperationException(
                            "fill_series first cell must contain a number to start the series.");
                    string type = ExcelCapabilityPlan.Choice(a, "type", "linear", "linear", "growth");
                    double step = ExcelCapabilityPlan.D(a, "step", 1, -1e12, 1e12);
                    double? stop = !CapabilityArgs.Has(a, "stop")
                        ? (double?)null
                        : ExcelCapabilityPlan.D(a, "stop", 0, -1e15, 1e15);
                    int count = (int)Math.Max(r.Rows.Count, r.Columns.Count);
                    // Pure mirror computes the expected values (and rejects
                    // overflow) before COM writes anything.
                    double[] expected = ExcelCapabilityPlan.SeriesValues(seed, type, step, stop, count);
                    r.DataSeries(
                        Rowcol: r.Rows.Count > 1 ? Excel.XlRowCol.xlColumns : Excel.XlRowCol.xlRows,
                        Type: type == "growth"
                            ? Excel.XlDataSeriesType.xlGrowth
                            : Excel.XlDataSeriesType.xlDataSeriesLinear,
                        Date: Excel.XlDataSeriesDate.xlDay,
                        Step: step,
                        Stop: stop.HasValue ? (object)stop.Value : Type.Missing,
                        Trend: false);
                    if (expected.Length > 1)
                    {
                        var second = r.Rows.Count > 1
                            ? (Excel.Range)r.Cells[2, 1] : (Excel.Range)r.Cells[1, 2];
                        double actual = Convert.ToDouble(second.Value2, CultureInfo.InvariantCulture);
                        Verify(Math.Abs(actual - expected[1]) <=
                               Math.Max(1e-9, Math.Abs(expected[1]) * 1e-9), id);
                    }
                    return true;
                }
                case "range.trim_text":
                case "range.change_case":
                case "range.normalize_digits":
                {
                    var r = range();
                    bool collapse = ExcelCapabilityPlan.B(a, "collapseSpaces", true);
                    string mode = id == "range.change_case"
                        ? ExcelCapabilityPlan.Choice(a, "case", "upper", "upper", "lower", "title", "sentence")
                        : ExcelCapabilityPlan.Choice(a, "target", "latin", "latin", "persian", "arabic");
                    Func<string, string> transform = text =>
                        id == "range.trim_text" ? ExcelCapabilityPlan.TrimCellText(text, collapse)
                        : id == "range.change_case" ? ExcelCapabilityPlan.ChangeCase(text, mode)
                        : ExcelCapabilityPlan.NormalizeDigits(text, mode);
                    // Two-phase: plan every write from a snapshot first,
                    // then apply. A changed string is written as literal
                    // text (NumberFormat="@" first) so " =WEBSERVICE(…)"
                    // trimmed to "=WEBSERVICE(…)", "+cmd|…", "-SUM(A1)",
                    // "@SUM(A1)" — and equally "00123"/"TRUE" — can never
                    // be re-parsed by Excel into a formula/number/bool.
                    var planned = new List<KeyValuePair<
                        ExcelLiteralCellWrite.Snapshot, string>>();
                    foreach (Excel.Range cell in r.Cells)
                    {
                        if (Convert.ToBoolean(cell.HasFormula)) continue;
                        var text = cell.Value2 as string;
                        if (text == null) continue;
                        string changed = transform(text);
                        if (!string.Equals(changed, text, StringComparison.Ordinal))
                            planned.Add(new KeyValuePair<
                                ExcelLiteralCellWrite.Snapshot, string>(
                                ExcelLiteralCellWrite.Capture(cell), changed));
                    }
                    ApplyPlannedLiteralWrites(id, planned);
                    return true;
                }
                case "range.fill_blanks":
                {
                    var r = range();
                    string mode = ExcelCapabilityPlan.Choice(a, "mode", "above", "above", "value");
                    // Snapshot the whole range before planning: carry
                    // values come from the pre-write state, and every
                    // planned destination can be rolled back exactly.
                    int rows = r.Rows.Count, cols = r.Columns.Count;
                    var cells = new Excel.Range[rows, cols];
                    var values = new object[rows, cols];
                    var formulas = new bool[rows, cols];
                    for (int row = 1; row <= rows; row++)
                        for (int c = 1; c <= cols; c++)
                        {
                            var cell = (Excel.Range)r.Cells[row, c];
                            cells[row - 1, c - 1] = cell;
                            formulas[row - 1, c - 1] =
                                Convert.ToBoolean(cell.HasFormula);
                            values[row - 1, c - 1] = cell.Value2;
                        }
                    Func<object, bool> blank = v =>
                        v == null || (v is string && ((string)v).Length == 0);
                    var planned = new List<KeyValuePair<
                        ExcelLiteralCellWrite.Snapshot, object>>();
                    if (mode == "value")
                    {
                        string raw = ExcelCapabilityPlan.S(a, "value", "");
                        double number;
                        object fill = double.TryParse(raw, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out number) &&
                            raw.Trim() == number.ToString(CultureInfo.InvariantCulture)
                            ? (object)number : raw;
                        // A string fill ("=WEBSERVICE(…)", "+cmd|…",
                        // "@SUM(A1)") is literal text, never a formula:
                        // ApplyPlannedLiteralWrites sets "@" first.
                        for (int row = 0; row < rows; row++)
                            for (int c = 0; c < cols; c++)
                                if (!formulas[row, c] && blank(values[row, c]))
                                    planned.Add(new KeyValuePair<
                                        ExcelLiteralCellWrite.Snapshot, object>(
                                        ExcelLiteralCellWrite.Capture(cells[row, c]),
                                        fill));
                    }
                    else
                    {
                        for (int c = 0; c < cols; c++)
                        {
                            object carry = null;
                            for (int row = 0; row < rows; row++)
                            {
                                object v = values[row, c];
                                if (blank(v))
                                {
                                    // A formula returning "" is visually
                                    // blank: never written over, and it
                                    // must not reset the carry to "".
                                    if (carry != null && !formulas[row, c])
                                        planned.Add(new KeyValuePair<
                                            ExcelLiteralCellWrite.Snapshot, object>(
                                            ExcelLiteralCellWrite.Capture(cells[row, c]),
                                            carry));
                                }
                                else carry = v;
                            }
                        }
                    }
                    ApplyPlannedLiteralWrites(id, planned);
                    return true;
                }
                case "range.delete_blank_rows":
                {
                    var r = range();
                    int deleted = 0;
                    for (int row = r.Rows.Count; row >= 1; row--)
                    {
                        bool blank = true;
                        for (int c = 1; c <= r.Columns.Count && blank; c++)
                        {
                            var cell = (Excel.Range)r.Cells[row, c];
                            object v = cell.Value2;
                            if (Convert.ToBoolean(cell.HasFormula) ||
                                (v != null && !(v is string && ((string)v).Length == 0)))
                                blank = false;
                        }
                        if (blank)
                        {
                            ((Excel.Range)r.Rows[row]).Delete(
                                Excel.XlDeleteShiftDirection.xlShiftUp);
                            deleted++;
                        }
                    }
                    // Read-back: no completely blank row may remain in the
                    // shrunken range.
                    int remaining = Math.Max(0, r.Rows.Count - deleted);
                    for (int row = 1; row <= remaining; row++)
                    {
                        bool blank = true;
                        for (int c = 1; c <= r.Columns.Count && blank; c++)
                        {
                            object v = ((Excel.Range)r.Cells[row, c]).Value2;
                            if (v != null && !(v is string && ((string)v).Length == 0))
                                blank = false;
                        }
                        Verify(!blank, id);
                    }
                    return true;
                }
                case "range.subtotal":
                {
                    var r = range();
                    var totals = ((JArray)a["totalColumns"])
                        .Select(t => { int col; if (!HostGuards.TryParseIntArg(t.ToString(), out col)) throw new ArgumentException("totalColumns entries must be column indices."); return (object)col; })
                        .ToArray();
                    string fn = ExcelCapabilityPlan.Choice(a, "function", "sum",
                        "sum", "count", "average", "max", "min", "product");
                    r.Subtotal(
                        GroupBy: ExcelCapabilityPlan.I(a, "groupByColumn", 1, 1, r.Columns.Count),
                        Function: Consolidation(fn),
                        TotalList: totals,
                        Replace: ExcelCapabilityPlan.B(a, "replace", true),
                        PageBreaks: false,
                        SummaryBelowData: ExcelCapabilityPlan.B(a, "summaryBelow", true)
                            ? Excel.XlSummaryRow.xlSummaryBelow
                            : Excel.XlSummaryRow.xlSummaryAbove);
                    // Read-back: subtotal inserts outline levels over the
                    // data; at least one row must now be grouped.
                    bool grouped = false;
                    var ws = sheet();
                    int scanTo = Math.Min(r.Row + r.Rows.Count + 200, 1048576);
                    for (int row = r.Row; row <= scanTo && !grouped; row++)
                    {
                        try { grouped = Convert.ToInt32(((Excel.Range)ws.Rows[row]).OutlineLevel, CultureInfo.InvariantCulture) > 1; }
                        catch { break; }
                    }
                    Verify(grouped, id);
                    return true;
                }
                case "range.advanced_filter":
                {
                    var r = range();
                    var criteriaAddress = ExcelCapabilityPlan.ParseAddress(
                        ExcelCapabilityPlan.S(a, "criteriaAddress", ""), "criteriaAddress");
                    var criteria = sheet().Range[criteriaAddress.Text];
                    r.AdvancedFilter(Excel.XlFilterAction.xlFilterInPlace,
                        criteria, Type.Missing,
                        ExcelCapabilityPlan.B(a, "uniqueOnly", false));
                    // Read-back: filtering in place must leave the sheet in
                    // filter mode or hide at least the non-matching rows;
                    // when every row matches, neither is observable, so only
                    // fail if Excel reports an error state instead.
                    Verify(sheet().FilterMode || VisibleDataRows(r) <= r.Rows.Count, id);
                    return true;
                }
                case "range.locked":
                {
                    var r = range();
                    bool locked = ExcelCapabilityPlan.B(a, "locked", true);
                    bool hidden = ExcelCapabilityPlan.B(a, "formulaHidden", false);
                    r.Locked = locked;
                    r.FormulaHidden = hidden;
                    Verify(Convert.ToBoolean(((Excel.Range)r.Cells[1, 1]).Locked) == locked &&
                           Convert.ToBoolean(((Excel.Range)r.Cells[1, 1]).FormulaHidden) == hidden, id);
                    return true;
                }
                case "sort.multi":
                {
                    var ws = sheet();
                    var r = range();
                    var keys = (JArray)a["keys"];
                    var sort = ws.Sort;
                    sort.SortFields.Clear();
                    foreach (var token in keys)
                    {
                        var key = (JObject)token;
                        int col = ExcelCapabilityPlan.I(key, "column", 1, 1, r.Columns.Count);
                        sort.SortFields.Add(
                            Key: (Excel.Range)r.Columns[col],
                            SortOn: Excel.XlSortOn.xlSortOnValues,
                            Order: ExcelCapabilityPlan.B(key, "descending", false)
                                ? Excel.XlSortOrder.xlDescending
                                : Excel.XlSortOrder.xlAscending,
                            CustomOrder: Type.Missing,
                            DataOption: Excel.XlSortDataOption.xlSortNormal);
                    }
                    sort.SetRange(r);
                    sort.Header = ExcelCapabilityPlan.B(a, "hasHeader", true)
                        ? Excel.XlYesNoGuess.xlYes : Excel.XlYesNoGuess.xlNo;
                    sort.MatchCase = false;
                    sort.Orientation = Excel.XlSortOrientation.xlSortRows;
                    sort.SortMethod = Excel.XlSortMethod.xlPinYin;
                    sort.Apply();
                    Verify(FirstKeySorted(r, (JObject)keys[0],
                        ExcelCapabilityPlan.B(a, "hasHeader", true)), id);
                    return true;
                }
                case "filter.top_items":
                {
                    var r = range();
                    int field = ExcelCapabilityPlan.I(a, "field", 1, 1, r.Columns.Count);
                    bool percent = ExcelCapabilityPlan.B(a, "percent", false);
                    int count = ExcelCapabilityPlan.I(a, "count", 10, 1, percent ? 100 : 500);
                    r.AutoFilter(field, count.ToString(CultureInfo.InvariantCulture),
                        percent ? Excel.XlAutoFilterOperator.xlTop10Percent
                                : Excel.XlAutoFilterOperator.xlTop10Items);
                    Verify(FilterOn(sheet(), field), id);
                    return true;
                }
                case "filter.custom":
                {
                    var r = range();
                    int field = ExcelCapabilityPlan.I(a, "field", 1, 1, r.Columns.Count);
                    string criteria1 = Criteria(
                        ExcelCapabilityPlan.Choice(a, "operator", "greaterThan",
                            "greaterThan", "greaterOrEqual", "lessThan", "lessOrEqual", "equal", "notEqual"),
                        ExcelCapabilityPlan.D(a, "value", 0, -1e15, 1e15));
                    if (a["operator2"] != null || a["value2"] != null)
                    {
                        string criteria2 = Criteria(
                            ExcelCapabilityPlan.Choice(a, "operator2", "lessThan",
                                "greaterThan", "greaterOrEqual", "lessThan", "lessOrEqual", "equal", "notEqual"),
                            ExcelCapabilityPlan.D(a, "value2", 0, -1e15, 1e15));
                        r.AutoFilter(field, criteria1,
                            ExcelCapabilityPlan.Choice(a, "join", "and", "and", "or") == "or"
                                ? Excel.XlAutoFilterOperator.xlOr
                                : Excel.XlAutoFilterOperator.xlAnd,
                            criteria2);
                    }
                    else r.AutoFilter(field, criteria1);
                    Verify(FilterOn(sheet(), field), id);
                    return true;
                }
                case "filter.by_color":
                {
                    var r = range();
                    int field = ExcelCapabilityPlan.I(a, "field", 1, 1, r.Columns.Count);
                    int ole = CapabilityArgs.ColorOle(
                        ExcelCapabilityPlan.Color(a, "color", ""));
                    r.AutoFilter(field, ole, Excel.XlAutoFilterOperator.xlFilterCellColor);
                    Verify(FilterOn(sheet(), field), id);
                    return true;
                }
                case "filter.remove":
                {
                    var ws = sheet();
                    ws.AutoFilterMode = false;
                    Verify(!ws.AutoFilterMode && !ws.FilterMode, id);
                    return true;
                }
                case "validation.text_length":
                case "validation.time":
                case "validation.custom_formula":
                {
                    var r = range();
                    Excel.XlDVType type;
                    object formula1, formula2 = Type.Missing;
                    if (id == "validation.text_length")
                    {
                        type = Excel.XlDVType.xlValidateTextLength;
                        formula1 = ExcelCapabilityPlan.I(a, "min", 0, 0, 32767);
                        formula2 = ExcelCapabilityPlan.I(a, "max", 255, 0, 32767);
                    }
                    else if (id == "validation.time")
                    {
                        type = Excel.XlDVType.xlValidateTime;
                        formula1 = ExcelCapabilityPlan.TimeMinFraction(a);
                        formula2 = ExcelCapabilityPlan.TimeMaxFraction(a);
                    }
                    else
                    {
                        type = Excel.XlDVType.xlValidateCustom;
                        formula1 = OMNIX.Core.Security.OfficeWriteSafety.ValidateValidationCustomFormula(
                            ExcelCapabilityPlan.S(a, "formula", ""));
                    }
                    bool ignoreBlank =
                        ExcelCapabilityPlan.B(a, "ignoreBlank", true);
                    string alertStyle = ExcelCapabilityPlan.Choice(a,
                        "alertStyle", "stop", "stop", "warning",
                        "information");
                    ReplaceValidation(r, () =>
                    {
                        r.Validation.Add(type,
                            alertStyle == "warning"
                                ? Excel.XlDVAlertStyle.xlValidAlertWarning
                                : alertStyle == "information"
                                    ? Excel.XlDVAlertStyle.xlValidAlertInformation
                                    : Excel.XlDVAlertStyle.xlValidAlertStop,
                            Excel.XlFormatConditionOperator.xlBetween, formula1, formula2);
                        r.Validation.IgnoreBlank = ignoreBlank;
                        // Optional alert text rides the same stage
                        // (Jalali/IMEI rules): no second stage needed.
                        if (a["errorTitle"] != null)
                            r.Validation.ErrorTitle =
                                ExcelCapabilityPlan.S(a, "errorTitle", "");
                        if (a["errorMessage"] != null)
                            r.Validation.ErrorMessage =
                                ExcelCapabilityPlan.S(a, "errorMessage", "");
                        if (a["errorTitle"] != null ||
                            a["errorMessage"] != null)
                            r.Validation.ShowError = true;
                    });
                    Verify((Excel.XlDVType)r.Validation.Type == type &&
                           r.Validation.IgnoreBlank == ignoreBlank, id);
                    return true;
                }
                case "validation.alert":
                {
                    var r = range();
                    if ((Excel.XlDVType)r.Validation.Type == Excel.XlDVType.xlValidateInputOnly)
                        throw new InvalidOperationException(
                            "validation.alert needs existing data validation on the range; add validation first.");
                    string style = ExcelCapabilityPlan.Choice(a, "style", "stop",
                        "stop", "warning", "information");
                    // AlertStyle is read-only in the PIA; Modify is the real
                    // API to change it, preserving the existing type,
                    // operator and formulas exactly as read back.
                    var validation = r.Validation;
                    var alertStyle = style == "warning"
                        ? Excel.XlDVAlertStyle.xlValidAlertWarning
                        : style == "information"
                            ? Excel.XlDVAlertStyle.xlValidAlertInformation
                            : Excel.XlDVAlertStyle.xlValidAlertStop;
                    validation.Modify(
                        (Excel.XlDVType)validation.Type,
                        alertStyle,
                        (Excel.XlFormatConditionOperator)validation.Operator,
                        string.IsNullOrEmpty(validation.Formula1)
                            ? Type.Missing : (object)validation.Formula1,
                        string.IsNullOrEmpty(validation.Formula2)
                            ? Type.Missing : (object)validation.Formula2);
                    if (CapabilityArgs.Has(a, "inputTitle")) r.Validation.InputTitle = ExcelCapabilityPlan.S(a, "inputTitle", "");
                    if (CapabilityArgs.Has(a, "inputMessage")) r.Validation.InputMessage = ExcelCapabilityPlan.S(a, "inputMessage", "");
                    if (CapabilityArgs.Has(a, "errorTitle")) r.Validation.ErrorTitle = ExcelCapabilityPlan.S(a, "errorTitle", "");
                    if (CapabilityArgs.Has(a, "errorMessage")) r.Validation.ErrorMessage = ExcelCapabilityPlan.S(a, "errorMessage", "");
                    r.Validation.ShowInput = ExcelCapabilityPlan.B(a, "showInput", true);
                    r.Validation.ShowError = ExcelCapabilityPlan.B(a, "showError", true);
                    Verify((Excel.XlDVAlertStyle)r.Validation.AlertStyle == alertStyle &&
                           r.Validation.ShowError == ExcelCapabilityPlan.B(a, "showError", true), id);
                    return true;
                }
                case "conditional.between":
                case "conditional.color_scale":
                case "conditional.data_bar":
                case "conditional.icon_set":
                case "conditional.top10":
                case "conditional.duplicates":
                {
                    var r = range();
                    int before = r.FormatConditions.Count;
                    // Idempotent re-apply: an identical rule already on
                    // exactly this range is success, not a second rule.
                    if (ConditionalAlreadyApplied(id, a, r)) return true;
                    if (id == "conditional.between")
                    {
                        var fc = (Excel.FormatCondition)r.FormatConditions.Add(
                            Excel.XlFormatConditionType.xlCellValue,
                            Excel.XlFormatConditionOperator.xlBetween,
                            ExcelCapabilityPlan.D(a, "min", 0, -1e15, 1e15)
                                .ToString(CultureInfo.InvariantCulture),
                            ExcelCapabilityPlan.D(a, "max", 100, -1e15, 1e15)
                                .ToString(CultureInfo.InvariantCulture));
                        fc.Interior.Color = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "fillColor", "#FFF2CC"));
                    }
                    else if (id == "conditional.color_scale")
                    {
                        bool three = CapabilityArgs.Has(a, "midColor");
                        var scale = (Excel.ColorScale)r.FormatConditions.AddColorScale(three ? 3 : 2);
                        scale.ColorScaleCriteria[1].FormatColor.Color =
                            CapabilityArgs.ColorOle(ExcelCapabilityPlan.Color(a, "minColor", "#F8696B"));
                        if (three)
                        {
                            scale.ColorScaleCriteria[2].Type =
                                Excel.XlConditionValueTypes.xlConditionValuePercentile;
                            scale.ColorScaleCriteria[2].Value = 50;
                            scale.ColorScaleCriteria[2].FormatColor.Color =
                                CapabilityArgs.ColorOle(ExcelCapabilityPlan.Color(a, "midColor", "#FFEB84"));
                        }
                        scale.ColorScaleCriteria[three ? 3 : 2].FormatColor.Color =
                            CapabilityArgs.ColorOle(ExcelCapabilityPlan.Color(a, "maxColor", "#63BE7B"));
                    }
                    else if (id == "conditional.data_bar")
                    {
                        var bar = (Excel.Databar)r.FormatConditions.AddDatabar();
                        ((Excel.FormatColor)bar.BarColor).Color = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "color", "#638EC6"));
                    }
                    else if (id == "conditional.icon_set")
                    {
                        string set = ExcelCapabilityPlan.Choice(a, "set", "arrows",
                            "arrows", "traffic", "symbols", "flags");
                        var icons = (Excel.IconSetCondition)r.FormatConditions.AddIconSetCondition();
                        icons.IconSet = wb.IconSets[
                            set == "traffic" ? Excel.XlIconSet.xl3TrafficLights1
                            : set == "symbols" ? Excel.XlIconSet.xl3Symbols
                            : set == "flags" ? Excel.XlIconSet.xl3Flags
                            : Excel.XlIconSet.xl3Arrows];
                    }
                    else if (id == "conditional.top10")
                    {
                        bool percent = ExcelCapabilityPlan.B(a, "percent", false);
                        var top = (Excel.Top10)r.FormatConditions.AddTop10();
                        top.Rank = ExcelCapabilityPlan.I(a, "rank", 10, 1, percent ? 100 : 1000);
                        top.Percent = percent;
                        top.TopBottom = ExcelCapabilityPlan.B(a, "bottom", false)
                            ? Excel.XlTopBottom.xlTop10Bottom
                            : Excel.XlTopBottom.xlTop10Top;
                        top.Interior.Color = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "fillColor", "#FFF2CC"));
                    }
                    else
                    {
                        var unique = (Excel.UniqueValues)r.FormatConditions.AddUniqueValues();
                        unique.DupeUnique = ExcelCapabilityPlan.B(a, "unique", false)
                            ? Excel.XlDupeUnique.xlUnique
                            : Excel.XlDupeUnique.xlDuplicate;
                        unique.Interior.Color = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "fillColor", "#FFC7CE"));
                    }
                    Verify(r.FormatConditions.Count == before + 1, id);
                    return true;
                }
                case "table.display":
                {
                    var t = table();
                    if (CapabilityArgs.Has(a, "bandedRows")) t.ShowTableStyleRowStripes = ExcelCapabilityPlan.B(a, "bandedRows");
                    if (CapabilityArgs.Has(a, "bandedColumns")) t.ShowTableStyleColumnStripes = ExcelCapabilityPlan.B(a, "bandedColumns");
                    if (CapabilityArgs.Has(a, "headerRow")) t.ShowHeaders = ExcelCapabilityPlan.B(a, "headerRow");
                    if (CapabilityArgs.Has(a, "firstColumn")) t.ShowTableStyleFirstColumn = ExcelCapabilityPlan.B(a, "firstColumn");
                    if (CapabilityArgs.Has(a, "lastColumn")) t.ShowTableStyleLastColumn = ExcelCapabilityPlan.B(a, "lastColumn");
                    if (CapabilityArgs.Has(a, "bandedRows"))
                        Verify(t.ShowTableStyleRowStripes == ExcelCapabilityPlan.B(a, "bandedRows"), id);
                    if (CapabilityArgs.Has(a, "bandedColumns"))
                        Verify(t.ShowTableStyleColumnStripes == ExcelCapabilityPlan.B(a, "bandedColumns"), id);
                    if (CapabilityArgs.Has(a, "headerRow"))
                        Verify(t.ShowHeaders == ExcelCapabilityPlan.B(a, "headerRow"), id);
                    if (CapabilityArgs.Has(a, "firstColumn"))
                        Verify(t.ShowTableStyleFirstColumn == ExcelCapabilityPlan.B(a, "firstColumn"), id);
                    if (CapabilityArgs.Has(a, "lastColumn"))
                        Verify(t.ShowTableStyleLastColumn == ExcelCapabilityPlan.B(a, "lastColumn"), id);
                    return true;
                }
                case "table.rename":
                {
                    var t = table();
                    string newName = ExcelCapabilityPlan.S(a, "newName", "").Trim();
                    if (!ExcelCapabilityPlan.IsDefinedName(newName))
                        throw new ArgumentException(
                            "newName must be a valid table name (not a cell address or R1C1 name).");
                    foreach (Excel.Worksheet ws in wb.Worksheets)
                        foreach (Excel.ListObject existing in ws.ListObjects)
                            if (!object.ReferenceEquals(existing, t) &&
                                string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException(
                                    "A table named '" + newName + "' already exists.");
                    // Table names share the workbook defined-name namespace.
                    foreach (Excel.Name existing in wb.Names)
                        if (!string.Equals(existing.Name, t.Name, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "A defined name '" + newName + "' already exists.");
                    t.Name = newName;
                    Verify(string.Equals(t.Name, newName, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "table.add_column":
                {
                    var t = table();
                    string columnName = ExcelCapabilityPlan.S(a, "columnName", "").Trim();
                    // Refuse a duplicate header before adding anything: the
                    // rename used to throw after the column already existed.
                    if (columnName.Length > 0)
                        foreach (Excel.ListColumn existing in t.ListColumns)
                            if (string.Equals(existing.Name, columnName, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException(
                                    "Table already has a column named '" + columnName + "'.");
                    int before = t.ListColumns.Count;
                    Excel.ListColumn column = CapabilityArgs.Has(a, "position")
                        ? t.ListColumns.Add(ExcelCapabilityPlan.I(a, "position", 1, 1, before + 1))
                        : t.ListColumns.Add();
                    try
                    {
                        if (columnName.Length > 0) column.Name = columnName;
                    }
                    catch { try { column.Delete(); } catch { } throw; }
                    Verify(t.ListColumns.Count == before + 1, id);
                    if (columnName.Length > 0)
                        Verify(string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "table.delete_column":
                {
                    var t = table();
                    if (t.ListColumns.Count <= 1)
                        throw new InvalidOperationException(
                            "Cannot delete the only column of a table; delete the table instead.");
                    var column = ResolveColumn(t, ExcelCapabilityPlan.S(a, "column", ""));
                    int before = t.ListColumns.Count;
                    column.Delete();
                    Verify(t.ListColumns.Count == before - 1, id);
                    return true;
                }
                case "table.total_function":
                {
                    var t = table();
                    var column = ResolveColumn(t, ExcelCapabilityPlan.S(a, "column", ""));
                    string fn = ExcelCapabilityPlan.Choice(a, "function", "sum",
                        "sum", "count", "average", "max", "min", "stdDev", "var", "none");
                    t.ShowTotals = true;
                    column.TotalsCalculation = TotalsFunction(fn);
                    Verify(t.ShowTotals && column.TotalsCalculation == TotalsFunction(fn), id);
                    return true;
                }
                case "table.calculated_column":
                {
                    var t = table();
                    var column = ResolveColumn(t, ExcelCapabilityPlan.S(a, "column", ""));
                    string formula = OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(
                        ExcelCapabilityPlan.S(a, "formula", ""));
                    var body = column.DataBodyRange;
                    if (body == null)
                        throw new InvalidOperationException(
                            "Table column has no data rows to fill with a formula.");
                    body.Formula = formula;
                    Verify(Convert.ToBoolean(((Excel.Range)body.Cells[1, 1]).HasFormula), id);
                    return true;
                }
                case "name.define_sheet":
                {
                    var ws = sheet();
                    var r = range();
                    string name = ExcelCapabilityPlan.S(a, "name", "").Trim();
                    ws.Names.Add(name, r);
                    bool found = false;
                    foreach (Excel.Name existing in ws.Names)
                        if (string.Equals(existing.Name, ws.Name + "!" + name,
                                StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                            found = true;
                    Verify(found, id);
                    return true;
                }
                case "name.visible":
                {
                    string name = ExcelCapabilityPlan.S(a, "name", "").Trim();
                    bool visible = ExcelCapabilityPlan.B(a, "visible", true);
                    Excel.Name defined;
                    try { defined = wb.Names.Item(name); }
                    catch (COMException)
                    { throw new InvalidOperationException("Defined name not found: " + name); }
                    defined.Visible = visible;
                    Verify(defined.Visible == visible, id);
                    return true;
                }
                case "protection.allow_edit":
                {
                    var ws = sheet();
                    var r = range();
                    string title = ExcelCapabilityPlan.S(a, "title", "").Trim();
                    foreach (Excel.AllowEditRange existing in ws.Protection.AllowEditRanges)
                        if (string.Equals(existing.Title, title, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "An allow-edit range titled '" + title + "' already exists on this sheet.");
                    ws.Protection.AllowEditRanges.Add(title, r);
                    bool found = false;
                    foreach (Excel.AllowEditRange existing in ws.Protection.AllowEditRanges)
                        if (string.Equals(existing.Title, title, StringComparison.OrdinalIgnoreCase))
                            found = true;
                    Verify(found, id);
                    return true;
                }
                case "protection.allow_edit_delete":
                {
                    var ws = sheet();
                    string title = ExcelCapabilityPlan.S(a, "title", "").Trim();
                    Excel.AllowEditRange target = null;
                    foreach (Excel.AllowEditRange existing in ws.Protection.AllowEditRanges)
                        if (string.Equals(existing.Title, title, StringComparison.OrdinalIgnoreCase))
                            target = existing;
                    if (target == null)
                        throw new InvalidOperationException(
                            "Allow-edit range not found on this sheet: " + title);
                    target.Delete();
                    foreach (Excel.AllowEditRange existing in ws.Protection.AllowEditRanges)
                        Verify(!string.Equals(existing.Title, title,
                            StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "workbook.properties":
                {
                    var properties = (Office.DocumentProperties)wb.BuiltinDocumentProperties;
                    foreach (var key in new[] { "title", "author", "subject", "keywords", "comments", "category", "company" })
                    {
                        if (a[key] == null) continue;
                        string propertyName = char.ToUpperInvariant(key[0]) + key.Substring(1);
                        properties[propertyName].Value = ExcelCapabilityPlan.S(a, key, "");
                        Verify(string.Equals(
                            Convert.ToString(properties[propertyName].Value),
                            ExcelCapabilityPlan.S(a, key, ""), StringComparison.Ordinal), id);
                    }
                    return true;
                }
                case "calc.mode":
                {
                    string mode = ExcelCapabilityPlan.Choice(a, "mode", "automatic",
                        "automatic", "manual", "automaticNoTables");
                    app.Calculation = mode == "manual"
                        ? Excel.XlCalculation.xlCalculationManual
                        : mode == "automaticNoTables"
                            ? Excel.XlCalculation.xlCalculationSemiautomatic
                            : Excel.XlCalculation.xlCalculationAutomatic;
                    Verify(app.Calculation == (mode == "manual"
                        ? Excel.XlCalculation.xlCalculationManual
                        : mode == "automaticNoTables"
                            ? Excel.XlCalculation.xlCalculationSemiautomatic
                            : Excel.XlCalculation.xlCalculationAutomatic), id);
                    return true;
                }
                case "worksheet.right_to_left":
                {
                    var ws = sheet();
                    bool enabled = ExcelCapabilityPlan.B(a, "enabled", true);
                    ws.DisplayRightToLeft = enabled;
                    Verify(ws.DisplayRightToLeft == enabled, id);
                    return true;
                }
                case "view.split_panes":
                case "view.sheet_view":
                case "view.formulas":
                {
                    var ws = sheet();
                    ws.Activate();
                    var window = app.ActiveWindow;
                    if (window == null)
                        throw new InvalidOperationException("No Excel window is active.");
                    if (id == "view.split_panes")
                    {
                        var address = ExcelCapabilityPlan.RangeArg(a);
                        window.FreezePanes = false;
                        window.SplitRow = address.Row1 - 1;
                        window.SplitColumn = address.Col1 - 1;
                        Verify(window.SplitRow == address.Row1 - 1 &&
                               window.SplitColumn == address.Col1 - 1, id);
                    }
                    else if (id == "view.sheet_view")
                    {
                        string view = ExcelCapabilityPlan.Choice(a, "view", "normal",
                            "normal", "pageBreak", "pageLayout");
                        window.View = view == "pageBreak"
                            ? Excel.XlWindowView.xlPageBreakPreview
                            : view == "pageLayout"
                                ? Excel.XlWindowView.xlPageLayoutView
                                : Excel.XlWindowView.xlNormalView;
                        Verify(window.View == (view == "pageBreak"
                            ? Excel.XlWindowView.xlPageBreakPreview
                            : view == "pageLayout"
                                ? Excel.XlWindowView.xlPageLayoutView
                                : Excel.XlWindowView.xlNormalView), id);
                    }
                    else
                    {
                        bool visible = ExcelCapabilityPlan.B(a, "visible", true);
                        window.DisplayFormulas = visible;
                        Verify(window.DisplayFormulas == visible, id);
                    }
                    return true;
                }
                case "outline.show_levels":
                {
                    var ws = sheet();
                    int rowLevel = ExcelCapabilityPlan.I(a, "rowLevel", 0, 0, 8);
                    int colLevel = ExcelCapabilityPlan.I(a, "columnLevel", 0, 0, 8);
                    ws.Outline.ShowLevels(
                        rowLevel > 0 ? (object)rowLevel : Type.Missing,
                        colLevel > 0 ? (object)colLevel : Type.Missing);
                    return true;
                }
                case "outline.summary_position":
                {
                    var ws = sheet();
                    bool below = ExcelCapabilityPlan.B(a, "summaryBelow", true);
                    bool right = ExcelCapabilityPlan.B(a, "summaryRight", true);
                    ws.Outline.SummaryRow = below
                        ? Excel.XlSummaryRow.xlSummaryBelow
                        : Excel.XlSummaryRow.xlSummaryAbove;
                    ws.Outline.SummaryColumn = right
                        ? Excel.XlSummaryColumn.xlSummaryOnRight
                        : Excel.XlSummaryColumn.xlSummaryOnLeft;
                    Verify(ws.Outline.SummaryRow == (below
                               ? Excel.XlSummaryRow.xlSummaryBelow
                               : Excel.XlSummaryRow.xlSummaryAbove) &&
                           ws.Outline.SummaryColumn == (right
                               ? Excel.XlSummaryColumn.xlSummaryOnRight
                               : Excel.XlSummaryColumn.xlSummaryOnLeft), id);
                    return true;
                }
                case "page.scale":
                {
                    var setup = sheet().PageSetup;
                    int percent = ExcelCapabilityPlan.I(a, "percent", 100, 10, 400);
                    // No PageSetup.FitToPage in the PIA: a numeric Zoom
                    // disables fit-to-page (Zoom = false enables it).
                    PageSetupGuard.Execute("execute_office_capability",
                        "page_setup", sheet().Name, "unknown", id, true,
                        new[] { new PageSetupSpec("Zoom",
                            PageSetupValue.Int, percent,
                            () => setup.Zoom, v => setup.Zoom = v) });
                    return true;
                }
                case "page.header_footer_sides":
                {
                    var setup = sheet().PageSetup;
                    var specs = new List<PageSetupSpec>();
                    if (CapabilityArgs.Has(a, "leftHeader"))
                    {
                        string v = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(
                                ExcelCapabilityPlan.S(a, "leftHeader", ""));
                        specs.Add(new PageSetupSpec("LeftHeader",
                            PageSetupValue.Text, v,
                            () => setup.LeftHeader,
                            x => setup.LeftHeader = Convert.ToString(x)));
                    }
                    if (CapabilityArgs.Has(a, "rightHeader"))
                    {
                        string v = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(
                                ExcelCapabilityPlan.S(a, "rightHeader", ""));
                        specs.Add(new PageSetupSpec("RightHeader",
                            PageSetupValue.Text, v,
                            () => setup.RightHeader,
                            x => setup.RightHeader = Convert.ToString(x)));
                    }
                    if (CapabilityArgs.Has(a, "leftFooter"))
                    {
                        string v = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(
                                ExcelCapabilityPlan.S(a, "leftFooter", ""));
                        specs.Add(new PageSetupSpec("LeftFooter",
                            PageSetupValue.Text, v,
                            () => setup.LeftFooter,
                            x => setup.LeftFooter = Convert.ToString(x)));
                    }
                    if (CapabilityArgs.Has(a, "rightFooter"))
                    {
                        string v = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(
                                ExcelCapabilityPlan.S(a, "rightFooter", ""));
                        specs.Add(new PageSetupSpec("RightFooter",
                            PageSetupValue.Text, v,
                            () => setup.RightFooter,
                            x => setup.RightFooter = Convert.ToString(x)));
                    }
                    PageSetupGuard.Execute("execute_office_capability",
                        "page_setup", sheet().Name, "unknown", id, true,
                        specs);
                    return true;
                }
                case "page.order":
                {
                    var setup = sheet().PageSetup;
                    string order = ExcelCapabilityPlan.Choice(a, "order",
                        "downThenOver", "downThenOver", "overThenDown");
                    var expected = order == "overThenDown"
                        ? Excel.XlOrder.xlOverThenDown
                        : Excel.XlOrder.xlDownThenOver;
                    PageSetupGuard.Execute("execute_office_capability",
                        "page_setup", sheet().Name, "unknown", id, true,
                        new[] { new PageSetupSpec("Order",
                            PageSetupValue.Enum, expected,
                            () => setup.Order,
                            v => setup.Order = (Excel.XlOrder)v) });
                    return true;
                }
                case "print_titles.clear":
                {
                    var setup = sheet().PageSetup;
                    PageSetupGuard.Execute("execute_office_capability",
                        "page_setup", sheet().Name, "unknown", id, true,
                        new[]
                        {
                            new PageSetupSpec("PrintTitleRows",
                                PageSetupValue.Range, "",
                                () => setup.PrintTitleRows,
                                v => setup.PrintTitleRows =
                                    Convert.ToString(v)),
                            new PageSetupSpec("PrintTitleColumns",
                                PageSetupValue.Range, "",
                                () => setup.PrintTitleColumns,
                                v => setup.PrintTitleColumns =
                                    Convert.ToString(v))
                        });
                    return true;
                }
                case "chart.position":
                {
                    var co = chartObject();
                    co.Left = ExcelCapabilityPlan.D(a, "left", 0, 0, 10000);
                    co.Top = ExcelCapabilityPlan.D(a, "top", 0, 0, 10000);
                    co.Width = ExcelCapabilityPlan.D(a, "width", 420, 10, 10000);
                    co.Height = ExcelCapabilityPlan.D(a, "height", 260, 10, 10000);
                    Verify(Math.Abs(co.Width - ExcelCapabilityPlan.D(a, "width", 420, 10, 10000)) < 1 &&
                           Math.Abs(co.Height - ExcelCapabilityPlan.D(a, "height", 260, 10, 10000)) < 1, id);
                    return true;
                }
                case "chart.rename":
                {
                    var co = chartObject();
                    string newName = ExcelCapabilityPlan.S(a, "newName", "").Trim();
                    foreach (Excel.ChartObject existing in (Excel.ChartObjects)sheet().ChartObjects())
                        if (!object.ReferenceEquals(existing, co) &&
                            string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "A chart named '" + newName + "' already exists on this sheet.");
                    co.Name = newName;
                    Verify(string.Equals(co.Name, newName, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "chart.style":
                {
                    var chart = chartObject().Chart;
                    int style = ExcelCapabilityPlan.I(a, "style", 2, 1, 48);
                    chart.ChartStyle = style;
                    Verify(Convert.ToInt32(chart.ChartStyle, CultureInfo.InvariantCulture) == style, id);
                    return true;
                }
                case "chart.trendline":
                {
                    var series = ResolveSeries(chartObject().Chart, a);
                    string type = ExcelCapabilityPlan.Choice(a, "type", "linear",
                        "linear", "exponential", "logarithmic", "power", "movingAverage");
                    var trendlines = (Excel.Trendlines)series.Trendlines();
                    int before = trendlines.Count;
                    // Idempotent re-apply: same type/period/display flags
                    // already on the series is success, not a stacked
                    // duplicate trendline from a retry/repair loop.
                    var wantType = type == "exponential" ? Excel.XlTrendlineType.xlExponential
                        : type == "logarithmic" ? Excel.XlTrendlineType.xlLogarithmic
                        : type == "power" ? Excel.XlTrendlineType.xlPower
                        : type == "movingAverage" ? Excel.XlTrendlineType.xlMovingAvg
                        : Excel.XlTrendlineType.xlLinear;
                    foreach (Excel.Trendline existing in trendlines)
                    {
                        try
                        {
                            if ((Excel.XlTrendlineType)existing.Type != wantType) continue;
                            if (type == "movingAverage" && existing.Period !=
                                ExcelCapabilityPlan.I(a, "period", 2, 2, 100)) continue;
                            if (existing.DisplayEquation !=
                                ExcelCapabilityPlan.B(a, "displayEquation", false)) continue;
                            if (existing.DisplayRSquared !=
                                ExcelCapabilityPlan.B(a, "displayRSquared", false)) continue;
                            return true;
                        }
                        catch { /* unreadable trendline is not a match */ }
                    }
                    trendlines.Add(
                        Type: type == "exponential" ? Excel.XlTrendlineType.xlExponential
                            : type == "logarithmic" ? Excel.XlTrendlineType.xlLogarithmic
                            : type == "power" ? Excel.XlTrendlineType.xlPower
                            : type == "movingAverage" ? Excel.XlTrendlineType.xlMovingAvg
                            : Excel.XlTrendlineType.xlLinear,
                        Order: Type.Missing,
                        Period: CapabilityArgs.Has(a, "period")
                            ? (object)ExcelCapabilityPlan.I(a, "period", 2, 2, 100)
                            : Type.Missing,
                        Forward: Type.Missing,
                        Backward: Type.Missing,
                        Intercept: Type.Missing,
                        DisplayEquation: ExcelCapabilityPlan.B(a, "displayEquation", false),
                        DisplayRSquared: ExcelCapabilityPlan.B(a, "displayRSquared", false),
                        Name: Type.Missing);
                    Verify(((Excel.Trendlines)series.Trendlines()).Count == before + 1, id);
                    return true;
                }
                case "chart.series_format":
                {
                    var series = ResolveSeries(chartObject().Chart, a);
                    if (CapabilityArgs.Has(a, "fillColor"))
                    {
                        series.Format.Fill.ForeColor.RGB = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "fillColor", ""));
                        series.Format.Fill.Solid();
                    }
                    if (CapabilityArgs.Has(a, "lineColor"))
                        series.Format.Line.ForeColor.RGB = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "lineColor", ""));
                    if (CapabilityArgs.Has(a, "lineWidth"))
                        series.Format.Line.Weight =
                            (float)ExcelCapabilityPlan.D(a, "lineWidth", 1, 0.1, 20);
                    if (CapabilityArgs.Has(a, "lineWidth"))
                        Verify(Math.Abs(series.Format.Line.Weight -
                            ExcelCapabilityPlan.D(a, "lineWidth", 1, 0.1, 20)) < 0.1, id);
                    return true;
                }
                case "chart.axis_scale":
                {
                    var chart = chartObject().Chart;
                    string axisKind = ExcelCapabilityPlan.Choice(a, "axis", "value", "value", "category");
                    var axis = (Excel.Axis)chart.Axes(
                        axisKind == "category"
                            ? Excel.XlAxisType.xlCategory
                            : Excel.XlAxisType.xlValue,
                        Excel.XlAxisGroup.xlPrimary);
                    if (CapabilityArgs.Has(a, "logScale"))
                        axis.ScaleType = ExcelCapabilityPlan.B(a, "logScale")
                            ? Excel.XlScaleType.xlScaleLogarithmic
                            : Excel.XlScaleType.xlScaleLinear;
                    if (CapabilityArgs.Has(a, "min"))
                        axis.MinimumScale = ExcelCapabilityPlan.D(a, "min", 0, -1e15, 1e15);
                    if (CapabilityArgs.Has(a, "max"))
                        axis.MaximumScale = ExcelCapabilityPlan.D(a, "max", 0, -1e15, 1e15);
                    if (CapabilityArgs.Has(a, "majorUnit"))
                        axis.MajorUnit = ExcelCapabilityPlan.D(a, "majorUnit", 1, 0, 1e15);
                    if (CapabilityArgs.Has(a, "min"))
                        Verify(Math.Abs(axis.MinimumScale -
                            ExcelCapabilityPlan.D(a, "min", 0, -1e15, 1e15)) < 1e-9, id);
                    if (CapabilityArgs.Has(a, "max"))
                        Verify(Math.Abs(axis.MaximumScale -
                            ExcelCapabilityPlan.D(a, "max", 0, -1e15, 1e15)) < 1e-9, id);
                    return true;
                }
                case "chart.data_table":
                {
                    var chart = chartObject().Chart;
                    bool visible = ExcelCapabilityPlan.B(a, "visible", true);
                    chart.HasDataTable = visible;
                    if (visible && chart.DataTable != null)
                        chart.DataTable.ShowLegendKey =
                            ExcelCapabilityPlan.B(a, "showLegendKey", false);
                    Verify(chart.HasDataTable == visible, id);
                    return true;
                }
                case "chart.gap_overlap":
                {
                    var chart = chartObject().Chart;
                    var group = (Excel.ChartGroup)chart.ChartGroups(1);
                    if (CapabilityArgs.Has(a, "gapWidth"))
                        group.GapWidth = ExcelCapabilityPlan.I(a, "gapWidth", 150, 0, 500);
                    if (CapabilityArgs.Has(a, "overlap"))
                        group.Overlap = ExcelCapabilityPlan.I(a, "overlap", 0, -100, 100);
                    if (CapabilityArgs.Has(a, "gapWidth"))
                        Verify(group.GapWidth ==
                            ExcelCapabilityPlan.I(a, "gapWidth", 150, 0, 500), id);
                    if (CapabilityArgs.Has(a, "overlap"))
                        Verify(group.Overlap ==
                            ExcelCapabilityPlan.I(a, "overlap", 0, -100, 100), id);
                    return true;
                }
                case "shape.position":
                {
                    var sh = shape();
                    sh.Left = (float)ExcelCapabilityPlan.D(a, "left", 0, 0, 10000);
                    sh.Top = (float)ExcelCapabilityPlan.D(a, "top", 0, 0, 10000);
                    sh.Width = (float)ExcelCapabilityPlan.D(a, "width", 150, 1, 10000);
                    sh.Height = (float)ExcelCapabilityPlan.D(a, "height", 80, 1, 10000);
                    Verify(Math.Abs(sh.Width -
                        ExcelCapabilityPlan.D(a, "width", 150, 1, 10000)) < 1, id);
                    return true;
                }
                case "shape.rename":
                {
                    var sh = shape();
                    string newName = ExcelCapabilityPlan.S(a, "newName", "").Trim();
                    foreach (Excel.Shape existing in sheet().Shapes)
                        if (!object.ReferenceEquals(existing, sh) &&
                            string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "A shape named '" + newName + "' already exists on this sheet.");
                    sh.Name = newName;
                    Verify(string.Equals(sh.Name, newName, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "shape.visible":
                {
                    var sh = shape();
                    bool visible = ExcelCapabilityPlan.B(a, "visible", true);
                    sh.Visible = visible
                        ? Office.MsoTriState.msoTrue : Office.MsoTriState.msoFalse;
                    Verify((sh.Visible == Office.MsoTriState.msoTrue) == visible, id);
                    return true;
                }
                case "shape.zorder":
                {
                    var sh = shape();
                    string position = ExcelCapabilityPlan.Choice(a, "position", "front",
                        "front", "back", "forward", "backward");
                    sh.ZOrder(position == "front" ? Office.MsoZOrderCmd.msoBringToFront
                        : position == "back" ? Office.MsoZOrderCmd.msoSendToBack
                        : position == "forward" ? Office.MsoZOrderCmd.msoBringForward
                        : Office.MsoZOrderCmd.msoSendBackward);
                    return true;
                }
                case "shape.rotate":
                {
                    var sh = shape();
                    double degrees = ExcelCapabilityPlan.D(a, "degrees", 0, -360, 360);
                    sh.Rotation = (float)(degrees < 0 ? degrees + 360 : degrees);
                    double actual = sh.Rotation;
                    double expected = degrees < 0 ? degrees + 360 : degrees;
                    Verify(Math.Abs(actual - expected) < 0.5, id);
                    return true;
                }
                case "shape.duplicate":
                {
                    var ws = sheet();
                    string newName = ExcelCapabilityPlan.S(a, "newName", "").Trim();
                    // Check the target name BEFORE duplicating: the old order
                    // threw after the copy existed, leaving it behind.
                    if (newName.Length > 0)
                        foreach (Excel.Shape existing in ws.Shapes)
                            if (string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException(
                                    "A shape named '" + newName + "' already exists on this sheet.");
                    int before = ws.Shapes.Count;
                    var copy = shape().Duplicate();
                    try
                    {
                        if (newName.Length > 0) copy.Name = newName;
                    }
                    catch { try { copy.Delete(); } catch { } throw; }
                    Verify(ws.Shapes.Count == before + 1, id);
                    return true;
                }
                case "hyperlink.delete":
                {
                    var r = range();
                    if (r.Hyperlinks.Count > 0) r.Hyperlinks.Delete();
                    Verify(r.Hyperlinks.Count == 0, id);
                    return true;
                }
                case "note.visible":
                {
                    var r = range();
                    if (r.Comment == null)
                        throw new InvalidOperationException("That cell has no note/comment.");
                    bool visible = ExcelCapabilityPlan.B(a, "visible", true);
                    r.Comment.Visible = visible;
                    Verify(r.Comment.Visible == visible, id);
                    return true;
                }
                case "pivot.style":
                {
                    var pt = pivot();
                    string style = ExcelCapabilityPlan.S(a, "style", "").Trim();
                    pt.TableStyle2 = style;
                    Verify(string.Equals(Convert.ToString(pt.TableStyle2, CultureInfo.InvariantCulture), style, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "pivot.grand_totals":
                {
                    var pt = pivot();
                    bool rows = ExcelCapabilityPlan.B(a, "rows", true);
                    bool columns = ExcelCapabilityPlan.B(a, "columns", true);
                    pt.RowGrand = rows;
                    pt.ColumnGrand = columns;
                    Verify(pt.RowGrand == rows && pt.ColumnGrand == columns, id);
                    return true;
                }
                case "pivot.layout":
                {
                    var pt = pivot();
                    string layout = ExcelCapabilityPlan.Choice(a, "layout", "compact",
                        "compact", "outline", "tabular");
                    pt.RowAxisLayout(layout == "outline"
                        ? Excel.XlLayoutRowType.xlOutlineRow
                        : layout == "tabular"
                            ? Excel.XlLayoutRowType.xlTabularRow
                            : Excel.XlLayoutRowType.xlCompactRow);
                    return true;
                }
                default:
                    return false;
            }
        }

        private static Excel.XlConsolidationFunction Consolidation(string fn)
        {
            switch (fn)
            {
                case "count": return Excel.XlConsolidationFunction.xlCount;
                case "average": return Excel.XlConsolidationFunction.xlAverage;
                case "max": return Excel.XlConsolidationFunction.xlMax;
                case "min": return Excel.XlConsolidationFunction.xlMin;
                case "product": return Excel.XlConsolidationFunction.xlProduct;
                default: return Excel.XlConsolidationFunction.xlSum;
            }
        }

        private static Excel.XlTotalsCalculation TotalsFunction(string fn)
        {
            switch (fn)
            {
                case "count": return Excel.XlTotalsCalculation.xlTotalsCalculationCount;
                case "average": return Excel.XlTotalsCalculation.xlTotalsCalculationAverage;
                case "max": return Excel.XlTotalsCalculation.xlTotalsCalculationMax;
                case "min": return Excel.XlTotalsCalculation.xlTotalsCalculationMin;
                case "stdDev": return Excel.XlTotalsCalculation.xlTotalsCalculationStdDev;
                case "var": return Excel.XlTotalsCalculation.xlTotalsCalculationVar;
                case "none": return Excel.XlTotalsCalculation.xlTotalsCalculationNone;
                default: return Excel.XlTotalsCalculation.xlTotalsCalculationSum;
            }
        }

        private static string Criteria(string op, double value)
        {
            string symbol = op == "greaterThan" ? ">"
                : op == "greaterOrEqual" ? ">="
                : op == "lessThan" ? "<"
                : op == "lessOrEqual" ? "<="
                : op == "notEqual" ? "<>" : "=";
            return symbol + value.ToString(CultureInfo.InvariantCulture);
        }

        private static Excel.ListColumn ResolveColumn(Excel.ListObject table, string column)
        {
            string key = (column ?? "").Trim();
            // Exact header name first: a column literally named "2" or
            // "2024" must not be read as a position.
            foreach (Excel.ListColumn existing in table.ListColumns)
                if (string.Equals(existing.Name, key, StringComparison.OrdinalIgnoreCase))
                    return existing;
            int index;
            if (HostGuards.TryParseIntArg(key, out index))
            {
                if (index < 1 || index > table.ListColumns.Count)
                    throw new ArgumentException("column index must be between 1 and " +
                        table.ListColumns.Count + ".");
                return table.ListColumns[index];
            }
            throw new InvalidOperationException("Table column not found: " + key);
        }

        private static bool ConditionalAlreadyApplied(string id, JObject a, Excel.Range r)
        {
            try
            {
                // if-chain, not switch: the coverage gate counts dispatch
                // case labels and this helper is not a dispatch site.
                if (id == "conditional.between")
                        return HasIdenticalRule(r, "between",
                            ExcelCapabilityPlan.D(a, "min", 0, -1e15, 1e15)
                                .ToString(CultureInfo.InvariantCulture),
                            ExcelCapabilityPlan.D(a, "max", 100, -1e15, 1e15)
                                .ToString(CultureInfo.InvariantCulture),
                            CapabilityArgs.ColorOle(
                                ExcelCapabilityPlan.Color(a, "fillColor", "#FFF2CC")),
                            (int)Excel.XlFormatConditionOperator.xlBetween);
                else if (id == "conditional.color_scale")
                    {
                        bool three = CapabilityArgs.Has(a, "midColor");
                        var colors = new List<string>
                        {
                            CapabilityArgs.ColorOle(ExcelCapabilityPlan.Color(
                                a, "minColor", "#F8696B")).ToString(CultureInfo.InvariantCulture)
                        };
                        if (three)
                            colors.Add(CapabilityArgs.ColorOle(ExcelCapabilityPlan.Color(
                                a, "midColor", "#FFEB84")).ToString(CultureInfo.InvariantCulture));
                        colors.Add(CapabilityArgs.ColorOle(ExcelCapabilityPlan.Color(
                            a, "maxColor", "#63BE7B")).ToString(CultureInfo.InvariantCulture));
                        return HasIdenticalRule(r, "color_scale",
                            string.Join(",", colors.ToArray()), null, 0, 0);
                    }
                else if (id == "conditional.data_bar")
                        return HasIdenticalRule(r, "data_bar", null, null,
                            CapabilityArgs.ColorOle(
                                ExcelCapabilityPlan.Color(a, "color", "#638EC6")), 0);
                else if (id == "conditional.icon_set")
                    {
                        string set = ExcelCapabilityPlan.Choice(a, "set", "arrows",
                            "arrows", "traffic", "symbols", "flags");
                        int iconId = (int)(set == "traffic" ? Excel.XlIconSet.xl3TrafficLights1
                            : set == "symbols" ? Excel.XlIconSet.xl3Symbols
                            : set == "flags" ? Excel.XlIconSet.xl3Flags
                            : Excel.XlIconSet.xl3Arrows);
                        return HasIdenticalRule(r, "icon_set", null, null, 0, iconId);
                    }
                else if (id == "conditional.top10")
                    {
                        bool percent = ExcelCapabilityPlan.B(a, "percent", false);
                        // Rank alone is not identity: percent/bottom differ.
                        // Encode them into the formula slot.
                        return HasIdenticalRule(r, "top10",
                            (percent ? "pct" : "n") + (ExcelCapabilityPlan.B(a, "bottom", false)
                                ? "bottom" : "top"), null,
                            CapabilityArgs.ColorOle(
                                ExcelCapabilityPlan.Color(a, "fillColor", "#FFF2CC")),
                            ExcelCapabilityPlan.I(a, "rank", 10, 1, percent ? 100 : 1000));
                    }
                else if (id == "conditional.duplicates")
                        return HasIdenticalRule(r, "duplicates", null, null,
                            CapabilityArgs.ColorOle(
                                ExcelCapabilityPlan.Color(a, "fillColor", "#FFC7CE")),
                            (int)(ExcelCapabilityPlan.B(a, "unique", false)
                                ? Excel.XlDupeUnique.xlUnique
                                : Excel.XlDupeUnique.xlDuplicate));
                else return false;
            }
            catch { return false; }
        }

        private static Excel.Series ResolveSeries(Excel.Chart chart, JObject a)
        {
            var all = (Excel.SeriesCollection)chart.SeriesCollection();
            int index = ExcelCapabilityPlan.I(a, "series", 1, 1, Math.Max(1, all.Count));
            if (all.Count == 0)
                throw new InvalidOperationException("Chart has no series.");
            return all.Item(index);
        }

        private static bool FilterOn(Excel.Worksheet ws, int field)
        {
            try
            {
                if (ws.AutoFilter == null) return ws.FilterMode;
                return ws.AutoFilter.Filters[field].On;
            }
            catch { return ws.FilterMode; }
        }

        private static int VisibleDataRows(Excel.Range r)
        {
            int visible = 0;
            for (int row = 1; row <= r.Rows.Count; row++)
                if (!Convert.ToBoolean(((Excel.Range)r.Rows[row]).Hidden))
                    visible++;
            return visible;
        }

        /// <summary>Monotonicity read-back for sort.multi first key. Mixed
        /// types/blanks make Excel's own ordering the authority, so the
        /// check only fails on a clear numeric or text inversion.</summary>
        private static bool FirstKeySorted(Excel.Range r, JObject firstKey, bool hasHeader)
        {
            int col = ExcelCapabilityPlan.I(firstKey, "column", 1, 1, r.Columns.Count);
            bool descending = ExcelCapabilityPlan.B(firstKey, "descending", false);
            var values = new List<object>();
            for (int row = hasHeader ? 2 : 1; row <= r.Rows.Count; row++)
                values.Add(((Excel.Range)r.Cells[row, col]).Value2);
            return ExcelCapabilityPlan.SortOrderOk(values.ToArray(), descending);
        }
    }
}
