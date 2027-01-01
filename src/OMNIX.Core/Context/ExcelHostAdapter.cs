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
    public sealed class ExcelHostAdapter : IHostAdapter, IChangeReverter, IRequestScopeIdentityHost, IIndexedHostAdapter, IVisibleOfficeExecutionHost, ILiveFollowDisplay, IOfficeCapabilityHost, IOfficeRibbonHost, IOfficeAccessHost, Agent.IPlanVerificationHost, Agent.IPlanTargetInspectionHost, IStructuralLayoutHost, IDocumentSearchProvider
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
        // Live follow-along throttle + last ribbon tab activated:
        // reveal runs per build stage on the UI thread, so repeat
        // activations of the same sheet/range/tab are skipped.
        private readonly Tools.FollowAlongGate _followAlong =
            new Tools.FollowAlongGate();
        private string _lastRibbonTab;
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
        // 2026-12-21: reveal BADINDEX on db-lists). Direct lookup
        // first (one COM call, Excel matches sheet names
        // case-insensitively — same diet ExcelCheck already
        // uses): enumerating every worksheet and reading each
        // Name cost sheet-count COM calls on EVERY reveal and
        // apply-path lookup, ~10 per stage on a fuel build.
        // Only the missing-sheet COMException becomes null;
        // a chart sheet of that name is not a worksheet.
        internal static Excel.Worksheet FindWorksheet(Excel.Workbook wb, string name)
        {
            if (wb == null || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                return wb.Worksheets[name] as Excel.Worksheet;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        /// <summary>Live follow-along (Ali 2026-12-31): activate
        /// the real sheet, select/scroll the real cell range,
        /// switch the real ribbon tab for the tool, show
        /// tool · sheet!cell · ribbon in Excel's status bar, and
        /// journal every decision (shown/throttled/skipped/failed)
        /// so the bug file proves where OMNIX actually was.
        /// Presentation only: never throws into execution.</summary>
        public void RevealOperation(string toolName, ToolArguments args, OfficeExecutionStage stage)
        {
            string ribbon = "";
            string sheetShown = "";
            string cellShown = "";
            string outcome = "skipped";
            _gatedSheet = null;
            _gatedAddress = null;
            // Lane B: intended target from the arguments, so a
            // throttled/skipped/failed reveal still journals
            // where OMNIX meant to go (was: empty cell + hash).
            string intendedSheet = "";
            string intendedCell = "";
            try
            {
                // Shared extractor (journal): nested object or
                // stringified args, case-insensitive keys,
                // top-level destination-style keys and
                // qualified Sheet!A1. The local copy missed
                // stringified/top-level targets, so exactly
                // those throttled reveals journaled nothing.
                Logging.RuntimeDiagnosticJournal
                    .RevealSheetCellFromGetter(
                        key => args.Token(key),
                        out intendedSheet, out intendedCell);
                if (intendedCell.Length == 0 &&
                    toolName == ToolNames.ReadDocumentSection)
                    intendedCell = Tools.LiveFollow.AddressFor(
                        args.Integer("row", 1, 1, 1048576),
                        args.Integer("column", 1, 1, 16384),
                        args.Integer("rows", 10, 1, 100),
                        args.Integer("columns", 8, 1, 32));
            }
            catch { }
            try
            {
                if (toolName == ToolNames.ExecuteOfficeCapability)
                {
                    string capability = args.Get("capability", "");
                    // Same extraction as the intended target
                    // above; running it twice per capability
                    // reveal re-parsed stringified args and
                    // re-scanned every key for nothing.
                    string sheetName = intendedSheet;
                    string address = intendedCell;
                    Excel.Workbook capabilityWorkbook = null;
                    try { capabilityWorkbook = _app.ActiveWorkbook; } catch { }
                    if (capabilityWorkbook != null &&
                        !string.IsNullOrWhiteSpace(sheetName))
                    {
                        if (!FollowAlongAllows(sheetName, address))
                            outcome = "throttled";
                        else
                        {
                            var ws = FindWorksheet(capabilityWorkbook, sheetName);
                            if (ws != null)
                            {
                                if (HostGuards.IsUnqualifiedRangeAddress(address))
                                {
                                    ShowRange(ws.Range[address]);
                                    cellShown = address;
                                }
                                else ActivateSheetVisible(ws);
                                // Sheet-only activation must not
                                // journal the unselected address
                                // as the cell shown.
                                sheetShown = ws.Name;
                                outcome = "shown";
                            }
                        }
                    }
                    // Ribbon LAST: selecting a table/chart makes Excel
                    // switch to its contextual tab, overriding ours.
                    ribbon = ActivateCapabilityRibbonTab(capability,
                        outcome == "throttled");
                }
                else
                {
                    var wb = _app.ActiveWorkbook;
                    if (wb != null)
                    {
                        if (toolName == ToolNames.ReadDocumentSection)
                        {
                            string sheetName = args.Get("sheet", "");
                            // Gate from arguments alone first: a
                            // throttled duplicate must not pay
                            // worksheet enumeration + Range COM.
                            int row = args.Integer("row", 1, 1, 1048576);
                            int col = args.Integer("column", 1, 1, 16384);
                            int rows = args.Integer("rows", 10, 1, 100);
                            int cols = args.Integer("columns", 8, 1, 32);
                            string address = Tools.LiveFollow.AddressFor(
                                row, col, rows, cols);
                            if (string.IsNullOrWhiteSpace(sheetName))
                            {
                                // No named sheet: nothing to show.
                            }
                            else if (!FollowAlongAllows(sheetName,
                                    address))
                                outcome = "throttled";
                            else
                            {
                                var ws = FindWorksheet(wb, sheetName);
                                if (ws != null)
                                {
                                    var range = ((Excel.Range)
                                        ws.Cells[row, col])
                                        .Resize[rows, cols];
                                    ShowRange(range);
                                    sheetShown = ws.Name;
                                    cellShown = address;
                                    outcome = "shown";
                                }
                            }
                        }
                        else if (toolName == ToolNames.CreateDataTable &&
                            stage != OfficeExecutionStage.Inspect)
                        {
                            string sheetName = args.Get("sheet", "");
                            // Gate before worksheet enumeration:
                            // throttled duplicates pay no COM.
                            if (string.IsNullOrWhiteSpace(sheetName))
                            {
                            }
                            else if (!FollowAlongAllows(sheetName, "A1"))
                                outcome = "throttled";
                            else
                            {
                                var ws = FindWorksheet(wb, sheetName);
                                if (ws != null)
                                {
                                    ActivateSheetVisible(ws);
                                    Excel.Range target = null;
                                    try
                                    {
                                        if (ws.ListObjects.Count > 0)
                                            target = ws.ListObjects[1].Range;
                                    }
                                    catch { }
                                    if (target == null) target = ws.UsedRange;
                                    if (target != null)
                                    {
                                        ShowRange(target);
                                        cellShown =
                                            target.Address[false, false];
                                    }
                                    sheetShown = ws.Name;
                                    outcome = "shown";
                                }
                            }
                        }
                        else if (toolName == ToolNames.CaptureChartAsImage)
                        {
                            string chartName = args.Get("chart", "");
                            var ws = _app.ActiveSheet as Excel.Worksheet;
                            if (ws != null)
                            {
                                foreach (Excel.ChartObject chart in
                                    (Excel.ChartObjects)ws.ChartObjects())
                                {
                                    if (string.IsNullOrWhiteSpace(chartName) ||
                                        string.Equals(chart.Name, chartName,
                                            StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (!FollowAlongAllows(
                                                ws.Name, chart.Name))
                                            outcome = "throttled";
                                        else
                                        {
                                            chart.Activate();
                                            sheetShown = ws.Name;
                                            cellShown = chart.Name;
                                            outcome = "shown";
                                        }
                                        break;
                                    }
                                }
                            }
                        }
                        else
                        {
                            // Every other tool carrying a real
                            // sheet+address target (write/formula/
                            // format/highlight and staged-build
                            // stage calls merged by RevealCall):
                            // show exactly that sheet and cell.
                            string sheetName = args.Get("sheet", "");
                            string address = args.Get("address",
                                args.Get("range", ""));
                            bool hasAddress = HostGuards
                                .IsUnqualifiedRangeAddress(address);
                            if (!string.IsNullOrWhiteSpace(sheetName))
                            {
                                // Gate from arguments alone: a
                                // throttled duplicate pays no
                                // worksheet enumeration (each
                                // sheet name is a COM call).
                                if (!FollowAlongAllows(sheetName,
                                        hasAddress ? address : "A1"))
                                    outcome = "throttled";
                                else
                                {
                                    var ws = FindWorksheet(wb,
                                        sheetName);
                                    if (ws != null && hasAddress)
                                    {
                                        ShowRange(ws.Range[address]);
                                        sheetShown = ws.Name;
                                        cellShown = address;
                                        outcome = "shown";
                                    }
                                    else if (ws != null)
                                    {
                                        ActivateSheetVisible(ws);
                                        sheetShown = ws.Name;
                                        outcome = "shown";
                                    }
                                }
                            }
                            else if (hasAddress)
                            {
                                var ws = _app.ActiveSheet
                                    as Excel.Worksheet;
                                if (ws != null)
                                {
                                    if (!FollowAlongAllows(ws.Name,
                                            address))
                                        outcome = "throttled";
                                    else
                                    {
                                        ShowRange(ws.Range[address]);
                                        sheetShown = ws.Name;
                                        cellShown = address;
                                        outcome = "shown";
                                    }
                                }
                            }
                        }
                    }
                    // Ribbon LAST (selection first): Excel's
                    // contextual tab must not override the tool
                    // being shown; capture for status/journal.
                    ribbon = ActivateRelevantRibbonTab(toolName,
                        outcome == "throttled");
                }
            }
            catch (Exception ex)
            {
                outcome = "failed";
                Logging.Logger.Error("ui",
                    "Excel live follow-along reveal failed for " +
                    toolName, ex);
            }
            // Display on Excel itself + journal the exact decision.
            if (outcome == "shown")
            {
                try
                {
                    string status = Tools.LiveFollow.StatusText(
                        toolName, sheetShown, cellShown, ribbon);
                    if (status.Length > 0) _app.StatusBar = status;
                }
                catch { }
            }
            ForgetGatedRevealIfNotShown(outcome);
            try
            {
                Logging.RuntimeDiagnosticJournal.Event(
                    "live_follow", toolName,
                    stage.ToString().ToLowerInvariant(), null, null,
                    Logging.RuntimeDiagnosticJournal
                        .LiveFollowDetail(outcome, ribbon,
                            sheetShown, cellShown,
                            SheetHash(sheetShown.Length > 0
                                ? sheetShown : intendedSheet),
                            intendedSheet, intendedCell));
            }
            catch { }
        }

        // Single-entry cache: consecutive stages reveal the same
        // sheet, and the hash ran per reveal (shown + throttled).
        private string _sheetHashName;
        private string _sheetHashValue;

        private string SheetHash(string sheet)
        {
            if (string.IsNullOrEmpty(sheet)) return "";
            if (sheet == _sheetHashName) return _sheetHashValue;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes(sheet));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++)
                    sb.Append(h[i].ToString("x2",
                        System.Globalization.CultureInfo.InvariantCulture));
                _sheetHashName = sheet;
                _sheetHashValue = sb.ToString();
                return _sheetHashValue;
            }
        }

        /// <summary>Request end: hand Excel's status bar back.</summary>
        public void ClearLiveFollow()
        {
            try { _app.StatusBar = false; } catch { }
            _followAlong.Reset();
        }

        public bool TryActivateRibbonTab(string tabIdMso, out string error)
        {
            error = "";
            if (!OfficeRibbonMap.IsActivatableTabId(HostType.Excel, tabIdMso))
            { error = "tab id is not in the governed Office map for Excel"; return false; }
            if (_ribbonUi == null)
            { error = "Ribbon UI is not bound yet (Office has not supplied IRibbonUI)"; return false; }
            try
            {
                _ribbonUi.ActivateTabMso(tabIdMso);
                _lastRibbonTab = tabIdMso;
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private string ActivateCapabilityRibbonTab(string capability,
            bool dedupeIfSame = false)
        {
            // Exact tab from the governed map (wired control's tab), not a
            // prefix guess: e.g. Excel sort.range -> Data, Word
            // review.accept_one -> Review, PowerPoint transition.set ->
            // Transitions.
            string tab = OfficeRibbonMap.TabIdMsoForCapability(
                HostType.Excel, capability);
            if (tab.Length == 0) return "";
            // Throttled reveal showed nothing new; re-activating
            // the same tab only fights a tab the user picked.
            if (dedupeIfSame && tab == _lastRibbonTab) return tab;
            string error;
            if (TryActivateRibbonTab(tab, out error)) return tab;
            Logging.Logger.Error("ui",
                "Excel ribbon tab activation failed: " + tab +
                " (" + error + ")", null);
            return "";
        }

        private string ActivateRelevantRibbonTab(string toolName,
            bool dedupeIfSame = false)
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
            if (tab == null || _ribbonUi == null) return "";
            // Shown reveals never dedupe: _lastRibbonTab goes stale
            // when the user or Excel (contextual tab) changes the
            // visible tab, and selection may have switched it.
            // A throttled reveal changed no selection, so the
            // same tab needs no re-activation COM call.
            if (dedupeIfSame && tab == _lastRibbonTab) return tab;
            try
            {
                _ribbonUi.ActivateTabMso(tab);
                _lastRibbonTab = tab;
                return tab;
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("ui",
                    "Excel ribbon tab activation failed: " + tab, ex);
                return "";
            }
        }

        private string _gatedSheet;
        private string _gatedAddress;

        private bool FollowAlongAllows(string sheet, string address)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp() *
                1000 / System.Diagnostics.Stopwatch.Frequency;
            bool allowed =
                _followAlong.ShouldReveal(sheet, address, now);
            if (allowed)
            {
                _gatedSheet = sheet;
                _gatedAddress = address;
            }
            return allowed;
        }

        // The gate recorded the target before COM ran; a
        // skipped/failed reveal (sheet not created yet) must
        // not suppress the retry for the duplicate window.
        private void ForgetGatedRevealIfNotShown(string outcome)
        {
            if (_gatedSheet == null) return;
            if (outcome != "shown")
                _followAlong.Forget(_gatedSheet,
                    _gatedAddress);
            _gatedSheet = null;
            _gatedAddress = null;
        }

        /// <summary>Activate a sheet so the user SEES it: follow-along
        /// needs ScreenUpdating on at the activation moment even
        /// when a performance batch turned it off; the prior setting
        /// is restored so batching keeps its speed.</summary>
        private void ActivateSheetVisible(Excel.Worksheet ws)
        {
            if (ws == null) return;
            bool updating = true;
            try { updating = _app.ScreenUpdating; } catch { }
            try
            {
                if (!updating) _app.ScreenUpdating = true;
                ws.Activate();
            }
            finally
            {
                if (!updating)
                    try { _app.ScreenUpdating = false; } catch { }
            }
        }

        private void ShowRange(Excel.Range range)
        {
            if (range == null) return;
            bool updating = true;
            try { updating = _app.ScreenUpdating; } catch { }
            try
            {
                if (!updating) _app.ScreenUpdating = true;
                var ws = range.Worksheet as Excel.Worksheet;
                if (ws != null) ws.Activate();
                // Goto scrolls the range into view; Select shows
                // exactly what this stage is working on.
                _app.Goto(range, true);
                // Anchor cell only: selecting a huge future extent
                // hides which cell is being worked on.
                ((Excel.Range)range.Cells[1, 1]).Select();
            }
            catch
            {
                try { range.Select(); } catch { }
            }
            finally
            {
                if (!updating)
                    try { _app.ScreenUpdating = false; } catch { }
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
                    // Register for the after-apply content-hash
                    // stamp; unregistered, Reject had no guard.
                    _pendingRangeSnapshot = preview.JournalSnapshot;
                    _pendingRangeArgs = argumentsJson;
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
                        // Apply runs the script design too: capture
                        // alignment/direction/font so Reject does
                        // not leave old text in the new RTL look.
                        var formatBefore = ExcelChangeSnapshot.CaptureExcelShapeFormat(shape);
                        bool persian = Agent.Database.DesignSystem
                            .IsPersianText(after);
                        var formatFields = PowerPointFidelity
                            .TextDesignChangedFields(formatBefore,
                                persian);
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.ExcelShapeText,
                            CapabilityId = capability,
                            Sheet = ws.Name,
                            ShapeName = shape.Name,
                            ShapeId = shape.ID,
                            BeforeText = before,
                            AfterText = after,
                            ShapeBefore = formatFields.Count > 0
                                ? formatBefore : null,
                            ShapeAfter = formatFields.Count > 0
                                ? PowerPointFidelity
                                    .ExpectedTextDesignAfter(
                                        formatBefore, persian,
                                        Agent.Database.DesignSystem.Ppt
                                            .PlanFor(true).FontName)
                                : null,
                            ChangedFields = formatFields.Count > 0
                                ? formatFields : null,
                            Truncated = before.Length > 32767 ||
                                after.Length > 32767 ||
                                PowerPointFidelity
                                    .TextDesignUnrestorable(
                                        formatBefore, persian) ||
                                ExcelChangeSnapshot
                                    .ShapeTextRunsUnrestorable(shape) ||
                                ExcelChangeSnapshot
                                    .ShapeHyperlinkUnrestorable(shape) ||
                                ExcelChangeSnapshot
                                    .ShapeIdAmbiguous(ws, shape.ID)
                        };
                    }
                }
            }
            catch { /* snapshot is best-effort; preview still valid */ }
            // shape.format journal (db0907d27): only
            // shape.text was captured, so Reject could never
            // undo an Excel fill/line/font change. Text is
            // unchanged by the capability, so Before/After
            // text both pin the live text as the guard.
            try
            {
                var root = OMNIX.Core.AiGateway.Http.ProviderProtocol
                    .ParseObjectBounded(argumentsJson ?? "{}");
                string capability = Convert.ToString(root["capability"])
                    .Trim().ToLowerInvariant();
                var args = root["args"] as Newtonsoft.Json.Linq.JObject;
                if (capability == "shape.format" && args != null)
                {
                    var wb = _app.ActiveWorkbook;
                    string sheetName = Convert.ToString(args["sheet"]);
                    string shapeName =
                        Convert.ToString(args["shape"]).Trim();
                    var ws = wb == null ? null
                        : string.IsNullOrWhiteSpace(sheetName)
                            ? _app.ActiveSheet as Excel.Worksheet
                            : FindWorksheet(wb, sheetName);
                    Excel.Shape shape = null;
                    if (ws != null && shapeName.Length > 0)
                        try { shape = ws.Shapes.Item(shapeName); }
                        catch { shape = null; }
                    if (shape != null)
                    {
                        var before =
                            ExcelChangeSnapshot
                                .CaptureExcelShapeFormat(shape);
                        var fields = PowerPointFidelity
                            .ExcelShapeFormatChangedFields(
                                before, args);
                        string Ole(string key)
                        {
                            string v = Convert.ToString(args[key])
                                .Trim();
                            return v.Length == 0 ? null
                                : CapabilityArgs.ColorOle(v)
                                    .ToString(System.Globalization
                                        .CultureInfo
                                        .InvariantCulture);
                        }
                        string text = "";
                        try
                        {
                            text = shape.TextFrame2.TextRange.Text
                                ?? "";
                        }
                        catch { }
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.ExcelShapeText,
                            CapabilityId = capability,
                            Sheet = ws.Name,
                            ShapeName = shape.Name,
                            ShapeId = shape.ID,
                            BeforeText = text,
                            AfterText = text,
                            ShapeBefore = before,
                            ShapeAfter = PowerPointFidelity
                                .ExpectedExcelShapeFormatAfter(
                                    before, args, Ole("fillColor"),
                                    Ole("lineColor"),
                                    Ole("fontColor")),
                            ChangedFields = fields,
                            Truncated = fields.Count == 0 ||
                                PowerPointFidelity
                                    .ExcelShapeFormatUnrestorable(
                                        before, fields) ||
                                ExcelChangeSnapshot
                                    .ShapeIdAmbiguous(ws, shape.ID)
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

        /// <summary>Roll back sheets THIS build just created after an
        /// incomplete/failed/stopped database build, so a retry uses
        /// the original sheet names instead of colliding into
        /// "Sheet 2" copies of a half-built system. Only names the
        /// executor proved this build created (create stage landed,
        /// name verified absent before the build) may be passed;
        /// identity markers are re-verified here before any delete,
        /// and sheets that fail verification are left in place and
        /// reported, never deleted by name alone.</summary>
        public bool TryRollbackCreatedSheets(
            System.Collections.Generic.IList<string> sheets,
            out System.Collections.Generic.List<string> deleted,
            out string error)
        {
            return ExcelChangeSnapshot.TryRollbackCreatedSheets(
                _app, sheets, out deleted, out error);
        }
        public void ApplyCapability(string argumentsJson)
        {
            var pending = string.Equals(_pendingRangeArgs, argumentsJson,
                    StringComparison.Ordinal) ? _pendingRangeSnapshot : null;
            _pendingRangeSnapshot = null;
            _pendingRangeArgs = null;
            try { ExcelCapabilityEngine.Apply(_app, argumentsJson); }
            finally
            {
                ExcelChangeSnapshot.StampAfterCells(_app, pending);
                ExcelChangeSnapshot.StampSheetContentHashes(
                    _app, pending);
            }
        }

        /// <summary>Database-build completion stamp (ToolExecutor
        /// creates that snapshot after the stages land).</summary>
        internal void StampSheetContentHashes(JournalSnapshot snapshot)
        {
            ExcelChangeSnapshot.StampSheetContentHashes(_app, snapshot);
        }

        /// <summary>Database-build batch mode (312s build): one
        /// ScreenUpdating/EnableEvents/Calculation switch for the
        /// WHOLE staged build instead of Excel repainting,
        /// recalculating every SUMIFS chain and firing events
        /// after every per-column stage. Follow-along still shows
        /// each stage: RevealOperation toggles ScreenUpdating on
        /// for the activation moment and back off (see
        /// ActivateSheetVisible/ShowRange), so the user sees the
        /// sheet/range being worked on without per-cell flicker.
        /// Calculation goes manual; the executor calls
        /// CalculateNow before functional verification and before
        /// the final pass, so verified values are real. Dispose
        /// restores the user's exact prior settings (a user who
        /// had manual calculation keeps manual), in an order that
        /// never leaves events off or the screen frozen, even on
        /// Stop/failure. Nested begins are counted, not stacked.</summary>
        private int _batchDepth;
        private bool _batchUpdating = true;
        private bool _batchEvents = true;
        private Excel.XlCalculation _batchCalculation =
            Excel.XlCalculation.xlCalculationAutomatic;

        internal IDisposable BeginDatabaseBatch()
        {
            if (_batchDepth++ > 0)
                return new DatabaseBatchScope(this);
            try { _batchUpdating = _app.ScreenUpdating; } catch { }
            try { _batchEvents = _app.EnableEvents; } catch { }
            try { _batchCalculation = _app.Calculation; } catch { }
            try { _app.ScreenUpdating = false; } catch { }
            try { _app.EnableEvents = false; } catch { }
            try
            {
                _app.Calculation =
                    Excel.XlCalculation.xlCalculationManual;
            }
            catch { }
            // Journaling must never throw past here: depth is
            // already incremented and settings already switched,
            // so an escaping exception would leak batch mode
            // (screen frozen, events off) with no scope to
            // dispose.
            try
            {
                Logging.RuntimeDiagnosticJournal.Event(
                    "database_apply", Tools.ToolNames.BuildDatabase,
                    "batch_mode_on", null, null,
                    "screenUpdating=false;enableEvents=false;" +
                    "calculation=manual;priorCalculation=" +
                    _batchCalculation);
            }
            catch { }
            return new DatabaseBatchScope(this);
        }

        /// <summary>Recalculate now (batch mode is manual): called
        /// before functional-stage verification and the final
        /// pass so totals/summary values read back are computed,
        /// not stale zeros.</summary>
        internal void CalculateNow()
        {
            try { _app.Calculate(); } catch { }
        }

        private void EndDatabaseBatch()
        {
            if (--_batchDepth > 0) return;
            _batchDepth = 0;
            // Events first (a restore-triggered recalc must not
            // run with events still suppressed), then calculation
            // (restoring automatic recalculates once, with the
            // finished workbook), screen last so the user sees
            // the final state paint once.
            try { _app.EnableEvents = _batchEvents; } catch { }
            try { _app.Calculation = _batchCalculation; } catch { }
            try { _app.ScreenUpdating = _batchUpdating; } catch { }
            try
            {
                Logging.RuntimeDiagnosticJournal.Event(
                    "database_apply", Tools.ToolNames.BuildDatabase,
                    "batch_mode_off", null, null,
                    "screenUpdating=" + _batchUpdating +
                    ";enableEvents=" + _batchEvents +
                    ";calculation=" + _batchCalculation);
            }
            catch { }
        }

        private sealed class DatabaseBatchScope : IDisposable
        {
            private ExcelHostAdapter _owner;
            public DatabaseBatchScope(ExcelHostAdapter owner)
            { _owner = owner; }
            public void Dispose()
            {
                var owner = _owner; _owner = null;
                if (owner != null) owner.EndDatabaseBatch();
            }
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
            ExcelChangeSnapshot.StampSheetContentHashes(_app, pending);
        }

        public WritePreview PrepareWrite(string toolName, string argumentsJson)
        {
            switch (toolName)
            {
                case ToolNames.CreateDataTable:
                    var tablePreview = ExcelTableBuilder.Prepare(
                        _app, argumentsJson);
                    if (tablePreview != null &&
                        tablePreview.JournalSnapshot != null)
                    {
                        _pendingRangeSnapshot =
                            tablePreview.JournalSnapshot;
                        _pendingRangeArgs = argumentsJson;
                    }
                    return tablePreview;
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
            if (toolName == ToolNames.CreateDataTable)
            {
                try { ExcelTableBuilder.Apply(_app, argumentsJson); }
                finally { StampPendingRange(argumentsJson); }
            }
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
            // Batched compiled stages: format_range ranges /
            // insert_formula cells apply many single-range writes
            // in one stage. Every item is validated exactly as a
            // standalone write before confirmation.
            var batchItems = BatchItems(toolName, args);
            if (batchItems != null)
                return PrepareBatch(adapter, toolName, args,
                    batchItems, argumentsJson);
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
                string highlightColor = args.Get("color",
                    args.Get("fillColor",
                        args.Get("backgroundColor", "")));
                string colorEn = string.IsNullOrWhiteSpace(
                        highlightColor)
                    ? "yellow" : highlightColor.Trim();
                after = target.Address[false, false] + " (" + GetCellCount(target) + " cells) will be highlighted " + colorEn + ".";
                afterFa = target.Address[false, false] + " (" +
                    Localization.BidiText.LocalizeDigits(GetCellCount(target).ToString(), true) +
                    " خانه) با رنگ " + colorEn + " برجسته خواهد شد.";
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
            var batchItems = BatchItems(toolName, args);
            if (batchItems != null)
            {
                ApplyBatch(adapter, toolName, args, batchItems);
                return;
            }
            string address = NormalizeAddress(args.Get("address", args.Get("range", "")));
            var ws = RequireWorksheet(adapter, toolName, args.Get("sheet", ""));
            Excel.Range target = ResolveAndValidateTarget(adapter, ws, toolName, address, args);

            switch (toolName)
            {
                case ToolNames.WriteToCell:
                    ApplyTypedCellValue(target, args.Token("value"));
                    break;
                case ToolNames.InsertFormula:
                    // Only a stale text format is reset: unconditional
                    // "General" clobbered the number format a format
                    // stage had already applied to this cell (real
                    // Excel 2026-12-29: db-format-products-stock
                    // passed, then failed after the aggregate
                    // insert_formula rewrote G5 as General).
                    ResetStaleTextFormat(target);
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
                    // Requested color (canonical #RRGGBB from
                    // schema) or the default yellow; a named
                    // color previously passed schema as an
                    // ignored extra and highlighted yellow
                    // whatever the model asked for.
                    string highlightColor = args.Get("color",
                        args.Get("fillColor",
                            args.Get("backgroundColor", "")));
                    target.Interior.Color =
                        string.IsNullOrWhiteSpace(
                            highlightColor)
                            ? 0x3BEBFF
                            : System.Drawing.ColorTranslator
                                .ToOle(System.Drawing
                                    .ColorTranslator.FromHtml(
                                        highlightColor.Trim()));
                    break;
                case ToolNames.FormatRange:
                    ApplyFormatting(target, args);
                    break;
                default:
                    throw new OmnixException(ErrorCode.CORE_ERROR, "Unknown Excel write tool: " + toolName, "", "");
            }
            Logging.Logger.Install("Excel write tool applied: " + toolName + " -> " + target.Address[false, false]);
        }

        /// <summary>Batched items for format_range (ranges) and
        /// insert_formula/write_to_cell (cells), or null for a
        /// standalone write. Bounded: a batch is one approved
        /// mutation, so item count and total cells stay capped
        /// exactly like the single-range path.</summary>
        private static System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject>
            BatchItems(string toolName, ToolArguments args)
        {
            string key = toolName == ToolNames.FormatRange ? "ranges"
                : toolName == ToolNames.InsertFormula ||
                  toolName == ToolNames.WriteToCell ? "cells"
                : null;
            if (key == null) return null;
            var array = args.Token(key) as Newtonsoft.Json.Linq.JArray;
            if (array == null) return null;
            if (array.Count < 1 || array.Count > 32)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    toolName + " " + key + " must contain 1-32 items.",
                    toolName + " batch size=" + array.Count + ".",
                    "Split the batch into smaller explicit writes.");
            var items = new System.Collections.Generic.List<
                Newtonsoft.Json.Linq.JObject>();
            foreach (var token in array)
            {
                var item = token as Newtonsoft.Json.Linq.JObject;
                if (item == null)
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        toolName + " " + key + " items must be objects.",
                        toolName + " batch item is not an object.",
                        "Use {address, ...} objects per item.");
                items.Add(item);
            }
            return items;
        }

        private static WritePreview PrepareBatch(
            ExcelHostAdapter adapter, string toolName,
            ToolArguments args,
            System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject> items,
            string argumentsJson)
        {
            // Items may name their own sheet (cycle13
            // cross-sheet header design): each item is
            // validated on ITS sheet, never silently
            // retargeted to the top-level sheet. Items
            // without a sheet keep the top-level sheet
            // exactly as before.
            string topSheet = args.Get("sheet", "");
            var sheetCache = new System.Collections.Generic
                .Dictionary<string, Excel.Worksheet>(
                    System.StringComparer.OrdinalIgnoreCase);
            System.Func<string, Excel.Worksheet> sheetFor =
                name =>
                {
                    Excel.Worksheet found;
                    if (!sheetCache.TryGetValue(name ?? "",
                            out found))
                    {
                        found = RequireWorksheet(adapter,
                            toolName, name);
                        sheetCache[name ?? ""] = found;
                    }
                    return found;
                };
            var ws = sheetFor(topSheet);
            long totalCells = 0;
            string firstAddress = null;
            string firstSheet = null;
            var sheetsSeen = new System.Collections.Generic
                .List<string>();
            foreach (var item in items)
            {
                var itemArgs = ToolArguments.FromObject(item);
                string itemSheet = itemArgs.Get("sheet",
                    topSheet);
                var itemWs = sheetFor(itemSheet);
                string itemAddress = NormalizeAddress(
                    itemArgs.Get("address", ""));
                var target = ResolveAndValidateTarget(adapter,
                    itemWs, toolName, itemAddress, itemArgs);
                if (firstAddress == null)
                {
                    firstAddress = target.Address[false, false];
                    firstSheet = itemWs.Name;
                }
                if (!sheetsSeen.Contains(itemWs.Name))
                    sheetsSeen.Add(itemWs.Name);
                totalCells += GetCellCount(target);
                if (totalCells > MaxFormatCells)
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        toolName + " batch is too large for one " +
                        "AI-approved mutation.",
                        "Requested " + totalCells + " cells; limit=" +
                        MaxFormatCells + ".",
                        "Use a smaller batch and approve it separately.");
            }
            ws = sheetFor(firstSheet);
            // Name every sheet in the confirmation summary:
            // a cross-sheet batch must not hide later sheets
            // behind the first target (validation.batch
            // preview does the same).
            string summary = items.Count + " batched " + toolName +
                " item(s) on " + (sheetsSeen.Count > 1
                    ? sheetsSeen.Count + " sheets (" +
                      string.Join(", ", sheetsSeen) + ")"
                    : "sheet " + ws.Name) + " (" + totalCells +
                " cells, first " + firstSheet + "!" +
                firstAddress + ")";
            return new WritePreview
            {
                ToolName = toolName,
                Title = "Excel — " + ws.Name + " — " + toolName,
                SummaryEn = summary,
                SummaryFa = summary,
                DetailsEn = "Before: existing sheet content.\n" +
                    "After — exact changes:\n" + summary,
                DetailsFa = "قبل: محتوای موجود کاربرگ.\n" +
                    "بعد — تغییرات دقیق:\n" + summary,
                Before = "Sheet " + ws.Name,
                After = summary,
                ArgumentsJson = argumentsJson,
                TargetLabel = Agent.Database.CellCitation
                    .FormatSheetRange(ws.Name, firstAddress, false),
                Citations = new System.Collections.Generic.List<
                    Agent.Database.CellCitation>
                {
                    new Agent.Database.CellCitation
                    {
                        Sheet = ws.Name,
                        Address = firstAddress,
                        Label = toolName,
                        Kind = Agent.Database.CitationKind
                            .GeneralTarget
                    }
                },
                // A multi-range batch cannot be captured by the
                // single-range snapshot: mark truncated so Reject
                // reports honestly instead of restoring one item
                // and claiming success. Build rollback deletes
                // the build's own sheets, which covers compiled
                // batches exactly.
                JournalSnapshot = new JournalSnapshot
                {
                    Kind = JournalRevertKind.ExcelRange,
                    Sheet = ws.Name,
                    Address = firstAddress,
                    Truncated = true
                }
            };
        }

        private static void ApplyBatch(
            ExcelHostAdapter adapter, string toolName,
            ToolArguments args,
            System.Collections.Generic.List<Newtonsoft.Json.Linq.JObject> items)
        {
            // Per-item sheet as in PrepareBatch (cycle13):
            // a cross-sheet header chunk paints each item
            // on its own sheet.
            string topSheet = args.Get("sheet", "");
            var sheetCache = new System.Collections.Generic
                .Dictionary<string, Excel.Worksheet>(
                    System.StringComparer.OrdinalIgnoreCase);
            System.Func<string, Excel.Worksheet> sheetFor =
                name =>
                {
                    Excel.Worksheet found;
                    if (!sheetCache.TryGetValue(name ?? "",
                            out found))
                    {
                        found = RequireWorksheet(adapter,
                            toolName, name);
                        sheetCache[name ?? ""] = found;
                    }
                    return found;
                };
            var ws = sheetFor(topSheet);
            // Validate every item before the first write: a bad
            // item late in the batch must not leave earlier items
            // applied under a failed stage.
            var targets = new System.Collections.Generic.List<
                System.Tuple<Excel.Range, ToolArguments>>();
            long totalCells = 0;
            var sheetsSeen = new System.Collections.Generic
                .HashSet<string>(
                    System.StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var itemArgs = ToolArguments.FromObject(item);
                var itemWs = sheetFor(itemArgs.Get("sheet",
                    topSheet));
                sheetsSeen.Add(itemWs.Name);
                string itemAddress = NormalizeAddress(
                    itemArgs.Get("address", ""));
                var target = ResolveAndValidateTarget(adapter,
                    itemWs, toolName, itemAddress, itemArgs);
                totalCells += GetCellCount(target);
                if (totalCells > MaxFormatCells)
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        toolName + " batch is too large for one " +
                        "AI-approved mutation.",
                        "Requested " + totalCells + " cells; limit=" +
                        MaxFormatCells + ".",
                        "Use a smaller batch and approve it separately.");
                targets.Add(System.Tuple.Create(target, itemArgs));
            }
            foreach (var pair in targets)
            {
                var target = pair.Item1;
                var itemArgs = pair.Item2;
                if (toolName == ToolNames.FormatRange)
                    ApplyFormatting(target, itemArgs);
                else if (itemArgs.Token("formula") != null)
                {
                    ResetStaleTextFormat(target);
                    target.Formula = OMNIX.Core.Security
                        .OfficeWriteSafety.ValidateExcelFormula(
                            itemArgs.Get("formula", ""));
                    if (!Convert.ToBoolean(target.HasFormula))
                        throw new InvalidOperationException(
                            "Excel did not accept this cell as a " +
                            "formula. Inspect the target cell " +
                            "before retrying.");
                }
                else
                    ApplyTypedCellValue(target,
                        itemArgs.Token("value"));
            }
            Logging.Logger.Install("Excel write tool applied: " +
                toolName + " batch x" + targets.Count + " -> " +
                (sheetsSeen.Count > 1
                    ? sheetsSeen.Count + " sheets (first " +
                      ws.Name + ")"
                    : ws.Name));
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

            // One Font object for the whole item: target.Font is a
            // COM round trip, and a batched format stage applies
            // up to 12 items × ~6 font properties per sheet.
            Excel.Font font = null;
            Func<Excel.Font> getFont = () =>
                font ?? (font = target.Font);

            string fontName = args.Get("fontName", "");
            if (!string.IsNullOrWhiteSpace(fontName)) getFont().Name = fontName;

            string fontSize = args.Get("fontSize", "");
            if (!string.IsNullOrWhiteSpace(fontSize))
                getFont().Size = double.Parse(fontSize, System.Globalization.CultureInfo.InvariantCulture);

            bool value;
            if (bool.TryParse(args.Get("bold", ""), out value)) getFont().Bold = value;
            if (bool.TryParse(args.Get("italic", ""), out value)) getFont().Italic = value;
            if (bool.TryParse(args.Get("underline", ""), out value))
                getFont().Underline = value ? Excel.XlUnderlineStyle.xlUnderlineStyleSingle : Excel.XlUnderlineStyle.xlUnderlineStyleNone;
            if (bool.TryParse(args.Get("wrapText", ""), out value)) target.WrapText = value;

            string fontColor = args.Get("fontColor", "");
            if (!string.IsNullOrWhiteSpace(fontColor))
                getFont().Color = System.Drawing.ColorTranslator.ToOle(System.Drawing.ColorTranslator.FromHtml(fontColor));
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
            if (border == "none" || border == "thin")
            {
                // One Borders object (was fetched per property).
                var borders = target.Borders;
                if (border == "none")
                    borders.LineStyle = Excel.XlLineStyle.xlLineStyleNone;
                else
                {
                    borders.LineStyle = Excel.XlLineStyle.xlContinuous;
                    borders.Weight = Excel.XlBorderWeight.xlThin;
                }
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
        /// <summary>Alignment/direction/font of an Excel shape's
        /// text (the fields the script design changes), in the
        /// shared journal shape-state shape. Unknown = -1/null.</summary>
        /// <summary>Mixed-run probe for Excel shape.text (PPT
        /// parity): the snapshot stores plain before-text only, so
        /// Reject rewriting it flattens mixed font runs (name/size/
        /// bold/italic/underline/strike/sub/superscript/colour)
        /// and reports success. Per-character signatures via
        /// TextRange2.Characters; text past the probe cap or any
        /// read failure is unrestorable, never assumed uniform.</summary>
        internal static bool ShapeTextRunsUnrestorable(
            Excel.Shape shape)
        {
            try
            {
                var range = shape.TextFrame2.TextRange;
                string text = range.Text ?? "";
                if (text.Length == 0) return false;
                if (text.Length > 2000) return true;
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                var signatures = new List<string>();
                var paragraphSignatures = new List<string>();
                for (int i = 1; i <= text.Length; i++)
                {
                    var character = range.Characters[i, 1];
                    var font = character.Font;
                    // Paragraph alignment/direction per character:
                    // the snapshot keeps one whole-range alignment,
                    // so mixed paragraphs flatten on Reject.
                    // Full paragraph particles (db0837d27):
                    // alignment/direction alone let mixed
                    // indents/spacing/bullets/tab stops probe
                    // uniform and Reject flattened them.
                    var pf = character.ParagraphFormat;
                    if (pf.TabStops.Count > 32) return true;
                    string tabs = "";
                    for (int t = 1; t <= pf.TabStops.Count; t++)
                        tabs += pf.TabStops.Item(t).Position
                                .ToString("F2", inv) + ":" +
                            (int)pf.TabStops.Item(t).Type + ";";
                    paragraphSignatures.Add(
                        (int)pf.Alignment +
                        "|" + (int)pf.TextDirection +
                        "|" + pf.FirstLineIndent
                            .ToString("F2", inv) +
                        "|" + pf.LeftIndent.ToString("F2", inv) +
                        "|" + pf.RightIndent.ToString("F2", inv) +
                        "|" + pf.SpaceBefore.ToString("F2", inv) +
                        "|" + pf.SpaceAfter.ToString("F2", inv) +
                        "|" + pf.SpaceWithin.ToString("F3", inv) +
                        "|" + (int)pf.LineRuleWithin +
                        "|" + (int)pf.LineRuleBefore +
                        "|" + (int)pf.LineRuleAfter +
                        "|" + (int)pf.BaselineAlignment +
                        "|" + (int)pf.HangingPunctuation +
                        "|" + pf.TabStops.DefaultSpacing
                            .ToString("F2", inv) +
                        "|" + (int)pf.Bullet.Visible +
                        "|" + (int)pf.Bullet.Type +
                        // Dormant bullet (db0907d27): with
                        // Bullet.Type none the character/font
                        // particles are parked defaults;
                        // signing them probed uniform shapes
                        // unrestorable, while an active
                        // bullet's font colour/bold/italic
                        // were unsigned and flattened.
                        "|" + (pf.Bullet.Type ==
                                Office.MsoBulletType.msoBulletNone
                            ? "none"
                            : pf.Bullet.Character + "|" +
                              (pf.Bullet.Font.Name ?? "") + "|" +
                              pf.Bullet.Font.Size
                                  .ToString("F2", inv) + "|" +
                              pf.Bullet.Font.Fill.ForeColor.RGB
                                  .ToString(inv) + "|" +
                              pf.Bullet.Font.Fill.BackColor.RGB
                                  .ToString(inv) + "|" +
                              (int)pf.Bullet.Font.Bold + "|" +
                              (int)pf.Bullet.Font.Italic) +
                        "|" + pf.Bullet.RelativeSize
                            .ToString("F3", inv) +
                        "|" + pf.Bullet.StartValue +
                        "|" + tabs);
                    // Full Font2 particle signature
                    // (db0807d27, PPT probe parity): only a
                    // thin subset was signed, so one glowing/
                    // highlighted/word-art/language-different
                    // character probed uniform and Reject's
                    // text rewrite flattened it. An unreadable
                    // particle throws into the fail-closed
                    // catch below; the old colour="?" recorded
                    // the same blind marker on both sides.
                    string colour = font.Fill.Type.ToString() +
                        ":" + font.Fill.ForeColor.RGB
                            .ToString(inv) + ":" +
                        font.Fill.BackColor.RGB.ToString(inv) +
                        ":" + font.Fill.Transparency
                            .ToString("F3", inv);
                    signatures.Add(
                        (font.Name ?? "") + "|" +
                        font.Size.ToString(inv) + "|" +
                        (int)font.Bold + "|" + (int)font.Italic +
                        "|" + (int)font.UnderlineStyle + "|" +
                        (int)font.StrikeThrough + "|" +
                        (int)font.Subscript + "|" +
                        (int)font.Superscript + "|" + colour +
                        "|" + (int)font.Allcaps +
                        "|" + (int)font.Smallcaps +
                        "|" + (int)font.Caps +
                        "|" + (int)font.DoubleStrikeThrough +
                        "|" + font.Kerning.ToString("F2", inv) +
                        "|" + font.Spacing.ToString("F2", inv) +
                        "|" + font.UnderlineColor.RGB
                            .ToString(inv) +
                        "|" + font.Highlight.RGB.ToString(inv) +
                        "|" + font.Glow.Radius
                            .ToString("F2", inv) +
                        "|" + font.Glow.Color.RGB.ToString(inv) +
                        "|" + font.Glow.Transparency
                            .ToString("F3", inv) +
                        "|" + (int)font.Reflection.Type +
                        "|" + font.Reflection.Size
                            .ToString("F2", inv) +
                        "|" + font.Reflection.Transparency
                            .ToString("F3", inv) +
                        "|" + font.Reflection.Offset
                            .ToString("F2", inv) +
                        "|" + font.Reflection.Blur
                            .ToString("F2", inv) +
                        "|" + ((int)font.SoftEdgeFormat)
                            .ToString("F2", inv) +
                        "|" + (int)font.WordArtformat +
                        "|" + (int)font.Equalize +
                        "|" + (int)((dynamic)font).LanguageID +
                        "|" + (font.NameAscii ?? "") +
                        "|" + (font.NameComplexScript ?? "") +
                        "|" + (font.NameFarEast ?? "") +
                        "|" + (font.NameOther ?? "") +
                        "|" + (int)font.Line.Visible +
                        "|" + font.Line.Weight
                            .ToString("F2", inv) +
                        "|" + font.Line.ForeColor.RGB
                            .ToString(inv) +
                        // Dormant line/shadow particles
                        // (db0837d27): back/dash/style/
                        // transparency and shadow blur/
                        // offset/size/style/rotate were
                        // unsigned, so one such character
                        // probed uniform.
                        "|" + font.Line.BackColor.RGB
                            .ToString(inv) +
                        "|" + (int)font.Line.DashStyle +
                        "|" + (int)font.Line.Style +
                        "|" + font.Line.Transparency
                            .ToString("F3", inv) +
                        "|" + (int)font.Shadow.Visible +
                        "|" + (int)font.Shadow.Type +
                        "|" + font.Shadow.ForeColor.RGB
                            .ToString(inv) +
                        "|" + font.Shadow.Transparency
                            .ToString("F3", inv) +
                        "|" + font.Shadow.Blur
                            .ToString("F2", inv) +
                        "|" + font.Shadow.OffsetX
                            .ToString("F2", inv) +
                        "|" + font.Shadow.OffsetY
                            .ToString("F2", inv) +
                        "|" + font.Shadow.Size
                            .ToString("F2", inv) +
                        "|" + (int)font.Shadow.Style +
                        "|" + (int)font.Shadow.RotateWithShape);
                }
                return PowerPointFidelity.TextRunsUnrestorable(
                        signatures, false) ||
                    PowerPointFidelity.ParagraphFormatUnrestorable(
                        paragraphSignatures, false);
            }
            catch { return true; }
        }

        /// <summary>True when the shape carries a hyperlink the
        /// plain-text snapshot cannot capture/restore: Reject's
        /// text rewrite must not silently drop or keep a link the
        /// journal never recorded. No hyperlink = reversible;
        /// unreadable = unrestorable, never assumed none.</summary>
        internal static bool ShapeHyperlinkUnrestorable(
            Excel.Shape shape)
        {
            try
            {
                var link = shape.Hyperlink;
                if (link == null) return false;
                return !string.IsNullOrEmpty(link.Address) ||
                    !string.IsNullOrEmpty(link.SubAddress);
            }
            catch { return true; }
        }

        /// <summary>True when another shape on the sheet shares the
        /// id: revert resolves by id alone, so a duplicate id can
        /// restore text into the wrong shape. Unreadable sheet
        /// fails closed.</summary>
        internal static bool ShapeIdAmbiguous(
            Excel.Worksheet sheet, int shapeId)
        {
            try
            {
                int matches = 0;
                foreach (Excel.Shape candidate in sheet.Shapes)
                    if (candidate.ID == shapeId) matches++;
                return matches != 1;
            }
            catch { return true; }
        }

        internal static JournalPptShapeState CaptureExcelShapeFormat(
            Excel.Shape shape)
        {
            var state = new JournalPptShapeState();
            try
            {
                var range = shape.TextFrame2.TextRange;
                try
                {
                    state.Alignment =
                        (int)range.ParagraphFormat.Alignment;
                }
                catch { state.Alignment = -1; }
                try
                {
                    var direction =
                        range.ParagraphFormat.TextDirection;
                    state.TextDirection = direction ==
                        Office.MsoTextDirection
                            .msoTextDirectionRightToLeft ? 1
                        : direction == Office.MsoTextDirection
                            .msoTextDirectionLeftToRight ? 0 : -1;
                }
                catch { state.TextDirection = -1; }
                try { state.FontName = range.Font.Name; } catch { }
                try
                {
                    state.FontNameComplexScript =
                        range.Font.NameComplexScript;
                }
                catch { }
                // Font colour/size/bold for shape.format
                // journal (db0907d27).
                try { state.FontColorOle = range.Font.Fill.ForeColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
                try { state.FontThemeColor = (int)range.Font.Fill.ForeColor.ObjectThemeColor; } catch { }
                try { state.FontTintAndShade = range.Font.Fill.ForeColor.TintAndShade; } catch { }
                try { state.FontBrightness = range.Font.Fill.ForeColor.Brightness; } catch { }
                try { state.FontSize = range.Font.Size; } catch { }
                try { state.Bold = range.Font.Bold == Office.MsoTriState.msoTrue ? 1 : range.Font.Bold == Office.MsoTriState.msoFalse ? 0 : -1; } catch { }
            }
            catch { }
            // Fill/line particles (db0907d27), each isolated:
            // shape.format over a themed/dormant fill or a
            // custom-arrow line was guard/restore-blind.
            try { state.FillType = (int)shape.Fill.Type; } catch { }
            try { state.FillTransparency = shape.Fill.Transparency; } catch { }
            try { state.FillColorOle = shape.Fill.ForeColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.FillBackColorOle = shape.Fill.BackColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.FillForeThemeColor = (int)shape.Fill.ForeColor.ObjectThemeColor; } catch { }
            try { state.FillForeTintAndShade = shape.Fill.ForeColor.TintAndShade; } catch { }
            try { state.FillForeBrightness = shape.Fill.ForeColor.Brightness; } catch { }
            try { state.FillBackThemeColor = (int)shape.Fill.BackColor.ObjectThemeColor; } catch { }
            try { state.FillBackTintAndShade = shape.Fill.BackColor.TintAndShade; } catch { }
            try { state.FillBackBrightness = shape.Fill.BackColor.Brightness; } catch { }
            try { state.LineVisible = shape.Line.Visible == Office.MsoTriState.msoTrue ? 1 : shape.Line.Visible == Office.MsoTriState.msoFalse ? 0 : -1; } catch { }
            try { state.LineColorOle = shape.Line.ForeColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.LineWeight = shape.Line.Weight; } catch { }
            try { state.LineDashStyle = (int)shape.Line.DashStyle; } catch { }
            try { state.LineStyle = (int)shape.Line.Style; } catch { }
            try { state.LineBackColorOle = shape.Line.BackColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.LineTransparency = shape.Line.Transparency; } catch { }
            try { state.LineBeginArrowStyle = (int)shape.Line.BeginArrowheadStyle; } catch { }
            try { state.LineBeginArrowLength = (int)shape.Line.BeginArrowheadLength; } catch { }
            try { state.LineBeginArrowWidth = (int)shape.Line.BeginArrowheadWidth; } catch { }
            try { state.LineEndArrowStyle = (int)shape.Line.EndArrowheadStyle; } catch { }
            try { state.LineEndArrowLength = (int)shape.Line.EndArrowheadLength; } catch { }
            try { state.LineEndArrowWidth = (int)shape.Line.EndArrowheadWidth; } catch { }
            // Line cap/join + glow/reflection/soft-edge
            // (db0937d27), each isolated.
            try { state.LineCap = (int)((dynamic)shape.Line).Cap; } catch { }
            try { state.LineJoin = (int)((dynamic)shape.Line).Join; } catch { }
            try { state.GlowRadius = shape.Glow.Radius; } catch { }
            try { state.GlowColorOle = shape.Glow.Color.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.GlowTransparency = shape.Glow.Transparency; } catch { }
            try { state.ReflectionType = (int)shape.Reflection.Type; } catch { }
            try { state.ReflectionSize = shape.Reflection.Size; } catch { }
            try { state.ReflectionTransparency = shape.Reflection.Transparency; } catch { }
            try { state.ReflectionOffset = shape.Reflection.Offset; } catch { }
            try { state.ReflectionBlur = shape.Reflection.Blur; } catch { }
            try { state.SoftEdgeRadius = shape.SoftEdge.Radius; } catch { }
            // Line theme + ThreeD (db1007d27): fill writes
            // now guard them, so Excel must capture them
            // or every fill format is unrestorable.
            try { state.LineForeThemeColor = (int)shape.Line.ForeColor.ObjectThemeColor; } catch { }
            try { state.LineForeTintAndShade = shape.Line.ForeColor.TintAndShade; } catch { }
            try { state.LineForeBrightness = shape.Line.ForeColor.Brightness; } catch { }
            try { state.LineBackThemeColor = (int)shape.Line.BackColor.ObjectThemeColor; } catch { }
            try { state.LineBackTintAndShade = shape.Line.BackColor.TintAndShade; } catch { }
            try { state.LineBackBrightness = shape.Line.BackColor.Brightness; } catch { }
            try { state.ThreeDVisible = shape.ThreeD.Visible == Office.MsoTriState.msoTrue ? 1 : shape.ThreeD.Visible == Office.MsoTriState.msoFalse ? 0 : -1; } catch { }
            try { state.ThreeDBevelTopType = (int)shape.ThreeD.BevelTopType; } catch { }
            try { state.ThreeDBevelBottomType = (int)shape.ThreeD.BevelBottomType; } catch { }
            try { state.ThreeDDepth = shape.ThreeD.Depth; } catch { }
            try { state.ThreeDExtrusionColorOle = shape.ThreeD.ExtrusionColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.ThreeDContourColorOle = shape.ThreeD.ContourColor.RGB.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { }
            try { state.ThreeDPresetMaterial = (int)shape.ThreeD.PresetMaterial; } catch { }
            try { state.ThreeDRotationX = shape.ThreeD.RotationX; } catch { }
            try { state.ThreeDRotationY = shape.ThreeD.RotationY; } catch { }
            try { state.ThreeDRotationZ = shape.ThreeD.RotationZ; } catch { }
            try { state.ThreeDBevelTopDepth = shape.ThreeD.BevelTopDepth; } catch { }
            try { state.ThreeDBevelTopInset = shape.ThreeD.BevelTopInset; } catch { }
            try { state.ThreeDBevelBottomDepth = shape.ThreeD.BevelBottomDepth; } catch { }
            try { state.ThreeDBevelBottomInset = shape.ThreeD.BevelBottomInset; } catch { }
            try { state.ThreeDContourWidth = shape.ThreeD.ContourWidth; } catch { }
            try { state.ThreeDExtrusionColorType = (int)shape.ThreeD.ExtrusionColorType; } catch { }
            try { state.ThreeDPresetCamera = (int)shape.ThreeD.PresetCamera; } catch { }
            try { state.ThreeDPresetLighting = (int)shape.ThreeD.PresetLighting; } catch { }
            try { state.ThreeDPresetLightingDirection = (int)shape.ThreeD.PresetLightingDirection; } catch { }
            try { state.ThreeDPresetExtrusionDirection = (int)shape.ThreeD.PresetExtrusionDirection; } catch { }
            try { state.ThreeDProjectText = shape.ThreeD.ProjectText == Office.MsoTriState.msoTrue ? 1 : shape.ThreeD.ProjectText == Office.MsoTriState.msoFalse ? 0 : -1; } catch { }
            try { state.ThreeDPerspective = shape.ThreeD.Perspective == Office.MsoTriState.msoTrue ? 1 : shape.ThreeD.Perspective == Office.MsoTriState.msoFalse ? 0 : -1; } catch { }
            try { state.ThreeDFieldOfView = shape.ThreeD.FieldOfView; } catch { }
            try { state.ThreeDLightingAngle = shape.ThreeD.LightAngle; } catch { }
            try { state.ThreeDZ = shape.ThreeD.Z; } catch { }
            return state;
        }

        /// <summary>Write the captured alignment/direction/font
        /// back and verify by re-capture (db0807d27): every
        /// field failure used to be swallowed and the caller
        /// read back only the text, claiming a faithful
        /// restore when the format never landed.</summary>
        internal static bool RestoreExcelShapeFormat(
            Excel.Shape shape, JournalSnapshot snapshot)
        {
            if (snapshot.ChangedFields == null ||
                snapshot.ShapeBefore == null) return true;
            var before = snapshot.ShapeBefore;
            try
            {
                var range = shape.TextFrame2 == null ? null
                    : shape.TextFrame2.TextRange;
                // Dormant/theme particles before activation
                // fields (db0907d27, PowerPoint parity).
                var ordered = new List<string>();
                foreach (string field in new[]
                         { "FillType", "FillColorOle",
                           "FillForeThemeColor",
                           "FillForeTintAndShade",
                           "FillForeBrightness",
                           "FillBackColorOle",
                           "FillBackThemeColor",
                           "FillBackTintAndShade",
                           "FillBackBrightness",
                           "LineColorOle", "LineWeight",
                           "LineBackColorOle", "LineDashStyle",
                           "LineStyle", "LineTransparency",
                           "LineBeginArrowStyle",
                           "LineBeginArrowLength",
                           "LineBeginArrowWidth",
                           "LineEndArrowStyle",
                           "LineEndArrowLength",
                           "LineEndArrowWidth",
                           "LineCap", "LineJoin",
                           "LineForeThemeColor",
                           "LineForeTintAndShade",
                           "LineForeBrightness",
                           "LineBackThemeColor",
                           "LineBackTintAndShade",
                           "LineBackBrightness",
                           "ThreeDBevelTopType",
                           "ThreeDBevelBottomType",
                           "ThreeDDepth",
                           "ThreeDExtrusionColorOle",
                           "ThreeDContourColorOle",
                           "ThreeDPresetMaterial",
                           "ThreeDRotationX", "ThreeDRotationY",
                           "ThreeDRotationZ",
                           "ThreeDBevelTopDepth",
                           "ThreeDBevelTopInset",
                           "ThreeDBevelBottomDepth",
                           "ThreeDBevelBottomInset",
                           "ThreeDContourWidth",
                           "ThreeDExtrusionColorType",
                           "ThreeDPresetCamera",
                           "ThreeDPresetLighting",
                           "ThreeDPresetLightingDirection",
                           "ThreeDPresetExtrusionDirection",
                           "ThreeDProjectText",
                           "ThreeDPerspective",
                           "ThreeDFieldOfView",
                           "ThreeDLightingAngle", "ThreeDZ",
                           "ThreeDVisible",
                           "GlowColorOle", "GlowTransparency",
                           "GlowRadius",
                           "ReflectionSize",
                           "ReflectionTransparency",
                           "ReflectionOffset", "ReflectionBlur",
                           "ReflectionType",
                           "SoftEdgeRadius" })
                    if (snapshot.ChangedFields.Contains(field))
                        ordered.Add(field);
                foreach (string field in snapshot.ChangedFields)
                    if (!ordered.Contains(field) &&
                        field != "LineVisible")
                        ordered.Add(field);
                if (snapshot.ChangedFields.Contains("LineVisible"))
                    ordered.Add("LineVisible");
                foreach (string field in ordered)
                {
                    switch (field)
                    {
                        case "Alignment":
                            range.ParagraphFormat.Alignment =
                                (Office.MsoParagraphAlignment)
                                    before.Alignment;
                            break;
                        case "TextDirection":
                            range.ParagraphFormat.TextDirection =
                                before.TextDirection == 1
                                    ? Office.MsoTextDirection
                                        .msoTextDirectionRightToLeft
                                    : Office.MsoTextDirection
                                        .msoTextDirectionLeftToRight;
                            break;
                        case "FontName":
                            range.Font.Name = before.FontName;
                            break;
                        case "FontNameComplexScript":
                            range.Font.NameComplexScript =
                                before.FontNameComplexScript;
                            break;
                        case "FillType":
                            if (before.FillType ==
                                    (int)Office.MsoFillType
                                        .msoFillBackground)
                                shape.Fill.Background();
                            else if (before.FillType ==
                                    (int)Office.MsoFillType
                                        .msoFillSolid &&
                                !string.IsNullOrEmpty(
                                    before.FillColorOle))
                            {
                                shape.Fill.ForeColor.RGB =
                                    int.Parse(before.FillColorOle);
                                shape.Fill.Solid();
                            }
                            break;
                        case "FillColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.FillColorOle))
                            {
                                shape.Fill.ForeColor.RGB =
                                    int.Parse(before.FillColorOle);
                                if (before.FillType !=
                                        (int)Office.MsoFillType
                                            .msoFillBackground)
                                    shape.Fill.Solid();
                            }
                            break;
                        case "FillForeThemeColor":
                            if (before.FillForeThemeColor > 0)
                                shape.Fill.ForeColor
                                    .ObjectThemeColor =
                                    (Office.MsoThemeColorIndex)
                                        before.FillForeThemeColor;
                            break;
                        case "FillForeTintAndShade":
                            if (before.FillForeThemeColor > 0 &&
                                before.FillForeTintAndShade
                                    .HasValue)
                                shape.Fill.ForeColor.TintAndShade =
                                    (float)before
                                        .FillForeTintAndShade.Value;
                            break;
                        case "FillForeBrightness":
                            if (before.FillForeThemeColor > 0 &&
                                before.FillForeBrightness.HasValue)
                                shape.Fill.ForeColor.Brightness =
                                    (float)before
                                        .FillForeBrightness.Value;
                            break;
                        case "FillBackColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.FillBackColorOle))
                                shape.Fill.BackColor.RGB =
                                    int.Parse(
                                        before.FillBackColorOle);
                            break;
                        case "FillBackThemeColor":
                            if (before.FillBackThemeColor > 0)
                                shape.Fill.BackColor
                                    .ObjectThemeColor =
                                    (Office.MsoThemeColorIndex)
                                        before.FillBackThemeColor;
                            break;
                        case "FillBackTintAndShade":
                            if (before.FillBackThemeColor > 0 &&
                                before.FillBackTintAndShade
                                    .HasValue)
                                shape.Fill.BackColor.TintAndShade =
                                    (float)before
                                        .FillBackTintAndShade.Value;
                            break;
                        case "FillBackBrightness":
                            if (before.FillBackThemeColor > 0 &&
                                before.FillBackBrightness.HasValue)
                                shape.Fill.BackColor.Brightness =
                                    (float)before
                                        .FillBackBrightness.Value;
                            break;
                        case "LineVisible":
                            shape.Line.Visible =
                                before.LineVisible == 1
                                    ? Office.MsoTriState.msoTrue
                                    : Office.MsoTriState.msoFalse;
                            break;
                        case "LineColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.LineColorOle))
                                shape.Line.ForeColor.RGB =
                                    int.Parse(before.LineColorOle);
                            break;
                        case "LineWeight":
                            shape.Line.Weight =
                                (float)before.LineWeight;
                            break;
                        case "LineBackColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.LineBackColorOle))
                                shape.Line.BackColor.RGB =
                                    int.Parse(
                                        before.LineBackColorOle);
                            break;
                        case "LineDashStyle":
                            shape.Line.DashStyle =
                                (Office.MsoLineDashStyle)
                                    before.LineDashStyle;
                            break;
                        case "LineStyle":
                            shape.Line.Style =
                                (Office.MsoLineStyle)
                                    before.LineStyle;
                            break;
                        case "LineTransparency":
                            shape.Line.Transparency =
                                (float)before.LineTransparency;
                            break;
                        case "LineBeginArrowStyle":
                            shape.Line.BeginArrowheadStyle =
                                (Office.MsoArrowheadStyle)
                                    before.LineBeginArrowStyle;
                            break;
                        case "LineBeginArrowLength":
                            shape.Line.BeginArrowheadLength =
                                (Office.MsoArrowheadLength)
                                    before.LineBeginArrowLength;
                            break;
                        case "LineBeginArrowWidth":
                            shape.Line.BeginArrowheadWidth =
                                (Office.MsoArrowheadWidth)
                                    before.LineBeginArrowWidth;
                            break;
                        case "LineEndArrowStyle":
                            shape.Line.EndArrowheadStyle =
                                (Office.MsoArrowheadStyle)
                                    before.LineEndArrowStyle;
                            break;
                        case "LineEndArrowLength":
                            shape.Line.EndArrowheadLength =
                                (Office.MsoArrowheadLength)
                                    before.LineEndArrowLength;
                            break;
                        case "LineEndArrowWidth":
                            shape.Line.EndArrowheadWidth =
                                (Office.MsoArrowheadWidth)
                                    before.LineEndArrowWidth;
                            break;
                        case "LineCap":
                            ((dynamic)shape.Line).Cap =
                                (Office.MsoLineCapStyle)
                                    before.LineCap;
                            break;
                        case "LineJoin":
                            ((dynamic)shape.Line).Join =
                                (Office.MsoLineJoinStyle)
                                    before.LineJoin;
                            break;
                        case "GlowRadius":
                            shape.Glow.Radius =
                                (float)before.GlowRadius;
                            break;
                        case "GlowColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.GlowColorOle))
                                shape.Glow.Color.RGB =
                                    int.Parse(before.GlowColorOle);
                            break;
                        case "GlowTransparency":
                            shape.Glow.Transparency =
                                (float)before.GlowTransparency;
                            break;
                        case "ReflectionType":
                            shape.Reflection.Type =
                                (Office.MsoReflectionType)
                                    before.ReflectionType;
                            break;
                        case "ReflectionSize":
                            shape.Reflection.Size =
                                (float)before.ReflectionSize;
                            break;
                        case "ReflectionTransparency":
                            shape.Reflection.Transparency =
                                (float)before
                                    .ReflectionTransparency;
                            break;
                        case "ReflectionOffset":
                            shape.Reflection.Offset =
                                (float)before.ReflectionOffset.Value;
                            break;
                        case "ReflectionBlur":
                            shape.Reflection.Blur =
                                (float)before.ReflectionBlur;
                            break;
                        case "SoftEdgeRadius":
                            shape.SoftEdge.Radius =
                                (float)before.SoftEdgeRadius;
                            break;
                        case "LineForeThemeColor":
                            if (before.LineForeThemeColor > 0)
                                shape.Line.ForeColor.ObjectThemeColor =
                                    (Office.MsoThemeColorIndex)
                                        before.LineForeThemeColor;
                            break;
                        case "LineForeTintAndShade":
                            if (before.LineForeThemeColor > 0 &&
                                before.LineForeTintAndShade.HasValue)
                                shape.Line.ForeColor.TintAndShade =
                                    (float)before
                                        .LineForeTintAndShade.Value;
                            break;
                        case "LineForeBrightness":
                            if (before.LineForeThemeColor > 0 &&
                                before.LineForeBrightness.HasValue)
                                shape.Line.ForeColor.Brightness =
                                    (float)before
                                        .LineForeBrightness.Value;
                            break;
                        case "LineBackThemeColor":
                            if (before.LineBackThemeColor > 0)
                                shape.Line.BackColor.ObjectThemeColor =
                                    (Office.MsoThemeColorIndex)
                                        before.LineBackThemeColor;
                            break;
                        case "LineBackTintAndShade":
                            if (before.LineBackThemeColor > 0 &&
                                before.LineBackTintAndShade.HasValue)
                                shape.Line.BackColor.TintAndShade =
                                    (float)before
                                        .LineBackTintAndShade.Value;
                            break;
                        case "LineBackBrightness":
                            if (before.LineBackThemeColor > 0 &&
                                before.LineBackBrightness.HasValue)
                                shape.Line.BackColor.Brightness =
                                    (float)before
                                        .LineBackBrightness.Value;
                            break;
                        case "FontThemeColor":
                            if (range == null) return false;
                            if (before.FontThemeColor > 0)
                                range.Font.Fill.ForeColor
                                    .ObjectThemeColor =
                                    (Office.MsoThemeColorIndex)
                                        before.FontThemeColor;
                            break;
                        case "FontTintAndShade":
                            if (range == null) return false;
                            if (before.FontThemeColor > 0 &&
                                before.FontTintAndShade.HasValue)
                                range.Font.Fill.ForeColor
                                    .TintAndShade = (float)before
                                    .FontTintAndShade.Value;
                            break;
                        case "FontBrightness":
                            if (range == null) return false;
                            if (before.FontThemeColor > 0 &&
                                before.FontBrightness.HasValue)
                                range.Font.Fill.ForeColor
                                    .Brightness = (float)before
                                    .FontBrightness.Value;
                            break;
                        case "ThreeDVisible":
                            shape.ThreeD.Visible =
                                before.ThreeDVisible == 1
                                    ? Office.MsoTriState.msoTrue
                                    : Office.MsoTriState.msoFalse;
                            break;
                        case "ThreeDBevelTopType":
                            shape.ThreeD.BevelTopType =
                                (Office.MsoBevelType)
                                    before.ThreeDBevelTopType;
                            break;
                        case "ThreeDBevelBottomType":
                            shape.ThreeD.BevelBottomType =
                                (Office.MsoBevelType)
                                    before.ThreeDBevelBottomType;
                            break;
                        case "ThreeDDepth":
                            shape.ThreeD.Depth =
                                (float)before.ThreeDDepth.Value;
                            break;
                        case "ThreeDExtrusionColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.ThreeDExtrusionColorOle))
                                shape.ThreeD.ExtrusionColor.RGB =
                                    int.Parse(before
                                        .ThreeDExtrusionColorOle);
                            break;
                        case "ThreeDContourColorOle":
                            if (!string.IsNullOrEmpty(
                                    before.ThreeDContourColorOle))
                                shape.ThreeD.ContourColor.RGB =
                                    int.Parse(before
                                        .ThreeDContourColorOle);
                            break;
                        case "ThreeDPresetMaterial":
                            shape.ThreeD.PresetMaterial =
                                (Office.MsoPresetMaterial)
                                    before.ThreeDPresetMaterial;
                            break;
                        case "ThreeDRotationX":
                            shape.ThreeD.RotationX =
                                (float)before.ThreeDRotationX.Value;
                            break;
                        case "ThreeDRotationY":
                            shape.ThreeD.RotationY =
                                (float)before.ThreeDRotationY.Value;
                            break;
                        case "ThreeDRotationZ":
                            shape.ThreeD.RotationZ =
                                (float)before.ThreeDRotationZ.Value;
                            break;
                        case "ThreeDBevelTopDepth":
                            shape.ThreeD.BevelTopDepth =
                                (float)before.ThreeDBevelTopDepth.Value;
                            break;
                        case "ThreeDBevelTopInset":
                            shape.ThreeD.BevelTopInset =
                                (float)before.ThreeDBevelTopInset.Value;
                            break;
                        case "ThreeDBevelBottomDepth":
                            shape.ThreeD.BevelBottomDepth =
                                (float)before.ThreeDBevelBottomDepth.Value;
                            break;
                        case "ThreeDBevelBottomInset":
                            shape.ThreeD.BevelBottomInset =
                                (float)before.ThreeDBevelBottomInset.Value;
                            break;
                        case "ThreeDContourWidth":
                            shape.ThreeD.ContourWidth =
                                (float)before.ThreeDContourWidth.Value;
                            break;
                        case "ThreeDFieldOfView":
                            shape.ThreeD.FieldOfView =
                                (float)before.ThreeDFieldOfView.Value;
                            break;
                        case "ThreeDLightingAngle":
                            shape.ThreeD.LightAngle =
                                (float)before.ThreeDLightingAngle.Value;
                            break;
                        case "ThreeDZ":
                            shape.ThreeD.Z =
                                (float)before.ThreeDZ.Value;
                            break;
                        case "ThreeDExtrusionColorType":
                            shape.ThreeD.ExtrusionColorType =
                                (Office.MsoExtrusionColorType)before.ThreeDExtrusionColorType;
                            break;
                        case "ThreeDPresetCamera":
                            shape.ThreeD.SetPresetCamera(
                                (Office.MsoPresetCamera)before.ThreeDPresetCamera);
                            break;
                        case "ThreeDPresetLighting":
                            shape.ThreeD.PresetLighting =
                                (Office.MsoLightRigType)before.ThreeDPresetLighting;
                            break;
                        case "ThreeDPresetLightingDirection":
                            shape.ThreeD.PresetLightingDirection =
                                (Office.MsoPresetLightingDirection)before.ThreeDPresetLightingDirection;
                            break;
                        case "ThreeDPresetExtrusionDirection":
                            shape.ThreeD.SetExtrusionDirection(
                                (Office.MsoPresetExtrusionDirection)before.ThreeDPresetExtrusionDirection);
                            break;
                        case "ThreeDProjectText":
                            shape.ThreeD.ProjectText =
                                before.ThreeDProjectText == 1
                                    ? Office.MsoTriState.msoTrue
                                    : Office.MsoTriState.msoFalse;
                            break;
                        case "ThreeDPerspective":
                            shape.ThreeD.Perspective =
                                before.ThreeDPerspective == 1
                                    ? Office.MsoTriState.msoTrue
                                    : Office.MsoTriState.msoFalse;
                            break;
                        case "FontColorOle":
                            if (range == null) return false;
                            if (!string.IsNullOrEmpty(
                                    before.FontColorOle))
                                range.Font.Fill.ForeColor.RGB =
                                    int.Parse(before.FontColorOle);
                            break;
                        case "FontSize":
                            if (range == null) return false;
                            range.Font.Size =
                                (float)before.FontSize;
                            break;
                        case "Bold":
                            if (range == null) return false;
                            range.Font.Bold = before.Bold == 1
                                ? Office.MsoTriState.msoTrue
                                : Office.MsoTriState.msoFalse;
                            break;
                        default:
                            return false;
                    }
                }
                var restored = CaptureExcelShapeFormat(shape);
                foreach (string field in snapshot.ChangedFields)
                    if (!PowerPointFidelity.ShapeFieldEquals(
                            restored, before, field))
                        return false;
                return true;
            }
            catch { return false; }
        }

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
            int runProbeBudget = 2000;
            foreach (Excel.Range cell in target.Cells)
            {
                var item = new JournalCellSnapshot
                {
                    Row = cell.Row,
                    Col = cell.Column,
                    Bold = -1,
                    Italic = -1
                };
                // Array formulas and merged topology are not in the
                // snapshot: restoring plain Formula/Value2 over them
                // un-arrays the formula / loses the merge while
                // claiming success. Fail closed (evidence-only).
                try
                {
                    if (Convert.ToBoolean(cell.HasArray) ||
                        Convert.ToBoolean(cell.MergeCells))
                        snapshot.Truncated = true;
                }
                catch { snapshot.Truncated = true; }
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
                // Style reads fail closed: a swallowed error left
                // FillColorOle unknown and Reject stripped a fill it
                // never captured. Excel also returns null for a
                // mixed rich-text attribute (Convert.ToBoolean(null)
                // recorded mixed bold as not-bold): null = mixed
                // runs the uniform restore would flatten.
                try { item.NumberFormat = Convert.ToString(cell.NumberFormat); }
                catch { snapshot.Truncated = true; }
                try
                {
                    object name = cell.Font.Name;
                    if (name == null) snapshot.Truncated = true;
                    else item.FontName = Convert.ToString(name);
                }
                catch { snapshot.Truncated = true; }
                try
                {
                    object size = cell.Font.Size;
                    if (size == null) snapshot.Truncated = true;
                    else item.FontSize = Convert.ToDouble(size);
                }
                catch { snapshot.Truncated = true; }
                try
                {
                    object bold = cell.Font.Bold;
                    if (bold == null) snapshot.Truncated = true;
                    else item.Bold = Convert.ToBoolean(bold) ? 1 : 0;
                }
                catch { snapshot.Truncated = true; }
                try
                {
                    object italic = cell.Font.Italic;
                    if (italic == null) snapshot.Truncated = true;
                    else item.Italic = Convert.ToBoolean(italic) ? 1 : 0;
                }
                catch { snapshot.Truncated = true; }
                try
                {
                    object color = cell.Font.Color;
                    if (color == null) snapshot.Truncated = true;
                    else item.FontColorOle = Convert.ToString(color);
                }
                catch { snapshot.Truncated = true; }
                try
                {
                    var pattern = (Excel.XlPattern)cell.Interior.Pattern;
                    // Pattern fills restore as solid/none only: not
                    // faithful. Decide before the Color read, whose
                    // throw used to skip this truncation entirely.
                    if (pattern != Excel.XlPattern.xlPatternNone &&
                        pattern != Excel.XlPattern.xlPatternSolid)
                        snapshot.Truncated = true;
                    if (pattern != Excel.XlPattern.xlPatternNone)
                        item.FillColorOle = Convert.ToString(cell.Interior.Color);
                }
                catch { snapshot.Truncated = true; }
                // Mixed rich-text runs beyond the whole-cell null
                // checks (e.g. underline-only mixes): bounded
                // per-character probe, same rule as shape text.
                if (item.Kind == "text" && item.Value != null &&
                    item.Value.Length > 1)
                {
                    // Over-budget (or budget already spent) means
                    // this cell was never probed for mixed runs:
                    // claiming reversible flattened underline/
                    // strike mixes on Reject. Fail closed, same
                    // rule as shape text past its probe cap.
                    if (runProbeBudget <= 0 ||
                        item.Value.Length > runProbeBudget)
                    {
                        runProbeBudget = 0;
                        snapshot.Truncated = true;
                    }
                    else
                    {
                        runProbeBudget -= item.Value.Length;
                        try
                        {
                            var signatures = new List<string>();
                            var inv = System.Globalization
                                .CultureInfo.InvariantCulture;
                            for (int i = 1; i <= item.Value.Length; i++)
                            {
                                var font = cell.Characters[i, 1].Font;
                                signatures.Add(
                                    Convert.ToString(font.Name) + "|" +
                                    Convert.ToString(font.Size, inv) + "|" +
                                    Convert.ToString(font.Bold) + "|" +
                                    Convert.ToString(font.Italic) + "|" +
                                    Convert.ToString(font.Color) + "|" +
                                    Convert.ToString(font.Underline) + "|" +
                                    Convert.ToString(font.Strikethrough));
                            }
                            if (PowerPointFidelity
                                    .TextRunsUnrestorable(signatures, false))
                                snapshot.Truncated = true;
                        }
                        catch { snapshot.Truncated = true; }
                    }
                }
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
            if (snapshot == null || snapshot.Truncated ||
                snapshot.Kind != JournalRevertKind.ExcelRange) return;
            try
            {
                // Every failure below leaves the snapshot unstamped:
                // mark it evidence-only instead of letting Reject
                // restore before-cells with no after-guard.
                if (string.IsNullOrEmpty(snapshot.Sheet) ||
                    string.IsNullOrEmpty(snapshot.Address))
                { snapshot.Truncated = true; return; }
                var wb = app.ActiveWorkbook;
                if (wb == null) { snapshot.Truncated = true; return; }
                foreach (Excel.Worksheet ws in wb.Worksheets)
                    if (string.Equals(ws.Name, snapshot.Sheet,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var after = Capture(ws.Range[snapshot.Address],
                            snapshot.Sheet);
                        if (!after.Truncated &&
                            after.Cells != null && after.Cells.Count > 0)
                            snapshot.AfterCells = after.Cells;
                        else snapshot.Truncated = true;
                        return;
                    }
                snapshot.Truncated = true; // sheet gone at stamp time
            }
            catch { snapshot.Truncated = true; }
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
                    {
                        // The marker name is deterministic per sheet
                        // name: an earlier build's sheet renamed away
                        // keeps its marker (RefersTo follows): never steal
                        // another build's marker — deleting it
                        // repointed the old entry's Reject at this
                        // new sheet. Leave it; this sheet then has no
                        // marker and its Reject refuses honestly.
                        string refers = Convert.ToString(
                            existing.RefersTo) ?? "";
                        if (!JournalSnapshot.MarkerRefersToSheet(
                                refers, sheetName) &&
                            refers.IndexOf("#REF",
                                StringComparison.OrdinalIgnoreCase) < 0)
                            return;
                        existing.Delete();
                    }
                wb.Names.Add(marker,
                    "='" + sheetName.Replace("'", "''") + "'!$A$1",
                    false);
            }
            catch { }
        }

        /// <summary>Remove a created sheet's identity marker once
        /// the sheet is gone: deletion left the hidden defined
        /// name pointing at #REF! in the workbook forever
        /// (db0137d27). Only a #REF! marker is removed — a marker
        /// still referring to a live (renamed) sheet belongs to
        /// that sheet's journal entry and stays.</summary>
        public static void CleanupSheetMarker(Excel.Workbook wb,
            string sheetName)
        {
            try
            {
                string marker =
                    JournalSnapshot.SheetMarkerName(sheetName);
                var stale = new List<Excel.Name>();
                foreach (Excel.Name existing in wb.Names)
                {
                    if (!string.Equals(existing.Name, marker,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    string refers = Convert.ToString(
                        existing.RefersTo) ?? "";
                    if (refers.IndexOf("#REF",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        stale.Add(existing);
                }
                foreach (var name in stale)
                    try { name.Delete(); } catch { }
            }
            catch { }
        }

        /// <summary>Content fingerprint of a created sheet: every
        /// UsedRange cell's formula text (not computed value, so
        /// volatile NOW()/RAND() never false-trigger) or invariant
        /// constant, plus shape/table/chart identity counts. Null
        /// when unreadable or over the cell cap — Reject then stays
        /// evidence-only instead of deleting unverified content.</summary>
        public static string SheetContentHash(Excel.Worksheet ws)
        {
            try
            {
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                var lines = new List<string>();
                var used = ws.UsedRange;
                long rows = Convert.ToInt64(used.Rows.CountLarge);
                long cols = Convert.ToInt64(used.Columns.CountLarge);
                if (rows * cols > 200000) return null;
                lines.Add("used|" + used.Row + "|" + used.Column +
                          "|" + rows + "|" + cols);
                object raw = used.Formula;
                var grid = raw as object[,];
                if (grid != null)
                {
                    for (int r = grid.GetLowerBound(0);
                         r <= grid.GetUpperBound(0); r++)
                        for (int c = grid.GetLowerBound(1);
                             c <= grid.GetUpperBound(1); c++)
                        {
                            object v = grid[r, c];
                            if (v == null) continue;
                            string text = v is double
                                ? ((double)v).ToString("R", inv)
                                : Convert.ToString(v, inv);
                            if (text.Length == 0) continue;
                            // Type tag: text "123"/"TRUE" collided
                            // with number 123/boolean TRUE, and an
                            // error code with its integer.
                            lines.Add(r + "|" + c + "|" +
                                      CellValueTag(v) +
                                      text.Length + ":" + text);
                        }
                }
                else if (raw != null)
                {
                    string text = raw is double
                        ? ((double)raw).ToString("R", inv)
                        : Convert.ToString(raw, inv);
                    if (text.Length > 0)
                        lines.Add("1|1|" + CellValueTag(raw) +
                                  text.Length + ":" + text);
                }
                // Style is user content too: restyling, annotating
                // or recolouring the tab of a created sheet was
                // invisible to a values-only hash and Reject
                // deleted it. Per-cell style up to a bounded cell
                // count; above it, uniform-or-mixed bulk markers
                // (a single-cell restyle flips uniform to mixed).
                // Any style read failure nulls the whole hash via
                // the outer catch: evidence-only, never guessed.
                lines.Add("tab|" + ws.Index.ToString(inv) + "|" +
                    Convert.ToString(ws.Tab.Color, inv) + "|" +
                    (int)ws.Visible + "|" +
                    Convert.ToBoolean(ws.AutoFilterMode) + "|" +
                    Convert.ToBoolean(ws.ProtectContents) +
                    // Tab theme/tint (same resolved RGB),
                    // code name, standard row/col size and
                    // sheet enable-flags are user setup too
                    // (db0207d27).
                    "|" + SafeValidationText(() =>
                        Convert.ToString(ws.Tab.ThemeColor, inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToDouble(ws.Tab.TintAndShade).ToString("R", inv)) +
                    "|" + SafeValidationText(() => ws.CodeName) +
                    "|" + SafeValidationText(() =>
                        ws.StandardHeight.ToString("R", inv)) +
                    "|" + SafeValidationText(() =>
                        ws.StandardWidth.ToString("R", inv)) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.EnableAutoFilter).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.EnablePivotTable).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.EnableOutlining).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.DisplayPageBreaks).ToString()) +
                    // RTL display, calculation enablement,
                    // drawing-object/scenario protection and an
                    // applied filter are user setup too
                    // (db0337d27).
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.DisplayRightToLeft).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.EnableCalculation).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.ProtectDrawingObjects).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.ProtectScenarios).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.FilterMode).ToString()));
                // Protection allowances: loosening what a
                // protected sheet permits kept the old hash.
                lines.Add("protection|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowFormattingCells)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowFormattingColumns)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowFormattingRows)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowInsertingColumns)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowInsertingRows)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowInsertingHyperlinks)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowDeletingColumns)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowDeletingRows)
                        .ToString()) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowSorting).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowFiltering).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.Protection.AllowUsingPivotTables)
                        .ToString()));
                // Freeze panes / zoom / gridlines live on the
                // window showing the sheet (db0207d27). An
                // inactive sheet is briefly activated to read
                // them (db0237d27); unreadable view (hidden
                // sheet) fails closed: evidence-only beats
                // deleting a freeze/zoom edit unguarded.
                string viewLine = ViewHashLine(ws, inv);
                if (viewLine == null) return null;
                lines.Add(viewLine);
                // Filter criteria and sort state are user work:
                // only AutoFilterMode was hashed, so criteria/sort
                // set after creation were deleted unguarded.
                if (Convert.ToBoolean(ws.AutoFilterMode) &&
                    ws.AutoFilter != null)
                {
                    lines.Add("filterrange|" +
                        ws.AutoFilter.Range.Address);
                    int filterIndex = 0;
                    foreach (Excel.Filter filter in
                        ws.AutoFilter.Filters)
                    {
                        filterIndex++;
                        if (!filter.On) continue;
                        lines.Add("filter|" + filterIndex + "|" +
                            Convert.ToString(filter.Operator, inv) +
                            "|" + FilterCriteriaText(
                                filter.Criteria1, inv) +
                            "|" + FilterCriteriaText(
                                filter.Criteria2, inv));
                    }
                }
                var sort = ws.Sort;
                if (sort != null && sort.SortFields.Count > 0)
                {
                    lines.Add("sort|" +
                        Convert.ToString(sort.Header, inv) + "|" +
                        Convert.ToBoolean(sort.MatchCase) + "|" +
                        Convert.ToString(sort.Orientation, inv) +
                        "|" + SafeValidationText(() =>
                            ((int)sort.SortMethod).ToString(inv)) +
                        "|" + SafeValidationText(
                            () => sort.Rng.Address));
                    foreach (Excel.SortField field in
                        sort.SortFields)
                        lines.Add("sortfield|" +
                            field.Key.Address + "|" +
                            Convert.ToString(field.SortOn, inv) +
                            "|" + Convert.ToString(field.Order, inv) +
                            "|" + Convert.ToString(
                                field.DataOption, inv) +
                            "|" + FilterCriteriaText(
                                field.CustomOrder, inv));
                }
                // Print setup is user work too (area/titles are
                // also sheet names below; orientation, scaling,
                // margins and header/footer text are not).
                var page = ws.PageSetup;
                lines.Add("print|" +
                    (page.PrintArea ?? "") + "|" +
                    (page.PrintTitleRows ?? "") + "|" +
                    (page.PrintTitleColumns ?? "") + "|" +
                    (int)page.Orientation + "|" +
                    (int)page.PaperSize + "|" +
                    Convert.ToString(page.Zoom, inv) + "|" +
                    Convert.ToString(page.FitToPagesWide, inv) +
                    "|" + Convert.ToString(
                        page.FitToPagesTall, inv) + "|" +
                    page.LeftMargin.ToString("0.00", inv) + "|" +
                    page.RightMargin.ToString("0.00", inv) + "|" +
                    page.TopMargin.ToString("0.00", inv) + "|" +
                    page.BottomMargin.ToString("0.00", inv) + "|" +
                    page.HeaderMargin.ToString("0.00", inv) + "|" +
                    page.FooterMargin.ToString("0.00", inv) + "|" +
                    Convert.ToBoolean(page.CenterHorizontally) +
                    "|" + Convert.ToBoolean(page.CenterVertically) +
                    "|" + Convert.ToBoolean(page.PrintGridlines) +
                    "|" + Convert.ToBoolean(page.PrintHeadings) +
                    "|" + (page.LeftHeader ?? "") + "|" +
                    (page.CenterHeader ?? "") + "|" +
                    (page.RightHeader ?? "") + "|" +
                    (page.LeftFooter ?? "") + "|" +
                    (page.CenterFooter ?? "") + "|" +
                    (page.RightFooter ?? "") +
                    // First-page/odd-even header-footer switches,
                    // first page number and print flags are user
                    // setup too (db0137d27).
                    "|" + SafeValidationText(() =>
                        Convert.ToString(page.FirstPageNumber, inv)) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        page.DifferentFirstPageHeaderFooter)
                        .ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        page.OddAndEvenPagesHeaderFooter)
                        .ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        page.BlackAndWhite).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        page.Draft).ToString()) +
                    "|" + SafeValidationText(() =>
                        ((int)page.PrintComments).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)page.PrintErrors).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)page.Order).ToString(inv)) +
                    "|" + SafeValidationText(() => ws.ScrollArea) +
                    "|" + SafeValidationText(() =>
                        ((int)ws.EnableSelection).ToString(inv)) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.Outline.SummaryRow).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        ws.Outline.SummaryColumn).ToString()) +
                    "|" + SafeValidationText(() =>
                        Convert.ToString(page.FitToPagesWide, inv) +
                        ":" + Convert.ToString(page.FitToPagesTall, inv)) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        page.AlignMarginsHeaderFooter).ToString()) +
                    "|" + SafeValidationText(() => Convert.ToBoolean(
                        page.ScaleWithDocHeaderFooter).ToString()) +
                    // Print scale (when not fit-to-page) and
                    // quality are user setup too (db0237d27).
                    "|" + SafeValidationText(() =>
                        Convert.ToString(page.Zoom, inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToString(page.PrintQuality, inv)));
                // Manual page breaks, external-data query
                // tables, scenarios, allow-edit ranges, header/
                // footer pictures and sheet custom properties
                // are user work none of the lines above see
                // (db0307d27). Automatic breaks are excluded:
                // they move with printer/print setup and would
                // false-block Reject.
                foreach (Excel.HPageBreak br in ws.HPageBreaks)
                    if (br.Type ==
                            Excel.XlPageBreak
                                .xlPageBreakManual)
                        lines.Add("rowbreak|" +
                            br.Location.Address);
                foreach (Excel.VPageBreak br in ws.VPageBreaks)
                    if (br.Type ==
                            Excel.XlPageBreak
                                .xlPageBreakManual)
                        lines.Add("colbreak|" +
                            br.Location.Address);
                foreach (Excel.QueryTable query in ws.QueryTables)
                    lines.Add("querytable|" + (query.Name ?? "") +
                        "|" + SafeValidationText(
                            () => Convert.ToString(query.CommandText, inv)) +
                        "|" + SafeValidationText(() =>
                            query.Destination.Address) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.EnableRefresh)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.BackgroundQuery)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            query.RefreshPeriod.ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.SaveData)
                            .ToString()) +
                        // Query kind and refresh behaviour are
                        // user setup too (db0337d27).
                        "|" + SafeValidationText(() =>
                            ((int)query.QueryType).ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.RowNumbers)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.FillAdjacentFormulas)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.PreserveFormatting)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.AdjustColumnWidth)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.FieldNames)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)query.RefreshStyle)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(query.SavePassword)
                            .ToString()));
                foreach (Excel.Scenario scenario in (Excel.Scenarios)ws.Scenarios())
                {
                    string values = "";
                    var rawValues = scenario.Values as Array;
                    if (rawValues != null)
                        foreach (object value in rawValues)
                            values += Convert.ToString(value,
                                inv) + ",";
                    lines.Add("scenario|" +
                        (scenario.Name ?? "") + "|" +
                        SafeValidationText(
                            () => scenario.Comment) + "|" +
                        SafeValidationText(() =>
                            scenario.ChangingCells.Address) +
                        "|" + values + "|" +
                        SafeValidationText(() => Convert
                            .ToBoolean(scenario.Hidden)
                            .ToString()) + "|" +
                        SafeValidationText(() => Convert
                            .ToBoolean(scenario.Locked)
                            .ToString()));
                }
                foreach (Excel.AllowEditRange range in
                    ws.Protection.AllowEditRanges)
                    lines.Add("allowedit|" + (range.Title ?? "") +
                        "|" + SafeValidationText(() =>
                            range.Range.Address) +
                        // Who may edit is user setup too:
                        // granting a user kept the hash
                        // (db0337d27).
                        "|" + SafeValidationText(() =>
                        {
                            var users = new List<string>();
                            foreach (Excel.UserAccess user in
                                range.Users)
                                users.Add((user.Name ?? "") +
                                    ":" + Convert.ToBoolean(
                                        user.AllowEdit));
                            return string.Join(",", users);
                        }));
                // Odd/even/first-page header-footer text
                // (db0337d27): LeftHeader... above reads only
                // one variant, so editing the first-page or
                // even-page header (with those switches on)
                // kept the hash.
                lines.Add("headerfootertext|" +
                    SafeValidationText(() =>
                        page.LeftHeader) + "|" +
                    SafeValidationText(() =>
                        page.CenterHeader) + "|" +
                    SafeValidationText(() =>
                        page.RightHeader) + "|" +
                    SafeValidationText(() =>
                        page.EvenPage.LeftHeader.Text) + "|" +
                    SafeValidationText(() =>
                        page.EvenPage.CenterHeader.Text) + "|" +
                    SafeValidationText(() =>
                        page.EvenPage.RightHeader.Text) + "|" +
                    SafeValidationText(() =>
                        page.FirstPage.LeftHeader.Text) + "|" +
                    SafeValidationText(() =>
                        page.FirstPage.CenterHeader.Text) + "|" +
                    SafeValidationText(() =>
                        page.FirstPage.RightHeader.Text) + "|" +
                    SafeValidationText(() =>
                        page.LeftFooter) + "|" +
                    SafeValidationText(() =>
                        page.CenterFooter) + "|" +
                    SafeValidationText(() =>
                        page.RightFooter) + "|" +
                    SafeValidationText(() =>
                        page.EvenPage.LeftFooter.Text) + "|" +
                    SafeValidationText(() =>
                        page.EvenPage.CenterFooter.Text) + "|" +
                    SafeValidationText(() =>
                        page.EvenPage.RightFooter.Text) + "|" +
                    SafeValidationText(() =>
                        page.FirstPage.LeftFooter.Text) + "|" +
                    SafeValidationText(() =>
                        page.FirstPage.CenterFooter.Text) + "|" +
                    SafeValidationText(() =>
                        page.FirstPage.RightFooter.Text));
                // Picture geometry/adjustment too: resizing or
                // brightening a header picture kept the hash
                // when only FileName was read (db0337d27).
                lines.Add("headerfooterpic|" +
                    HeaderPictureParticles(
                        page.LeftHeaderPicture, inv) + "|" +
                    HeaderPictureParticles(
                        page.CenterHeaderPicture, inv) + "|" +
                    HeaderPictureParticles(
                        page.RightHeaderPicture, inv) + "|" +
                    HeaderPictureParticles(
                        page.LeftFooterPicture, inv) + "|" +
                    HeaderPictureParticles(
                        page.CenterFooterPicture, inv) + "|" +
                    HeaderPictureParticles(
                        page.RightFooterPicture, inv));
                foreach (Excel.CustomProperty prop in
                    ws.CustomProperties)
                    lines.Add("customprop|" + (prop.Name ?? "") +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(prop.Value, inv)));
                if (rows * cols <= 5000)
                {
                    foreach (Excel.Range cell in used.Cells)
                    {
                        var font = cell.Font;
                        var interior = cell.Interior;
                        // Borders, alignment, merge topology and
                        // validation are user content too: adding
                        // any of them after creation was invisible
                        // to the hash and Reject deleted them.
                        var borders = cell.Borders;
                        string borderSig = "";
                        foreach (Excel.XlBordersIndex edge in new[]
                            { Excel.XlBordersIndex.xlEdgeLeft,
                              Excel.XlBordersIndex.xlEdgeTop,
                              Excel.XlBordersIndex.xlEdgeRight,
                              Excel.XlBordersIndex.xlEdgeBottom,
                              Excel.XlBordersIndex.xlDiagonalDown,
                              Excel.XlBordersIndex.xlDiagonalUp })
                        {
                            var border = borders[edge];
                            borderSig += Convert.ToString(
                                border.LineStyle, inv) + "," +
                                Convert.ToString(border.Weight, inv) +
                                "," + Convert.ToString(
                                    border.Color, inv) + "," +
                                SafeValidationText(() =>
                                    Convert.ToString(
                                        border.ThemeColor, inv)) +
                                "," + SafeValidationText(() =>
                                    Convert.ToDouble(border.TintAndShade).ToString("R", inv)) + ";";
                        }
                        var validation = cell.Validation;
                        string validationSig =
                            ((int)validation.Type).ToString(inv);
                        if (validation.Type !=
                                (int)Excel.XlDVType.xlValidateInputOnly)
                        {
                            validationSig += "|" +
                                SafeValidationText(
                                    () => validation.Formula1) +
                                "|" + SafeValidationText(
                                    () => validation.Formula2) +
                                "|" + SafeValidationText(() =>
                                    ((int)validation.Operator)
                                        .ToString(inv)) +
                                "|" + Convert.ToBoolean(
                                    validation.IgnoreBlank) +
                                "|" + Convert.ToBoolean(
                                    validation.InCellDropdown) +
                                // Prompt/error text is user work:
                                // adding an input message or
                                // custom error alert kept the
                                // old hash and Reject deleted it.
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        validation.ShowInput)
                                        .ToString()) +
                                "|" + SafeValidationText(
                                    () => validation.InputTitle) +
                                "|" + SafeValidationText(
                                    () => validation.InputMessage) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        validation.ShowError)
                                        .ToString()) +
                                "|" + SafeValidationText(
                                    () => validation.ErrorTitle) +
                                "|" + SafeValidationText(
                                    () => validation.ErrorMessage) +
                                "|" + SafeValidationText(() =>
                                    ((int)validation.AlertStyle)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)validation.IMEMode)
                                        .ToString(inv));
                        }
                        lines.Add("style|" + cell.Row + "|" +
                            cell.Column + "|" +
                            Convert.ToString(cell.NumberFormat) +
                            "|" + Convert.ToString(font.Name) +
                            "|" + Convert.ToString(font.Size, inv) +
                            "|" + Convert.ToString(font.Bold) +
                            "|" + Convert.ToString(font.Italic) +
                            "|" + Convert.ToString(font.Color, inv) +
                            "|" + Convert.ToString(font.Underline) +
                            "|" + Convert.ToString(
                                font.Strikethrough) +
                            "|" + Convert.ToString(font.Superscript) +
                            "|" + Convert.ToString(font.Subscript) +
                            "|" + Convert.ToString(font.Shadow) +
                            "|" + Convert.ToString(font.OutlineFont) +
                            "|" + (int)interior.Pattern + "|" +
                            Convert.ToString(interior.Color, inv) +
                            "|" + borderSig +
                            "|" + Convert.ToString(
                                cell.HorizontalAlignment, inv) +
                            "|" + Convert.ToString(
                                cell.VerticalAlignment, inv) +
                            "|" + Convert.ToString(cell.WrapText) +
                            "|" + Convert.ToString(
                                cell.Orientation, inv) +
                            "|" + Convert.ToString(
                                cell.IndentLevel, inv) +
                            "|" + Convert.ToString(
                                cell.ShrinkToFit) +
                            "|" + Convert.ToString(cell.MergeCells) +
                            "|" + (Convert.ToBoolean(cell.MergeCells)
                                ? cell.MergeArea.Address : "") +
                            "|" + Convert.ToString(cell.Locked) +
                            // Two-tone pattern colour and hidden
                            // formula flag are user edits too.
                            "|" + Convert.ToString(
                                interior.PatternColor, inv) +
                            "|" + Convert.ToString(
                                cell.FormulaHidden) +
                            // Apostrophe quote-prefix and
                            // theme/tint colour particles: a
                            // theme recolour can keep the
                            // resolved RGB (db0137d27).
                            "|" + SafeValidationText(() =>
                                Convert.ToBoolean(((dynamic)cell).QuotePrefix)
                                    .ToString()) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(font.ThemeColor,
                                    inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToDouble(font.TintAndShade).ToString(
                                    "R", inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(
                                    interior.ThemeColor, inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToDouble(interior.TintAndShade).ToString(
                                    "R", inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(
                                    interior.PatternThemeColor,
                                    inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToDouble(interior.PatternTintAndShade).ToString("R", inv)) +
                            // Named style, reading order and
                            // add-indent are user edits whose
                            // resolved particles can coincide
                            // (db0237d27).
                            "|" + SafeValidationText(() =>
                            {
                                var cellStyle = cell.Style
                                    as Excel.Style;
                                return cellStyle == null
                                    ? "" : cellStyle.Name;
                            }) +
                            "|" + Convert.ToString(
                                cell.ReadingOrder, inv) +
                            "|" + Convert.ToString(cell.AddIndent) +
                            "|" + validationSig +
                            "|" + RichTextParticle(cell, inv));
                    }
                }
                else
                {
                    // Bulk markers for every per-cell particle:
                    // above 5000 cells only a handful were
                    // hashed, so e.g. a font-size/pattern/
                    // locked change kept the old hash and
                    // Reject deleted it (db0137d27). Range
                    // properties read null when mixed, so a
                    // single-cell edit flips uniform to mixed.
                    lines.Add("stylebulk|" +
                        StyleBulkParticles(used, inv,
                            (int)rows, (int)cols));
                    // Adaptive subrange markers (db0237d27,
                    // replacing fixed ~500-cell blocks): a
                    // block whose particles read mixed (null)
                    // subdivides until uniform or single-cell,
                    // so an edit inside an already-mixed block
                    // flips its identity instead of staying
                    // mixed-before/mixed-after. Budget overflow
                    // fails closed (null hash), never guesses.
                    int styleBudget = 12000;
                    AddStyleBlockLines(lines, ws, used.Row,
                        used.Column, (int)rows, (int)cols, inv,
                        ref styleBudget);
                    // Validation was not hashed at all above 5000
                    // cells. Range.Validation on a multi-cell range
                    // reports only the upper-left cell (Microsoft
                    // docs), so enumerate just the validation cells
                    // via SpecialCells(xlCellTypeAllValidation);
                    // none found throws -> marker (a later added
                    // validation then changes the hash). More than
                    // 5000 validation cells fails closed (null).
                    try
                    {
                        var validated = used.SpecialCells(
                            Excel.XlCellType.xlCellTypeAllValidation,
                            System.Type.Missing);
                        if (Convert.ToInt64(
                                validated.Cells.CountLarge) > 5000)
                            throw new InvalidOperationException(
                                "too many validation cells to hash");
                        foreach (Excel.Range cell in validated.Cells)
                        {
                            var v = cell.Validation;
                            lines.Add(ValidationHashLine(
                                cell, inv, "validationbulk"));
                        }
                    }
                    catch (InvalidOperationException) { throw; }
                    catch { lines.Add("validationbulk|none"); }
                }
                // Conditional formatting lives off the cells: a
                // rule added after creation was deleted unguarded.
                // Every rule kind is fingerprinted particle by
                // particle (CfRuleHashLine); an unknown kind
                // still fails closed via the outer catch.
                // Whole sheet, not UsedRange: a rule anchored
                // outside the used range was invisible and
                // Reject deleted it (db0137d27).
                foreach (object rule in ws.Cells.FormatConditions)
                    lines.Add(CfRuleHashLine(rule, inv));
                {
                    // Same for validation outside UsedRange
                    // (the per-cell branch only walks used
                    // cells; the bulk branch sweeps used only).
                    // Not size-gated (db0207d27): above 5000
                    // cells an outside validation was invisible
                    // and Reject deleted it. The 5000 validation
                    // -cell cap still fails closed (null).
                    try
                    {
                        var validatedAll = ws.Cells.SpecialCells(
                            Excel.XlCellType.xlCellTypeAllValidation,
                            System.Type.Missing);
                        if (Convert.ToInt64(validatedAll.Cells
                                .CountLarge) > 5000)
                            throw new InvalidOperationException(
                                "too many validation cells to hash");
                        foreach (Excel.Range cell in
                            validatedAll.Cells)
                        {
                            if (cell.Row >= used.Row &&
                                cell.Row < used.Row + rows &&
                                cell.Column >= used.Column &&
                                cell.Column < used.Column + cols)
                                continue;
                            var v = cell.Validation;
                            // Full operator/prompt particles,
                            // as inside UsedRange: type/formulas
                            // only let a prompt-only edit outside
                            // keep the old hash (db0207d27).
                            lines.Add(ValidationHashLine(
                                cell, inv, "validationoutside"));
                        }
                    }
                    catch (InvalidOperationException) { throw; }
                    catch
                    {
                        lines.Add("validationoutside|none");
                    }
                }
                // Row/column size, hidden and outline state are
                // user edits, inside and outside UsedRange
                // (hiding a row below the used range does not
                // extend it). Adaptive blocks over every row/
                // column (db0237d27, replacing per-row lines
                // and fixed 1024/64 blocks): a block reading
                // mixed size/hidden subdivides to single
                // rows/columns, so an edit inside an already
                // -mixed block flips identity. Uniform sheets
                // collapse to one line; budget overflow fails
                // closed (null hash).
                lines.Add("dimsbulk|" +
                    Convert.ToString(used.RowHeight, inv) + "|" +
                    Convert.ToString(used.ColumnWidth, inv) + "|" +
                    Convert.ToString(used.Height, inv) + "|" +
                    Convert.ToString(used.Width, inv));
                int dimBudget = 20000;
                AddDimBlockLines(lines, ws, true, 1, 1048576,
                    inv, ref dimBudget);
                AddDimBlockLines(lines, ws, false, 1, 16384,
                    inv, ref dimBudget);
                foreach (Excel.Comment comment in ws.Comments)
                    lines.Add("comment|" +
                        ((Excel.Range)comment.Parent).Address + "|" +
                        (comment.Author ?? "") + "|" +
                        (comment.Text() ?? "") + "|" +
                        SafeValidationText(() => Convert.ToBoolean(
                            comment.Visible).ToString()) +
                        // Comment box geometry is user work too
                        // (db0237d27).
                        "|" + SafeValidationText(() =>
                            comment.Shape.Left.ToString("0.0", inv)) +
                        "|" + SafeValidationText(() =>
                            comment.Shape.Top.ToString("0.0", inv)) +
                        "|" + SafeValidationText(() =>
                            comment.Shape.Width.ToString("0.0", inv)) +
                        "|" + SafeValidationText(() =>
                            comment.Shape.Height.ToString("0.0", inv)));
                AddThreadedCommentLines(lines, ws, inv);
                foreach (Excel.Hyperlink link in ws.Hyperlinks)
                    lines.Add("link|" + link.Range.Address + "|" +
                        (link.Address ?? "") + "|" +
                        (link.SubAddress ?? "") + "|" +
                        SafeValidationText(() => link.TextToDisplay) +
                        "|" + SafeValidationText(
                            () => link.ScreenTip) +
                        "|" + SafeValidationText(
                            () => link.EmailSubject));
                foreach (Excel.Shape shape in ws.Shapes)
                {
                    // Geometry/visibility/z-order are user edits:
                    // moving or resizing a shape kept the old hash.
                    // So are its text and alt text: editing a
                    // caption kept the old hash too.
                    string shapeText;
                    try
                    {
                        shapeText = shape.TextFrame2 == null ||
                            shape.TextFrame2.TextRange == null
                            ? "" : shape.TextFrame2.TextRange.Text
                                ?? "";
                    }
                    catch { shapeText = "na"; }
                    lines.Add("shape|" + shape.ID + "|" +
                              (shape.Name ?? "") + "|" +
                              (int)shape.Type + "|" +
                              shape.Left.ToString("0.0", inv) + "|" +
                              shape.Top.ToString("0.0", inv) + "|" +
                              shape.Width.ToString("0.0", inv) + "|" +
                              shape.Height.ToString("0.0", inv) + "|" +
                              shape.Rotation.ToString("0.0", inv) +
                              "|" + (int)shape.Visible + "|" +
                              shape.ZOrderPosition + "|" +
                              shapeText.Length + ":" + shapeText +
                              "|" + SafeValidationText(
                                  () => shape.AlternativeText) +
                              // Appearance is user work too:
                              // recolouring/thickening a shape
                              // kept the old hash.
                              "|" + SafeValidationText(() =>
                                  ((int)shape.Fill.Type)
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.Fill.ForeColor.RGB
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.Fill.BackColor.RGB
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  ((int)shape.Line.Visible)
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.Line.ForeColor.RGB
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.Line.Weight
                                      .ToString("0.00", inv)) +
                              "|" + SafeValidationText(() =>
                                  ((int)shape.Line.DashStyle)
                                      .ToString(inv)) +
                              // Macro assignment, print/lock/
                              // placement and title are user
                              // edits too (db0207d27).
                              "|" + SafeValidationText(
                                  () => shape.OnAction) +
                              "|" + SafeValidationText(() =>
                                  Convert.ToBoolean(shape.Locked)
                                      .ToString()) +
                              "|" + SafeValidationText(() =>
                                  Convert.ToBoolean(((dynamic)shape.DrawingObject).PrintObject)
                                      .ToString()) +
                              "|" + SafeValidationText(() =>
                                  ((int)shape.Placement)
                                      .ToString(inv)) +
                              "|" + SafeValidationText(
                                  () => shape.Title) +
                              // Shape hyperlink and fill/line
                              // transparency are user edits too
                              // (db0237d27).
                              "|" + SafeValidationText(
                                  () => shape.Hyperlink.Address) +
                              "|" + SafeValidationText(
                                  () => shape.Hyperlink.SubAddress) +
                              "|" + SafeValidationText(() =>
                                  shape.Fill.Transparency
                                      .ToString("R", inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.Line.Transparency
                                      .ToString("R", inv)) +
                              // Form-control state (db0337d27):
                              // a checkbox/combo linked cell,
                              // list source or value was
                              // invisible; non-control shapes
                              // record "na" for each particle.
                              "|" + SafeValidationText(() =>
                                  ((int)shape.FormControlType)
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.LinkedCell) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.ListFillRange) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.Value
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.Min
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.Max
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.SmallChange
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.LargeChange
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  shape.ControlFormat.DropDownLines
                                      .ToString(inv)) +
                              "|" + SafeValidationText(() =>
                                  ((int)shape.ControlFormat
                                      .MultiSelect).ToString(inv)));
                }
                foreach (Excel.ListObject table in ws.ListObjects)
                {
                    // Style name: restyling the table (not just
                    // stripe flags) kept the old hash.
                    var style = table.TableStyle
                        as Excel.TableStyle;
                    lines.Add("table|" + (table.Name ?? "") + "|" +
                              SafeValidationText(
                                  () => table.DisplayName) + "|" +
                              table.Range.Address + "|" +
                              table.ShowTotals + "|" +
                              table.ShowTableStyleRowStripes + "|" +
                              table.ShowTableStyleColumnStripes + "|" +
                              table.ShowTableStyleFirstColumn + "|" +
                              table.ShowTableStyleLastColumn + "|" +
                              (style == null ? "" : style.Name ?? "") +
                              // Headers/filter-dropdown visibility
                              // and each column's totals function
                              // are user edits too: hiding headers
                              // or switching a total Sum->Average
                              // kept the old hash.
                              "|" + table.ShowHeaders + "|" +
                              table.ShowAutoFilter + "|" +
                              table.ShowAutoFilterDropDown +
                              "|" + SafeValidationText(
                                  () => table.Comment) +
                              "|" + SafeValidationText(() =>
                                  table.HeaderRowRange.Address) +
                              "|" + SafeValidationText(() =>
                                  table.DataBodyRange.Address) +
                              "|" + SafeValidationText(() =>
                                  table.TotalsRowRange.Address) +
                              "|" + SafeValidationText(() =>
                                  ((int)table.SourceType)
                                      .ToString(inv)));
                    foreach (Excel.ListColumn column in
                        table.ListColumns)
                        lines.Add("tablecol|" +
                            (table.Name ?? "") + "|" +
                            column.Index + "|" +
                            (column.Name ?? "") + "|" +
                            Convert.ToString(
                                column.TotalsCalculation, inv));
                    // The table's OWN AutoFilter criteria: the
                    // worksheet filter hashed above is a
                    // different object, so filtering a table
                    // (hidden rows are only sample-visible in
                    // row dims) kept the old hash.
                    var tableFilter = table.AutoFilter;
                    if (tableFilter != null)
                    {
                        lines.Add("tablefilter|" +
                            (table.Name ?? "") + "|" +
                            tableFilter.Range.Address);
                        int tableFilterIndex = 0;
                        foreach (Excel.Filter filter in
                            tableFilter.Filters)
                        {
                            tableFilterIndex++;
                            if (!filter.On) continue;
                            lines.Add("tablefilter|" +
                                (table.Name ?? "") + "|" +
                                tableFilterIndex + "|" +
                                Convert.ToString(
                                    filter.Operator, inv) + "|" +
                                FilterCriteriaText(
                                    filter.Criteria1, inv) + "|" +
                                FilterCriteriaText(
                                    filter.Criteria2, inv));
                        }
                    }
                }
                // Sheet-scoped defined names, pivot tables and
                // sparklines live off the cells: adding any after
                // creation was deleted unguarded.
                foreach (Excel.Name name in ws.Names)
                    lines.Add("name|" + (name.Name ?? "") + "|" +
                        SafeValidationText(
                            () => Convert.ToString(name.RefersTo)) +
                        "|" + Convert.ToBoolean(name.Visible) +
                        "|" + SafeValidationText(() => name.Comment) +
                        "|" + SafeValidationText(
                            () => Convert.ToString(name.Category)) +
                        "|" + SafeValidationText(() =>
                            ((int)name.MacroType).ToString(inv)) +
                        "|" + SafeValidationText(
                            () => name.ShortcutKey));
                // Workbook-scoped names (and other sheets'
                // sheet-scoped names) pointing at this sheet
                // (db0207d27): only ws.Names was hashed, so a
                // workbook name the user added for the created
                // sheet broke to #REF! when Reject deleted it.
                // Names pointing elsewhere are not hashed:
                // deleting this sheet cannot hurt them, and
                // hashing them would false-block Reject.
                var wb = ws.Parent as Excel.Workbook;
                if (wb != null)
                    foreach (Excel.Name name in wb.Names)
                    {
                        string display = name.Name ?? "";
                        if (display.StartsWith(ws.Name + "!",
                                StringComparison.OrdinalIgnoreCase) ||
                            display.StartsWith("'" +
                                ws.Name.Replace("'", "''") + "'!",
                                StringComparison.OrdinalIgnoreCase))
                            continue; // sheet-scoped here: above
                        if (!NameRefersToSheet(name, ws, wb))
                            continue;
                        lines.Add("wbname|" + display + "|" +
                            SafeValidationText(() =>
                                Convert.ToString(name.RefersTo)) +
                            "|" + Convert.ToBoolean(name.Visible) +
                            "|" + SafeValidationText(
                                () => name.Comment) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(name.Category)) +
                            "|" + SafeValidationText(() =>
                                ((int)name.MacroType)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(
                                () => name.ShortcutKey));
                    }
                foreach (Excel.PivotTable pivot in
                    (Excel.PivotTables)ws.PivotTables())
                {
                    // Layout/style/grand-total particles beyond
                    // name/source/grand flags (db0207d27):
                    // restyling or re-laying-out the pivot kept
                    // the old hash and Reject deleted it.
                    lines.Add("pivot|" + (pivot.Name ?? "") + "|" +
                        SafeValidationText(
                            () => pivot.TableRange1.Address) +
                        "|" + SafeValidationText(
                            () => Convert.ToString(pivot.SourceData)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(pivot.RowGrand)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(pivot.ColumnGrand)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)pivot.LayoutRowDefault)
                                .ToString(inv)) +
                        "|" + SafeValidationText(
                            () => Convert.ToString(pivot.TableStyle2, inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.ShowDrillIndicators)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.PreserveFormatting)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.HasAutoFormat)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.MergeLabels)
                            .ToString()) +
                        "|" + SafeValidationText(
                            () => pivot.GrandTotalName) +
                        "|" + SafeValidationText(() =>
                            pivot.DataBodyRange.Address) +
                        "|" + SafeValidationText(() =>
                            pivot.TableRange2.Address) +
                        "|" + SafeValidationText(() =>
                            pivot.CacheIndex.ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.ManualUpdate)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.SaveData)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.EnableDrilldown)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.DisplayErrorString)
                            .ToString()) +
                        "|" + SafeValidationText(
                            () => pivot.ErrorString) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.DisplayNullString)
                            .ToString()) +
                        "|" + SafeValidationText(
                            () => pivot.NullString) +
                        "|" + SafeValidationText(() =>
                            pivot.CompactRowIndent.ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.ShowValuesRow)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.VisualTotals)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.AllowMultipleFilters)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivot.InGridDropZones)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivot.ShowTableStyleRowHeaders)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivot.ShowTableStyleColumnHeaders)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivot.ShowTableStyleRowStripes)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivot.ShowTableStyleColumnStripes)
                            .ToString()));
                    // PivotCache + calculated fields
                    // (db0437d27): only CacheIndex was hashed,
                    // so repointing the cache (source/command/
                    // connection), changing refresh/save
                    // behaviour or editing a calculated-field
                    // formula kept the hash and Reject deleted
                    // the user's pivot. Volatile particles
                    // (refresh date, record count, memory) are
                    // deliberately excluded: a plain refresh
                    // must not change the fingerprint.
                    var pivotCache = pivot.PivotCache();
                    lines.Add("pivotcache|" +
                        (pivot.Name ?? "") + "|" +
                        SafeValidationText(() =>
                            pivotCache.Index.ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            ((int)pivotCache.SourceType)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            FilterCriteriaText(
                                pivotCache.SourceData, inv)) +
                        "|" + SafeValidationText(
                            () => Convert.ToString(pivotCache.CommandText, inv)) +
                        "|" + SafeValidationText(() =>
                            ((int)pivotCache.CommandType)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            FilterCriteriaText(
                                pivotCache.Connection, inv)) +
                        "|" + SafeValidationText(() =>
                            pivotCache.RefreshPeriod
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivotCache.RefreshOnFileOpen)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivotCache.EnableRefresh)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivotCache.BackgroundQuery)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)pivotCache.MissingItemsLimit)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivotCache.OptimizeCache)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivotCache.UpgradeOnRefresh)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(pivotCache.OLAP)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                pivotCache.MaintainConnection)
                            .ToString()) +
                        "|" + SafeValidationText(
                            () => pivotCache.SourceConnectionFile) +
                        "|" + SafeValidationText(
                            () => pivotCache.SourceDataFile) +
                        "|" + SafeValidationText(() =>
                            ((int)pivotCache.QueryType)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            ((int)pivotCache.RobustConnect)
                                .ToString(inv)));
                    // Workbook/model connection (db0507d27):
                    // the cache Connection string was hashed,
                    // but the WorkbookConnection it resolves
                    // through (name/type, OLEDB/ODBC/model
                    // command text) was not, so repointing the
                    // connection or editing the data-model
                    // query kept the hash. Late-bound: the
                    // members differ across hosts; a missing
                    // member records "na" on both sides, a
                    // missing connection records "none".
                    lines.Add("pivotconn|" +
                        (pivot.Name ?? "") + "|" +
                        SafeValidationText(() =>
                        {
                            dynamic cache = pivotCache;
                            dynamic conn =
                                cache.WorkbookConnection;
                            if (conn == null) return "none";
                            Func<Func<object>, string> late =
                                read =>
                                {
                                    try
                                    {
                                        object value = read();
                                        return value == null
                                            ? "" : Convert
                                                .ToString(value,
                                                    inv);
                                    }
                                    catch { return "na"; }
                                };
                            return late(() => conn.Name) + "|" +
                                late(() => conn.Description) +
                                "|" + late(() => conn.Type) +
                                "|" + late(() =>
                                    conn.OLEDBConnection
                                        .Connection) +
                                "|" + late(() =>
                                    conn.OLEDBConnection
                                        .CommandText) +
                                "|" + late(() =>
                                    conn.OLEDBConnection
                                        .CommandType) +
                                "|" + late(() =>
                                    conn.ODBCConnection
                                        .Connection) +
                                "|" + late(() =>
                                    conn.ODBCConnection
                                        .CommandText) +
                                "|" + late(() =>
                                    conn.ODBCConnection
                                        .CommandType) +
                                "|" + late(() =>
                                    conn.ModelConnection
                                        .CommandText) +
                                "|" + late(() =>
                                    conn.ModelConnection
                                        .CommandType) +
                                "|" + late(() =>
                                    conn.DataFeedConnection
                                        .Connection) +
                                "|" + late(() =>
                                    conn.TextConnection
                                        .Connection);
                        }));
                    // Data fields (db0507d27): the PivotFields
                    // loop below never signed the data fields'
                    // own captions, so renaming "Sum of Sales"
                    // or switching its function/number format/
                    // show-as calculation kept the hash and
                    // Reject deleted the pivot. Cap fail-closed.
                    int dataFieldsSeen = 0;
                    foreach (Excel.PivotField dataField in
                        (Excel.PivotFields)pivot.DataFields[
                            Type.Missing])
                    {
                        if (++dataFieldsSeen > 1000)
                            throw new InvalidOperationException(
                                "too many data fields to hash");
                        lines.Add("pivotdata|" +
                            (pivot.Name ?? "") + "|" +
                            SafeValidationText(
                                () => dataField.Name) +
                            "|" + SafeValidationText(
                                () => dataField.Caption) +
                            "|" + SafeValidationText(
                                () => dataField.SourceName) +
                            "|" + SafeValidationText(() =>
                                ((int)dataField.Function)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(
                                () => dataField.NumberFormat) +
                            "|" + SafeValidationText(
                                () => Convert.ToString(dataField.BaseField, inv)) +
                            "|" + SafeValidationText(
                                () => Convert.ToString(dataField.BaseItem, inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)dataField.Calculation)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(dataField.Position, inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)dataField.Orientation)
                                    .ToString(inv)));
                    }
                    int calcFieldsSeen = 0;
                    foreach (Excel.PivotField calcField in
                        pivot.CalculatedFields())
                    {
                        if (++calcFieldsSeen > 1000)
                            throw new InvalidOperationException(
                                "too many calculated fields");
                        lines.Add("pivotcalc|" +
                            (pivot.Name ?? "") + "|" +
                            SafeValidationText(
                                () => calcField.Name) +
                            "|" + SafeValidationText(
                                () => calcField.Formula) +
                            "|" + SafeValidationText(
                                () => calcField.StandardFormula) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(calcField.IsCalculated)
                                .ToString()));
                    }
                    // Fields: orientation/position/function/
                    // filter (hidden items) are the pivot's
                    // actual layout; none was hashed.
                    int pivotItemsSeen = 0;
                    int calcItemsSeen = 0;
                    foreach (Excel.PivotField field in
                        (Excel.PivotFields)pivot.PivotFields())
                    {
                        string hidden = SafeValidationText(() =>
                        {
                            var names = new List<string>();
                            foreach (Excel.PivotItem item in
                                (Excel.PivotItems)field.HiddenItems[Type.Missing])
                            {
                                if (++pivotItemsSeen > 10000)
                                    throw new
                                        InvalidOperationException(
                                        "too many pivot items");
                                names.Add(item.Name ?? "");
                            }
                            return string.Join(",", names);
                        });
                        if (hidden == "na" &&
                            pivotItemsSeen > 10000)
                            throw new InvalidOperationException(
                                "too many pivot items to hash");
                        lines.Add("pivotfield|" +
                            (pivot.Name ?? "") + "|" +
                            SafeValidationText(() => field.Name) +
                            "|" + SafeValidationText(
                                () => field.Caption) +
                            "|" + SafeValidationText(() =>
                                ((int)field.Orientation)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(field.Position, inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)field.Function)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(
                                () => field.NumberFormat) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(field.ShowAllItems)
                                .ToString()) +
                            "|" + SafeValidationText(() =>
                                field.AutoSortOrder
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)field.LayoutForm)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(
                                () => Convert.ToString(field.BaseField, inv)) +
                            "|" + SafeValidationText(
                                () => Convert.ToString(field.BaseItem, inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)field.Calculation)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                            {
                                var subs = field.Subtotals
                                    as Array;
                                if (subs == null) return "";
                                var flags = new List<string>();
                                foreach (object flag in subs)
                                    flags.Add(Convert
                                        .ToBoolean(flag)
                                        .ToString());
                                return string.Join(",", flags);
                            }) +
                            "|" + SafeValidationText(() =>
                                field.DataRange.Address) +
                            "|" + SafeValidationText(
                                () => field.CurrentPageName) +
                            // AutoShow (top-N) / AutoSort
                            // (sort-by-values) and field flags
                            // were unhashed (db0407d27):
                            // re-filtering the pivot kept the
                            // hash and Reject deleted it.
                            "|" + SafeValidationText(() =>
                                field.AutoShowCount
                                    .ToString(inv)) +
                            "|" + SafeValidationText(
                                () => field.AutoShowField) +
                            "|" + SafeValidationText(() =>
                                ((int)field.AutoShowRange)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)field.AutoShowType)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(
                                () => field.AutoSortField) +
                            "|" + SafeValidationText(() =>
                                ((int)field.AutoSortOrder)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(field.ShowDetail)
                                .ToString()) +
                            "|" + SafeValidationText(() =>
                                ((int)field.LayoutSubtotalLocation)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(
                                    field.IncludeNewItemsInFilter)
                                .ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(
                                    field.EnableItemSelection)
                                .ToString()) +
                            "|" + hidden);
                        // Calculated items (db0437d27): a
                        // calculated item's formula was
                        // invisible like a calculated field's.
                        // Fields that cannot carry calculated
                        // items throw and record "na" on both
                        // sides; past the cap fail closed.
                        string calcItems = SafeValidationText(() =>
                        {
                            var parts = new List<string>();
                            foreach (Excel.PivotItem
                                calcItem in
                                field.CalculatedItems())
                            {
                                if (++calcItemsSeen > 1000)
                                    throw new
                                        InvalidOperationException(
                                        "too many calculated items");
                                parts.Add(
                                    (calcItem.Name ?? "") + "=" +
                                    (calcItem.Formula ?? "") + "=" +
                                    (calcItem.StandardFormula
                                        ?? ""));
                            }
                            return string.Join(";", parts);
                        });
                        if (calcItems == "na" &&
                            calcItemsSeen > 1000)
                            throw new InvalidOperationException(
                                "too many calculated items to hash");
                        lines.Add("pivotcalcitem|" +
                            (pivot.Name ?? "") + "|" +
                            SafeValidationText(() => field.Name) +
                            "|" + calcItems);
                    }
                }
                // Slicers/timelines anchored on this sheet
                // (db0407d27): they live in workbook
                // SlicerCaches, so adding/restyling/re-selecting
                // one kept the hash and Reject deleted the sheet
                // and slicer unguarded. Only slicers whose name
                // is a shape on this sheet are hashed (others
                // cannot be hurt by deleting this sheet).
                if (wb != null)
                {
                    var shapeNames = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase);
                    foreach (Excel.Shape shape in ws.Shapes)
                        if (!string.IsNullOrEmpty(shape.Name))
                            shapeNames.Add(shape.Name);
                    foreach (Excel.SlicerCache cache in
                        wb.SlicerCaches)
                    {
                        bool anchored = false;
                        foreach (Excel.Slicer slicer in
                            cache.Slicers)
                            if (slicer.Name != null &&
                                shapeNames.Contains(slicer.Name))
                            { anchored = true; break; }
                        if (!anchored) continue;
                        lines.Add("slicercache|" +
                            SafeValidationText(() => cache.Name) +
                            "|" + SafeValidationText(
                                () => cache.SourceName) +
                            "|" + SafeValidationText(() =>
                                FilterCriteriaText(
                                    cache.VisibleSlicerItemsList,
                                    inv)) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(cache.ShowAllItems)
                                .ToString()) +
                            "|" + SafeValidationText(() =>
                                ((int)cache.SortItems)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)cache.CrossFilterType)
                                    .ToString(inv)));
                        foreach (Excel.Slicer slicer in
                            cache.Slicers)
                        {
                            if (slicer.Name == null ||
                                !shapeNames.Contains(slicer.Name))
                                continue;
                            lines.Add("slicer|" +
                                (slicer.Name ?? "") + "|" +
                                SafeValidationText(
                                    () => slicer.Caption) +
                                "|" + SafeValidationText(
                                    () => Convert.ToString(slicer.Style, inv)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        slicer.DisplayHeader)
                                        .ToString()) +
                                "|" + SafeValidationText(() =>
                                    slicer.NumberOfColumns
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    slicer.RowHeight
                                        .ToString("F2", inv)) +
                                "|" + SafeValidationText(() =>
                                    slicer.ColumnWidth
                                        .ToString("F2", inv)) +
                                "|" + SafeValidationText(() =>
                                    slicer.Left
                                        .ToString("F2", inv)) +
                                "|" + SafeValidationText(() =>
                                    slicer.Top
                                        .ToString("F2", inv)) +
                                "|" + SafeValidationText(() =>
                                    slicer.Width
                                        .ToString("F2", inv)) +
                                "|" + SafeValidationText(() =>
                                    slicer.Height
                                        .ToString("F2", inv)));
                        }
                    }
                }
                // Whole sheet, not UsedRange: a sparkline
                // anchored outside the used range was
                // invisible (db0207d27).
                foreach (Excel.SparklineGroup group in
                    ws.Cells.SparklineGroups)
                    lines.Add("sparkline|" +
                        Convert.ToString(group.Type, inv) + "|" +
                        SafeValidationText(
                            () => group.Location.Address) + "|" +
                        SafeValidationText(() => group.SourceData) +
                        "|" + SafeValidationText(() =>
                            Convert.ToDouble(group.LineWeight).ToString("R", inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.Points.Markers.Visible)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.Points.Highpoint.Visible)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.Points.Lowpoint.Visible)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.Points.Firstpoint.Visible)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.Points.Lastpoint.Visible)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.Points.Negative.Visible)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToBoolean(group.DisplayHidden)
                                .ToString()) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.SeriesColor.Color, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Points.Markers.Color.Color, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Points.Highpoint.Color.Color, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Points.Lowpoint.Color.Color, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Points.Negative.Color.Color, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Axes.Horizontal.Axis.Color.Color, inv)) +
                        // Axis bounds/visibility/direction are
                        // user edits too (db0237d27).
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(group.Axes.Horizontal.Axis.Visible)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)group.Axes.Vertical.MinScaleType).ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            ((int)group.Axes.Vertical.MaxScaleType).ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Axes.Vertical.CustomMinScaleValue, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Axes.Vertical.CustomMaxScaleValue, inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(group.Axes.Horizontal.RightToLeftPlotOrder)
                            .ToString()) +
                        "|" + SafeValidationText(
                            () => group.DateRange) +
                        // First/last point colours: their
                        // display flags were hashed, the
                        // colours were not (db0337d27).
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Points.Firstpoint.Color.Color, inv)) +
                        "|" + SafeValidationText(() =>
                            Convert.ToString(group.Points.Lastpoint.Color.Color, inv)));
                foreach (Excel.ChartObject chart in (Excel.ChartObjects)ws.ChartObjects())
                {
                    // Name-only: retyping, retitling or
                    // repointing a series kept the old hash.
                    lines.Add("chart|" + (chart.Name ?? "") + "|" +
                        chart.Left.ToString("0.0", inv) + "|" +
                        chart.Top.ToString("0.0", inv) + "|" +
                        chart.Width.ToString("0.0", inv) + "|" +
                        chart.Height.ToString("0.0", inv) + "|" +
                        Convert.ToBoolean(chart.Visible) + "|" +
                        SafeValidationText(() =>
                            Convert.ToString(chart.Chart.ChartStyle,
                                inv)) + "|" +
                        SafeValidationText(() => Convert.ToBoolean(
                            chart.Chart.HasLegend).ToString()) +
                        "|" + (int)chart.Chart.ChartType + "|" +
                        Convert.ToBoolean(chart.Chart.HasTitle) +
                        "|" + (Convert.ToBoolean(
                                chart.Chart.HasTitle)
                            ? SafeValidationText(
                                () => chart.Chart.ChartTitle.Text)
                            : "") +
                        // Plot direction, data table, legend
                        // placement, blank/hidden-data handling
                        // and area fills are user edits too
                        // (db0207d27).
                        "|" + SafeValidationText(() =>
                            ((int)chart.Chart.PlotBy)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(chart.Chart.HasDataTable)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)chart.Chart.Legend.Position)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(
                                chart.Chart.Legend.IncludeInLayout)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)chart.Chart.DisplayBlanksAs)
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(chart.Chart.HasHiddenContent)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            ((int)chart.Chart.ChartArea.Format
                                .Fill.Type).ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            chart.Chart.ChartArea.Format.Fill
                                .ForeColor.RGB.ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            ((int)chart.Chart.PlotArea.Format
                                .Fill.Type).ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            chart.Chart.PlotArea.Format.Fill
                                .ForeColor.RGB.ToString(inv)) +
                        // 3-D view and data-visibility switches
                        // are user edits too (db0337d27).
                        "|" + SafeValidationText(() =>
                            Convert.ToString(chart.Chart.Rotation, inv)) +
                        "|" + SafeValidationText(() =>
                            chart.Chart.Elevation.ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            chart.Chart.Perspective.ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(chart.Chart.RightAngleAxes)
                            .ToString()) +
                        "|" + SafeValidationText(() =>
                            chart.Chart.HeightPercent
                                .ToString(inv)) +
                        "|" + SafeValidationText(() =>
                            chart.Chart.DepthPercent
                                .ToString(inv)) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(chart.Chart
                                .WallsAndGridlines2D).ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(chart.Chart.PlotVisibleOnly)
                            .ToString()) +
                        "|" + SafeValidationText(() => Convert
                            .ToBoolean(chart.Chart
                                .ShowDataLabelsOverMaximum)
                            .ToString()));
                    // Axes: rescaling/retitling/reformatting an
                    // axis kept the old hash (db0207d27).
                    foreach (Excel.XlAxisGroup axisGroup in new[]
                        { Excel.XlAxisGroup.xlPrimary,
                          Excel.XlAxisGroup.xlSecondary })
                    {
                        Excel.Axes axes;
                        try
                        {
                            axes = (Excel.Axes)chart.Chart.Axes(
                                System.Type.Missing, axisGroup);
                        }
                        catch { continue; }
                        foreach (Excel.Axis axis in axes)
                            lines.Add("axis|" +
                                (chart.Name ?? "") + "|" +
                                SafeValidationText(() =>
                                    ((int)axis.Type).ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.AxisGroup)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    axis.MinimumScale
                                        .ToString("R", inv)) +
                                "|" + SafeValidationText(() =>
                                    axis.MaximumScale
                                        .ToString("R", inv)) +
                                "|" + SafeValidationText(() =>
                                    axis.MajorUnit
                                        .ToString("R", inv)) +
                                "|" + SafeValidationText(() =>
                                    axis.MinorUnit
                                        .ToString("R", inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.ScaleType)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.Crosses)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    axis.CrossesAt
                                        .ToString("R", inv)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(axis.HasTitle)
                                        .ToString()) +
                                "|" + SafeValidationText(() =>
                                    axis.AxisTitle.Text) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        axis.HasMajorGridlines)
                                        .ToString()) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        axis.HasMinorGridlines)
                                        .ToString()) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.TickLabelPosition)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.DisplayUnit)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    axis.TickLabels.NumberFormat) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        axis.ReversePlotOrder)
                                        .ToString()) +
                                // Date-axis base unit / unit
                                // scales and tick-label font
                                // are user edits too
                                // (db0337d27).
                                "|" + SafeValidationText(() =>
                                    ((int)axis.BaseUnit)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.MajorUnitScale)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    ((int)axis.MinorUnitScale)
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToString(
                                        axis.TickLabels.Font.Name)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToString(
                                        axis.TickLabels.Font.Size, inv)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToString(
                                        axis.TickLabels.Font.Bold)));
                    }
                    // Chart groups: gap/overlap/hole/slice
                    // geometry kept the old hash.
                    try
                    {
                        foreach (Excel.ChartGroup group in
                            (Excel.ChartGroups)
                                chart.Chart.ChartGroups(
                                    System.Type.Missing))
                            lines.Add("chartgroup|" +
                                (chart.Name ?? "") + "|" +
                                SafeValidationText(() =>
                                    group.GapWidth.ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    group.Overlap.ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        group.VaryByCategories)
                                        .ToString()) +
                                "|" + SafeValidationText(() =>
                                    group.DoughnutHoleSize
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    group.FirstSliceAngle
                                        .ToString(inv)) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        group.HasDropLines)
                                        .ToString()) +
                                "|" + SafeValidationText(() =>
                                    Convert.ToBoolean(
                                        group.HasUpDownBars)
                                        .ToString()));
                    }
                    catch { lines.Add("chartgroup|na"); }
                    foreach (Excel.Series series in
                        (Excel.SeriesCollection)
                            chart.Chart.SeriesCollection(
                                System.Type.Missing))
                    {
                        lines.Add("series|" +
                            SafeValidationText(() => series.Formula) +
                            // Series appearance/labels/trendlines
                            // are user edits (db0207d27).
                            "|" + SafeValidationText(() =>
                                Convert.ToString(series.Name)) +
                            "|" + SafeValidationText(() =>
                                series.Format.Fill.ForeColor.RGB
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                series.Format.Line.ForeColor.RGB
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                series.Format.Line.Weight
                                    .ToString("R", inv)) +
                            "|" + SafeValidationText(() =>
                                ((int)series.MarkerStyle)
                                    .ToString(inv)) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(series.Smooth)
                                .ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(series.HasDataLabels)
                                .ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(((Excel.DataLabels)series.DataLabels())
                                    .ShowValue).ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(((Excel.DataLabels)series.DataLabels())
                                    .ShowCategoryName).ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(((Excel.DataLabels)series.DataLabels())
                                    .ShowSeriesName).ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(((Excel.DataLabels)series.DataLabels())
                                    .ShowPercentage).ToString()) +
                            "|" + SafeValidationText(() => Convert
                                .ToBoolean(((Excel.DataLabels)series.DataLabels())
                                    .ShowLegendKey).ToString()) +
                            "|" + SafeValidationText(() =>
                                ((int)((Excel.DataLabels)series.DataLabels()).Position)
                                    .ToString(inv)) +
                            // Pie explosion, leader lines,
                            // marker size/colours and
                            // invert-if-negative are user
                            // edits too (db0337d27).
                            "|" + SafeValidationText(() =>
                                series.Explosion.ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToBoolean(
                                    series.HasLeaderLines)
                                    .ToString()) +
                            "|" + SafeValidationText(() =>
                                series.MarkerSize.ToString(inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(series
                                    .MarkerBackgroundColor, inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToString(series
                                    .MarkerForegroundColor, inv)) +
                            "|" + SafeValidationText(() =>
                                Convert.ToBoolean(
                                    series.InvertIfNegative)
                                    .ToString()));
                        try
                        {
                            foreach (Excel.Trendline trend in
                                (Excel.Trendlines)series.Trendlines(
                                    System.Type.Missing))
                                lines.Add("trendline|" +
                                    SafeValidationText(() =>
                                        ((int)trend.Type)
                                            .ToString(inv)) +
                                    "|" + SafeValidationText(() =>
                                        trend.Order.ToString(inv)) +
                                    "|" + SafeValidationText(() =>
                                        trend.Period.ToString(inv)) +
                                    "|" + SafeValidationText(() =>
                                        trend.Forward
                                            .ToString("R", inv)) +
                                    "|" + SafeValidationText(() =>
                                        trend.Backward
                                            .ToString("R", inv)) +
                                    "|" + SafeValidationText(() =>
                                        Convert.ToBoolean(trend
                                            .DisplayEquation)
                                            .ToString()) +
                                    "|" + SafeValidationText(() =>
                                        Convert.ToBoolean(trend
                                            .DisplayRSquared)
                                            .ToString()) +
                                    "|" + SafeValidationText(
                                        () => trend.Name));
                        }
                        catch { lines.Add("trendline|na"); }
                    }
                }
                return JournalSnapshot.ContentHashOf(lines);
            }
            catch { return null; }
        }

        // Bulk style particles for one range (whole used range
        // or a <=~500-cell block): range properties read null
        // when mixed, so a single-cell edit flips uniform to
        // mixed in its block (db0207d27).
        private static string StyleBulkParticles(
            Excel.Range used,
            System.Globalization.CultureInfo inv,
            int rows, int cols)
        {
            return Convert.ToString(used.NumberFormat) + "|" +
                Convert.ToString(used.Font.Name) + "|" +
                Convert.ToString(used.Font.Bold) + "|" +
                Convert.ToString(used.Font.Color, inv) + "|" +
                Convert.ToString(used.Interior.Color, inv) + "|" +
                Convert.ToString(
                    used.HorizontalAlignment, inv) + "|" +
                Convert.ToString(used.WrapText) + "|" +
                Convert.ToString(used.MergeCells) + "|" +
                Convert.ToString(
                    used.Borders.LineStyle, inv) + "|" +
                Convert.ToString(used.Font.Size, inv) + "|" +
                Convert.ToString(used.Font.Italic) + "|" +
                Convert.ToString(used.Font.Underline, inv) + "|" +
                Convert.ToString(used.Font.Strikethrough) + "|" +
                Convert.ToString(used.Font.Superscript) + "|" +
                Convert.ToString(used.Font.Subscript) + "|" +
                Convert.ToString(used.Font.Shadow) + "|" +
                Convert.ToString(used.Font.OutlineFont) + "|" +
                SafeValidationText(() =>
                    ((int)used.Interior.Pattern).ToString(inv)) +
                "|" + Convert.ToString(
                    used.Interior.PatternColor, inv) + "|" +
                Convert.ToString(
                    used.VerticalAlignment, inv) + "|" +
                Convert.ToString(used.Orientation, inv) + "|" +
                Convert.ToString(used.IndentLevel, inv) + "|" +
                Convert.ToString(used.ShrinkToFit) + "|" +
                Convert.ToString(used.Locked) + "|" +
                Convert.ToString(used.FormulaHidden) + "|" +
                Convert.ToString(used.Borders.Weight, inv) + "|" +
                Convert.ToString(used.Borders.Color, inv) + "|" +
                SafeValidationText(() =>
                    Convert.ToBoolean(((dynamic)used).QuotePrefix)
                        .ToString()) +
                "|" + SafeValidationText(() =>
                    Convert.ToString(used.Font.ThemeColor, inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToDouble(used.Font.TintAndShade).ToString("R", inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToString(
                        used.Interior.ThemeColor, inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToDouble(used.Interior.TintAndShade).ToString("R", inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToString(
                        used.Interior.PatternThemeColor, inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToDouble(used.Interior.PatternTintAndShade).ToString("R", inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToString(used.Borders.ThemeColor, inv)) +
                "|" + SafeValidationText(() =>
                    Convert.ToDouble(used.Borders.TintAndShade).ToString("R", inv)) +
                "|" + SafeValidationText(() =>
                {
                    var bulkStyle = used.Style as Excel.Style;
                    return bulkStyle == null ? "" : bulkStyle.Name;
                }) +
                "|" + Convert.ToString(used.ReadingOrder, inv) +
                "|" + Convert.ToString(used.AddIndent) +
                // Per-edge borders (db0307d27): the aggregate
                // Borders particles above read null for a
                // single cell whose edges differ, so swapping
                // its top/bottom border in a >5000-cell sheet
                // kept the hash. Each edge exact, diagonals
                // included; a mixed edge reads empty and the
                // block subdivides.
                "|" + BulkBorderParticles(used, inv) +
                // Merge topology (db0307d27): MergeCells=true
                // alone cannot tell one merge from two inside
                // a uniform block, so a multi-cell merged
                // block reads "na" and subdivides to single
                // cells, each carrying its exact MergeArea.
                "|" + BulkMergeParticle(used, rows, cols) +
                // Rich-text runs, single-cell block (db0337d27).
                (rows == 1 && cols == 1
                    ? "|" + RichTextParticle(used, inv) : "");
        }

        private static string BulkBorderParticles(
            Excel.Range used,
            System.Globalization.CultureInfo inv)
        {
            string sig = "";
            foreach (Excel.XlBordersIndex edge in new[]
                { Excel.XlBordersIndex.xlEdgeLeft,
                  Excel.XlBordersIndex.xlEdgeTop,
                  Excel.XlBordersIndex.xlEdgeRight,
                  Excel.XlBordersIndex.xlEdgeBottom,
                  Excel.XlBordersIndex.xlDiagonalDown,
                  Excel.XlBordersIndex.xlDiagonalUp })
            {
                var border = used.Borders[edge];
                sig += Convert.ToString(border.LineStyle, inv) +
                    "," + Convert.ToString(border.Weight, inv) +
                    "," + Convert.ToString(border.Color, inv) +
                    "," + SafeValidationText(() =>
                        Convert.ToString(border.ThemeColor,
                            inv)) +
                    "," + SafeValidationText(() =>
                        Convert.ToDouble(border.TintAndShade).ToString("R", inv)) +
                    ";";
            }
            return sig;
        }

        private static string BulkMergeParticle(
            Excel.Range used, int rows, int cols)
        {
            object merged = used.MergeCells;
            if (merged == null) return "";
            if (!Convert.ToBoolean(merged)) return "nomerge";
            if (rows > 1 || cols > 1) return "na";
            return used.MergeArea.Address;
        }

        // One header/footer picture's particles (db0337d27).
        private static string HeaderPictureParticles(
            Excel.Graphic picture,
            System.Globalization.CultureInfo inv)
        {
            return SafeValidationText(() => picture.Filename) +
                "," + SafeValidationText(() =>
                    picture.Width.ToString("0.0", inv)) +
                "," + SafeValidationText(() =>
                    picture.Height.ToString("0.0", inv)) +
                "," + SafeValidationText(() =>
                    picture.Brightness.ToString("R", inv)) +
                "," + SafeValidationText(() =>
                    picture.Contrast.ToString("R", inv)) +
                "," + SafeValidationText(() =>
                    ((int)picture.ColorType).ToString(inv)) +
                "," + SafeValidationText(() =>
                    picture.CropLeft.ToString("0.0", inv)) +
                "," + SafeValidationText(() =>
                    picture.CropRight.ToString("0.0", inv)) +
                "," + SafeValidationText(() =>
                    picture.CropTop.ToString("0.0", inv)) +
                "," + SafeValidationText(() =>
                    picture.CropBottom.ToString("0.0", inv)) +
                "," + SafeValidationText(() => Convert.ToBoolean(
                    picture.LockAspectRatio).ToString());
        }

        // Rich-text character runs (db0337d27): a cell whose
        // characters differ in font reads mixed (empty) for
        // every font particle, so moving bold/colour/size from
        // one word to another kept the hash and Reject deleted
        // the user's rich formatting. When the cell font is
        // mixed, fingerprint run-length-encoded per-character
        // font particles; uniform cells cost one marker. A
        // mixed cell too long to fingerprint throws into the
        // outer catch (null hash) instead of guessing.
        private static string RichTextParticle(
            Excel.Range cell,
            System.Globalization.CultureInfo inv)
        {
            var font = cell.Font;
            bool mixed =
                string.IsNullOrEmpty(
                    Convert.ToString(font.Name)) ||
                font.Size == null || font.Bold == null ||
                font.Italic == null || font.Color == null ||
                font.Underline == null ||
                font.Strikethrough == null ||
                font.Superscript == null ||
                font.Subscript == null || font.Shadow == null ||
                font.OutlineFont == null;
            if (!mixed) return "rich:uniform";
            string text = cell.Value2 as string;
            if (text == null) return "rich:nontext";
            if (text.Length == 0) return "rich:empty";
            if (text.Length > 5000)
                throw new InvalidOperationException(
                    "rich text cell too long to hash");
            var sb = new StringBuilder("rich:");
            string lastSig = null;
            int run = 0;
            for (int i = 1; i <= text.Length; i++)
            {
                var chFont = cell.Characters[i, 1].Font;
                string sig =
                    Convert.ToString(chFont.Name) + "," +
                    Convert.ToString(chFont.Size, inv) + "," +
                    Convert.ToString(chFont.Bold) + "," +
                    Convert.ToString(chFont.Italic) + "," +
                    Convert.ToString(chFont.Color, inv) + "," +
                    Convert.ToString(chFont.Underline, inv) +
                    "," + Convert.ToString(
                        chFont.Strikethrough) + "," +
                    Convert.ToString(chFont.Superscript) + "," +
                    Convert.ToString(chFont.Subscript) + "," +
                    SafeValidationText(() => Convert.ToString(
                        chFont.ThemeColor, inv)) + "," +
                    SafeValidationText(() => Convert.ToDouble(chFont.TintAndShade).ToString("R", inv));
                if (sig == lastSig) { run++; continue; }
                if (lastSig != null)
                    sb.Append(run.ToString(inv)).Append('x')
                      .Append(lastSig).Append(';');
                lastSig = sig;
                run = 1;
            }
            sb.Append(run.ToString(inv)).Append('x')
              .Append(lastSig);
            return sb.ToString();
        }

        // One validation cell's full hash line (type, formulas,
        // operator, blank/dropdown, prompt/error particles),
        // shared by the bulk and outside-UsedRange sweeps so
        // they can never disagree (db0207d27).
        private static string ValidationHashLine(
            Excel.Range cell,
            System.Globalization.CultureInfo inv, string prefix)
        {
            var v = cell.Validation;
            return prefix + "|" + cell.Row + "|" + cell.Column +
                "|" + ((int)v.Type).ToString(inv) + "|" +
                SafeValidationText(() => v.Formula1) + "|" +
                SafeValidationText(() => v.Formula2) + "|" +
                SafeValidationText(() =>
                    ((int)v.Operator).ToString(inv)) + "|" +
                SafeValidationText(() =>
                    Convert.ToBoolean(v.IgnoreBlank).ToString()) +
                "|" + SafeValidationText(() =>
                    Convert.ToBoolean(v.InCellDropdown)
                        .ToString()) +
                "|" + SafeValidationText(() =>
                    Convert.ToBoolean(v.ShowInput).ToString()) +
                "|" + SafeValidationText(() => v.InputTitle) +
                "|" + SafeValidationText(() => v.InputMessage) +
                "|" + SafeValidationText(() =>
                    Convert.ToBoolean(v.ShowError).ToString()) +
                "|" + SafeValidationText(() => v.ErrorTitle) +
                "|" + SafeValidationText(() => v.ErrorMessage) +
                "|" + SafeValidationText(() =>
                    ((int)v.AlertStyle).ToString(inv)) +
                "|" + SafeValidationText(() =>
                    ((int)v.IMEMode).ToString(inv));
        }

        // Adaptive style blocks (db0237d27): range particles
        // read null when mixed, so a mixed block subdivides
        // (longer side first) until uniform or single-cell.
        // An edit inside an already-mixed block therefore
        // flips the line set; fixed blocks could not see it.
        // Budget overflow throws into the outer catch (null
        // hash, evidence-only) rather than guessing.
        private static bool StyleBlockIsMixed(string particles)
        {
            return particles.StartsWith("|") ||
                particles.EndsWith("|") ||
                particles.Contains("||") ||
                particles.StartsWith("na|") ||
                particles.EndsWith("|na") ||
                particles.Contains("|na|");
        }

        private static void AddStyleBlockLines(
            List<string> lines, Excel.Worksheet ws, int row,
            int col, int rows, int cols,
            System.Globalization.CultureInfo inv,
            ref int budget)
        {
            if (--budget < 0)
                throw new InvalidOperationException(
                    "style budget exceeded hashing sheet");
            var block = ws.Range[ws.Cells[row, col],
                ws.Cells[row + rows - 1, col + cols - 1]];
            string particles = StyleBulkParticles(block, inv,
                rows, cols);
            if ((rows > 1 || cols > 1) &&
                StyleBlockIsMixed(particles))
            {
                if (cols >= rows && cols > 1)
                {
                    int half = cols / 2;
                    AddStyleBlockLines(lines, ws, row, col,
                        rows, half, inv, ref budget);
                    AddStyleBlockLines(lines, ws, row,
                        col + half, rows, cols - half, inv,
                        ref budget);
                }
                else
                {
                    int half = rows / 2;
                    AddStyleBlockLines(lines, ws, row, col,
                        half, cols, inv, ref budget);
                    AddStyleBlockLines(lines, ws, row + half,
                        col, rows - half, cols, inv, ref budget);
                }
                return;
            }
            lines.Add("styleblock|" + row + "|" + col + "|" +
                rows + "|" + cols + "|" + particles);
        }

        // Adaptive row/column dimension blocks (db0237d27):
        // RowHeight/ColumnWidth and Hidden read null when
        // mixed inside the block, so mixed blocks subdivide
        // to single rows/columns; uniform spans collapse.
        private static void AddDimBlockLines(
            List<string> lines, Excel.Worksheet ws, bool isRow,
            int start, int count,
            System.Globalization.CultureInfo inv,
            ref int budget)
        {
            if (count <= 0) return;
            if (--budget < 0)
                throw new InvalidOperationException(
                    "dimension budget exceeded hashing sheet");
            var block = isRow
                ? ws.Range[ws.Cells[start, 1],
                    ws.Cells[start + count - 1, 1]]
                : ws.Range[ws.Cells[1, start],
                    ws.Cells[1, start + count - 1]];
            string size = Convert.ToString(
                isRow ? block.RowHeight : block.ColumnWidth,
                inv);
            string hidden = Convert.ToString(block.Hidden);
            // OutlineLevel reads null when grouping is mixed
            // inside the block (db0307d27): the old line read
            // it only after the size/hidden subdivision test
            // and collapsed mixed to "na", so regrouping rows
            // of uniform height/hidden kept the hash and
            // Reject deleted the user's grouping unguarded.
            string outline = Convert.ToString(
                block.OutlineLevel, inv);
            // CustomHeight/CustomWidth read null when mixed
            // inside the block (db0337d27): the old row read
            // Convert.ToBoolean(null) == False, so a block with
            // some custom-height rows at uniform height/hidden/
            // outline read "False" like a uniform block and
            // toggling another row's custom flag at the same
            // height kept the hash; CustomWidth was not hashed
            // at all. Raw read: mixed -> "" -> subdivide. A
            // throwing read records "na" (distinct from both
            // booleans) without subdividing into a budget blow.
            string custom;
            try
            {
                object rawCustom = isRow
                    ? ((dynamic)block).CustomHeight : ((dynamic)block).CustomWidth;
                custom = rawCustom == null
                    ? "" : Convert.ToBoolean(rawCustom).ToString();
            }
            catch { custom = "na"; }
            if (count > 1 &&
                (size.Length == 0 || hidden.Length == 0 ||
                 outline.Length == 0 || custom.Length == 0))
            {
                int half = count / 2;
                AddDimBlockLines(lines, ws, isRow, start, half,
                    inv, ref budget);
                AddDimBlockLines(lines, ws, isRow, start + half,
                    count - half, inv, ref budget);
                return;
            }
            lines.Add((isRow ? "rowblock|" : "colblock|") +
                start + "|" + count + "|" + size + "|" +
                hidden + "|" + outline + "|" + custom);
        }

        // Modern threaded comments (db0307d27): PIA 15 has no
        // CommentsThreaded member, so ws.Comments alone let
        // Reject delete a sheet carrying a threaded comment
        // the user added in current Excel. Enumerate late-bound
        // (dynamic) where the host supports it: parent cell,
        // author, text, date, resolved flag and every reply.
        // A host without the member cannot create threaded
        // comments either; it records an honest unsupported
        // marker. But a threaded comment authored in current
        // Excel and saved leaves a legacy shadow note on the
        // cell ("[Threaded comment] Your version of Excel
        // allows you to read this threaded comment...",
        // author "tc=<thread id>") that an old host enumerates
        // via ws.Comments (db0337d27). The shadow's presence
        // was hashed, yet a reply/resolve/text edit saved
        // from new Excel leaves the shadow byte-identical, so
        // Reject deleted the edited thread unguarded. A shadow
        // on an unsupported host therefore fails closed
        // (throw -> null hash, evidence-only); no shadow keeps
        // the marker, so ordinary old-host sheets are not
        // false-blocked. A thread written by a non-Excel tool
        // with no shadow stays undetectable on such a host.
        // Any other read failure throws into the outer catch:
        // null hash, evidence-only, never guessed.
        private static void AddThreadedCommentLines(
            List<string> lines, Excel.Worksheet ws,
            System.Globalization.CultureInfo inv)
        {
            dynamic threaded;
            try { threaded = ((dynamic)ws).CommentsThreaded; }
            catch (Microsoft.CSharp.RuntimeBinder
                    .RuntimeBinderException)
            { UnsupportedThreaded(lines, ws); return; }
            catch (MissingMemberException)
            { UnsupportedThreaded(lines, ws); return; }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                if (ex.ErrorCode ==
                        unchecked((int)0x80020006) ||
                    ex.ErrorCode ==
                        unchecked((int)0x80020003))
                {
                    UnsupportedThreaded(lines, ws);
                    return;
                }
                throw;
            }
            int count = Convert.ToInt32(threaded.Count, inv);
            for (int i = 1; i <= count; i++)
            {
                dynamic comment = threaded[i];
                string line = "threadedcomment|" +
                    Convert.ToString(
                        (object)((Excel.Range)comment.Parent).Address, inv) +
                    "|" + Convert.ToString(
                        (object)comment.Author.Name, inv) +
                    "|" + Convert.ToString(
                        (object)comment.Text, inv) +
                    "|" + Convert.ToString(
                        (object)comment.Date, inv) +
                    "|" + Convert.ToBoolean(comment.Resolved);
                dynamic replies = comment.Replies;
                int replyCount = Convert.ToInt32(
                    replies.Count, inv);
                for (int r = 1; r <= replyCount; r++)
                {
                    dynamic reply = replies[r];
                    line += "|reply:" + Convert.ToString(
                            (object)reply.Author.Name, inv) +
                        ":" + Convert.ToString(
                            (object)reply.Text, inv) +
                        ":" + Convert.ToString(
                            (object)reply.Date, inv);
                }
                lines.Add(line);
            }
        }

        // Unsupported-host threaded handling (db0337d27): a
        // legacy shadow note proves a threaded comment exists
        // that this host cannot fingerprint, so fail closed;
        // otherwise record the honest unsupported marker.
        private static void UnsupportedThreaded(
            List<string> lines, Excel.Worksheet ws)
        {
            foreach (Excel.Comment comment in ws.Comments)
            {
                string author = comment.Author ?? "";
                string text = comment.Text() ?? "";
                if (author.StartsWith("tc=",
                        StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("[Threaded comment]",
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "threaded comment shadow on unsupported host");
            }
            lines.Add("threadedcomment|unsupported");
        }

        // Freeze/zoom/view particles. COM exposes sheet-view
        // state only for a window's active sheet, so an
        // inactive sheet is briefly activated to read it
        // (db0237d27: the old shared inactive marker let a
        // freeze/zoom edit on a non-active built sheet pass
        // the Reject guard). Events/screen updating are off
        // during the switch and the original sheet, grouped
        // sheets and selection are restored. A hidden sheet
        // cannot be activated: return null so the caller
        // fails closed instead of guessing. Selection/scroll
        // address is deliberately not hashed: transient, and
        // hashing it would false-block Reject after a click.
        private static string ViewHashLine(Excel.Worksheet ws,
            System.Globalization.CultureInfo inv)
        {
            try
            {
                string active = ViewLineForActiveSheet(ws, inv);
                if (active != null) return active;
                if (ws.Visible !=
                        Excel.XlSheetVisibility.xlSheetVisible)
                    return null;
                var wb = ws.Parent as Excel.Workbook;
                var app = ws.Application;
                if (wb == null || app == null) return null;
                object originalSheet = null;
                var groupedNames = new List<string>();
                Excel.Range originalSelection = null;
                try
                {
                    originalSheet = app.ActiveSheet;
                    originalSelection = app.Selection
                        as Excel.Range;
                    foreach (object sheet in
                        app.ActiveWindow.SelectedSheets)
                    {
                        var groupedSheet = sheet
                            as Excel.Worksheet;
                        if (groupedSheet != null)
                            groupedNames.Add(groupedSheet.Name);
                    }
                }
                catch { }
                bool events = app.EnableEvents;
                bool updating = app.ScreenUpdating;
                try
                {
                    app.EnableEvents = false;
                    app.ScreenUpdating = false;
                    ws.Activate();
                    return ViewLineForActiveSheet(ws, inv);
                }
                finally
                {
                    try
                    {
                        var originalWs = originalSheet
                            as Excel.Worksheet;
                        var originalChart = originalSheet
                            as Excel.Chart;
                        if (originalWs != null)
                            originalWs.Activate();
                        else if (originalChart != null)
                            originalChart.Activate();
                        var originalWb = originalWs == null
                            ? null
                            : originalWs.Parent
                                as Excel.Workbook;
                        if (originalWs != null &&
                            originalWb != null &&
                            groupedNames.Count > 1 &&
                            string.Equals(originalWb.FullName,
                                wb.FullName,
                                StringComparison
                                    .OrdinalIgnoreCase))
                            foreach (string name in groupedNames)
                            {
                                if (string.Equals(name,
                                        originalWs.Name,
                                        StringComparison
                                            .OrdinalIgnoreCase))
                                    continue;
                                try
                                {
                                    ((Excel.Worksheet)
                                        wb.Worksheets[name])
                                        .Select(false);
                                }
                                catch { }
                            }
                        if (originalSelection != null)
                            try { originalSelection.Select(); }
                            catch { }
                    }
                    catch { }
                    try { app.ScreenUpdating = updating; }
                    catch { }
                    try { app.EnableEvents = events; }
                    catch { }
                }
            }
            catch { return null; }
        }

        private static string ViewLineForActiveSheet(
            Excel.Worksheet ws,
            System.Globalization.CultureInfo inv)
        {
            var wb = ws.Parent as Excel.Workbook;
            foreach (Excel.Window win in ws.Application.Windows)
            {
                var winWb = win.Parent as Excel.Workbook;
                var active = win.ActiveSheet as Excel.Worksheet;
                if (winWb == null || active == null ||
                    wb == null ||
                    !string.Equals(winWb.FullName, wb.FullName,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(active.Name, ws.Name,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                // Grouped (ctrl-clicked) sheets are transient
                // window selection, not sheet content
                // (db0307d27): hashing them false-blocked
                // Reject after a tab ctrl-click, exactly like
                // the selection address deliberately excluded.
                // ViewHashLine still restores the grouping it
                // disturbs while activating an inactive sheet.
                return "view|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        win.FreezePanes).ToString()) + "|" +
                    SafeValidationText(() =>
                        win.SplitRow.ToString(inv)) + "|" +
                    SafeValidationText(() =>
                        win.SplitColumn.ToString(inv)) + "|" +
                    SafeValidationText(() =>
                        Convert.ToString(win.Zoom, inv)) + "|" +
                    SafeValidationText(() => Convert.ToBoolean(
                        win.DisplayGridlines).ToString()) +
                    "|" + SafeValidationText(() =>
                        Convert.ToBoolean(win.DisplayHeadings)
                            .ToString()) +
                    "|" + SafeValidationText(() =>
                        Convert.ToBoolean(win.DisplayZeros)
                            .ToString()) +
                    "|" + SafeValidationText(() =>
                        win.GridlineColor.ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)win.View).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToBoolean(win.DisplayFormulas)
                            .ToString()) +
                    "|" + SafeValidationText(() =>
                        Convert.ToBoolean(win.Split).ToString());
            }
            return null;
        }

        // True when a defined name refers to this sheet: exact
        // via RefersToRange when it is a plain range, else a
        // token scan of the RefersTo formula (quoted/unquoted
        // and 3-D Sheet1:Sheet3 forms).
        private static bool NameRefersToSheet(Excel.Name name,
            Excel.Worksheet ws, Excel.Workbook wb)
        {
            try
            {
                var range = name.RefersToRange;
                var sheet = range.Worksheet;
                var owner = sheet.Parent as Excel.Workbook;
                if (owner != null &&
                    string.Equals(owner.FullName, wb.FullName,
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(sheet.Name, ws.Name,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
                // RefersToRange reports only the first area of
                // a multi-area name; scan the formula then.
                string multi = Convert.ToString(name.RefersTo)
                    ?? "";
                if (multi.IndexOf(',') < 0) return false;
            }
            catch { }
            string refers;
            try { refers = Convert.ToString(name.RefersTo) ?? ""; }
            catch { return false; }
            string quoted = "'" + ws.Name.Replace("'", "''") + "'!";
            if (refers.IndexOf(quoted,
                    StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            string quoted3d = "'" + ws.Name.Replace("'", "''") + ":";
            string quoted3dEnd = ":" +
                ws.Name.Replace("'", "''") + "'!";
            if (refers.IndexOf(quoted3d,
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                refers.IndexOf(quoted3dEnd,
                    StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            // Unquoted: Sheet! or Sheet: or :Sheet! at a token
            // boundary (not part of a longer sheet name).
            for (int i = 0; i + ws.Name.Length < refers.Length; i++)
            {
                if (string.Compare(refers, i, ws.Name, 0,
                        ws.Name.Length,
                        StringComparison.OrdinalIgnoreCase) != 0)
                    continue;
                char after = refers[i + ws.Name.Length];
                if (after != '!' && after != ':')
                    continue;
                if (i > 0)
                {
                    char before = refers[i - 1];
                    if (char.IsLetterOrDigit(before) ||
                        before == '_' || before == '.')
                        continue;
                }
                return true;
            }
            return false;
        }

        /// <summary>One CF rule's hash line, every particle: the
        /// old line carried type/formulas/fill/font-colour/bold
        /// only, so a text/date-operator rule, a bordered or
        /// patterned fill, a number format or a shadowed font
        /// kept the old hash and Reject deleted the user's rule
        /// unguarded; colour-scale/data-bar/icon/top10/unique/
        /// above-average rules nulled the whole sheet hash
        /// instead of being fingerprinted. Signatures are the
        /// same exact ones identity uses, so hash and identity
        /// can never disagree about a particle. An unknown rule
        /// kind throws into the outer catch (null hash).</summary>
        private static string CfRuleHashLine(object rule,
            System.Globalization.CultureInfo inv)
        {
            var fc = rule as Excel.FormatCondition;
            if (fc != null)
                return "cf|" + (int)fc.Type + "|" +
                    fc.AppliesTo.Address + "|" + fc.Priority +
                    "|" + Convert.ToBoolean(fc.StopIfTrue) +
                    "|" + SafeValidationText(() =>
                        ((int)fc.Operator).ToString(inv)) +
                    "|" + SafeValidationText(() => fc.Formula1) +
                    "|" + SafeValidationText(() => fc.Formula2) +
                    "|" + SafeValidationText(() => fc.Text) +
                    "|" + SafeValidationText(() =>
                        ((int)fc.TextOperator).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)fc.DateOperator).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)fc.ScopeType).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToString(fc.PTCondition)) +
                    // Fill colour itself (db0407d27):
                    // CfFormatOf signs pattern/theme/tint only
                    // and identity checks colour separately, so
                    // recolouring a solid fill red->blue kept
                    // the hash and Reject deleted the rule.
                    "|" + SafeValidationText(() =>
                        Convert.ToString(fc.Interior.Color, inv)) +
                    "|" + OfficeCapabilityExcel.CfFormatOf(fc.Font,
                        fc.Borders, fc.Interior, fc.NumberFormat) +
                    "|" + OfficeCapabilityExcel
                        .CfBorderSignatureOf(fc.Borders) +
                    "|" + OfficeCapabilityExcel
                        .CfPatternSignatureOf(fc.Interior) +
                    // Palette indexes (db0437d27): RGB alone
                    // cannot see a ColorIndex re-spelling.
                    "|" + OfficeCapabilityExcel.CfColorIndexHash(
                        fc.Font, fc.Borders, fc.Interior);
            var cs = rule as Excel.ColorScale;
            if (cs != null)
            {
                var colors = new List<int>(); var types =
                    new List<int>(); var values = new List<double>();
                var themes = new List<int>(); var tints =
                    new List<double>();
                foreach (Excel.ColorScaleCriterion c in
                    cs.ColorScaleCriteria)
                {
                    colors.Add(Convert.ToInt32(
                        c.FormatColor.Color, inv));
                    types.Add((int)c.Type);
                    values.Add(OfficeCapabilityExcel
                        .CfCriterionValue(c.Value));
                    int theme = OfficeCapabilityExcel
                        .CfThemeOf(c.FormatColor);
                    themes.Add(theme);
                    tints.Add(OfficeCapabilityExcel
                        .CfTintOf(c.FormatColor, theme));
                }
                return "cfscale|" + cs.AppliesTo.Address + "|" +
                    cs.Priority + "|" +
                    SafeValidationText(() => cs.Formula) + "|" +
                    SafeValidationText(() =>
                        ((int)cs.ScopeType).ToString(inv)) + "|" +
                    SafeValidationText(() =>
                        Convert.ToString(cs.PTCondition)) + "|" +
                    ExcelCapabilityPlan.CfColorScaleSignature(
                        colors.ToArray(), types.ToArray(),
                        values.ToArray(), cs.StopIfTrue,
                        themes.ToArray(), tints.ToArray());
            }
            var db = rule as Excel.Databar;
            if (db != null)
                return "cfbar|" + db.AppliesTo.Address + "|" +
                    db.Priority + "|" +
                    SafeValidationText(() => db.Formula) + "|" +
                    SafeValidationText(() =>
                        ((int)db.ScopeType).ToString(inv)) + "|" +
                    SafeValidationText(() =>
                        Convert.ToString(db.PTCondition)) + "|" +
                    SafeValidationText(() =>
                        Convert.ToString(db.ShowValue)) + "|" +
                    ExcelCapabilityPlan.CfDataBarSignature(
                        Convert.ToInt32(
                            ((Excel.FormatColor)db.BarColor).Color,
                            inv),
                        (int)db.MinPoint.Type,
                        OfficeCapabilityExcel.CfCriterionValue(
                            db.MinPoint.Value),
                        (int)db.MaxPoint.Type,
                        OfficeCapabilityExcel.CfCriterionValue(
                            db.MaxPoint.Value),
                        Convert.ToBoolean(((dynamic)db).ShowBarOnly), db.StopIfTrue,
                        OfficeCapabilityExcel.DataBarParticles(db),
                        OfficeCapabilityExcel
                            .DataBarColorParticles(db));
            var ic = rule as Excel.IconSetCondition;
            if (ic != null)
            {
                var types = new List<int>(); var ops =
                    new List<int>(); var values = new List<double>();
                var icons = new List<int>();
                int thresholds = Math.Max(0,
                    ic.IconCriteria.Count - 1);
                for (int i = 1; i <= ic.IconCriteria.Count; i++)
                {
                    var c = ic.IconCriteria[i];
                    icons.Add((int)c.Icon);
                    if (i > thresholds) break;
                    types.Add((int)c.Type);
                    ops.Add((int)c.Operator);
                    values.Add(OfficeCapabilityExcel
                        .CfCriterionValue(c.Value));
                }
                return "cficons|" + ic.AppliesTo.Address + "|" +
                    ic.Priority + "|" +
                    // Criteria/icon counts explicit
                    // (db0437d27): a custom set that lost a
                    // band must split even if enumeration
                    // spellings shorten the arrays.
                    SafeValidationText(() =>
                        ic.IconCriteria.Count.ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((Excel.IconSet)ic.IconSet).Count.ToString(inv)) + "|" +
                    SafeValidationText(() => ic.Formula) + "|" +
                    SafeValidationText(() =>
                        ((int)ic.ScopeType).ToString(inv)) + "|" +
                    SafeValidationText(() =>
                        Convert.ToString(ic.PTCondition)) + "|" +
                    ExcelCapabilityPlan.CfIconSetSignature(
                        (int)((Excel.IconSet)ic.IconSet).ID, ic.ReverseOrder,
                        ic.ShowIconOnly, types.ToArray(),
                        ops.ToArray(), values.ToArray(),
                        ic.StopIfTrue, icons.ToArray(),
                        ic.PercentileValues);
            }
            var top = rule as Excel.Top10;
            if (top != null)
                return "cftop|" + top.AppliesTo.Address + "|" +
                    top.Priority + "|" +
                    Convert.ToBoolean(top.StopIfTrue) + "|" +
                    top.Rank + "|" +
                    Convert.ToBoolean(top.Percent) + "|" +
                    (int)top.TopBottom + "|" +
                    SafeValidationText(() =>
                        ((int)top.CalcFor).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)top.ScopeType).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToString(top.PTCondition)) +
                    "|" + CfFillHash(top.Font, top.Borders,
                        top.Interior, top.NumberFormat);
            var unique = rule as Excel.UniqueValues;
            if (unique != null)
                return "cfdupe|" + unique.AppliesTo.Address + "|" +
                    unique.Priority + "|" +
                    Convert.ToBoolean(unique.StopIfTrue) + "|" +
                    (int)unique.DupeUnique + "|" +
                    SafeValidationText(() =>
                        ((int)unique.ScopeType).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToString(unique.PTCondition)) +
                    "|" + CfFillHash(unique.Font, unique.Borders,
                        unique.Interior, unique.NumberFormat);
            var above = rule as Excel.AboveAverage;
            if (above != null)
                return "cfabove|" + above.AppliesTo.Address + "|" +
                    above.Priority + "|" +
                    Convert.ToBoolean(above.StopIfTrue) + "|" +
                    (int)above.AboveBelow + "|" +
                    above.NumStdDev + "|" +
                    SafeValidationText(() =>
                        ((int)above.CalcFor).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        ((int)above.ScopeType).ToString(inv)) +
                    "|" + SafeValidationText(() =>
                        Convert.ToString(above.PTCondition)) +
                    "|" + CfFillHash(above.Font, above.Borders,
                        above.Interior, above.NumberFormat);
            throw new InvalidOperationException(
                "unknown conditional format kind");
        }

        private static string CfFillHash(Excel.Font font,
            Excel.Borders borders, Excel.Interior interior,
            object numberFormat)
        {
            // Fill colour first (db0407d27, see CfRuleHashLine).
            return SafeValidationText(() => Convert.ToString(
                    interior.Color,
                    System.Globalization.CultureInfo
                        .InvariantCulture)) + "|" +
                OfficeCapabilityExcel.CfFormatOf(font, borders,
                    interior, numberFormat) + "|" +
                OfficeCapabilityExcel.CfBorderSignatureOf(borders) +
                "|" + OfficeCapabilityExcel
                    .CfPatternSignatureOf(interior) +
                "|" + OfficeCapabilityExcel.CfColorIndexHash(
                    font, borders, interior);
        }

        // Some validation/CF properties throw for rule types they
        // do not apply to (e.g. Operator on a list validation):
        // record a stable marker instead of nulling the whole
        // hash; type+formulas+applies-to are still fingerprinted.
        // Grid value type tag for SheetContentHash: constants keep
        // their COM type in Range.Formula (string/double/bool,
        // error as integer code), formulas arrive as "=..." text.
        private static string CellValueTag(object value)
        {
            if (value is string) return "s:";
            if (value is double) return "d:";
            if (value is bool) return "b:";
            return "o" + value.GetType().Name + ":";
        }

        // Filter criteria / custom sort order can be a multi-value
        // array; Convert.ToString(array) is the type name, so every
        // multi-value filter collided with every other.
        private static string FilterCriteriaText(object value,
            System.Globalization.CultureInfo inv)
        {
            if (value == null) return "";
            var array = value as Array;
            if (array == null) return Convert.ToString(value, inv);
            var parts = new List<string>();
            foreach (object item in array)
                parts.Add(Convert.ToString(item, inv));
            return "[" + string.Join(",", parts) + "]";
        }

        private static string SafeValidationText(Func<string> read)
        {
            try { return read() ?? ""; }
            catch { return "na"; }
        }

        /// <summary>Stamp created-sheet content hashes after apply
        /// (see JournalSnapshot.SheetContentHashes). Any sheet that
        /// cannot be hashed marks the snapshot truncated:
        /// evidence-only beats deleting unverified user content.</summary>
        public static void StampSheetContentHashes(
            Excel.Application app, JournalSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Truncated ||
                snapshot.Kind != JournalRevertKind.ExcelNewSheets)
                return;
            try
            {
                var wb = app.ActiveWorkbook;
                if (wb == null || snapshot.Sheets == null)
                { snapshot.Truncated = true; return; }
                var hashes = new List<string>();
                foreach (string name in snapshot.Sheets)
                {
                    Excel.Worksheet found = null;
                    foreach (Excel.Worksheet ws in wb.Worksheets)
                        if (string.Equals(ws.Name, name,
                                StringComparison.OrdinalIgnoreCase))
                            found = ws;
                    string hash = found == null
                        ? null : SheetContentHash(found);
                    if (hash == null)
                    { snapshot.Truncated = true; return; }
                    hashes.Add(hash);
                }
                snapshot.SheetContentHashes = hashes;
            }
            catch { snapshot.Truncated = true; }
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
            if (entry == null || !entry.CanRevert("Excel") ||
                snapshot == null || snapshot.Truncated ||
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
                    int shapeMatches = 0;
                    foreach (Excel.Shape candidate in shapeSheet.Shapes)
                        if (candidate.ID == snapshot.ShapeId)
                        { shape = candidate; shapeMatches++; }
                    if (shapeMatches > 1)
                    {
                        error = "More than one shape on sheet \"" +
                            snapshot.Sheet +
                            "\" shares this shape id; not reverting.";
                        return false;
                    }
                    bool textlessFormat =
                        snapshot.CapabilityId == "shape.format" &&
                        string.IsNullOrEmpty(snapshot.BeforeText) &&
                        string.IsNullOrEmpty(snapshot.AfterText);
                    if (shape == null ||
                        (!textlessFormat &&
                         (shape.TextFrame2 == null ||
                          shape.TextFrame2.TextRange == null)))
                    {
                        error = "Shape \"" + snapshot.ShapeName +
                            "\" no longer exists on sheet \"" +
                            snapshot.Sheet + "\".";
                        return false;
                    }
                    string live = shape.TextFrame2 == null ||
                        shape.TextFrame2.TextRange == null
                        ? "" : shape.TextFrame2.TextRange.Text ?? "";
                    if (!string.Equals(live, snapshot.AfterText ?? "",
                            StringComparison.Ordinal))
                    {
                        error = "The shape text has changed since OMNIX applied it; not reverting.";
                        return false;
                    }
                    if (!PowerPointFidelity.TextFormatGuardAllows(
                            CaptureExcelShapeFormat(shape),
                            snapshot.ShapeBefore, snapshot.ShapeAfter,
                            snapshot.ChangedFields))
                    {
                        error = "The shape text format has changed since OMNIX applied it; not reverting.";
                        return false;
                    }
                    if (!textlessFormat)
                        shape.TextFrame2.TextRange.Text =
                            snapshot.BeforeText ?? "";
                    if (!RestoreExcelShapeFormat(shape, snapshot))
                    {
                        error = "Journal revert read-back verification failed for the shape text format; inspect the shape before retrying.";
                        return false;
                    }
                    if (!textlessFormat && !string.Equals(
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
                // Atomicity: capture the live range first; a mid-loop
                // failure (protected/merged/array cell) must roll the
                // already-restored cells back to their live values,
                // not leave a half-reverted range reported as failed.
                List<JournalCellSnapshot> rollbackCells = null;
                try
                {
                    var liveCapture = Capture(ws.Range[snapshot.Address],
                        snapshot.Sheet);
                    if (!liveCapture.Truncated)
                        rollbackCells = liveCapture.Cells;
                }
                catch { rollbackCells = null; }
                try
                {
                    foreach (var item in snapshot.Cells ?? new List<JournalCellSnapshot>())
                        RestoreCell((Excel.Range)ws.Cells[item.Row, item.Col], item);
                }
                catch (Exception restoreFailure)
                {
                    int rolled = 0;
                    if (rollbackCells != null)
                        foreach (var item in rollbackCells)
                        {
                            try
                            {
                                RestoreCell((Excel.Range)ws.Cells[item.Row, item.Col], item);
                                rolled++;
                            }
                            catch { }
                        }
                    error = "Journal revert failed mid-restore (" +
                        restoreFailure.Message + "); " +
                        (rollbackCells == null
                            ? "live state could not be captured, range may be partly restored; inspect before retrying."
                            : rolled + " cell(s) rolled back to the pre-revert state.");
                    return false;
                }
                try { ws.Activate(); ws.Range[snapshot.Address].Select(); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryRollbackCreatedSheets(
            Excel.Application app,
            System.Collections.Generic.IList<string> sheets,
            out System.Collections.Generic.List<string> deleted,
            out string error)
        {
            deleted = new System.Collections.Generic.List<string>();
            error = null;
            if (sheets == null || sheets.Count == 0) return true;
            try
            {
                var wb = app.ActiveWorkbook;
                if (wb == null)
                { error = "No workbook is active."; return false; }
                var snapshot = new JournalSnapshot
                {
                    Kind = JournalRevertKind.ExcelNewSheets,
                    Sheets = new System.Collections.Generic.List<string>(sheets),
                    SheetMarkers = JournalSnapshot.SheetMarkersFor(
                        new System.Collections.Generic.List<string>(sheets))
                };
                // Content hashes stamped NOW: the sheets hold only
                // what this build wrote moments ago (the executor
                // passes only sheets it created in this run), so
                // the hash guard verifies delete-time integrity,
                // not later user edits. A sheet that cannot be
                // hashed stays undeleted and is reported.
                StampSheetContentHashes(app, snapshot);
                if (snapshot.Truncated)
                {
                    error = "Created sheets could not be verified " +
                        "for rollback; they were left in place.";
                    return false;
                }
                return DeleteSheets(app, wb, snapshot, out error,
                    true, deleted);
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private static bool DeleteSheets(Excel.Application app, Excel.Workbook wb,
            JournalSnapshot snapshot, out string error,
            bool rollbackMode = false,
            System.Collections.Generic.List<string> deleted = null)
        {
            error = null;
            var names = snapshot.Sheets ?? new List<string>();
            // Identity markers: a sheet recreated under a created
            // name (rename the original, make your own) carries
            // no marker — deleting it would destroy the user's
            // sheet. Unconditional (Reversible already requires
            // parallel markers; defense in depth).
            if (snapshot.SheetMarkers == null ||
                snapshot.SheetMarkers.Count != names.Count)
            {
                error = "Created-sheet identity markers are missing; " +
                        "not deleting by name alone.";
                return false;
            }
            if (snapshot.SheetContentHashes == null ||
                snapshot.SheetContentHashes.Count != names.Count)
            {
                error = "Created-sheet content hashes are missing; " +
                        "not deleting unverified content.";
                return false;
            }
            var targets = new List<Excel.Worksheet>();
            var targetNames = new List<string>();
            var renamed = new List<string>();
            var seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (name == null || !seen.Add(name)) continue;
                Excel.Worksheet found = null;
                foreach (Excel.Worksheet sheet in wb.Worksheets)
                    if (string.Equals(sheet.Name, name,
                            StringComparison.OrdinalIgnoreCase))
                        found = sheet;
                if (found == null)
                {
                    // Missing name: already deleted (marker gone
                    // or #REF! — a partial-failure retry must be
                    // able to finish the rest) versus renamed
                    // away (marker still refers to the live
                    // sheet under its new name).
                    string refers = null;
                    try
                    {
                        foreach (Excel.Name existing in wb.Names)
                            if (string.Equals(existing.Name,
                                    snapshot.SheetMarkers[i],
                                    StringComparison.OrdinalIgnoreCase))
                                refers = Convert.ToString(
                                    existing.RefersTo) ?? "";
                    }
                    catch { }
                    if (refers != null && refers.IndexOf("#REF",
                            StringComparison.OrdinalIgnoreCase) < 0)
                        renamed.Add(name);
                    else
                        CleanupSheetMarker(wb, name);
                    continue;
                }
                if (!SheetMarkerMatches(wb, name,
                        snapshot.SheetMarkers[i]))
                {
                    if (rollbackMode)
                    { renamed.Add(name); continue; }
                    error = "Sheet \"" + name + "\" is not the " +
                            "sheet OMNIX created (identity marker " +
                            "missing); not deleting it.";
                    return false;
                }
                // Content guard: the marker proves identity, not
                // that the sheet still holds only what OMNIX
                // created. All-or-nothing before any Delete().
                if (!string.Equals(SheetContentHash(found),
                        snapshot.SheetContentHashes[i],
                        StringComparison.Ordinal))
                {
                    if (rollbackMode)
                    { renamed.Add(name); continue; }
                    error = "Sheet \"" + name + "\" has been " +
                            "edited since OMNIX created it; not " +
                            "deleting it.";
                    return false;
                }
                targets.Add(found);
                targetNames.Add(name);
            }
            if (targets.Count == 0)
            {
                error = renamed.Count > 0
                    ? (rollbackMode
                        ? "Rollback left sheet(s) " +
                          string.Join(", ", renamed) +
                          " in place (renamed or identity " +
                          "unverified)."
                        : "Created sheet(s) " +
                          string.Join(", ", renamed) +
                          " were renamed; rename them back to revert.")
                    : "The created sheet(s) no longer exist.";
                return false;
            }
            if (wb.Sheets.Count - targets.Count < 1)
            {
                error = "Excel requires at least one sheet; delete manually after adding another sheet.";
                return false;
            }
            // Visible-sheet guard: deleting every visible sheet
            // (only hidden sheets remain) threw mid-loop after
            // some sheets were already gone (db0137d27).
            int visibleRemaining = 0;
            foreach (Excel.Worksheet sheet in wb.Worksheets)
                if (sheet.Visible ==
                        Excel.XlSheetVisibility.xlSheetVisible &&
                    !targets.Contains(sheet))
                    visibleRemaining++;
            if (visibleRemaining < 1)
            {
                error = "Deleting these sheets would leave no " +
                        "visible sheet; make another sheet " +
                        "visible first, then retry.";
                return false;
            }
            bool structureProtected = false;
            try { structureProtected = wb.ProtectStructure; }
            catch { }
            if (structureProtected)
            {
                error = "The workbook structure is protected; " +
                        "unprotect it, then retry deleting the " +
                        "created sheet(s).";
                return false;
            }
            var remaining = new List<string>();
            bool alerts = app.DisplayAlerts;
            try
            {
                app.DisplayAlerts = false;
                for (int i = 0; i < targets.Count; i++)
                {
                    try
                    {
                        // Every target's content hash was verified
                        // above, before any delete runs.
                        var sheet = targets[i];
                        sheet.Delete();
                        if (deleted != null)
                            deleted.Add(targetNames[i]);
                        CleanupSheetMarker(wb, targetNames[i]);
                    }
                    catch { remaining.Add(targetNames[i]); }
                }
            }
            finally { try { app.DisplayAlerts = alerts; } catch { } }
            if (remaining.Count > 0 || renamed.Count > 0)
            {
                var parts = new List<string>();
                if (remaining.Count > 0)
                    parts.Add("could not delete " +
                        string.Join(", ", remaining) +
                        " (remaining; retry the revert to " +
                        "finish)");
                if (renamed.Count > 0)
                    parts.Add(rollbackMode
                        ? "sheet(s) " + string.Join(", ", renamed) +
                          " left in place (renamed or identity " +
                          "unverified)"
                        : "renamed sheet(s) " +
                          string.Join(", ", renamed) +
                          " still exist under their new name");
                error = "Partial revert: " +
                        string.Join("; ", parts) + ".";
                return false;
            }
            return true;
        }

        private static void RestoreCell(Excel.Range cell, JournalCellSnapshot item)
        {
            switch (item.Kind)
            {
                case "formula":
                    // Text format first: if the applied change
                    // wrote text ("@" format) into a formerly
                    // formula cell, assigning Formula under "@"
                    // stored it as inert literal text and the
                    // style subset below restored the old format
                    // over dead text.
                    cell.NumberFormat =
                        string.IsNullOrEmpty(item.NumberFormat) ||
                        item.NumberFormat == "@"
                            ? "General" : item.NumberFormat;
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
