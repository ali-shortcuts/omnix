using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#if !OMNIX_PURE_TEST
using Excel = Microsoft.Office.Interop.Excel;
#endif

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Additive Excel worksheet/table builder.
    /// Existing sheets are never overwritten. Primitive strings are always literal text.
    /// Formula/date cells require explicit typed objects, so a model cannot accidentally turn
    /// ordinary imported text into executable Excel formulas.
    /// </summary>
    public static class ExcelTableBuilder
    {
        public static JObject ValidatePlan(string json)
        {
            return ExcelTablePlanValidator.ValidatePlan(json);
        }

        public static int HeaderRow(JObject plan)
        {
            return ExcelTablePlanValidator.HeaderRow(plan);
        }

#if !OMNIX_PURE_TEST
        private static Excel.Workbook RequireEditableWorkbook(Excel.Application app)
        {
            var wb = app.ActiveWorkbook;
            if (wb == null || wb.ReadOnly || wb.ProtectStructure)
                throw new InvalidOperationException("An editable workbook with unprotected structure is required.");
            return wb;
        }

        private static bool SheetExists(Excel.Workbook wb, string name)
        {
            foreach (object item in wb.Sheets)
            {
                // Legacy macro/dialog sheets are neither Worksheet nor
                // Chart; casting them threw InvalidCastException.
                string existing = item is Excel.Worksheet
                    ? ((Excel.Worksheet)item).Name
                    : item is Excel.Chart ? ((Excel.Chart)item).Name : null;
                if (existing == null) continue;
                if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string ResolveUniqueSheetName(Excel.Workbook wb, string preferred)
        {
            if (!SheetExists(wb, preferred)) return preferred;
            for (int n = 2; n <= 999; n++)
            {
                string suffix = " (" + n + ")";
                int baseLength = Math.Max(1, 31 - suffix.Length);
                string baseName = preferred.Length > baseLength
                    ? preferred.Substring(0, baseLength) : preferred;
                // Never split a surrogate pair at the cut: a lone
                // high surrogate is not a name Excel can store.
                if (baseName.Length > 0 &&
                    char.IsHighSurrogate(baseName[baseName.Length - 1]))
                    baseName = baseName.Substring(
                        0, baseName.Length - 1);
                string candidate = baseName + suffix;
                if (!SheetExists(wb, candidate)) return candidate;
            }
            throw new InvalidOperationException("Could not resolve a unique worksheet name.");
        }

        public static WritePreview Prepare(Excel.Application app, string json)
        {
            var plan = ValidatePlan(json);
            var wb = RequireEditableWorkbook(app);
            string requested = (string)plan["sheet"];
            bool uniqueName = ExcelTablePlanValidator.UniqueNameRequested(plan);
            string resolved = requested;

            if (SheetExists(wb, requested))
            {
                if (!uniqueName)
                    throw new InvalidOperationException("That sheet already exists. Existing data will not be overwritten.");
                resolved = ResolveUniqueSheetName(wb, requested);
            }

            // Bind the exact previewed name into the approved arguments. Apply must not silently
            // choose a different destination after the user has reviewed the preview.
            plan["sheet"] = resolved;
            plan["uniqueName"] = false;
            plan["startRow"] = HeaderRow(plan);

            var headers = (JArray)plan["headers"];
            var rows = (JArray)plan["rows"];
            int formulas = rows.SelectMany(r => (JArray)r).Count(v => v is JObject && ((JObject)v)["formula"] != null && ((JObject)v)["formula"].Type != JTokenType.Null);
            int dates = rows.SelectMany(r => (JArray)r).Count(v => v is JObject && ((JObject)v)["date"] != null && ((JObject)v)["date"].Type != JTokenType.Null);

            return new WritePreview
            {
                ToolName = ToolNames.CreateDataTable,
                Title = "Create Excel sheet: " + resolved,
                TitleFa = "ساخت کاربرگ Excel: " + resolved,
                SummaryEn = "Create a new Excel sheet: " + resolved,
                SummaryFa = "ساخت کاربرگ جدید Excel: " + resolved,
                DetailsEn = "Before: all existing worksheets remain unchanged. A new sheet will be added." +
                    "\nAfter — exact changes: sheet '" + resolved + "'; header row " + HeaderRow(plan) +
                    "; title: " + ((string)plan["title"] ?? "none") + "; " + headers.Count +
                    " columns, " + rows.Count + " data rows, " + formulas +
                    " real Excel formulas, " + dates +
                    " typed dates. A styled table and fitted columns will be created.",
                DetailsFa = "قبل: همهٔ کاربرگ‌های موجود دست‌نخورده می‌مانند. یک کاربرگ جدید افزوده می‌شود." +
                    "\nبعد — تغییرات دقیق: کاربرگ «" + resolved + "»؛ ردیف سربرگ " +
                    Localization.BidiText.LocalizeDigits(HeaderRow(plan).ToString(), true) +
                    "؛ عنوان: " + ((string)plan["title"] ?? "هیچ") + "؛ " +
                    Localization.BidiText.LocalizeDigits(headers.Count.ToString(), true) +
                    " ستون، " +
                    Localization.BidiText.LocalizeDigits(rows.Count.ToString(), true) +
                    " ردیف داده، " +
                    Localization.BidiText.LocalizeDigits(formulas.ToString(), true) +
                    " فرمول واقعی Excel، " +
                    Localization.BidiText.LocalizeDigits(dates.ToString(), true) +
                    " تاریخ تایپ‌شده. یک جدول سبک‌دار و ستون‌های هم‌اندازه ساخته می‌شود." +
                    (plan["design"] is JObject
                        ? " طرح داخلی (ردیف‌های عنوان/زیرعنوان/یادداشت، پهنای ستون‌ها، جهت کاربرگ، رنگ تب، تنظیم چاپ) اعمال می‌شود."
                        : ""),
                Before = "All existing worksheets remain unchanged. A new sheet will be added.",
                After = "Sheet '" + resolved + "'; header row " + HeaderRow(plan) + "; title: " + ((string)plan["title"] ?? "none") + "; " + headers.Count + " columns, " + rows.Count +
                        " data rows, " + formulas + " real Excel formulas, " + dates +
                        " typed dates. A styled table and fitted columns will be created." +
                        (plan["design"] is JObject
                            ? " The embedded design (title/subtitle/notes rows, column widths, sheet direction, tab colour, print setup) will be applied."
                            : ""),
                ArgumentsJson = plan.ToString(Formatting.None),
                TargetLabel = Agent.Database.CellCitation.FormatSheetRange(resolved, "A1", false),
                Citations = new List<Agent.Database.CellCitation>
                {
                    new Agent.Database.CellCitation
                    {
                        Sheet = resolved, Address = "A1",
                        Label = ToolNames.CreateDataTable,
                        Kind = Agent.Database.CitationKind.GeneralTarget
                    }
                },
                JournalSnapshot = new JournalSnapshot
                {
                    Kind = JournalRevertKind.ExcelNewSheets,
                    Sheets = new List<string> { resolved },
                    SheetMarkers = JournalSnapshot.SheetMarkersFor(
                        new List<string> { resolved })
                }
            };
        }

        public static void Apply(Excel.Application app, string json)
        {
            var plan = ValidatePlan(json);
            var wb = RequireEditableWorkbook(app);
            string sheetName = (string)plan["sheet"];
            if (SheetExists(wb, sheetName))
                throw new InvalidOperationException("The approved target sheet now exists. Nothing was overwritten; inspect the workbook and retry.");

            var headers = (JArray)plan["headers"];
            var rows = (JArray)plan["rows"];
            Excel.Worksheet created = null;
            bool completed = false;
            bool events = app.EnableEvents;
            object previousSheet = app.ActiveSheet;

            try
            {
                app.EnableEvents = false;
                created = (Excel.Worksheet)wb.Worksheets.Add(After: wb.Sheets[wb.Sheets.Count]);
                created.Name = sheetName;
                // Identity marker so a later Reject deletes only the
                // sheet OMNIX created, never a user sheet recreated
                // under the same name.
                Context.ExcelChangeSnapshot.StampSheetMarker(wb, sheetName);

                int headerRow = HeaderRow(plan);
                string title = (string)plan["title"];
                // Design subtitle/notes rows, re-validated in pure logic
                // (model-callable tool: design is untrusted input).
                var design = plan["design"] as JObject;
                var rowPlan = Agent.Database.DesignSystem.ResolveExcelRows(
                    design, headerRow, rows.Count, DateTime.Today);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    // With a design, heading splits: title row 1, subtitle
                    // row 2, spacer row 3. Without one, legacy merged
                    // banner over the rows above the header.
                    int headingRows = rowPlan.SplitHeading
                        ? 1 : Math.Min(2, HeaderRow(plan) - 1);
                    var heading = created.Range["A1"].Resize[headingRows, headers.Count];
                    heading.Merge();
                    heading.NumberFormat = "@";
                    heading.Value2 = title;
                    // Cosmetic styling isolated per property group: a
                    // rejected font/border/colour must never delete a
                    // built sheet (PageSetup class, in-table edition).
                    TryCosmetic(created, heading, "TitleStyle", () =>
                    {
                        heading.Font.Size = Agent.Database.DesignSystem.TitleFontSize;
                        heading.Font.Bold = true;
                        heading.HorizontalAlignment = Excel.XlHAlign.xlHAlignCenter;
                        heading.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                        ((Excel.Range)created.Rows[1]).RowHeight =
                            Agent.Database.DesignSystem.TitleRowHeight;
                        heading.Borders.LineStyle = Excel.XlLineStyle.xlContinuous;
                    });
                    if (design != null)
                    {
                        string font = (string)design["font"];
                        TryCosmetic(created, heading, "TitleDesign", () =>
                        {
                            heading.Interior.Color = Agent.Database.DesignSystem.OleColor(
                                Agent.Database.DesignSystem.AccentTint);
                            heading.Font.Color = Agent.Database.DesignSystem.OleColor(
                                Agent.Database.DesignSystem.Accent);
                            if (font == "Tahoma" || font == "Calibri")
                                heading.Font.Name = font;
                        });
                    }
                    if (rowPlan.SplitHeading)
                    {
                        var subtitle = ((Excel.Range)created.Cells[rowPlan.SubtitleRowNumber, 1])
                            .Resize[1, headers.Count];
                        subtitle.Merge();
                        subtitle.NumberFormat = "@";
                        subtitle.Value2 = rowPlan.SubtitleText;
                        string font = (string)design["font"];
                        TryCosmetic(created, subtitle, "SubtitleStyle", () =>
                        {
                            subtitle.Font.Size = rowPlan.SubtitleFontSize;
                            subtitle.Font.Color = Agent.Database.DesignSystem.OleColor(
                                rowPlan.SubtitleFontColor);
                            subtitle.HorizontalAlignment = AlignmentOf(rowPlan.SubtitleAlignment);
                            subtitle.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                            subtitle.WrapText = true;
                            if (font == "Tahoma" || font == "Calibri")
                                subtitle.Font.Name = font;
                            ((Excel.Range)created.Rows[rowPlan.SubtitleRowNumber]).RowHeight =
                                rowPlan.SubtitleRowHeightPt;
                        });
                    }
                }
                // Top navigation tabs (row 3): one HYPERLINK tab
                // per workbook sheet, written as ONE formula array.
                // Formula hyperlinks accept targets that do not
                // exist yet (later sheets of this build), unlike
                // Hyperlinks.Add. Frozen with rows 1-4, so sections
                // open from the top of the workbook, not only from
                // the sheet tabs at the bottom.
                if (rowPlan.NavSheets != null &&
                    rowPlan.NavSheets.Count > 1)
                {
                    var navRange = ((Excel.Range)created.Cells[
                        Agent.Database.DesignSystem.SpacerRow, 1])
                        .Resize[1, rowPlan.NavSheets.Count];
                    var navFormulas = new object[1, rowPlan.NavSheets.Count];
                    for (int i = 0; i < rowPlan.NavSheets.Count; i++)
                    {
                        string target = rowPlan.NavSheets[i];
                        navFormulas[0, i] = "=HYPERLINK(\"#'" +
                            target.Replace("'", "''") +
                            "'!A1\",\"" +
                            target.Replace("\"", "\"\"") + "\")";
                    }
                    // The tab FORMULAS are content, not cosmetics:
                    // Ali's sections must open from the top, so a
                    // rejected write or a read-back mismatch fails
                    // the sheet (rolled back by the caller) instead
                    // of warning-and-continuing with no tab row —
                    // TryCosmetic had no postcondition at all.
                    // Only the styling below stays cosmetic.
                    navRange.Formula = navFormulas;
                    object storedNav = navRange.Formula;
                    for (int i = 0; i < rowPlan.NavSheets.Count; i++)
                    {
                        string stored = Convert.ToString(
                            ExcelCellBatch.MatrixCell(storedNav, 0, i,
                                1, rowPlan.NavSheets.Count),
                            CultureInfo.InvariantCulture) ?? "";
                        string target = rowPlan.NavSheets[i]
                            .Replace("'", "''");
                        if (stored.IndexOf("HYPERLINK",
                                StringComparison.OrdinalIgnoreCase) < 0 ||
                            stored.IndexOf(target,
                                StringComparison.OrdinalIgnoreCase) < 0)
                            throw new InvalidOperationException(
                                "Navigation tab verification failed for sheet '" +
                                rowPlan.NavSheets[i] + "'.");
                    }
                    TryCosmetic(created, navRange, "NavTabsStyle", () =>
                    {
                        navRange.Font.Size =
                            Agent.Database.DesignSystem.BodyFontSize;
                        navRange.Font.Bold = true;
                        navRange.Font.Color =
                            Agent.Database.DesignSystem.OleColor(
                                Agent.Database.DesignSystem.Accent);
                        string navFont = design != null
                            ? (string)design["font"] : null;
                        if (navFont == "Tahoma" || navFont == "Calibri")
                            navRange.Font.Name = navFont;
                        navRange.Interior.Color =
                            Agent.Database.DesignSystem.OleColor(
                                Agent.Database.DesignSystem.AccentTint);
                        navRange.HorizontalAlignment =
                            Excel.XlHAlign.xlHAlignCenter;
                        navRange.VerticalAlignment =
                            Excel.XlVAlign.xlVAlignCenter;
                        navRange.ShrinkToFit = true;
                        navRange.Borders.LineStyle =
                            Excel.XlLineStyle.xlContinuous;
                        navRange.Borders.Weight =
                            Excel.XlBorderWeight.xlThin;
                        ((Excel.Range)created.Rows[
                            Agent.Database.DesignSystem.SpacerRow])
                            .RowHeight = rowPlan.NavRowHeightPt;
                        int current = rowPlan.NavSheets.FindIndex(
                            n => string.Equals(n,
                                rowPlan.NavCurrentSheet,
                                StringComparison.OrdinalIgnoreCase));
                        if (current >= 0)
                        {
                            var cell = (Excel.Range)created.Cells[
                                Agent.Database.DesignSystem.SpacerRow,
                                current + 1];
                            cell.Interior.Color =
                                Agent.Database.DesignSystem.OleColor(
                                    Agent.Database.DesignSystem.Accent);
                            cell.Font.Color =
                                Agent.Database.DesignSystem.OleColor(
                                    Agent.Database.DesignSystem.AccentInk);
                        }
                    });
                }
                int dataRowCount = Math.Max(1, rows.Count);
                var area = ((Excel.Range)created.Cells[headerRow, 1]).Resize[dataRowCount + 1, headers.Count];

                var headerValues=new object[1,headers.Count];
                for(int c=0;c<headers.Count;c++) headerValues[0,c]=(string)headers[c];
                var headerRange=((Excel.Range)created.Cells[headerRow,1]).Resize[1,headers.Count];
                headerRange.NumberFormat="@";
                headerRange.Value2=headerValues;
                var batches=ExcelCellBatch.Build(plan);
                foreach(var batch in batches)
                {
                    var target=((Excel.Range)created.Cells[headerRow+1+batch.Row,batch.Column+1]).Resize[batch.Count,1];
                    target.NumberFormat=batch.NumberFormat;
                    if(batch.IsFormula) target.Formula=batch.Values;
                    else target.Value2=batch.Values;
                }

                var table = created.ListObjects.Add(
                    Excel.XlListObjectSourceType.xlSrcRange,
                    area,
                    Type.Missing,
                    Excel.XlYesNoGuess.xlYes,
                    Type.Missing);
                // TableStyle/AutoFit/alignment are cosmetic: a missing
                // style or AutoFit rejection must not delete the table.
                TryCosmetic(created, area, "TableStyle",
                    () => table.TableStyle = "TableStyleMedium2");
                var header = ((Excel.Range)created.Cells[headerRow, 1]).Resize[1, headers.Count];
                TryCosmetic(created, header, "HeaderStyle", () =>
                {
                    header.WrapText = true;
                    header.HorizontalAlignment = Excel.XlHAlign.xlHAlignCenter;
                    header.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                    area.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                });
                // Design widths are exact: AutoFit + per-column
                // clamp reads were pure COM cost that ApplyDesign
                // then overwrote column by column anyway.
                bool designWidths = design != null &&
                    design["columns"] is JArray &&
                    ((JArray)design["columns"]).Count > 0;
                if (!designWidths)
                {
                    TryCosmetic(created, area, "ColumnsAutoFit",
                        () => area.Columns.AutoFit());
                    for (int c = 1; c <= headers.Count; c++)
                    {
                        int captured = c;
                        TryCosmetic(created, area, "ColumnWidthClamp", () =>
                        {
                            var column = (Excel.Range)created.Columns[captured];
                            if (Convert.ToDouble(column.ColumnWidth) > 36d) column.ColumnWidth = 36d;
                            else if (Convert.ToDouble(column.ColumnWidth) < 10d) column.ColumnWidth = 10d;
                        });
                    }
                }
                TryCosmetic(created, header, "HeaderRowAutoFit",
                    () => header.EntireRow.AutoFit());
                ApplyDesign(created, plan, headerRow, headers.Count, area);
                if (rowPlan.NotesText != null)
                {
                    var notes = ((Excel.Range)created.Cells[rowPlan.NotesRowNumber, 1])
                        .Resize[1, headers.Count];
                    notes.Merge();
                    notes.NumberFormat = "@";
                    notes.Value2 = rowPlan.NotesText;
                    string notesFont = design != null ? (string)design["font"] : null;
                    TryCosmetic(created, notes, "NotesStyle", () =>
                    {
                        notes.Font.Size = rowPlan.NotesFontSize;
                        notes.Font.Italic = true;
                        notes.Font.Color = Agent.Database.DesignSystem.OleColor(
                            rowPlan.NotesFontColor);
                        notes.HorizontalAlignment = AlignmentOf(rowPlan.NotesAlignment);
                        notes.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                        notes.WrapText = true;
                        if (notesFont == "Tahoma" || notesFont == "Calibri")
                            notes.Font.Name = notesFont;
                        ((Excel.Range)created.Rows[rowPlan.NotesRowNumber]).RowHeight =
                            rowPlan.NotesRowHeightPt;
                    });
                }

                if(rows.Count>0)
                {
                    Excel.Range data=((Excel.Range)created.Cells[headerRow+1,1]).Resize[rows.Count,headers.Count];
                    // Two bounded bulk reads; formula type is checked once per semantic batch.
                    // Typed locals + an explicit delegate: the Office PIA surfaces
                    // Value2/Formula as dynamic, and a lambda may not be passed to a
                    // dynamically dispatched call (CS1977).
                    object dataValues=data.Value2;
                    object dataFormulas=data.Formula;
                    Func<ExcelCellBatch,bool?> hasFormula=batch=>
                    {
                        Excel.Range target=((Excel.Range)created.Cells[headerRow+1+batch.Row,batch.Column+1]).Resize[batch.Count,1];
                        object value=target.HasFormula;
                        return value is bool?(bool?)value:null;
                    };
                    ExcelCellBatch.Verify(plan,dataValues,dataFormulas,hasFormula);
                }

                if (table.ListColumns.Count != headers.Count ||
                    table.ListRows.Count != dataRowCount)
                    throw new InvalidOperationException("Table dimensions did not match the approved plan.");

                object storedHeaders=headerRange.Value2;
                for (int c = 0; c < headers.Count; c++)
                {
                    if (!Agent.OfficePostconditions.ValuesEqual(ExcelCellBatch.MatrixCell(storedHeaders,0,c,1,headers.Count),headers[c]))
                        throw new InvalidOperationException("Table header verification failed.");
                }

                completed = true;
            }
            catch (Exception failure)
            {
                if (created != null)
                {
                    bool alerts = true;
                    try { alerts = app.DisplayAlerts; }
                    catch (Exception readFailure)
                    {
                        LogCosmeticFailure("display_alerts_read", readFailure);
                    }
                    try
                    {
                        app.DisplayAlerts = false;
                        created.Delete();
                    }
                    catch (Exception cleanup)
                    {
                        throw new InvalidOperationException(
                            "Sheet creation failed and its new worksheet could not be removed. Inspect the new sheet before retrying.",
                            new AggregateException(failure, cleanup));
                    }
                    finally
                    {
                        // Guarded: a throwing restore must not mask
                        // the original build failure above.
                        try { app.DisplayAlerts = alerts; }
                        catch (Exception restoreFailure)
                        {
                            LogCosmeticFailure(
                                "display_alerts_restore", restoreFailure);
                        }
                    }
                }
                throw;
            }
            finally
            {
                try
                {
                    var ws = previousSheet as Excel.Worksheet;
                    var chart = previousSheet as Excel.Chart;
                    if (completed && created != null)
                    {
                        created.Activate();
                        created.Range["A1"].Select();
                    }
                    else if (ws != null) ws.Activate();
                    else if (chart != null) chart.Activate();
                }
                catch (Exception activationFailure)
                {
                    // Cosmetic activation must not mask the outcome,
                    // but it must not vanish either: journal it.
                    LogCosmeticFailure("sheet_activation", activationFailure);
                }
                finally
                {
                    try { app.EnableEvents = events; }
                    catch (Exception restoreFailure)
                    {
                        LogCosmeticFailure(
                            "enable_events_restore", restoreFailure);
                    }
                }
            }
        }


        private static void LogCosmeticFailure(string stage, Exception ex)
        {
            try
            {
                Logging.RuntimeDiagnosticJournal.ExceptionEvent(
                    "excel_table_" + stage, ToolNames.CreateDataTable,
                    "warning_continued", null, ex);
            }
            catch { /* journaling must never mask the outcome */ }
        }

        /// <summary>
        /// Consume the deterministic design object the database compiler embeds
        /// as plan["design"] (DesignSystem.SheetDesign; subtitle/notes rows
        /// are written in Apply via ResolveExcelRows): exact column widths
        /// (overriding AutoFit), RTL sheet view for Persian, tab colour, header/
        /// spacer row heights, body font, and print setup (orientation, A4,
        /// fit-to-width with tall=auto, repeated header row, footer, gridlines
        /// off). Every value is re-validated/clamped here because create_data_table
        /// is also model-callable: a supplied design can only ever produce these
        /// bounded cosmetic settings on the new sheet. Finishing stages still
        /// apply/verify header, title, totals, banding and tab colour.
        /// </summary>
        private static void ApplyDesign(Excel.Worksheet sheet, JObject plan,
            int headerRow, int columnCount, Excel.Range area)
        {
            var design = plan["design"] as JObject;
            if (design == null) return;

            var columns = design["columns"] as JArray;
            if (columns != null)
            {
                int count = Math.Min(columns.Count, columnCount);
                for (int c = 0; c < count; c++)
                {
                    var column = columns[c] as JObject;
                    double width;
                    if (column == null || !TryNumber(column["width"], out width)) continue;
                    int captured = c;
                    double capturedWidth = width;
                    TryCosmetic(sheet, area, "DesignColumnWidth", () =>
                        ((Excel.Range)sheet.Columns[captured + 1]).ColumnWidth =
                            Math.Max(4d, Math.Min(60d, capturedWidth)));
                }
            }

            if (design["rtl"] != null && design["rtl"].Type == JTokenType.Boolean)
            {
                bool rtl = (bool)design["rtl"];
                TryCosmetic(sheet, area, "DisplayRightToLeft",
                    () => sheet.DisplayRightToLeft = rtl);
            }

            int tabColor;
            if (TryOleColor((string)design["tabColor"], out tabColor))
            {
                int capturedColor = tabColor;
                TryCosmetic(sheet, area, "TabColor",
                    () => sheet.Tab.Color = capturedColor);
            }

            string font = (string)design["font"];
            if (font == "Tahoma" || font == "Calibri")
                TryCosmetic(sheet, area, "BodyFont",
                    () => area.Font.Name = font);

            double rowHeight;
            var header = design["header"] as JObject;
            if (header != null && TryNumber(header["rowHeight"], out rowHeight))
            {
                double capturedHeight = rowHeight;
                TryCosmetic(sheet, area, "HeaderRowHeight", () =>
                    ((Excel.Range)sheet.Rows[headerRow]).RowHeight =
                        Math.Max(15d, Math.Min(60d, capturedHeight)));
            }
            int spacerRow;
            if (TryInt(design["spacerRow"], out spacerRow) &&
                spacerRow >= 1 && spacerRow < headerRow &&
                TryNumber(design["spacerRowHeight"], out rowHeight))
            {
                int capturedSpacer = spacerRow;
                double capturedSpacerHeight = rowHeight;
                TryCosmetic(sheet, area, "SpacerRowHeight", () =>
                    ((Excel.Range)sheet.Rows[capturedSpacer]).RowHeight =
                        Math.Max(4d, Math.Min(30d, capturedSpacerHeight)));
            }

            // Compiled builds defer print setup to ONE ds-print
            // stage per sheet at the end (page.setup capability);
            // a direct create_data_table still applies it here.
            if (design["deferPrint"] != null &&
                design["deferPrint"].Type == JTokenType.Boolean &&
                (bool)design["deferPrint"])
                return;
            var print = design["print"] as JObject;
            if (print == null) return;
            ApplyPrintSetup(sheet, print, area,
                "build_database", "create_sheet_print_setup");
        }

        /// <summary>Print setup ONCE per sheet, batched and
        /// guarded: orientation, A4, fit wide/tall, repeat rows,
        /// footer, gridlines. Order matters: FitToPagesWide and
        /// FitToPagesTall are set BEFORE Zoom=false (the PIA has
        /// no PageSetup.FitToPage; Zoom=false is its proxy), and
        /// every property is isolated — a rejected FitToPagesTall
        /// (Ali's Excel) warns and rolls back only itself, never
        /// orientation/fit-wide, and never aborts the build.
        /// Returns the exact failed property names.</summary>
        public static List<string> ApplyPrintSetup(
            Excel.Worksheet sheet, JObject print, Excel.Range area,
            string tool, string stage)
        {
            var failed = new List<string>();
            if (sheet == null || print == null) return failed;
            Excel.PageSetup setup;
            try { setup = sheet.PageSetup; }
            catch (Exception ex)
            {
                if (area != null)
                    PageSetupWarn(sheet, area, "PageSetup", "get", ex);
                failed.Add("PageSetup");
                return failed;
            }
            // Cosmetic print setup ONCE per sheet, batched: each
            // property isolated (a rejected FitToPagesTall warns
            // and rolls back only itself; the build continues —
            // Ali's Excel rejected it and aborted every build at
            // db-lists), successes summarized in one group particle
            // per sheet instead of four particles per property.
            var printSpecs = new List<Logging.PageSetupSpec>();
            string orientation = (string)print["orientation"];
            if (orientation == "landscape" || orientation == "portrait")
            {
                var expected = orientation == "landscape"
                    ? Excel.XlPageOrientation.xlLandscape
                    : Excel.XlPageOrientation.xlPortrait;
                printSpecs.Add(new Logging.PageSetupSpec(
                    "Orientation", Logging.PageSetupValue.Enum, expected,
                    () => setup.Orientation,
                    v => setup.Orientation =
                        (Excel.XlPageOrientation)v));
            }
            printSpecs.Add(new Logging.PageSetupSpec(
                "PaperSize", Logging.PageSetupValue.Enum,
                Excel.XlPaperSize.xlPaperA4,
                () => setup.PaperSize,
                v => setup.PaperSize = (Excel.XlPaperSize)v));
            int fitWide, fitTall;
            if (TryInt(print["fitToPagesWide"], out fitWide) &&
                TryInt(print["fitToPagesTall"], out fitTall) &&
                fitWide >= 0 && fitWide <= 10 &&
                fitTall >= 0 && fitTall <= 100)
            {
                printSpecs.Add(new Logging.PageSetupSpec(
                    "FitToPagesWide", Logging.PageSetupValue.Int, fitWide,
                    () => setup.FitToPagesWide,
                    v => setup.FitToPagesWide = Convert.ToInt32(v)));
                printSpecs.Add(new Logging.PageSetupSpec(
                    "FitToPagesTall", Logging.PageSetupValue.Int, fitTall,
                    () => setup.FitToPagesTall,
                    v => setup.FitToPagesTall = Convert.ToInt32(v)));
                // Zoom=false last: enables fit-to-page (FitToPage
                // proxy) only after both axes are set.
                printSpecs.Add(new Logging.PageSetupSpec(
                    "Zoom", Logging.PageSetupValue.Bool, false,
                    () => setup.Zoom, v => setup.Zoom = v));
            }
            string repeatRows = (string)print["repeatRows"];
            if (repeatRows != null &&
                System.Text.RegularExpressions.Regex.IsMatch(repeatRows,
                    @"^\$[1-9][0-9]{0,6}:\$[1-9][0-9]{0,6}$"))
                printSpecs.Add(new Logging.PageSetupSpec(
                    "PrintTitleRows", Logging.PageSetupValue.Range,
                    repeatRows,
                    () => setup.PrintTitleRows,
                    v => setup.PrintTitleRows = Convert.ToString(v)));
            string footer = (string)print["footer"];
            if (!string.IsNullOrEmpty(footer) && footer.Length <= 255 &&
                IsSafeFooter(footer))
                printSpecs.Add(new Logging.PageSetupSpec(
                    "CenterFooter", Logging.PageSetupValue.Text, footer,
                    () => setup.CenterFooter,
                    v => setup.CenterFooter = Convert.ToString(v)));
            if (print["gridlines"] != null &&
                print["gridlines"].Type == JTokenType.Boolean)
                printSpecs.Add(new Logging.PageSetupSpec(
                    "PrintGridlines", Logging.PageSetupValue.Bool,
                    (bool)print["gridlines"],
                    () => setup.PrintGridlines,
                    v => setup.PrintGridlines = Convert.ToBoolean(v)));
            string sheetName = "unknown", range = "unknown";
            try { sheetName = sheet.Name; } catch { }
            try { if (area != null) range = area.Address; } catch { }
            List<string> failedProperties;
            Logging.PageSetupGuard.ExecuteCosmeticBatched(
                tool, stage, sheetName, range, printSpecs,
                out failedProperties);
            return failedProperties;
        }

        private static bool IsSafeFooter(string footer)
        {
            // Design is untrusted model input: & codes (&[Path], &F,
            // &[Picture]) must not be planted via create_data_table.
            // The design validator allows exactly the compiler's
            // &A/&P/&N page codes (and && literal, so "&&P" stays
            // text); everything else still validates.
            try
            {
                OMNIX.Core.Security.OfficeWriteSafety
                    .ValidateExcelDesignFooterText(footer);
                return true;
            }
            catch { return false; }
        }

        // One cosmetic COM operation, isolated: failure warns in the
        // monitor (exact property/stage/sheet/range) and the build
        // continues. Content writes never go through here.
        private static void TryCosmetic(Excel.Worksheet sheet,
            Excel.Range area, string property, Action apply)
        {
            try { apply(); }
            catch (Exception ex) { PageSetupWarn(sheet, area, property, "cosmetic", ex); }
        }

        private static void PageSetupWarn(Excel.Worksheet sheet,
            Excel.Range area, string property, string value, Exception ex)
        {
            string sheetName = "unknown", range = "unknown";
            try { sheetName = sheet.Name; } catch { }
            try { range = area.Address; } catch { }
            Logging.RuntimeDiagnosticJournal.PageSetupWarning(
                "build_database", "db-lists", sheetName, range,
                property, value, ex);
        }

        private static bool TryNumber(JToken token, out double value)
        {
            value = 0;
            if (token == null || (token.Type != JTokenType.Integer &&
                                  token.Type != JTokenType.Float)) return false;
            value = Convert.ToDouble(token, CultureInfo.InvariantCulture);
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool TryInt(JToken token, out int value)
        {
            value = 0;
            if (token == null || token.Type != JTokenType.Integer) return false;
            long raw = (long)token;
            if (raw < int.MinValue || raw > int.MaxValue) return false;
            value = (int)raw;
            return true;
        }

        private static Excel.XlHAlign AlignmentOf(string alignment)
        {
            if (alignment == "right") return Excel.XlHAlign.xlHAlignRight;
            if (alignment == "center") return Excel.XlHAlign.xlHAlignCenter;
            return Excel.XlHAlign.xlHAlignLeft;
        }

        private static bool TryOleColor(string hex, out int ole)
        {
            ole = Agent.Database.DesignSystem.OleColor(hex);
            return ole >= 0;
        }
#endif
    }
}
