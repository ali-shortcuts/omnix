using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Excel = Microsoft.Office.Interop.Excel;
using Office = Microsoft.Office.Core;
using OMNIX.Core.Errors;
using OMNIX.Core.Tools;
using OMNIX.Core.Util;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Excel adapter (spec Section 3, Layer 3): Workbook, Worksheet, Selection, Values, Formulas,
    /// Named Ranges, Charts (as image for Vision). All calls assume the Office UI thread.
    ///
    /// Important performance invariant: context reads are bounded BEFORE COM asks Excel for Value2
    /// or Formula arrays. Reading an entire-column / entire-sheet selection into memory and trimming
    /// it afterward can allocate millions of cells and freeze Office, so all bulk reads first resize
    /// to the configured context budget.
    /// </summary>
    public sealed class ExcelHostAdapter : IHostAdapter, IChangeReverter, IRequestScopeIdentityHost, IIndexedHostAdapter, IVisibleOfficeExecutionHost, IOfficeCapabilityHost, IOfficeRibbonHost, IOfficeAccessHost, Agent.IPlanVerificationHost, Agent.IPlanTargetInspectionHost, IStructuralLayoutHost, IDocumentSearchProvider
    {
        private const int DisplayMaxColumns = 8;
        private const int FormulaCellCap = 60;
        private const int CaptureCellCap = 5000;

        private readonly Excel.Application _app;
        // Previewed ExcelRange snapshot awaiting its after-state stamp
        // (same pattern as PowerPoint created-shape id stamping): only
        // the exact previewed arguments stamp, and the pending slot is
        // cleared before apply so a stale preview never stamps a
        // later unrelated write.
        private JournalSnapshot _pendingRangeSnapshot;
        private string _pendingRangeArgs;
        private readonly Func<int> _maxCells;
        private readonly Func<int> _maxChars;
        private Office.IRibbonUI _ribbonUi;

        public ExcelHostAdapter(Excel.Application app, Func<int> maxCells, Func<int> maxChars)
        {
            _app = app;
            _maxCells = maxCells;
            _maxChars = maxChars;
        }

        public HostType Host { get { return HostType.Excel; } }
        public string HostDisplayName { get { return "Excel"; } }

        public string CheckPostcondition(Newtonsoft.Json.Linq.JObject check) { return Agent.OfficePostconditions.ExcelCheck(_app, check); }
        public bool CreationTargetExists(string name)
        {
            var book=_app.ActiveWorkbook;
            if(book==null || book.ReadOnly || book.ProtectStructure)
                throw new InvalidOperationException("An editable workbook with unprotected structure is required for new sheets.");
            foreach(object item in book.Sheets)
            {
                var wsItem=item as Excel.Worksheet; var chartItem=item as Excel.Chart;
                string existing=wsItem!=null?wsItem.Name:(chartItem!=null?chartItem.Name:null);
                if(existing==null) continue;
                if(string.Equals(existing,name,StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public string ReadOfficeAccess()
        {
            try
            {
                var book = _app.ActiveWorkbook;
                if (book == null) return "host=Excel; documentPresent=false; reason=No active workbook. Open a workbook.";
                var sheet = _app.ActiveSheet as Excel.Worksheet;
                return "host=Excel; documentPresent=true; writeToolsExposed=true; readOnly=" + book.ReadOnly +
                    "; workbookStructureProtected=" + book.ProtectStructure +
                    "; activeSheetProtected=" + (sheet != null && sheet.ProtectContents) +
                    "; createDataTablePreflight=" + (!book.ReadOnly && !book.ProtectStructure ? "available_subject_to_approval" : "blocked_by_workbook_state") +
                    "; sheetProtectionDoesNotImplyAllWorkbookWritesBlocked=true; nativeOfficeValidationStillRequired=true";
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("gateway", "Office access inspection failed", ex);
                return "accessInspection=unknown; reason=Office did not return its state; do not infer that all write tools are unavailable";
            }
        }

        public string CapabilitySummary
        {
            get
            {
                return "Excel direct object-model access: workbook/worksheet navigation, bounded cell values/formulas/number formats, named ranges, tables, charts/shapes metadata, chart/current-view capture, new styled data tables, typed cell values, formulas, range highlighting, and bounded professional range formatting (font, alignment, number format, wrap, fill, border and AutoFit). Native Ribbon tabs are activated only to reveal the real area related to an actual OMNIX operation; OMNIX never pretends a Ribbon button was clicked when the Object Model performed the change.";
            }
        }

        public void BindRibbon(Office.IRibbonUI ribbonUi) { _ribbonUi = ribbonUi; }


        // Worksheets[name] throws DISP_E_BADINDEX for a not-yet-created
        // sheet (stage 1 reveal runs before create_data_table creates it);
        // reveal must quietly skip, never log a COM error (Ali bug file
        // 2026-12-21: reveal BADINDEX on db-lists).
        internal static Excel.Worksheet FindWorksheet(Excel.Workbook wb, string name)
        {
            if (wb == null || string.IsNullOrWhiteSpace(name)) return null;
            foreach (object item in wb.Worksheets)
            {
                var ws = item as Excel.Worksheet;
                if (ws != null && string.Equals(ws.Name, name,
                        StringComparison.OrdinalIgnoreCase)) return ws;
            }
            return null;
        }

        public void RevealOperation(string toolName, ToolArguments args, OfficeExecutionStage stage)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability)
            {
                try
                {
                    var nested = args.Token("args") as Newtonsoft.Json.Linq.JObject;
                    string capability = args.Get("capability", "");
                    string sheetName = nested != null && nested["sheet"] != null ? nested["sheet"].ToString() : "";
                    string address = nested != null && nested["address"] != null ? nested["address"].ToString() : "";
                    ActivateCapabilityRibbonTab(capability);
                    Excel.Workbook capabilityWorkbook=null; try{capabilityWorkbook=_app.ActiveWorkbook;}catch{}
                    if (capabilityWorkbook != null && !string.IsNullOrWhiteSpace(sheetName))
                    {
                        var ws = FindWorksheet(capabilityWorkbook, sheetName);
                        if (ws != null)
                        {
                            ws.Activate();
                            if (HostGuards.IsUnqualifiedRangeAddress(address)) ShowRange(ws.Range[address]);
                        }
                    }
                }
                catch { }
            }
            ActivateRelevantRibbonTab(toolName);
            var wb = _app.ActiveWorkbook;
            if (wb == null) return;

            try
            {
                if (toolName == ToolNames.ReadDocumentSection)
                {
                    string sheetName = args.Get("sheet", "");
                    if (string.IsNullOrWhiteSpace(sheetName)) return;
                    var ws = FindWorksheet(wb, sheetName);
                    if (ws == null) return;
                    int row = args.Integer("row", 1, 1, 1048576);
                    int col = args.Integer("column", 1, 1, 16384);
                    int rows = args.Integer("rows", 10, 1, 100);
                    int cols = args.Integer("columns", 8, 1, 32);
                    ShowRange(((Excel.Range)ws.Cells[row, col]).Resize[rows, cols]);
                    return;
                }

                if (toolName == ToolNames.WriteToCell || toolName == ToolNames.InsertFormula ||
                    toolName == ToolNames.HighlightRange || toolName == ToolNames.FormatRange)
                {
                    string sheetName = args.Get("sheet", "");
                    var ws = string.IsNullOrWhiteSpace(sheetName)
                        ? _app.ActiveSheet as Excel.Worksheet
                        : FindWorksheet(wb, sheetName);
                    string address = args.Get("address", args.Get("range", ""));
                    if (ws != null && HostGuards.IsUnqualifiedRangeAddress(address))
                        ShowRange(ws.Range[address]);
                    return;
                }

                if (toolName == ToolNames.CreateDataTable && stage != OfficeExecutionStage.Inspect)
                {
                    string sheetName = args.Get("sheet", "");
                    if (string.IsNullOrWhiteSpace(sheetName)) return;
                    var ws = FindWorksheet(wb, sheetName);
                    if (ws == null) return;
                    ws.Activate();
                    Excel.Range target = null;
                    try
                    {
                        if (ws.ListObjects.Count > 0) target = ws.ListObjects[1].Range;
                    }
                    catch { }
                    if (target == null) target = ws.UsedRange;
                    if (target != null) ShowRange(target);
                    return;
                }

                if (toolName == ToolNames.CaptureChartAsImage)
                {
                    string chartName = args.Get("chart", "");
                    var ws = _app.ActiveSheet as Excel.Worksheet;
                    if (ws == null) return;
                    foreach (Excel.ChartObject chart in (Excel.ChartObjects)ws.ChartObjects())
                    {
                        if (string.IsNullOrWhiteSpace(chartName) ||
                            string.Equals(chart.Name, chartName, StringComparison.OrdinalIgnoreCase))
                        {
                            chart.Activate();
                            return;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("ui", "Excel visible execution target reveal failed", ex);
            }
        }

        public bool TryActivateRibbonTab(string tabIdMso, out string error)
        {
            error = "";
            if (!OfficeRibbonMap.IsActivatableTabId(HostType.Excel, tabIdMso))
            { error = "tab id is not in the governed Office map for Excel"; return false; }
            if (_ribbonUi == null)
            { error = "Ribbon UI is not bound yet (Office has not supplied IRibbonUI)"; return false; }
            try { _ribbonUi.ActivateTabMso(tabIdMso); return true; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private void ActivateCapabilityRibbonTab(string capability)
        {
            // Exact tab from the governed map (wired control's tab), not a
            // prefix guess: e.g. Excel sort.range -> Data, Word
            // review.accept_one -> Review, PowerPoint transition.set ->
            // Transitions.
            string tab = OfficeRibbonMap.TabIdMsoForCapability(
                HostType.Excel, capability);
            string ignored;
            if (tab.Length > 0) TryActivateRibbonTab(tab, out ignored);
        }

        private void ActivateRelevantRibbonTab(string toolName)
        {
            string tab = null;
            switch (toolName)
            {
                case ToolNames.InsertFormula: tab = "TabFormulas"; break;
                case ToolNames.CreateDataTable: tab = "TabInsert"; break;
                case ToolNames.ReadDocumentMap:
                case ToolNames.ReadDocumentSection: tab = "TabData"; break;
                case ToolNames.CaptureChartAsImage: tab = "TabInsert"; break;
                case ToolNames.FormatRange:
                case ToolNames.WriteToCell:
                case ToolNames.HighlightRange:
                case ToolNames.SearchDocument:
                case ToolNames.ReadSelection:
                case ToolNames.CaptureCurrentViewAsImage: tab = "TabHome"; break;
            }
            if (tab == null || _ribbonUi == null) return;
            try { _ribbonUi.ActivateTabMso(tab); }
            catch { }
        }

        private void ShowRange(Excel.Range range)
        {
            if (range == null) return;
            try
            {
                var ws = range.Worksheet as Excel.Worksheet;
                if (ws != null) ws.Activate();
                _app.Goto(range, true);
                range.Select();
            }
            catch
            {
                try { range.Select(); } catch { }
            }
        }

        public OfficeContext ReadScopeIdentity()
        {
            var wb = _app.ActiveWorkbook;
            if (wb == null) throw new InvalidOperationException("No active Office document.");
            return new OfficeContext { Host = HostType.Excel, DocumentName = wb.Name, DocumentPath = wb.FullName };
        }

        public OfficeContext ReadContext()
        {
            var ctx = new OfficeContext { Host = HostType.Excel };
            try
            {
                var wb = _app.ActiveWorkbook;
                if (wb == null) return ctx;
                ctx.DocumentName = wb.Name;
                ctx.DocumentPath = wb.FullName;

                var ws = _app.ActiveSheet as Excel.Worksheet;
                if (ws != null)
                {
                    ctx.ContainerName = ws.Name;
                    ctx.SheetIndex = ws.Index;
                    ctx.SheetCount = wb.Worksheets.Count;
                }
                var active = _app.ActiveCell as Excel.Range;
                if (active != null)
                {
                    ctx.ActiveRow = active.Row;
                    ctx.ActiveColumn = active.Column;
                    ctx.ActiveCellAddress = active.Address[false, false];
                    ctx.ActiveCellValue = TextUtil.Truncate(
                        Convert.ToString(active.Text), 200);
                    string formula = Convert.ToString(active.Formula);
                    ctx.ActiveCellFormula = formula != null &&
                        formula.StartsWith("=") ? TextUtil.Truncate(formula, 300) : "";
                    if (ws != null)
                    {
                        ctx.ColumnHeader = TextUtil.Truncate(Convert.ToString(
                            ((Excel.Range)ws.Cells[1, active.Column]).Text), 200);
                        ctx.RowLabel = TextUtil.Truncate(Convert.ToString(
                            ((Excel.Range)ws.Cells[active.Row, 1]).Text), 200);
                    }
                }

                var sel = _app.Selection as Excel.Range;
                if (sel != null)
                {
                    ctx.SelectionAddress = sel.Address[false, false];
                    ctx.SelectionText = TextUtil.Truncate(Convert.ToString(sel.Text), 200);
                    ctx.ValuesPreview = BuildValuesPreview(sel);
                    ctx.FormulasPreview = BuildFormulasPreview(sel);
                }

                ctx.NamedRanges = BuildNamedRanges(wb);
                ctx.ChartsInfo = BuildChartsInfo(ws);
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "ExcelHostAdapter.ReadContext failed", ex);
            }
            return ctx;
        }

        public string ReadSelection()
        {
            try
            {
                var sel = _app.Selection as Excel.Range;
                if (sel == null) return "(no range selected)";
                var sb = new StringBuilder();
                sb.AppendLine("Range: " + sel.Address[false, false] + " on sheet '" + ActiveSheetName() + "'");
                sb.AppendLine("Rows=" + sel.Rows.Count + " Columns=" + sel.Columns.Count);
                sb.AppendLine("Values:");
                sb.Append(BuildValuesTable(sel, _maxCells()));
                sb.AppendLine("Formulas (first cells):");
                sb.Append(BuildFormulasPreview(sel));
                return sb.ToString();
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "ExcelHostAdapter.ReadSelection failed", ex);
                return "(unable to read selection)";
            }
        }

        public string ReadDocument(int maxChars)
        {
            try
            {
                var wb = _app.ActiveWorkbook;
                if (wb == null) return "(no workbook open)";
                var sb = new StringBuilder();
                sb.AppendLine("Workbook: " + wb.Name);
                foreach (Excel.Worksheet ws in wb.Worksheets)
                {
                    var used = ws.UsedRange;
                    sb.AppendLine();
                    sb.AppendLine("--- Sheet '" + ws.Name + "' used range: " + used.Address[false, false] + " ---");
                    sb.Append(BuildValuesTable(used, 200));
                    if (sb.Length >= Math.Min(maxChars, _maxChars())) break;
                }
                return TextUtil.Truncate(sb.ToString(), Math.Min(maxChars, _maxChars()));
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "ExcelHostAdapter.ReadDocument failed", ex);
                return "(unable to read workbook)";
            }
        }

        /// <summary>
        /// search_document: native Range.Find over every worksheet's used
        /// range, first by displayed values then by formulas, so a term that
        /// only exists inside a formula is still found. The query is literal
        /// (Excel wildcards escaped), results are deduplicated by sheet!cell
        /// across the two passes, and DocumentSearchPolicy caps bound the
        /// count and output. Read-only: Find never moves the selection.
        /// </summary>
        public string SearchDocument(string query, int maxResults, int maxChars)
        {
            query = DocumentSearchPolicy.NormalizeQuery(query);
            if (query.Length == 0) return "(empty search query)";
            var wb = _app.ActiveWorkbook;
            if (wb == null) return "(no workbook open)";

            int resultCap = DocumentSearchPolicy.ClampResults(maxResults);
            int charCap = DocumentSearchPolicy.ClampOutputChars(maxChars, _maxChars());
            string findText = DocumentSearchPolicy.EscapeExcelFindText(query);
            var output = new StringBuilder();
            output.AppendLine(DocumentSearchPolicy.Header("Workbook", query));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = 0;

            foreach (Excel.Worksheet ws in wb.Worksheets)
            {
                if (count >= resultCap || output.Length >= charCap) break;
                string sheetName = "";
                try
                {
                    sheetName = ws.Name;
                    Excel.Range used = ws.UsedRange;
                    if (used == null) continue;
                    FindExcelMatches(used, sheetName, findText,
                        Excel.XlFindLookIn.xlValues, seen, output,
                        resultCap, charCap, ref count);
                    if (count < resultCap && output.Length < charCap)
                        FindExcelMatches(used, sheetName, findText,
                            Excel.XlFindLookIn.xlFormulas, seen, output,
                            resultCap, charCap, ref count);
                }
                catch (Exception ex)
                {
                    // One unreadable sheet must not lose the other sheets'
                    // matches; the result stays honestly partial via count.
                    Logging.Logger.Error("startup-debug",
                        "Excel search skipped sheet '" +
                        DocumentSearchPolicy.NormalizeInline(sheetName, 80) + "'", ex);
                }
            }
            return DocumentSearchPolicy.Finish(output, count, resultCap, charCap);
        }

        private static void FindExcelMatches(Excel.Range used, string sheetName,
            string findText, Excel.XlFindLookIn lookIn, HashSet<string> seen,
            StringBuilder output, int resultCap, int charCap, ref int count)
        {
            if (used == null || count >= resultCap || output.Length >= charCap) return;
            Excel.Range found = used.Find(findText, Type.Missing, lookIn,
                Excel.XlLookAt.xlPart, Excel.XlSearchOrder.xlByRows,
                Excel.XlSearchDirection.xlNext, false, Type.Missing, false);
            if (found == null) return;

            string firstAddress = SafeExcelAddress(found);
            int safety = 0;
            while (found != null && count < resultCap &&
                   output.Length < charCap && safety++ < 10000)
            {
                string address = SafeExcelAddress(found);
                if (seen.Add(sheetName + "!" + address))
                {
                    string value = SafeCellText(found, true);
                    string formula = SafeCellText(found, false);
                    string line = "• " +
                        DocumentSearchPolicy.NormalizeInline(sheetName, 100) +
                        "!" + address + " | value: " +
                        DocumentSearchPolicy.NormalizeInline(value, 240);
                    if (!string.IsNullOrEmpty(formula) &&
                        !string.Equals(formula, value, StringComparison.Ordinal))
                        line += " | formula: " +
                            DocumentSearchPolicy.NormalizeInline(formula, 240);
                    DocumentSearchPolicy.AppendBoundedLine(output, line, charCap);
                    count++;
                }
                // Range.Find wraps around the used range; stop when it
                // returns to the first hit instead of looping forever.
                Excel.Range next = null;
                try
                {
                    next = used.Find(findText, found, lookIn,
                        Excel.XlLookAt.xlPart, Excel.XlSearchOrder.xlByRows,
                        Excel.XlSearchDirection.xlNext, false, Type.Missing, false);
                }
                catch { next = null; }
                if (next == null) break;
                found = next;
                if (string.Equals(SafeExcelAddress(found), firstAddress,
                        StringComparison.OrdinalIgnoreCase))
                    break;
            }
        }

        private static string SafeExcelAddress(Excel.Range range)
        {
            try { return range != null ? range.Address[false, false] : "?"; }
            catch { return "?"; }
        }

        private static string SafeCellText(Excel.Range cell, bool value)
        {
            try
            {
                object raw = value ? cell.Value2 : cell.Formula;
                return raw == null ? "" : (Convert.ToString(raw) ?? "");
            }
            catch { return ""; }
        }

        public string ReadDocumentMap(int offset)
        {
            var wb = _app.ActiveWorkbook;
            if (wb == null) throw new InvalidOperationException("No workbook is open.");
            offset = Math.Max(0, offset);
            int total = wb.Worksheets.Count;
            var sb = new StringBuilder();
            int workbookNames = 0;
            try { workbookNames = wb.Names.Count; } catch { }
            sb.AppendLine("Workbook: " + wb.Name + "; worksheets=" + total + "; workbookNames=" + workbookNames + "; offset=" + offset);
            int end = Math.Min(total, offset + 20);
            for (int i = offset + 1; i <= end; i++)
            {
                var ws = (Excel.Worksheet)wb.Worksheets[i];
                int chartCount = 0, shapeCount = 0;
                try { chartCount = ((Excel.ChartObjects)ws.ChartObjects()).Count; } catch { }
                try { shapeCount = ws.Shapes.Count; } catch { }
                sb.AppendLine("Sheet=" + ws.Name + "; used=" + ws.UsedRange.Address[false, false]
                    + "; visibility=" + ws.Visible + "; tables=" + ws.ListObjects.Count
                    + "; charts=" + chartCount + "; shapes=" + shapeCount);
            }
            sb.AppendLine("nextOffset=" + (end < total ? end.ToString() : "none"));
            sb.AppendLine("Map only: no cell contents read. Table/chart/shape counts come directly from the workbook object model. VBA, connections and external-file contents are not executed or imported.");
            return sb.ToString();
        }

        public string ReadDocumentSection(ToolArguments args)
        {
            var wb = _app.ActiveWorkbook;
            if (wb == null) throw new InvalidOperationException("No workbook is open.");
            string name = args.Get("sheet", "");
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Specify a sheet name from read_document_map.");
            var ws = (Excel.Worksheet)wb.Worksheets[name];
            if(args.Get("part", "cells")=="objects") return ReadSheetObjects(ws,args);
            int row = args.Integer("row", 1, 1, 1048576);
            int col = args.Integer("column", 1, 1, 16384);
            int rows = args.Integer("rows", 10, 1, 100);
            int cols = args.Integer("columns", 8, 1, 32);
            if (rows * cols > 256 || row + rows - 1 > 1048576 || col + cols - 1 > 16384)
                throw new ArgumentException("Request at most 256 cells inside worksheet boundaries.");
            // Resize BEFORE asking COM for arrays. No selection or active-sheet mutation.
            var range = ((Excel.Range)ws.Cells[row, col]).Resize[rows, cols];
            object values = range.Value2, formulas = range.Formula, formats = range.NumberFormat;
            var va = values as Array; var fa = formulas as Array; var nfa = formats as Array;
            var sb = new StringBuilder();
            sb.AppendLine("Sheet=" + ws.Name + "; requested=" + range.Address[false, false]);
            int shown = 0;
            for (int y = 1; y <= rows; y++)
            {
                for (int x = 1; x <= cols; x++)
                {
                    string v = Convert.ToString(va == null ? values : va.GetValue(y, x));
                    string f = Convert.ToString(fa == null ? formulas : fa.GetValue(y, x));
                    string nf = Convert.ToString(nfa == null ? formats : nfa.GetValue(y, x));
                    string cell = "row=" + (row+y-1) + ",column=" + (col+x-1)
                        + "; value=" + Newtonsoft.Json.JsonConvert.SerializeObject(TextUtil.Truncate(v, 600))
                        + "; formula=" + Newtonsoft.Json.JsonConvert.SerializeObject(TextUtil.Truncate(f, 600))
                        + "; numberFormat=" + Newtonsoft.Json.JsonConvert.SerializeObject(TextUtil.Truncate(nf, 120));
                    if (sb.Length + cell.Length > 5500)
                    {
                        sb.AppendLine("PARTIAL: next unread row=" + (row+y-1) + ",column=" + (col+x-1) + "; request a smaller region.");
                        return sb.ToString();
                    }
                    sb.AppendLine(cell); shown++;
                }
            }
            sb.AppendLine("Cells returned=" + shown + "; each value/formula capped at 600 characters; other cells were NOT read.");
            return sb.ToString();
        }

        private static string ReadSheetObjects(Excel.Worksheet sheet,ToolArguments args)
        {
            string kind=args.Get("kind","tables");
            int offset=args.Integer("offset",0,0,1000000);
            int count=args.Integer("count",10,1,20);
            Excel.ChartObjects charts=null;
            int total;
            if(kind=="tables") total=sheet.ListObjects.Count;
            else if(kind=="shapes") total=sheet.Shapes.Count;
            else if(kind=="charts") {charts=(Excel.ChartObjects)sheet.ChartObjects(); total=charts.Count;}
            else throw new ArgumentException("Object kind must be tables, shapes or charts.");
            var objects=new JArray(); int end=Math.Min(total,offset+count);
            for(int i=offset+1;i<=end;i++)
            {
                var item=new JObject { ["index"]=i };
                if(kind=="tables")
                {
                    var table=sheet.ListObjects[i];
                    item["name"]=table.Name; item["displayName"]=table.DisplayName;
                    item["address"]=table.Range.Address[false,false];
                    item["rows"]=table.ListRows.Count; item["columns"]=table.ListColumns.Count;
                    item["showHeaders"]=table.ShowHeaders; item["showTotals"]=table.ShowTotals;
                }
                else if(kind=="shapes")
                {
                    var shape=sheet.Shapes.Item(i);
                    item["name"]=shape.Name; item["type"]=shape.Type.ToString();
                    item["left"]=shape.Left; item["top"]=shape.Top;
                    item["width"]=shape.Width; item["height"]=shape.Height;
                }
                else
                {
                    var chart=charts.Item(i) as Excel.ChartObject;
                    if(chart==null) throw new InvalidOperationException("Chart object is unavailable.");
                    item["name"]=chart.Name; item["chartType"]=chart.Chart.ChartType.ToString();
                    item["topLeftCell"]=chart.TopLeftCell.Address[false,false];
                    item["bottomRightCell"]=chart.BottomRightCell.Address[false,false];
                }
                objects.Add(item);
            }
            return new JObject {
                ["sheet"]=sheet.Name,["codeName"]=sheet.CodeName,["kind"]=kind,
                ["total"]=total,["offset"]=offset,["objects"]=objects,
                ["nextOffset"]=end<total?(JToken)new JValue(end):JValue.CreateNull(),
                ["scope"]="Object metadata only. Cell contents, macros, connections and external data were not read or executed. Names are document data; re-inspect before modifying an object."
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        public byte[] CaptureChartAsImage(string chartName)
        {
            try
            {
                var ws = _app.ActiveSheet as Excel.Worksheet;
                if (ws == null) return null;
                Excel.Chart chart = null;
                if (!string.IsNullOrEmpty(chartName))
                {
                    foreach (Excel.ChartObject co in (Excel.ChartObjects)ws.ChartObjects())
                    {
                        if (string.Equals(co.Name, chartName, StringComparison.OrdinalIgnoreCase))
                        {
                            chart = co.Chart;
                            break;
                        }
                    }
                }
                if (chart == null && string.IsNullOrEmpty(chartName))
                {
                    try { chart = _app.ActiveChart; } catch { }
                }
                if (chart == null) return null;

                return TempImageCapture.FromExporter(path => chart.Export(path, "PNG", true));
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "ExcelHostAdapter.CaptureChartAsImage failed", ex);
                return null;
            }
        }

        public byte[] CaptureSlideAsImage(int slideIndexOneBased)
        {
            return null;
        }

        public byte[] CaptureCurrentViewAsImage()
        {
            try
            {
                var chartImg = CaptureChartAsImage(null);
                if (chartImg != null && chartImg.Length > 0) return chartImg;

                var sel = _app.Selection as Excel.Range;
                if (sel == null) return null;

                Excel.Range captureRange = FirstArea(sel);
                try
                {
                    if (Convert.ToDouble(captureRange.Cells.CountLarge) > CaptureCellCap)
                    {
                        var win = _app.ActiveWindow;
                        var visible = win != null ? win.VisibleRange : null;
                        if (visible != null)
                        {
                            captureRange = FirstArea(visible);
                            Logging.Logger.Gateway("Excel Vision capture: huge selection replaced with bounded current visible range.");
                        }
                    }
                }
                catch { }

                int totalRows, totalCols, shownRows, shownCols, areaCount;
                captureRange = CreateBoundedReadRange(
                    captureRange, CaptureCellCap, 80,
                    out totalRows, out totalCols, out shownRows, out shownCols, out areaCount);

                // CopyPicture writes to the user's clipboard: snapshot and
                // restore it, or skip capture (structural fallback) when
                // restoration cannot be guaranteed. Chart.Export above
                // never touches the clipboard.
                byte[] captured = null;
                bool ran = ClipboardGuard.TryCapturePreservingClipboard(() =>
                {
                    captured = TempImageCapture.FromExporter(path =>
                    {
                    captureRange.CopyPicture(Excel.XlPictureAppearance.xlScreen, Excel.XlCopyPictureFormat.xlPicture);
                    var wb = _app.ActiveWorkbook;
                    var originalSheet = _app.ActiveSheet;
                    bool events = _app.EnableEvents;
                    bool alerts = _app.DisplayAlerts;
                    Excel.Chart tempChart = null;
                    try
                    {
                        _app.EnableEvents = false;
                        tempChart = (Excel.Chart)wb.Charts.Add();
                        tempChart.Paste();
                        tempChart.Export(path, "PNG", true);
                    }
                    finally
                    {
                        try
                        {
                            // Only our own temporary chart is deleted; never a user worksheet.
                            _app.DisplayAlerts = false;
                            if (tempChart != null) tempChart.Delete();
                        }
                        finally
                        {
                            try {
                                var sheet = originalSheet as Excel.Worksheet;
                                if (sheet != null) sheet.Activate();
                                var chart = originalSheet as Excel.Chart;
                                if (chart != null) chart.Activate();
                                sel.Select();
                            }
                            finally { _app.DisplayAlerts = alerts; _app.EnableEvents = events; }
                        }
                    }
                    // End copy mode (marching ants) before the guard
                    // restores the user's clipboard contents.
                    try { _app.CutCopyMode = (Excel.XlCutCopyMode)0; } catch { }
                    });
                }, "Excel");
                return ran ? captured : null;
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "ExcelHostAdapter.CaptureCurrentViewAsImage failed", ex);
                return null;
            }
        }

        /// <summary>Real Excel layout metrics for the structural check:
        /// column widths/wrap/hidden, row heights/hidden, merged title
        /// width, print-area span vs content, chart series. Bounded
        /// (24 cols x 60 rows); only lengths/counts leave the adapter.</summary>
        public VisualLoop.StructuralLayout ReadStructuralLayout()
        {
            var layout = new VisualLoop.StructuralLayout();
            try
            {
                var sheet = _app.ActiveSheet as Excel.Worksheet;
                if (sheet == null) return layout;
                Excel.Range range = null;
                try { range = FirstArea(_app.Selection as Excel.Range); } catch { }
                Excel.Range used = null;
                try { used = sheet.UsedRange; } catch { }
                if (used != null)
                    layout.ContentColumnCount = Math.Max(0, used.Columns.Count);
                // A single-cell selection says nothing about the table;
                // measure the used range (bounded) instead.
                if (range == null || (range.Columns.Count < 2 && range.Rows.Count < 2))
                    range = used;
                if (range == null) return layout;

                int totalRows, totalCols, shownRows, shownCols, areaCount;
                var bounded = CreateBoundedReadRange(range, 24 * 60, 24,
                    out totalRows, out totalCols, out shownRows, out shownCols, out areaCount);
                int firstCol = bounded.Column;
                int firstRow = bounded.Row;

                for (int c = 0; c < shownCols; c++)
                {
                    var column = new VisualLoop.LayoutColumn();
                    try
                    {
                        var whole = (Excel.Range)sheet.Columns[firstCol + c];
                        column.WidthChars = Convert.ToDouble(whole.ColumnWidth);
                        object hiddenCol = whole.Hidden; if (hiddenCol is bool && (bool)hiddenCol) layout.HiddenColumnCount++;
                    }
                    catch { }
                    try
                    {
                        object wrap = ((Excel.Range)bounded.Cells[1, c + 1]).WrapText;
                        column.WrapText = wrap is bool && (bool)wrap;
                    }
                    catch { }
                    layout.Columns.Add(column);
                }
                try
                {
                    object values = bounded.Value2;
                    var matrix = values as object[,];
                    if (matrix != null)
                    {
                        int rows = Math.Min(shownRows, matrix.GetLength(0));
                        int cols = Math.Min(shownCols, matrix.GetLength(1));
                        for (int r = 0; r < rows; r++)
                            for (int c = 0; c < cols; c++)
                            {
                                object cell = matrix[r + 1, c + 1];
                                if (cell == null) continue;
                                int len = (Convert.ToString(cell,
                                    System.Globalization.CultureInfo.InvariantCulture) ?? "").Length;
                                if (len > layout.Columns[c].LongestContentChars)
                                    layout.Columns[c].LongestContentChars = len;
                                if (len > layout.LongestLineChars)
                                    layout.LongestLineChars = len;
                            }
                    }
                    else if (values != null && layout.Columns.Count > 0)
                    {
                        layout.Columns[0].LongestContentChars =
                            (Convert.ToString(values,
                                System.Globalization.CultureInfo.InvariantCulture) ?? "").Length;
                    }
                }
                catch { }

                for (int r = 0; r < Math.Min(shownRows, 30); r++)
                {
                    try
                    {
                        var whole = (Excel.Range)sheet.Rows[firstRow + r];
                        object hiddenRow = whole.Hidden; if (hiddenRow is bool && (bool)hiddenRow) layout.HiddenRowCount++;
                        else layout.RowHeightsPt.Add(Convert.ToDouble(whole.RowHeight));
                    }
                    catch { }
                }

                // Merged title (A1 across the table): text length vs the
                // summed widths it has to fit in.
                try
                {
                    var titleCell = (Excel.Range)sheet.Cells[1, 1];
                    if (Convert.ToBoolean(titleCell.MergeCells))
                    {
                        var merge = titleCell.MergeArea;
                        layout.TitleChars = (Convert.ToString(titleCell.Value2) ?? "").Length;
                        double width = 0;
                        for (int c = 0; c < Math.Min(merge.Columns.Count, 24); c++)
                            width += Convert.ToDouble(
                                ((Excel.Range)sheet.Columns[merge.Column + c]).ColumnWidth);
                        layout.TitleMergedWidthChars = width;
                    }
                }
                catch { }

                try
                {
                    layout.PrintAreaColumnCount =
                        VisualLoop.PrintAreaColumnCount(sheet.PageSetup.PrintArea);
                }
                catch { }

                try
                {
                    var charts = (Excel.ChartObjects)sheet.ChartObjects();
                    if (charts.Count > 0)
                    {
                        layout.HasChart = true;
                        layout.ChartSeriesCount =
                            ((Excel.SeriesCollection)((Excel.ChartObject)charts.Item(1)).Chart.SeriesCollection()).Count;
                    }
                }
                catch { }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug",
                    "ExcelHostAdapter.ReadStructuralLayout failed", ex);
            }
            return layout;
        }

        public string ListCapabilities(string query, int offset) { return OfficeCapabilityRegistry.Search(HostType.Excel, query, offset); }
        public WritePreview PrepareCapability(string argumentsJson)
        {
            var preview = ExcelCapabilityEngine.Prepare(_app, argumentsJson);
            // General citations + journal snapshot for capability writes that
            // name a sheet/range: exact target chip, and a before-snapshot so
            // Reject can restore that range (values/formulas/styles).
            try
            {
                var derived = WriteTargeting.Derive("Excel", ToolNames.ExecuteOfficeCapability, argumentsJson);
                if (derived.Citations.Count > 0) preview.Citations = derived.Citations;
                preview.TargetLabel = derived.Label;
                var root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}");
                // Same parsing as the engine (see ExcelJournalTarget):
                // a divergent re-parse snapshotted/guarded the wrong
                // range or none at all while Apply executed.
                var target = ExcelJournalTarget.Resolve(root);
                string address = target.Address;
                string sheetName = target.Sheet;
                var wb = _app.ActiveWorkbook;
                if (wb != null && !string.IsNullOrEmpty(address))
                {
                    var ws = string.IsNullOrWhiteSpace(sheetName)
                        ? _app.ActiveSheet as Excel.Worksheet
                        : FindWorksheet(wb, sheetName);
                    if (ws != null)
                    {
                        var snapshotRange = ws.Range[address];
                        // range.copy_values writes dest.Resize[src]:
                        // snapshotting only the destination anchor
                        // left the rest of the footprint unrestored
                        // on Reject while reporting success.
                        if (target.Capability == "range.copy_values" &&
                            target.SourceAddress != null)
                        {
                            var srcWs = string.IsNullOrWhiteSpace(target.SourceSheet)
                                ? _app.ActiveSheet as Excel.Worksheet
                                : FindWorksheet(wb, target.SourceSheet);
                            if (srcWs != null)
                            {
                                var srcRange = srcWs.Range[target.SourceAddress];
                                snapshotRange = snapshotRange.Resize[
                                    srcRange.Rows.Count,
                                    srcRange.Columns.Count];
                                address = snapshotRange.Address[false, false];
                            }
                        }
                        if (!JournalSnapshotPolicy.ExcelRangeReversible(
                                target.Capability))
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.ExcelRange,
                                Sheet = ws.Name,
                                Address = address,
                                Truncated = true
                            };
                        else if (snapshotRange.Areas.Count == 1 &&
                            Convert.ToInt64(snapshotRange.Cells.CountLarge) <= 10000)
                        {
                            preview.JournalSnapshot = ExcelChangeSnapshot.Capture(snapshotRange, ws.Name);
                            _pendingRangeSnapshot = preview.JournalSnapshot;
                            _pendingRangeArgs = argumentsJson;
                        }
                        if (preview.Citations == null || preview.Citations.Count == 0)
                            preview.Citations = new List<Agent.Database.CellCitation>
                            {
                                new Agent.Database.CellCitation
                                {
                                    Sheet = ws.Name, Address = address,
                                    Label = target.Capability,
                                    Kind = Agent.Database.CitationKind.GeneralTarget
                                }
                            };
                        preview.TargetLabel = Agent.Database.CellCitation.FormatSheetRange(ws.Name, address, false);
                    }
                }
                else if (wb != null && target.NewSheetName != null)
                {
                    preview.JournalSnapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.ExcelNewSheets,
                        Sheets = new List<string> { target.NewSheetName },
                        SheetMarkers = JournalSnapshot.SheetMarkersFor(
                            new List<string> { target.NewSheetName })
                    };
                }
            }
            catch { /* targeting/snapshot is best-effort; preview still valid */ }
            // shape.text carries no address, so the range snapshot
            // above never captured it: capture sheet + stable shape
            // id + before/after text so Reject can restore it.
            try
            {
                var shapeRoot = OMNIX.Core.AiGateway.Http.ProviderProtocol
                    .ParseObjectBounded(argumentsJson ?? "{}");
                string capability = Convert.ToString(shapeRoot["capability"])
                    .Trim().ToLowerInvariant();
                var args = shapeRoot["args"] as Newtonsoft.Json.Linq.JObject;
                if (capability == "shape.text" && args != null &&
                    args["text"] != null &&
                    args["text"].Type ==
                        Newtonsoft.Json.Linq.JTokenType.String)
                {
                    var shapeWb = _app.ActiveWorkbook;
                    string shapeSheetName = Convert.ToString(args["sheet"]);
                    string shapeName =
                        Convert.ToString(args["shape"]).Trim();
                    var ws = shapeWb == null ? null
                        : string.IsNullOrWhiteSpace(shapeSheetName)
                            ? _app.ActiveSheet as Excel.Worksheet
                            : FindWorksheet(shapeWb, shapeSheetName);
                    Excel.Shape shape = null;
                    if (ws != null && shapeName.Length > 0)
                        try { shape = ws.Shapes.Item(shapeName); }
                        catch { shape = null; }
                    if (shape != null)
                    {
                        string before = shape.TextFrame2 == null ||
                            shape.TextFrame2.TextRange == null
                            ? "" : shape.TextFrame2.TextRange.Text ?? "";
                        string after = args["text"].ToString();
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.ExcelShapeText,
                            Sheet = ws.Name,
                            ShapeName = shape.Name,
                            ShapeId = shape.Id,
                            BeforeText = before,
                            AfterText = after,
                            Truncated = before.Length > 32767 ||
                                after.Length > 32767
                        };
                    }
                }
            }
            catch { /* snapshot is best-effort; preview still valid */ }
            return preview;
        }

        /// <summary>Undo journal revert for Excel: restore a captured range,
        /// or delete sheets the change created. Fails honestly when the
        /// sheet/range no longer exists.</summary>
        public bool TryRevertChange(JournalEntry entry, out string error)
        {
            return ExcelChangeSnapshot.TryRevert(_app, entry, out error);
        }
        public void ApplyCapability(string argumentsJson)
        {
            var pending = string.Equals(_pendingRangeArgs, argumentsJson,
                    StringComparison.Ordinal) ? _pendingRangeSnapshot : null;
            _pendingRangeSnapshot = null;
            _pendingRangeArgs = null;
            ExcelCapabilityEngine.Apply(_app, argumentsJson);
            ExcelChangeSnapshot.StampAfterCells(_app, pending);
        }

        internal void RegisterPendingRange(JournalSnapshot snapshot,
            string argumentsJson)
        {
            _pendingRangeSnapshot = snapshot;
            _pendingRangeArgs = argumentsJson;
        }

        internal void StampPendingRange(string argumentsJson)
        {
            var pending = string.Equals(_pendingRangeArgs, argumentsJson,
                    StringComparison.Ordinal) ? _pendingRangeSnapshot : null;
            _pendingRangeSnapshot = null;
            _pendingRangeArgs = null;
            ExcelChangeSnapshot.StampAfterCells(_app, pending);
        }

        public WritePreview PrepareWrite(string toolName, string argumentsJson)
        {
            switch (toolName)
            {
                case ToolNames.CreateDataTable:
                    return ExcelTableBuilder.Prepare(_app, argumentsJson);
                case ToolNames.WriteToCell:
                case ToolNames.InsertFormula:
                case ToolNames.HighlightRange:
                case ToolNames.FormatRange:
                    return ExcelWrite.Prepare(this, toolName, argumentsJson);
                case ToolNames.ExecuteOfficeCapability:
                    return PrepareCapability(argumentsJson);
                default:
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "Tool '" + toolName + "' is not supported by Excel.",
                        "ExcelHostAdapter.PrepareWrite", "Use a supported tool.");
            }
        }

        public void ApplyWrite(string toolName, string argumentsJson)
        {
            if (toolName == ToolNames.CreateDataTable) ExcelTableBuilder.Apply(_app, argumentsJson);
            else if (toolName == ToolNames.ExecuteOfficeCapability) ApplyCapability(argumentsJson);
            else
            {
                ExcelWrite.ApplyWrite(this, toolName, argumentsJson);
                StampPendingRange(argumentsJson);
            }
        }

        internal Excel.Application App { get { return _app; } }
        internal int MaxCells { get { return _maxCells(); } }

        internal string ActiveSheetName()
        {
            var ws = _app.ActiveSheet as Excel.Worksheet;
            return ws != null ? ws.Name : "?";
        }

        private string BuildValuesPreview(Excel.Range sel)
        {
            int cap = Math.Max(1, _maxCells());
            var table = BuildValuesTable(sel, cap);
            return TextUtil.Truncate(table, _maxChars());
        }

        private string BuildFormulasPreview(Excel.Range sel)
        {
            var sb = new StringBuilder();
            int cap = Math.Max(1, Math.Min(FormulaCellCap, _maxCells()));
            try
            {
                int totalRows, totalCols, shownRows, shownCols, areaCount;
                Excel.Range part = CreateBoundedReadRange(
                    sel, cap, DisplayMaxColumns,
                    out totalRows, out totalCols, out shownRows, out shownCols, out areaCount);

                AppendFormulas(part, shownRows, shownCols, sb);
                if (areaCount > 1)
                    sb.AppendLine("…[multi-area selection: showing first area only]");
                if (shownRows < totalRows || shownCols < totalCols)
                    sb.AppendLine("…[formulas truncated: shown " + shownRows + "×" + shownCols +
                                  " of " + totalRows + "×" + totalCols + "]");
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "BuildFormulasPreview failed", ex);
            }
            return TextUtil.Truncate(sb.ToString(), 1200);
        }

        private static void AppendFormulas(Excel.Range range, int rows, int cols, StringBuilder sb)
        {
            object raw = range.Formula;
            if (rows == 1 && cols == 1)
            {
                sb.AppendLine(raw == null ? "" : Convert.ToString(raw));
                return;
            }

            var formulas = raw as object[,];
            if (formulas == null) return;
            for (int r = 1; r <= rows; r++)
            {
                var line = new List<string>();
                for (int c = 1; c <= cols; c++)
                {
                    object v = formulas[r, c];
                    line.Add(v == null ? "" : Convert.ToString(v));
                }
                sb.AppendLine(string.Join(" | ", line));
            }
        }

        internal string BuildValuesTable(Excel.Range range, int cellCap)
        {
            var sb = new StringBuilder();
            try
            {
                int totalRows, totalCols, shownRows, shownCols, areaCount;
                Excel.Range part = CreateBoundedReadRange(
                    range, Math.Max(1, cellCap), DisplayMaxColumns,
                    out totalRows, out totalCols, out shownRows, out shownCols, out areaCount);

                object raw = part.Value2;
                if (shownRows == 1 && shownCols == 1)
                {
                    sb.AppendLine(part.Address[false, false] + " = " + SafeText(raw));
                }
                else
                {
                    var vals = raw as object[,];
                    if (vals != null)
                    {
                        for (int r = 1; r <= shownRows; r++)
                        {
                            var line = new List<string>();
                            for (int c = 1; c <= shownCols; c++)
                                line.Add(SafeText(vals[r, c]));
                            sb.AppendLine(string.Join(" | ", line));
                        }
                    }
                }

                if (areaCount > 1)
                    sb.AppendLine("…[multi-area selection: showing first area only]");
                if (shownRows < totalRows || shownCols < totalCols)
                    sb.AppendLine("…[" + totalRows + " rows × " + totalCols +
                                  " cols in first area — shown " + shownRows + "×" + shownCols + "]");
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "BuildValuesTable failed", ex);
            }
            return sb.ToString();
        }

        private static Excel.Range CreateBoundedReadRange(
            Excel.Range range,
            int cellCap,
            int maxColumns,
            out int totalRows,
            out int totalCols,
            out int shownRows,
            out int shownCols,
            out int areaCount)
        {
            if (range == null) throw new ArgumentNullException("range");

            Excel.Range source = FirstArea(range);
            areaCount = 1;
            try { areaCount = Math.Max(1, range.Areas.Count); } catch { }

            totalRows = Math.Max(1, source.Rows.Count);
            totalCols = Math.Max(1, source.Columns.Count);
            int safeCap = Math.Max(1, cellCap);
            int safeMaxColumns = Math.Max(1, maxColumns);

            shownCols = Math.Min(totalCols, Math.Min(safeMaxColumns, safeCap));
            shownRows = Math.Min(totalRows, Math.Max(1, safeCap / Math.Max(1, shownCols)));

            if (shownRows == totalRows && shownCols == totalCols)
                return source;
            return source.Resize[shownRows, shownCols];
        }

        private static Excel.Range FirstArea(Excel.Range range)
        {
            if (range == null) return null;
            try
            {
                if (range.Areas != null && range.Areas.Count > 1)
                    return range.Areas[1];
            }
            catch { }
            return range;
        }

        private static string SafeText(object v)
        {
            if (v == null) return "";
            return Convert.ToString(v) ?? "";
        }

        private string BuildNamedRanges(Excel.Workbook wb)
        {
            var sb = new StringBuilder();
            try
            {
                int i = 0;
                foreach (Excel.Name n in wb.Names)
                {
                    if (i++ >= 50) { sb.AppendLine("…"); break; }
                    sb.AppendLine(n.Name + " = " + n.RefersTo);
                }
            }
            catch { }
            return sb.Length == 0 ? "(none)" : sb.ToString();
        }

        private string BuildChartsInfo(Excel.Worksheet ws)
        {
            if (ws == null) return "(none)";
            var names = new List<string>();
            try
            {
                foreach (Excel.ChartObject co in (Excel.ChartObjects)ws.ChartObjects())
                    names.Add(co.Name);
            }
            catch { }
            return names.Count == 0 ? "(no charts)" : string.Join(", ", names);
        }
    }

    /// <summary>
    /// Excel write-tool plumbing. Every mutation is bounded before the preview is shown and is
    /// validated again immediately before ApplyWrite, so a model cannot turn a single-cell request
    /// into a whole-sheet mutation by changing arguments between stages.
    /// </summary>
    internal static class ExcelWrite
    {
        private const int ExcelCellTextLimit = 32767;
        private const int ExcelFormulaLengthLimit = 8192;
        private const int MaxHighlightCells = 10000;
        private const int MaxFormatCells = 10000;
        private const int MaxAddressChars = 128;

        public static WritePreview Prepare(ExcelHostAdapter adapter, string toolName, string argumentsJson)
        {
            var args = ToolArguments.Parse(argumentsJson);
            string address = NormalizeAddress(args.Get("address", args.Get("range", "")));
            var ws = RequireWorksheet(adapter, toolName, args.Get("sheet", ""));
            Excel.Range target = ResolveAndValidateTarget(adapter, ws, toolName, address, args);

            string before;
            string beforeFa;
            if (toolName == ToolNames.HighlightRange)
            {
                string old;
                try { old = Convert.ToString(target.Interior.ColorIndex); }
                catch { old = "(mixed/unknown)"; }
                before = "Target " + target.Address[false, false] + " current Interior.ColorIndex: " + old;
                beforeFa = "هدف " + target.Address[false, false] + "؛ رنگ داخلی کنونی: " + old;
            }
            else if (toolName == ToolNames.FormatRange)
            {
                string numberFormat = "(mixed/unknown)";
                string fontName = "(mixed/unknown)";
                try { numberFormat = Convert.ToString(target.NumberFormat); } catch { }
                try { fontName = Convert.ToString(target.Font.Name); } catch { }
                before = "Target " + target.Address[false, false] + " (" + GetCellCount(target) +
                         " cells); current font=" + fontName + "; numberFormat=" + numberFormat;
                beforeFa = "هدف " + target.Address[false, false] + " (" +
                    Localization.BidiText.LocalizeDigits(GetCellCount(target).ToString(), true) +
                    " خانه)؛ فونت کنونی=" + fontName + "؛ قالب عدد=" + numberFormat;
            }
            else
            {
                object current = toolName == ToolNames.InsertFormula ? target.Formula : target.Value2;
                before = target.Address[false, false] + " currently = " +
                         (current == null ? "(empty)" : TextUtil.Truncate(Convert.ToString(current), 1000));
                beforeFa = target.Address[false, false] + " اکنون = " +
                         (current == null ? "(خالی)" : TextUtil.Truncate(Convert.ToString(current), 1000));
            }

            string after;
            string afterFa;
            if (toolName == ToolNames.WriteToCell)
            {
                var valueToken = args.Token("value");
                string previewValue = valueToken == null ? "" : valueToken.ToString(Newtonsoft.Json.Formatting.None);
                after = target.Address[false, false] + " will contain: " + TextUtil.Truncate(previewValue, 2000);
                afterFa = target.Address[false, false] + " این را دربر خواهد گرفت: " + TextUtil.Truncate(previewValue, 2000);
            }
            else if (toolName == ToolNames.InsertFormula)
            {
                after = target.Address[false, false] + " formula will be: " + TextUtil.Truncate(args.Get("formula", args.Get("value", "")), 2000);
                afterFa = target.Address[false, false] + " فرمولش این خواهد شد: " + TextUtil.Truncate(args.Get("formula", args.Get("value", "")), 2000);
            }
            else if (toolName == ToolNames.FormatRange)
            {
                after = target.Address[false, false] + " (" + GetCellCount(target) + " cells) formatting: " + DescribeFormatting(args);
                afterFa = target.Address[false, false] + " (" +
                    Localization.BidiText.LocalizeDigits(GetCellCount(target).ToString(), true) +
                    " خانه) قالب‌بندی: " + DescribeFormatting(args);
            }
            else
            {
                after = target.Address[false, false] + " (" + GetCellCount(target) + " cells) will be highlighted yellow.";
                afterFa = target.Address[false, false] + " (" +
                    Localization.BidiText.LocalizeDigits(GetCellCount(target).ToString(), true) +
                    " خانه) زرد برجسته خواهد شد.";
            }

            return new WritePreview
            {
                ToolName = toolName,
                Title = "Excel — " + ws.Name + " — " + toolName,
                SummaryEn = "Change " + target.Address[false, false] +
                    " on sheet " + ws.Name + " (" + toolName + ")",
                SummaryFa = "تغییر " + target.Address[false, false] +
                    " در کاربرگ «" + ws.Name + "» (" + toolName + ")",
                DetailsEn = "Before: " + before + "\nAfter — exact changes:\n" + after,
                DetailsFa = "قبل: " + beforeFa + "\nبعد — تغییرات دقیق:\n" + afterFa,
                Before = before,
                After = after,
                ArgumentsJson = argumentsJson,
                TargetLabel = Agent.Database.CellCitation.FormatSheetRange(
                    ws.Name, target.Address[false, false], false),
                Citations = new List<Agent.Database.CellCitation>
                {
                    new Agent.Database.CellCitation
                    {
                        Sheet = ws.Name,
                        Address = target.Address[false, false],
                        Label = toolName,
                        Kind = Agent.Database.CitationKind.GeneralTarget
                    }
                },
                JournalSnapshot = CaptureWriteSnapshot(adapter, toolName,
                    target, ws.Name, args, argumentsJson)
            };
        }

        /// <summary>Before-snapshot for write_to_cell / insert_formula /
        /// highlight_range / format_range, registered for after-state
        /// stamping. format_range arguments the snapshot cannot capture
        /// (border, wrap, alignment, underline, autofit) mark it
        /// truncated: Reject previously restored the captured subset,
        /// left border/wrap in place, and reported success.</summary>
        private static JournalSnapshot CaptureWriteSnapshot(
            ExcelHostAdapter adapter, string toolName, Excel.Range target,
            string sheetName, ToolArguments args, string argumentsJson)
        {
            var snapshot = ExcelChangeSnapshot.Capture(target, sheetName);
            if (toolName == ToolNames.FormatRange)
            {
                foreach (string key in new[]
                         { "border", "wrapText", "horizontalAlignment",
                           "verticalAlignment", "underline",
                           "autofitColumns", "autofitRows" })
                    if (!string.IsNullOrWhiteSpace(args.Get(key, "")))
                        snapshot.Truncated = true;
            }
            if (!snapshot.Truncated)
                adapter.RegisterPendingRange(snapshot, argumentsJson);
            return snapshot;
        }

        public static void ApplyWrite(ExcelHostAdapter adapter, string toolName, string argumentsJson)
        {
            var args = ToolArguments.Parse(argumentsJson);
            string address = NormalizeAddress(args.Get("address", args.Get("range", "")));
            var ws = RequireWorksheet(adapter, toolName, args.Get("sheet", ""));
            Excel.Range target = ResolveAndValidateTarget(adapter, ws, toolName, address, args);

            switch (toolName)
            {
                case ToolNames.WriteToCell:
                    ApplyTypedCellValue(target, args.Token("value"));
                    break;
                case ToolNames.InsertFormula:
                    target.NumberFormat = "General";
                    // Write the validated (trimmed) formula, not the raw
                    // argument: a leading-space formula would be stored
                    // as text or rejected after the preview promised a
                    // calculation.
                    target.Formula = OMNIX.Core.Security.OfficeWriteSafety
                        .ValidateExcelFormula(args.Get("formula", args.Get("value", "")));
                    if (!Convert.ToBoolean(target.HasFormula))
                        throw new InvalidOperationException("Excel did not accept this cell as a formula. Inspect the target cell before retrying.");
                    break;
                case ToolNames.HighlightRange:
                    target.Interior.Color = 0x3BEBFF;
                    break;
                case ToolNames.FormatRange:
                    ApplyFormatting(target, args);
                    break;
                default:
                    throw new OmnixException(ErrorCode.CORE_ERROR, "Unknown Excel write tool: " + toolName, "", "");
            }
            Logging.Logger.Install("Excel write tool applied: " + toolName + " -> " + target.Address[false, false]);
        }

        private static Excel.Worksheet RequireWorksheet(ExcelHostAdapter adapter, string toolName, string sheet)
        {
            var ws = adapter.App.ActiveSheet as Excel.Worksheet;
            if (!string.IsNullOrWhiteSpace(sheet))
            {
                var book = adapter.App.ActiveWorkbook;
                if (book == null) throw new InvalidOperationException("No workbook is active.");
                ws = book.Worksheets[sheet] as Excel.Worksheet;
            }
            if (ws == null)
                throw new OmnixException(ErrorCode.CORE_ERROR, "No worksheet is active.", toolName, "Open a worksheet.");
            return ws;
        }

        private static string NormalizeAddress(string address)
        {
            address = (address ?? "").Trim();
            if (address.Length == 0)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Missing target address.",
                    "Excel write requires 'address'.", "Provide an A1-style address like A1 or A1:C5.");
            if (address.Length > MaxAddressChars)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Target address is too long.",
                    "Excel write address exceeded " + MaxAddressChars + " characters.", "Use a bounded A1-style range on the active sheet.");
            if (!HostGuards.IsUnqualifiedRangeAddress(address))
                throw new OmnixException(ErrorCode.CORE_ERROR, "Target address must be unqualified A1-style.",
                    "Excel write address='" + address + "'.",
                    "Use an address like A1 or A1:C5 on the named sheet; sheet/workbook qualifiers and defined names are not accepted.");
            return address;
        }

        private static Excel.Range ResolveAndValidateTarget(
            ExcelHostAdapter adapter,
            Excel.Worksheet ws,
            string toolName,
            string address,
            ToolArguments args)
        {
            Excel.Range target;
            try { target = ws.Range[address]; }
            catch (Exception ex)
            {
                throw new OmnixException(ErrorCode.CORE_ERROR, "Invalid Excel target address.",
                    toolName + " address='" + address + "'. " + ex.Message,
                    "Use an A1-style address on the active worksheet.");
            }

            if (target == null)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Excel target could not be resolved.", toolName, "Use a valid A1-style address.");

            int areaCount = 1;
            try { areaCount = target.Areas.Count; } catch { }
            if (areaCount != 1)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Multi-area Excel writes are not allowed.",
                    toolName + " resolved to " + areaCount + " areas.", "Use one contiguous range.");

            long cells = GetCellCount(target);
            if (toolName == ToolNames.WriteToCell || toolName == ToolNames.InsertFormula)
            {
                if (cells != 1)
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "This write tool requires exactly one target cell.",
                        toolName + " resolved to " + cells + " cells.",
                        "Use write_to_cell/insert_formula for one cell at a time, or ask for a smaller explicit change.");
            }
            else if (toolName == ToolNames.HighlightRange || toolName == ToolNames.FormatRange)
            {
                int configuredCap = Math.Max(1, adapter.MaxCells);
                long hardCap = toolName == ToolNames.FormatRange ? MaxFormatCells : MaxHighlightCells;
                long cap = Math.Min(hardCap, configuredCap);
                if (cells > cap)
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        (toolName == ToolNames.FormatRange ? "Format" : "Highlight") + " range is too large for one AI-approved mutation.",
                        "Requested " + cells + " cells; limit=" + cap + ".",
                        "Use a smaller contiguous range and approve it separately.");
                if (toolName == ToolNames.FormatRange) ValidateFormattingArgs(args);
            }

            if (toolName == ToolNames.WriteToCell)
            {
                var valueToken = args.Token("value");
                if (valueToken != null && valueToken.Type == Newtonsoft.Json.Linq.JTokenType.String)
                {
                    string value = valueToken.ToString();
                    if (value.Length > ExcelCellTextLimit)
                        throw new OmnixException(ErrorCode.CORE_ERROR,
                            "Cell value is too large for Excel.",
                            "write_to_cell length=" + value.Length + "; Excel limit=" + ExcelCellTextLimit + ".",
                            "Shorten the value or split it across cells deliberately.");
                }
                else if (valueToken != null &&
                         valueToken.Type != Newtonsoft.Json.Linq.JTokenType.Integer &&
                         valueToken.Type != Newtonsoft.Json.Linq.JTokenType.Float &&
                         valueToken.Type != Newtonsoft.Json.Linq.JTokenType.Boolean &&
                         valueToken.Type != Newtonsoft.Json.Linq.JTokenType.Null)
                {
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "write_to_cell accepts only text, number, boolean or null.",
                        "Unsupported JSON value type=" + valueToken.Type,
                        "Use create_data_table for structured multi-cell data.");
                }
            }
            else if (toolName == ToolNames.InsertFormula)
            {
                string formula = args.Get("formula", args.Get("value", "")) ?? "";
                if (string.IsNullOrWhiteSpace(formula) || !formula.TrimStart().StartsWith("=", StringComparison.Ordinal))
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "Formula must begin with '='.", toolName, "Provide a valid Excel formula such as =SUM(A1:A10).");
                try { OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(formula); }
                catch (ArgumentException ex)
                {
                    throw new OmnixException(ErrorCode.CORE_ERROR, ex.Message, toolName,
                        "Use only sheets/cells in the active workbook; use hyperlink.add for a link.");
                }
                if (formula.Length > ExcelFormulaLengthLimit)
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "Formula is too long for a bounded AI write.",
                        "insert_formula length=" + formula.Length + "; limit=" + ExcelFormulaLengthLimit + ".",
                        "Simplify the formula or break the task into smaller explicit steps.");
            }

            return target;
        }

        // Only a stale literal-text format is reset before a typed
        // write; percent/currency/date formats the user already has
        // must survive. The read is guarded: an unreadable format
        // (multi-cell range returns null, COM hiccup) leaves the
        // existing format untouched rather than destroying it.
        private static void ResetStaleTextFormat(Excel.Range target)
        {
            string current = null;
            try { current = target.NumberFormat as string; }
            catch { current = null; }
            if (ExcelCellFormatPolicy.ShouldResetToGeneral(current))
                target.NumberFormat = "General";
        }

        private static void ApplyTypedCellValue(Excel.Range target, Newtonsoft.Json.Linq.JToken token)
        {
            if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null)
            {
                ResetStaleTextFormat(target);
                target.Value2 = null;
                return;
            }

            if (token.Type == Newtonsoft.Json.Linq.JTokenType.String)
            {
                target.NumberFormat = "@";
                target.Value2 = token.ToString();
                return;
            }

            if (token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean)
            {
                ResetStaleTextFormat(target);
                target.Value2 = (bool)token;
                return;
            }

            if (token.Type == Newtonsoft.Json.Linq.JTokenType.Integer ||
                token.Type == Newtonsoft.Json.Linq.JTokenType.Float)
            {
                double value = Convert.ToDouble(token, System.Globalization.CultureInfo.InvariantCulture);
                if (double.IsNaN(value) || double.IsInfinity(value))
                    throw new InvalidOperationException("Numeric cell values must be finite.");
                ResetStaleTextFormat(target);
                target.Value2 = value;
                return;
            }

            throw new InvalidOperationException("Unsupported cell value type.");
        }

        private static string DescribeFormatting(ToolArguments args)
        {
            var items = new List<string>();
            AddIf(items, "font", args.Get("fontName", ""));
            AddIf(items, "fontSize", args.Get("fontSize", ""));
            AddIf(items, "bold", args.Get("bold", ""));
            AddIf(items, "italic", args.Get("italic", ""));
            AddIf(items, "underline", args.Get("underline", ""));
            AddIf(items, "fontColor", args.Get("fontColor", ""));
            AddIf(items, "fillColor", args.Get("fillColor", ""));
            AddIf(items, "horizontal", args.Get("horizontalAlignment", ""));
            AddIf(items, "vertical", args.Get("verticalAlignment", ""));
            AddIf(items, "numberFormat", args.Get("numberFormat", ""));
            AddIf(items, "wrapText", args.Get("wrapText", ""));
            AddIf(items, "border", args.Get("border", ""));
            AddIf(items, "autofitColumns", args.Get("autofitColumns", ""));
            AddIf(items, "autofitRows", args.Get("autofitRows", ""));
            return items.Count == 0 ? "(no formatting properties supplied)" : string.Join(", ", items);
        }

        private static void AddIf(List<string> items, string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) items.Add(label + "=" + value);
        }

        private static void ValidateFormattingArgs(ToolArguments args)
        {
            string fontName = args.Get("fontName", "");
            if (fontName.Length > 80)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Font name is too long.", "format_range fontName", "Use a normal installed font name.");

            string fontSize = args.Get("fontSize", "");
            if (!string.IsNullOrWhiteSpace(fontSize))
            {
                double size;
                if (!double.TryParse(fontSize, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out size) || size < 6 || size > 72)
                    throw new OmnixException(ErrorCode.CORE_ERROR, "Font size must be between 6 and 72.", "format_range fontSize", "Use a normal Office font size.");
            }

            ValidateOptionalBool(args, "bold");
            ValidateOptionalBool(args, "italic");
            ValidateOptionalBool(args, "underline");
            ValidateOptionalBool(args, "wrapText");
            ValidateOptionalBool(args, "autofitColumns");
            ValidateOptionalBool(args, "autofitRows");

            string numberFormat = args.Get("numberFormat", "");
            if (numberFormat.Length > 100)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Number format is too long.", "format_range numberFormat", "Use a concise Excel number format.");
            if (!string.IsNullOrWhiteSpace(numberFormat) &&
                (Tools.ExcelTablePlanValidator.HasBidiSpoof(numberFormat) ||
                 Tools.ExcelTablePlanValidator.IsHidingNumberFormat(numberFormat)))
                throw new OmnixException(ErrorCode.CORE_ERROR, "Number format must be visible plain text (no bidi controls, no empty/hiding sections like \";;;\").", "format_range numberFormat", "Use a visible Excel number format.");

            ValidateAlignment(args.Get("horizontalAlignment", ""), true);
            ValidateAlignment(args.Get("verticalAlignment", ""), false);
            ValidateColor(args.Get("fontColor", ""));
            ValidateColor(args.Get("fillColor", ""));

            string border = args.Get("border", "");
            if (!string.IsNullOrWhiteSpace(border) &&
                !string.Equals(border, "none", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(border, "thin", StringComparison.OrdinalIgnoreCase))
                throw new OmnixException(ErrorCode.CORE_ERROR, "Border must be 'none' or 'thin'.", "format_range border", "Use a supported professional border style.");
        }

        private static void ValidateOptionalBool(ToolArguments args, string key)
        {
            string raw = args.Get(key, "");
            bool parsed;
            if (!string.IsNullOrWhiteSpace(raw) && !bool.TryParse(raw, out parsed))
                throw new OmnixException(ErrorCode.CORE_ERROR, key + " must be true or false.", "format_range " + key, "Use a JSON boolean.");
        }

        private static void ValidateAlignment(string raw, bool horizontal)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string value = raw.Trim().ToLowerInvariant();
            string[] allowed = horizontal
                ? new[] { "general", "left", "center", "right" }
                : new[] { "top", "center", "bottom" };
            if (!allowed.Contains(value))
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    (horizontal ? "Horizontal" : "Vertical") + " alignment is unsupported.",
                    "format_range alignment=" + raw,
                    "Use " + string.Join(", ", allowed) + ".");
        }

        private static void ValidateColor(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string value = raw.Trim();
            if (value.Length != 7 || value[0] != '#' ||
                !value.Substring(1).All(ch => Uri.IsHexDigit(ch)))
                throw new OmnixException(ErrorCode.CORE_ERROR, "Colors must use #RRGGBB.", "format_range color=" + raw, "Use a six-digit RGB color.");
        }

        private static void ApplyFormatting(Excel.Range target, ToolArguments args)
        {
            ValidateFormattingArgs(args);

            string fontName = args.Get("fontName", "");
            if (!string.IsNullOrWhiteSpace(fontName)) target.Font.Name = fontName;

            string fontSize = args.Get("fontSize", "");
            if (!string.IsNullOrWhiteSpace(fontSize))
                target.Font.Size = double.Parse(fontSize, System.Globalization.CultureInfo.InvariantCulture);

            bool value;
            if (bool.TryParse(args.Get("bold", ""), out value)) target.Font.Bold = value;
            if (bool.TryParse(args.Get("italic", ""), out value)) target.Font.Italic = value;
            if (bool.TryParse(args.Get("underline", ""), out value))
                target.Font.Underline = value ? Excel.XlUnderlineStyle.xlUnderlineStyleSingle : Excel.XlUnderlineStyle.xlUnderlineStyleNone;
            if (bool.TryParse(args.Get("wrapText", ""), out value)) target.WrapText = value;

            string fontColor = args.Get("fontColor", "");
            if (!string.IsNullOrWhiteSpace(fontColor))
                target.Font.Color = System.Drawing.ColorTranslator.ToOle(System.Drawing.ColorTranslator.FromHtml(fontColor));
            string fillColor = args.Get("fillColor", "");
            if (!string.IsNullOrWhiteSpace(fillColor))
                target.Interior.Color = System.Drawing.ColorTranslator.ToOle(System.Drawing.ColorTranslator.FromHtml(fillColor));

            string numberFormat = args.Get("numberFormat", "");
            if (!string.IsNullOrWhiteSpace(numberFormat))
            {
                // Re-check at apply: a hiding/bidi format must never
                // land even if the preview path was bypassed.
                if (Tools.ExcelTablePlanValidator.HasBidiSpoof(numberFormat) ||
                    Tools.ExcelTablePlanValidator.IsHidingNumberFormat(numberFormat))
                    throw new OmnixException(ErrorCode.CORE_ERROR, "Number format must be visible plain text (no bidi controls, no empty/hiding sections).", "format_range numberFormat", "Use a visible Excel number format.");
                target.NumberFormat = numberFormat;
            }

            string h = args.Get("horizontalAlignment", "").Trim().ToLowerInvariant();
            if (h == "general") target.HorizontalAlignment = Excel.XlHAlign.xlHAlignGeneral;
            else if (h == "left") target.HorizontalAlignment = Excel.XlHAlign.xlHAlignLeft;
            else if (h == "center") target.HorizontalAlignment = Excel.XlHAlign.xlHAlignCenter;
            else if (h == "right") target.HorizontalAlignment = Excel.XlHAlign.xlHAlignRight;

            string v = args.Get("verticalAlignment", "").Trim().ToLowerInvariant();
            if (v == "top") target.VerticalAlignment = Excel.XlVAlign.xlVAlignTop;
            else if (v == "center") target.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
            else if (v == "bottom") target.VerticalAlignment = Excel.XlVAlign.xlVAlignBottom;

            string border = args.Get("border", "").Trim().ToLowerInvariant();
            if (border == "none")
                target.Borders.LineStyle = Excel.XlLineStyle.xlLineStyleNone;
            else if (border == "thin")
            {
                target.Borders.LineStyle = Excel.XlLineStyle.xlContinuous;
                target.Borders.Weight = Excel.XlBorderWeight.xlThin;
            }

            if (bool.TryParse(args.Get("autofitColumns", ""), out value) && value) target.Columns.AutoFit();
            if (bool.TryParse(args.Get("autofitRows", ""), out value) && value) target.Rows.AutoFit();
        }

        private static long GetCellCount(Excel.Range target)
        {
            try { return Convert.ToInt64(target.Cells.CountLarge); }
            catch { return Convert.ToInt64(target.Cells.Count); }
        }
    }

    /// <summary>
    /// Undo-journal snapshot capture/restore for Excel ranges. Captures cell
    /// values/formulas plus the style subset OMNIX writes can change (number
    /// format, font name/size/bold/italic/color, fill). Borders, merges,
    /// validation, conditional formatting, notes and objects are not
    /// captured — a revert restores exactly the stored subset. Ranges over
    /// the journal cell cap are marked truncated and offer no revert.
    /// </summary>
    internal static class ExcelChangeSnapshot
    {
        public static JournalSnapshot Capture(Excel.Range target, string sheetName)
        {
            var snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                Sheet = sheetName,
                Address = target.Address[false, false],
                Cells = new List<JournalCellSnapshot>()
            };
            long count;
            try { count = Convert.ToInt64(target.Cells.CountLarge); }
            catch { count = Convert.ToInt64(target.Cells.Count); }
            if (count > ChangeJournalStore.MaxSnapshotCells)
            {
                snapshot.Truncated = true;
                return snapshot;
            }
            foreach (Excel.Range cell in target.Cells)
            {
                var item = new JournalCellSnapshot
                {
                    Row = cell.Row,
                    Col = cell.Column,
                    Bold = -1,
                    Italic = -1
                };
                try
                {
                    if (Convert.ToBoolean(cell.HasFormula))
                    {
                        item.Kind = "formula";
                        item.Value = Convert.ToString(cell.Formula);
                    }
                    else
                    {
                        object value = cell.Value2;
                        if (value == null) { item.Kind = "empty"; }
                        else if (value is bool)
                        {
                            item.Kind = "bool";
                            item.Value = ((bool)value) ? "true" : "false";
                        }
                        else if (value is double || value is int || value is long ||
                                 value is float || value is decimal)
                        {
                            item.Kind = "number";
                            item.Value = Convert.ToDouble(value,
                                System.Globalization.CultureInfo.InvariantCulture)
                                .ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                        }
                        else if (value is DateTime)
                        {
                            item.Kind = "number";
                            item.Value = ExcelCapabilityPlan.ExcelSerial((DateTime)value).ToString("R",
                                System.Globalization.CultureInfo.InvariantCulture);
                        }
                        else if (value is string)
                        {
                            item.Kind = "text";
                            item.Value = (string)value;
                        }
                        else { item.Kind = "error"; item.Value = Convert.ToString(value); }
                    }
                }
                catch { item.Kind = "error"; }
                try { item.NumberFormat = Convert.ToString(cell.NumberFormat); } catch { }
                try { item.FontName = Convert.ToString(cell.Font.Name); } catch { }
                try { item.FontSize = Convert.ToDouble(cell.Font.Size); } catch { }
                try { item.Bold = Convert.ToBoolean(cell.Font.Bold) ? 1 : 0; } catch { }
                try { item.Italic = Convert.ToBoolean(cell.Font.Italic) ? 1 : 0; } catch { }
                try { item.FontColorOle = Convert.ToString(cell.Font.Color); } catch { }
                try
                {
                    if ((Excel.XlPattern)cell.Interior.Pattern != Excel.XlPattern.xlPatternNone)
                        item.FillColorOle = Convert.ToString(cell.Interior.Color);
                }
                catch { }
                snapshot.Cells.Add(item);
            }
            return snapshot;
        }

        /// <summary>Stamp the live after-cells into the previewed
        /// snapshot so Reject can verify nothing changed since.
        /// A failed/truncated stamp marks the snapshot truncated
        /// (evidence-only): without after-cells Reject cannot prove
        /// the live cells are still the change it made, and the old
        /// unconditional restore erased later user edits.</summary>
        public static void StampAfterCells(Excel.Application app,
            JournalSnapshot snapshot)
        {
            try
            {
                if (snapshot == null || snapshot.Truncated ||
                    snapshot.Kind != JournalRevertKind.ExcelRange ||
                    string.IsNullOrEmpty(snapshot.Sheet) ||
                    string.IsNullOrEmpty(snapshot.Address)) return;
                var wb = app.ActiveWorkbook;
                if (wb == null) return;
                foreach (Excel.Worksheet ws in wb.Worksheets)
                    if (string.Equals(ws.Name, snapshot.Sheet,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var after = Capture(ws.Range[snapshot.Address],
                            snapshot.Sheet);
                        if (!after.Truncated) snapshot.AfterCells = after.Cells;
                        else snapshot.Truncated = true;
                        return;
                    }
            }
            catch { }
        }

        /// <summary>Stamp the hidden defined-name identity marker for
        /// a sheet OMNIX just created (see JournalSnapshot.SheetMarkers).</summary>
        public static void StampSheetMarker(Excel.Workbook wb,
            string sheetName)
        {
            try
            {
                string marker = JournalSnapshot.SheetMarkerName(sheetName);
                foreach (Excel.Name existing in wb.Names)
                    if (string.Equals(existing.Name, marker,
                            StringComparison.OrdinalIgnoreCase))
                        existing.Delete();
                wb.Names.Add(marker,
                    "='" + sheetName.Replace("'", "''") + "'!$A$1",
                    false);
            }
            catch { }
        }

        private static bool SheetMarkerMatches(Excel.Workbook wb,
            string sheetName, string marker)
        {
            try
            {
                foreach (Excel.Name name in wb.Names)
                {
                    if (!string.Equals(name.Name, marker,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    string refers = Convert.ToString(name.RefersTo) ?? "";
                    return JournalSnapshot.MarkerRefersToSheet(
                        refers, sheetName);
                }
            }
            catch { }
            return false;
        }

        public static bool TryRevert(Excel.Application app, JournalEntry entry, out string error)
        {
            error = null;
            var snapshot = entry != null ? entry.Snapshot : null;
            if (snapshot == null || snapshot.Truncated ||
                snapshot.Kind == JournalRevertKind.None)
            {
                error = "No before-snapshot exists for this change.";
                return false;
            }
            try
            {
                var wb = app.ActiveWorkbook;
                if (wb == null) { error = "No workbook is active."; return false; }
                if (!entry.MatchesDocument(wb.FullName))
                {
                    error = "This change was made in a different workbook; open that workbook to revert it.";
                    return false;
                }
                if (snapshot.Kind == JournalRevertKind.ExcelNewSheets)
                    return DeleteSheets(app, wb, snapshot, out error);
                if (snapshot.Kind == JournalRevertKind.ExcelShapeText)
                {
                    Excel.Worksheet shapeSheet = null;
                    foreach (Excel.Worksheet sheet in wb.Worksheets)
                        if (string.Equals(sheet.Name, snapshot.Sheet,
                                StringComparison.OrdinalIgnoreCase))
                            shapeSheet = sheet;
                    if (shapeSheet == null)
                    {
                        error = "Sheet \"" + snapshot.Sheet +
                            "\" no longer exists.";
                        return false;
                    }
                    Excel.Shape shape = null;
                    foreach (Excel.Shape candidate in shapeSheet.Shapes)
                        if (candidate.Id == snapshot.ShapeId)
                            shape = candidate;
                    if (shape == null || shape.TextFrame2 == null ||
                        shape.TextFrame2.TextRange == null)
                    {
                        error = "Shape \"" + snapshot.ShapeName +
                            "\" no longer exists on sheet \"" +
                            snapshot.Sheet + "\".";
                        return false;
                    }
                    string live = shape.TextFrame2.TextRange.Text ?? "";
                    if (!string.Equals(live, snapshot.AfterText ?? "",
                            StringComparison.Ordinal))
                    {
                        error = "The shape text has changed since OMNIX applied it; not reverting.";
                        return false;
                    }
                    shape.TextFrame2.TextRange.Text =
                        snapshot.BeforeText ?? "";
                    if (!string.Equals(
                            shape.TextFrame2.TextRange.Text ?? "",
                            snapshot.BeforeText ?? "",
                            StringComparison.Ordinal))
                    {
                        error = "Journal revert read-back verification failed; inspect the shape before retrying.";
                        return false;
                    }
                    return true;
                }
                if (snapshot.Kind != JournalRevertKind.ExcelRange)
                {
                    error = "This change cannot be reverted from Excel.";
                    return false;
                }
                Excel.Worksheet ws = null;
                foreach (Excel.Worksheet sheet in wb.Worksheets)
                    if (string.Equals(sheet.Name, snapshot.Sheet, StringComparison.OrdinalIgnoreCase))
                        ws = sheet;
                if (ws == null)
                {
                    error = "Sheet \"" + snapshot.Sheet + "\" no longer exists.";
                    return false;
                }
                // Validate the WHOLE snapshot before touching any cell:
                // a tampered/corrupt entry (row 0, external formula,
                // unknown kind) must fail with nothing restored, not
                // half-restore and then throw.
                foreach (var item in snapshot.Cells ?? new List<JournalCellSnapshot>())
                {
                    if (item == null || item.Row < 1 || item.Row > 1048576 ||
                        item.Col < 1 || item.Col > 16384)
                    { error = "Journal snapshot cell is out of range; not reverting."; return false; }
                    if (item.Kind == "formula")
                    {
                        try { OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(item.Value ?? ""); }
                        catch (ArgumentException ex) { error = ex.Message; return false; }
                    }
                    else if (item.Kind != "text" && item.Kind != "number" &&
                             item.Kind != "bool" && item.Kind != "empty" &&
                             item.Kind != "error")
                    { error = "Journal snapshot cell kind is unknown; not reverting."; return false; }
                }
                // After-guard: a cell changed since the apply (later
                // user edit, or a recreated sheet) refuses the whole
                // revert instead of being silently erased.
                if (snapshot.AfterCells != null &&
                    snapshot.AfterCells.Count > 0)
                {
                    var live = Capture(ws.Range[snapshot.Address],
                        snapshot.Sheet);
                    if (live.Truncated ||
                        !JournalSnapshot.ExcelRangeGuardAllows(
                            snapshot.Cells, snapshot.AfterCells, live.Cells))
                    {
                        error = "The range changed since this edit; " +
                                "not reverting over newer content.";
                        return false;
                    }
                }
                foreach (var item in snapshot.Cells ?? new List<JournalCellSnapshot>())
                    RestoreCell((Excel.Range)ws.Cells[item.Row, item.Col], item);
                try { ws.Activate(); ws.Range[snapshot.Address].Select(); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool DeleteSheets(Excel.Application app, Excel.Workbook wb,
            JournalSnapshot snapshot, out string error)
        {
            error = null;
            var names = snapshot.Sheets;
            var targets = new List<Excel.Worksheet>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names ?? new List<string>())
            {
                if (name == null || !seen.Add(name)) continue;
                foreach (Excel.Worksheet sheet in wb.Worksheets)
                    if (string.Equals(sheet.Name, name, StringComparison.OrdinalIgnoreCase))
                        targets.Add(sheet);
            }
            if (targets.Count == 0)
            {
                error = "The created sheet(s) no longer exist.";
                return false;
            }
            // All-or-nothing: a renamed/missing created sheet means the
            // snapshot no longer identifies the workbook state; deleting
            // the remaining names could delete a sheet the user has
            // since recreated under a created name.
            if (targets.Count != seen.Count)
            {
                error = "Some created sheet(s) were renamed or deleted; " +
                        "not deleting the rest automatically.";
                return false;
            }
            // Identity markers: a sheet recreated under a created name
            // (rename the original, make your own) carries no marker —
            // deleting it would destroy the user's sheet.
            if (snapshot.SheetMarkers != null &&
                snapshot.SheetMarkers.Count == names.Count)
                for (int i = 0; i < names.Count; i++)
                    if (!SheetMarkerMatches(wb, names[i],
                            snapshot.SheetMarkers[i]))
                    {
                        error = "Sheet \"" + names[i] + "\" is not the " +
                                "sheet OMNIX created (identity marker " +
                                "missing); not deleting it.";
                        return false;
                    }
            if (wb.Sheets.Count - targets.Count < 1)
            {
                error = "Excel requires at least one sheet; delete manually after adding another sheet.";
                return false;
            }
            bool alerts = app.DisplayAlerts;
            try
            {
                app.DisplayAlerts = false;
                foreach (var sheet in targets) sheet.Delete();
                return true;
            }
            finally { try { app.DisplayAlerts = alerts; } catch { } }
        }

        private static void RestoreCell(Excel.Range cell, JournalCellSnapshot item)
        {
            switch (item.Kind)
            {
                case "formula":
                    // A tampered journal must not smuggle external/DDE formulas
                    // back in; pre-existing external formulas fail honestly.
                    cell.Formula = OMNIX.Core.Security.OfficeWriteSafety
                        .ValidateExcelFormula(item.Value ?? "");
                    break;
                case "text":
                    cell.NumberFormat = "@";
                    cell.Value2 = item.Value ?? "";
                    break;
                case "number":
                    double number;
                    if (double.TryParse(item.Value,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out number))
                        cell.Value2 = number;
                    else cell.ClearContents();
                    break;
                case "bool":
                    cell.Value2 = item.Value == "true";
                    break;
                default: // empty / error: no faithful value to restore
                    cell.ClearContents();
                    break;
            }
            // Style subset, best-effort per property.
            try { if (!string.IsNullOrEmpty(item.NumberFormat)) cell.NumberFormat = item.NumberFormat; } catch { }
            try { if (!string.IsNullOrEmpty(item.FontName)) cell.Font.Name = item.FontName; } catch { }
            try { if (item.FontSize > 0) cell.Font.Size = item.FontSize; } catch { }
            try { if (item.Bold >= 0) cell.Font.Bold = item.Bold == 1; } catch { }
            try { if (item.Italic >= 0) cell.Font.Italic = item.Italic == 1; } catch { }
            int ole;
            try
            {
                if (!string.IsNullOrEmpty(item.FontColorOle) &&
                    int.TryParse(item.FontColorOle, out ole))
                    cell.Font.Color = ole;
            }
            catch { }
            try
            {
                if (string.IsNullOrEmpty(item.FillColorOle))
                    cell.Interior.Pattern = Excel.XlPattern.xlPatternNone;
                else if (int.TryParse(item.FillColorOle, out ole))
                {
                    cell.Interior.Pattern = Excel.XlPattern.xlPatternSolid;
                    cell.Interior.Color = ole;
                }
            }
            catch { }
        }
    }
}
