using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Excel = Microsoft.Office.Interop.Excel;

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

            ValidateSheetName((string)plan["sheet"]);
            if (plan["design"] != null && !(plan["design"] is JObject))
                throw new ArgumentException("design must be an object when present.");
            if (plan["title"] != null && (plan["title"].Type != JTokenType.String || ((string)plan["title"]).Length > 200))
                throw new ArgumentException("title must be text of at most 200 characters.");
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
            if (plan["startRow"] != null && plan["startRow"].Type != JTokenType.Integer)
                throw new ArgumentException("startRow must be an integer.");
            return plan["startRow"] != null ? (int)plan["startRow"] :
                string.IsNullOrWhiteSpace((string)plan["title"]) ? 1 : 4;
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
                if (double.IsNaN(number) || double.IsInfinity(number))
                    throw new ArgumentException("Numbers must be finite.");
                return;
            }

            if (value.Type == JTokenType.Boolean) return;

            var obj = value as JObject;
            if (obj == null)
                throw new ArgumentException("Cells must be text, numbers, booleans, null, or a typed formula/date object.");

            bool hasFormula = obj["formula"] != null;
            bool hasDate = obj["date"] != null;
            if (hasFormula == hasDate)
                throw new ArgumentException("Typed cells must contain exactly one of 'formula' or 'date'.");

            if (hasFormula)
            {
                string formula = (string)obj["formula"];
                if (string.IsNullOrWhiteSpace(formula) || !formula.TrimStart().StartsWith("=", StringComparison.Ordinal))
                    throw new ArgumentException("Formula cells must begin with '='.");
                if (formula.Length > MaxFormulaChars)
                    throw new ArgumentException("Formula exceeds the Excel formula safety limit.");
                OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(formula);
            }
            else
            {
                string date = (string)obj["date"];
                DateTime parsed;
                if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out parsed))
                    throw new ArgumentException("Date cells must use ISO yyyy-MM-dd.");
            }

            var format = obj["numberFormat"];
            if (format != null && (format.Type != JTokenType.String || format.ToString().Length > 80))
                throw new ArgumentException("numberFormat must be short text.");
        }

        private static void ValidateSheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 31 ||
                name.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']' }) >= 0 ||
                name.StartsWith("'") || name.EndsWith("'") || name.Any(char.IsControl))
                throw new ArgumentException("Use a valid new worksheet name (1–31 characters).");
        }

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
                string existing = item is Excel.Worksheet
                    ? ((Excel.Worksheet)item).Name
                    : ((Excel.Chart)item).Name;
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
                string candidate = (preferred.Length > baseLength ? preferred.Substring(0, baseLength) : preferred) + suffix;
                if (!SheetExists(wb, candidate)) return candidate;
            }
            throw new InvalidOperationException("Could not resolve a unique worksheet name.");
        }

        public static WritePreview Prepare(Excel.Application app, string json)
        {
            var plan = ValidatePlan(json);
            var wb = RequireEditableWorkbook(app);
            string requested = (string)plan["sheet"];
            bool uniqueName = plan["uniqueName"] != null && (bool)plan["uniqueName"];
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
            int formulas = rows.SelectMany(r => (JArray)r).Count(v => v is JObject && ((JObject)v)["formula"] != null);
            int dates = rows.SelectMany(r => (JArray)r).Count(v => v is JObject && ((JObject)v)["date"] != null);

            return new WritePreview
            {
                ToolName = ToolNames.CreateDataTable,
                Title = "Create Excel sheet: " + resolved,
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
                    Sheets = new List<string> { resolved }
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
                    heading.Font.Size = Agent.Database.DesignSystem.TitleFontSize;
                    heading.Font.Bold = true;
                    heading.HorizontalAlignment = Excel.XlHAlign.xlHAlignCenter;
                    heading.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                    ((Excel.Range)created.Rows[1]).RowHeight =
                        Agent.Database.DesignSystem.TitleRowHeight;
                    heading.Borders.LineStyle = Excel.XlLineStyle.xlContinuous;
                    if (design != null)
                    {
                        heading.Interior.Color = Agent.Database.DesignSystem.OleColor(
                            Agent.Database.DesignSystem.AccentTint);
                        heading.Font.Color = Agent.Database.DesignSystem.OleColor(
                            Agent.Database.DesignSystem.Accent);
                        string font = (string)design["font"];
                        if (font == "Tahoma" || font == "Calibri")
                            heading.Font.Name = font;
                    }
                    if (rowPlan.SplitHeading)
                    {
                        var subtitle = ((Excel.Range)created.Cells[rowPlan.SubtitleRowNumber, 1])
                            .Resize[1, headers.Count];
                        subtitle.Merge();
                        subtitle.NumberFormat = "@";
                        subtitle.Value2 = rowPlan.SubtitleText;
                        subtitle.Font.Size = rowPlan.SubtitleFontSize;
                        subtitle.Font.Color = Agent.Database.DesignSystem.OleColor(
                            rowPlan.SubtitleFontColor);
                        subtitle.HorizontalAlignment = AlignmentOf(rowPlan.SubtitleAlignment);
                        subtitle.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                        string font = (string)design["font"];
                        if (font == "Tahoma" || font == "Calibri")
                            subtitle.Font.Name = font;
                        ((Excel.Range)created.Rows[rowPlan.SubtitleRowNumber]).RowHeight =
                            rowPlan.SubtitleRowHeightPt;
                    }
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
                table.TableStyle = "TableStyleMedium2";

                ((Excel.Range)created.Cells[headerRow, 1]).Resize[1, headers.Count].WrapText = true;
                var header = ((Excel.Range)created.Cells[headerRow, 1]).Resize[1, headers.Count];
                header.HorizontalAlignment = Excel.XlHAlign.xlHAlignCenter;
                header.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                area.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                area.Columns.AutoFit();
                for (int c = 1; c <= headers.Count; c++)
                {
                    var column = (Excel.Range)created.Columns[c];
                    if (Convert.ToDouble(column.ColumnWidth) > 36d) column.ColumnWidth = 36d;
                    else if (Convert.ToDouble(column.ColumnWidth) < 10d) column.ColumnWidth = 10d;
                }
                ((Excel.Range)created.Cells[headerRow, 1]).Resize[1, headers.Count].EntireRow.AutoFit();
                ApplyDesign(created, plan, headerRow, headers.Count, area);
                if (rowPlan.NotesText != null)
                {
                    var notes = ((Excel.Range)created.Cells[rowPlan.NotesRowNumber, 1])
                        .Resize[1, headers.Count];
                    notes.Merge();
                    notes.NumberFormat = "@";
                    notes.Value2 = rowPlan.NotesText;
                    notes.Font.Size = rowPlan.NotesFontSize;
                    notes.Font.Italic = true;
                    notes.Font.Color = Agent.Database.DesignSystem.OleColor(
                        rowPlan.NotesFontColor);
                    notes.HorizontalAlignment = AlignmentOf(rowPlan.NotesAlignment);
                    notes.VerticalAlignment = Excel.XlVAlign.xlVAlignCenter;
                    notes.WrapText = true;
                    string notesFont = design != null ? (string)design["font"] : null;
                    if (notesFont == "Tahoma" || notesFont == "Calibri")
                        notes.Font.Name = notesFont;
                    ((Excel.Range)created.Rows[rowPlan.NotesRowNumber]).RowHeight =
                        rowPlan.NotesRowHeightPt;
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
                    bool alerts = app.DisplayAlerts;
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
                        app.DisplayAlerts = alerts;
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
                finally
                {
                    app.EnableEvents = events;
                }
            }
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
                    ((Excel.Range)sheet.Columns[c + 1]).ColumnWidth =
                        Math.Max(4d, Math.Min(60d, width));
                }
            }

            if (design["rtl"] != null && design["rtl"].Type == JTokenType.Boolean)
                sheet.DisplayRightToLeft = (bool)design["rtl"];

            int tabColor;
            if (TryOleColor((string)design["tabColor"], out tabColor))
                sheet.Tab.Color = tabColor;

            string font = (string)design["font"];
            if (font == "Tahoma" || font == "Calibri")
                area.Font.Name = font;

            double rowHeight;
            var header = design["header"] as JObject;
            if (header != null && TryNumber(header["rowHeight"], out rowHeight))
                ((Excel.Range)sheet.Rows[headerRow]).RowHeight =
                    Math.Max(15d, Math.Min(60d, rowHeight));
            int spacerRow;
            if (TryInt(design["spacerRow"], out spacerRow) &&
                spacerRow >= 1 && spacerRow < headerRow &&
                TryNumber(design["spacerRowHeight"], out rowHeight))
                ((Excel.Range)sheet.Rows[spacerRow]).RowHeight =
                    Math.Max(4d, Math.Min(30d, rowHeight));

            var print = design["print"] as JObject;
            if (print == null) return;
            Excel.PageSetup setup;
            try { setup = sheet.PageSetup; }
            catch (Exception ex)
            {
                PageSetupWarn(sheet, area, "PageSetup", "get", ex);
                return;
            }
            string orientation = (string)print["orientation"];
            if (orientation == "landscape" || orientation == "portrait")
                TryPageSetup(sheet, area, "Orientation", orientation,
                    () => setup.Orientation = orientation == "landscape"
                        ? Excel.XlPageOrientation.xlLandscape
                        : Excel.XlPageOrientation.xlPortrait);
            TryPageSetup(sheet, area, "PaperSize", "A4",
                () => setup.PaperSize = Excel.XlPaperSize.xlPaperA4);
            int fitWide, fitTall;
            if (TryInt(print["fitToPagesWide"], out fitWide) &&
                TryInt(print["fitToPagesTall"], out fitTall) &&
                fitWide >= 0 && fitWide <= 10 && fitTall >= 0 && fitTall <= 100)
            {
                // Cosmetic only: Ali's Excel rejected FitToPagesTall and
                // aborted every database build at db-lists. Each property
                // is isolated; failure warns and all stages continue.
                TryPageSetup(sheet, area, "Zoom", "false",
                    () => setup.Zoom = false);
                TryPageSetup(sheet, area, "FitToPagesWide",
                    fitWide.ToString(CultureInfo.InvariantCulture),
                    () => setup.FitToPagesWide = fitWide);
                TryPageSetup(sheet, area, "FitToPagesTall",
                    fitTall.ToString(CultureInfo.InvariantCulture),
                    () => setup.FitToPagesTall = fitTall);
            }
            string repeatRows = (string)print["repeatRows"];
            if (repeatRows != null &&
                System.Text.RegularExpressions.Regex.IsMatch(repeatRows, @"^\$[1-9][0-9]{0,3}:\$[1-9][0-9]{0,3}$"))
                TryPageSetup(sheet, area, "PrintTitleRows", repeatRows,
                    () => setup.PrintTitleRows = repeatRows);
            string footer = (string)print["footer"];
            if (!string.IsNullOrEmpty(footer) && footer.Length <= 100 &&
                !footer.Any(char.IsControl))
                TryPageSetup(sheet, area, "CenterFooter", "set",
                    () => setup.CenterFooter = footer);
            if (print["gridlines"] != null && print["gridlines"].Type == JTokenType.Boolean)
                TryPageSetup(sheet, area, "PrintGridlines",
                    ((bool)print["gridlines"]).ToString(),
                    () => setup.PrintGridlines = (bool)print["gridlines"]);
        }

        private static void TryPageSetup(Excel.Worksheet sheet,
            Excel.Range area, string property, string value, Action apply)
        {
            try { apply(); }
            catch (Exception ex) { PageSetupWarn(sheet, area, property, value, ex); }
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
    }
}
