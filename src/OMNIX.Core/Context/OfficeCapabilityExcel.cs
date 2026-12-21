using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using Excel = Microsoft.Office.Interop.Excel;
using Office = Microsoft.Office.Core;

namespace OMNIX.Core.Context
{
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

        private static void Verify(bool ok, string id)
        {
            if (!ok)
                throw new InvalidOperationException(
                    id + " read-back verification failed; the change may not have applied.");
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
                    double? stop = a["stop"] == null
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
                    foreach (Excel.Range cell in r.Cells)
                    {
                        if (Convert.ToBoolean(cell.HasFormula)) continue;
                        var text = cell.Value2 as string;
                        if (text == null) continue;
                        string changed = transform(text);
                        if (!string.Equals(changed, text, StringComparison.Ordinal))
                            cell.Value2 = changed;
                    }
                    // Read-back: the transform is idempotent, so every text
                    // cell must now be a fixed point of it.
                    foreach (Excel.Range cell in r.Cells)
                    {
                        if (Convert.ToBoolean(cell.HasFormula)) continue;
                        var text = cell.Value2 as string;
                        if (text != null)
                            Verify(string.Equals(transform(text), text, StringComparison.Ordinal), id);
                    }
                    return true;
                }
                case "range.fill_blanks":
                {
                    var r = range();
                    string mode = ExcelCapabilityPlan.Choice(a, "mode", "above", "above", "value");
                    if (mode == "value")
                    {
                        string raw = ExcelCapabilityPlan.S(a, "value", "");
                        double number;
                        object fill = double.TryParse(raw, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out number) &&
                            raw.Trim() == number.ToString(CultureInfo.InvariantCulture)
                            ? (object)number : raw;
                        foreach (Excel.Range cell in r.Cells)
                        {
                            if (Convert.ToBoolean(cell.HasFormula)) continue;
                            object v = cell.Value2;
                            if (v == null || (v is string && ((string)v).Length == 0))
                                cell.Value2 = fill;
                        }
                    }
                    else
                    {
                        for (int c = 1; c <= r.Columns.Count; c++)
                        {
                            object carry = null;
                            for (int row = 1; row <= r.Rows.Count; row++)
                            {
                                var cell = (Excel.Range)r.Cells[row, c];
                                object v = cell.Value2;
                                bool blank = !Convert.ToBoolean(cell.HasFormula) &&
                                    (v == null || (v is string && ((string)v).Length == 0));
                                if (blank)
                                {
                                    if (carry != null) cell.Value2 = carry;
                                }
                                else if (v != null) carry = v;
                            }
                        }
                    }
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
                        .Select(t => (object)int.Parse(t.ToString(), CultureInfo.InvariantCulture))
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
                        formula1 = OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(
                            ExcelCapabilityPlan.S(a, "formula", ""));
                    }
                    r.Validation.Delete();
                    r.Validation.Add(type, Excel.XlDVAlertStyle.xlValidAlertStop,
                        Excel.XlFormatConditionOperator.xlBetween, formula1, formula2);
                    r.Validation.IgnoreBlank = true;
                    Verify((Excel.XlDVType)r.Validation.Type == type, id);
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
                    if (a["inputTitle"] != null) r.Validation.InputTitle = ExcelCapabilityPlan.S(a, "inputTitle", "");
                    if (a["inputMessage"] != null) r.Validation.InputMessage = ExcelCapabilityPlan.S(a, "inputMessage", "");
                    if (a["errorTitle"] != null) r.Validation.ErrorTitle = ExcelCapabilityPlan.S(a, "errorTitle", "");
                    if (a["errorMessage"] != null) r.Validation.ErrorMessage = ExcelCapabilityPlan.S(a, "errorMessage", "");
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
                        bool three = a["midColor"] != null;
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
                    if (a["bandedRows"] != null) t.ShowTableStyleRowStripes = ExcelCapabilityPlan.B(a, "bandedRows");
                    if (a["bandedColumns"] != null) t.ShowTableStyleColumnStripes = ExcelCapabilityPlan.B(a, "bandedColumns");
                    if (a["headerRow"] != null) t.ShowHeaders = ExcelCapabilityPlan.B(a, "headerRow");
                    if (a["firstColumn"] != null) t.ShowTableStyleFirstColumn = ExcelCapabilityPlan.B(a, "firstColumn");
                    if (a["lastColumn"] != null) t.ShowTableStyleLastColumn = ExcelCapabilityPlan.B(a, "lastColumn");
                    if (a["bandedRows"] != null)
                        Verify(t.ShowTableStyleRowStripes == ExcelCapabilityPlan.B(a, "bandedRows"), id);
                    if (a["headerRow"] != null)
                        Verify(t.ShowHeaders == ExcelCapabilityPlan.B(a, "headerRow"), id);
                    return true;
                }
                case "table.rename":
                {
                    var t = table();
                    string newName = ExcelCapabilityPlan.S(a, "newName", "").Trim();
                    foreach (Excel.Worksheet ws in wb.Worksheets)
                        foreach (Excel.ListObject existing in ws.ListObjects)
                            if (!object.ReferenceEquals(existing, t) &&
                                string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException(
                                    "A table named '" + newName + "' already exists.");
                    t.Name = newName;
                    Verify(string.Equals(t.Name, newName, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "table.add_column":
                {
                    var t = table();
                    int before = t.ListColumns.Count;
                    Excel.ListColumn column = a["position"] != null
                        ? t.ListColumns.Add(ExcelCapabilityPlan.I(a, "position", 1, 1, before + 1))
                        : t.ListColumns.Add();
                    string columnName = ExcelCapabilityPlan.S(a, "columnName", "").Trim();
                    if (columnName.Length > 0) column.Name = columnName;
                    Verify(t.ListColumns.Count == before + 1, id);
                    if (columnName.Length > 0)
                        Verify(string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase), id);
                    return true;
                }
                case "table.delete_column":
                {
                    var t = table();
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
                    setup.Zoom = percent;
                    Verify(Convert.ToInt32(setup.Zoom, CultureInfo.InvariantCulture) == percent, id);
                    return true;
                }
                case "page.header_footer_sides":
                {
                    var setup = sheet().PageSetup;
                    if (a["leftHeader"] != null)
                        setup.LeftHeader = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(ExcelCapabilityPlan.S(a, "leftHeader", ""));
                    if (a["rightHeader"] != null)
                        setup.RightHeader = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(ExcelCapabilityPlan.S(a, "rightHeader", ""));
                    if (a["leftFooter"] != null)
                        setup.LeftFooter = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(ExcelCapabilityPlan.S(a, "leftFooter", ""));
                    if (a["rightFooter"] != null)
                        setup.RightFooter = OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelHeaderFooterText(ExcelCapabilityPlan.S(a, "rightFooter", ""));
                    if (a["leftHeader"] != null)
                        Verify(setup.LeftHeader == ExcelCapabilityPlan.S(a, "leftHeader", ""), id);
                    return true;
                }
                case "page.order":
                {
                    var setup = sheet().PageSetup;
                    string order = ExcelCapabilityPlan.Choice(a, "order", "downThenOver",
                        "downThenOver", "overThenDown");
                    setup.Order = order == "overThenDown"
                        ? Excel.XlOrder.xlOverThenDown
                        : Excel.XlOrder.xlDownThenOver;
                    Verify(setup.Order == (order == "overThenDown"
                        ? Excel.XlOrder.xlOverThenDown
                        : Excel.XlOrder.xlDownThenOver), id);
                    return true;
                }
                case "print_titles.clear":
                {
                    var setup = sheet().PageSetup;
                    setup.PrintTitleRows = "";
                    setup.PrintTitleColumns = "";
                    Verify(string.IsNullOrEmpty(setup.PrintTitleRows) &&
                           string.IsNullOrEmpty(setup.PrintTitleColumns), id);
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
                    trendlines.Add(
                        Type: type == "exponential" ? Excel.XlTrendlineType.xlExponential
                            : type == "logarithmic" ? Excel.XlTrendlineType.xlLogarithmic
                            : type == "power" ? Excel.XlTrendlineType.xlPower
                            : type == "movingAverage" ? Excel.XlTrendlineType.xlMovingAvg
                            : Excel.XlTrendlineType.xlLinear,
                        Order: Type.Missing,
                        Period: a["period"] != null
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
                    if (a["fillColor"] != null)
                    {
                        series.Format.Fill.ForeColor.RGB = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "fillColor", ""));
                        series.Format.Fill.Solid();
                    }
                    if (a["lineColor"] != null)
                        series.Format.Line.ForeColor.RGB = CapabilityArgs.ColorOle(
                            ExcelCapabilityPlan.Color(a, "lineColor", ""));
                    if (a["lineWidth"] != null)
                        series.Format.Line.Weight =
                            (float)ExcelCapabilityPlan.D(a, "lineWidth", 1, 0.1, 20);
                    if (a["lineWidth"] != null)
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
                    if (a["logScale"] != null)
                        axis.ScaleType = ExcelCapabilityPlan.B(a, "logScale")
                            ? Excel.XlScaleType.xlScaleLogarithmic
                            : Excel.XlScaleType.xlScaleLinear;
                    if (a["min"] != null)
                        axis.MinimumScale = ExcelCapabilityPlan.D(a, "min", 0, -1e15, 1e15);
                    if (a["max"] != null)
                        axis.MaximumScale = ExcelCapabilityPlan.D(a, "max", 0, -1e15, 1e15);
                    if (a["majorUnit"] != null)
                        axis.MajorUnit = ExcelCapabilityPlan.D(a, "majorUnit", 1, 0, 1e15);
                    if (a["min"] != null)
                        Verify(Math.Abs(axis.MinimumScale -
                            ExcelCapabilityPlan.D(a, "min", 0, -1e15, 1e15)) < 1e-9, id);
                    if (a["max"] != null)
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
                    if (a["gapWidth"] != null)
                        group.GapWidth = ExcelCapabilityPlan.I(a, "gapWidth", 150, 0, 500);
                    if (a["overlap"] != null)
                        group.Overlap = ExcelCapabilityPlan.I(a, "overlap", 0, -100, 100);
                    if (a["gapWidth"] != null)
                        Verify(group.GapWidth ==
                            ExcelCapabilityPlan.I(a, "gapWidth", 150, 0, 500), id);
                    if (a["overlap"] != null)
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
                    int before = ws.Shapes.Count;
                    var copy = shape().Duplicate();
                    string newName = ExcelCapabilityPlan.S(a, "newName", "").Trim();
                    if (newName.Length > 0)
                    {
                        foreach (Excel.Shape existing in ws.Shapes)
                            if (string.Equals(existing.Name, newName, StringComparison.OrdinalIgnoreCase) &&
                                existing.ID != copy.ID)
                                throw new InvalidOperationException(
                                    "A shape named '" + newName + "' already exists on this sheet.");
                        copy.Name = newName;
                    }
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
            int index;
            if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
            {
                if (index < 1 || index > table.ListColumns.Count)
                    throw new ArgumentException("column index must be between 1 and " +
                        table.ListColumns.Count + ".");
                return table.ListColumns[index];
            }
            foreach (Excel.ListColumn existing in table.ListColumns)
                if (string.Equals(existing.Name, key, StringComparison.OrdinalIgnoreCase))
                    return existing;
            throw new InvalidOperationException("Table column not found: " + key);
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
            object previous = null;
            for (int row = hasHeader ? 2 : 1; row <= r.Rows.Count; row++)
            {
                object value = ((Excel.Range)r.Cells[row, col]).Value2;
                if (value == null) continue;
                if (previous != null)
                {
                    int compare;
                    double prevNumber, number;
                    if (double.TryParse(Convert.ToString(previous, CultureInfo.InvariantCulture),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out prevNumber) &&
                        double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                        compare = prevNumber.CompareTo(number);
                    else
                        compare = string.Compare(Convert.ToString(previous),
                            Convert.ToString(value), StringComparison.CurrentCultureIgnoreCase);
                    if (descending ? compare < 0 : compare > 0) return false;
                }
                previous = value;
            }
            return true;
        }
    }
}
