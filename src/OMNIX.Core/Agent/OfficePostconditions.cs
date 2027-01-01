using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;
#if !OMNIX_PURE_TEST
using Excel=Microsoft.Office.Interop.Excel;
using Word=Microsoft.Office.Interop.Word;
using Ppt=Microsoft.Office.Interop.PowerPoint;
#endif

namespace OMNIX.Core.Agent
{
    public static class OfficePostconditions
    {
        private static int Index(JObject c,string name,int fallback,int max)
        {
            int n=c[name]==null?fallback:(int)c[name];
            if(n<1 || n>max) throw new ArgumentException("Invalid "+name);
            return n;
        }
        public static bool ValuesEqual(object actual,JToken expected)
        {
            if(expected==null || expected.Type==JTokenType.Null) return actual==null;
            if(expected.Type==JTokenType.Boolean) return actual is bool && (bool)actual==(bool)expected;
            if(expected.Type==JTokenType.Integer || expected.Type==JTokenType.Float)
            {
                if(!(actual is double || actual is int || actual is decimal || actual is float || actual is long)) return false;
                double a=Convert.ToDouble(actual,CultureInfo.InvariantCulture), b=(double)expected;
                return !double.IsNaN(a) && !double.IsInfinity(a) && Math.Abs(a-b)<=1e-9*Math.Max(1,Math.Abs(b));
            }
            return actual is string && string.Equals((string)actual,(string)expected,StringComparison.Ordinal);
        }

        // ---- verification root-cause helpers (pure, Linux-tested) ----
        // Real-Excel evidence 2026-12-29 (shop 133 stages): heading/
        // table checks PASSED right after create_data_table, then
        // failed on every cumulative VerifyAll after the first
        // range.fill_down stage. Fill-down writes the capacity rows
        // below the sample table and Excel expands the ListObject to
        // include them, so an exact-range table/aboveTable check
        // describes transient state, not the built database. The
        // single-column lists sheet could never pass at all: Excel
        // cannot merge one cell, so MergeCells stays false. And one
        // formula check per create stage failed from birth because
        // Excel rewrites in-table formulas to structured references
        // ([@label]) and normalises quoting/anchors. These helpers
        // encode the semantics the checker must use; every failure
        // message carries bounded expected-vs-actual so the next bug
        // file names the exact mismatch instead of only the kind.

        /// <summary>Bounded expected/actual rendering for failure
        /// messages and the verification log record.</summary>
        public static string Describe(object value)
        {
            return Describe(value, 180);
        }

        public static string Describe(object value, int maxChars)
        {
            if (value == null) return "<blank>";
            string text;
            var token = value as JToken;
            if (token != null)
                text = token.Type == JTokenType.Null ? "<blank>"
                    : token.ToString();
            else if (value is bool) text = ((bool)value) ? "true" : "false";
            else if (value is double || value is float || value is decimal)
                text = Convert.ToDouble(value, CultureInfo.InvariantCulture)
                    .ToString("R", CultureInfo.InvariantCulture);
            else text = Convert.ToString(value, CultureInfo.InvariantCulture);
            text = (text ?? "").Replace("\r", " ").Replace("\n", " ")
                .Replace(";", ",");
            if (text.Length == 0) return "<blank>";
            int cap = Math.Max(16, maxChars);
            return text.Length <= cap ? text
                : text.Substring(0, cap - 3) + "...";
        }

        /// <summary>Parse an A1 range (optional $ anchors, single cell
        /// allowed) into 1-based bounds.</summary>
        public static bool TryParseRange(string address,
            out int left, out int top, out int right, out int bottom)
        {
            left = top = right = bottom = 0;
            if (string.IsNullOrWhiteSpace(address)) return false;
            string[] parts = address.Trim().Split(':');
            if (parts.Length < 1 || parts.Length > 2) return false;
            if (!TryParseCell(parts[0], out left, out top)) return false;
            if (parts.Length == 1) { right = left; bottom = top; return true; }
            return TryParseCell(parts[1], out right, out bottom) &&
                   right >= left && bottom >= top;
        }

        private static bool TryParseCell(string cell, out int column, out int row)
        {
            column = 0; row = 0;
            if (string.IsNullOrWhiteSpace(cell)) return false;
            cell = cell.Trim().Replace("$", "");
            int i = 0;
            while (i < cell.Length && char.IsLetter(cell[i]))
            {
                column = column * 26 +
                    (char.ToUpperInvariant(cell[i]) - 'A' + 1);
                i++;
            }
            if (column < 1 || i == 0 || i >= cell.Length) return false;
            return int.TryParse(cell.Substring(i),
                NumberStyles.None, CultureInfo.InvariantCulture, out row) &&
                row >= 1;
        }

        public static string ColumnName(int column)
        {
            var sb = new StringBuilder();
            while (column > 0)
            {
                int remainder = (column - 1) % 26;
                sb.Insert(0, (char)('A' + remainder));
                column = (column - 1) / 26;
            }
            return sb.ToString();
        }

        /// <summary>Table-range match. Exact by default; with
        /// allowExpansion (compiled database tables) the ListObject
        /// may have grown downward over the capacity rows fill-down
        /// wrote, but top-left and width must stay exact — a table
        /// elsewhere or wider/narrower never passes.</summary>
        public static bool TableRangeMatches(string expected,
            string actual, bool allowExpansion)
        {
            int el, et, er, eb, al, at, ar, ab;
            if (!TryParseRange(expected, out el, out et, out er, out eb) ||
                !TryParseRange(actual, out al, out at, out ar, out ab))
                return string.Equals(expected, actual,
                    StringComparison.OrdinalIgnoreCase);
            if (el != al || et != at || er != ar) return false;
            return allowExpansion ? ab >= eb : ab == eb;
        }

        /// <summary>Heading frame match. A one-cell heading cannot be
        /// merged in Excel (MergeCells is always false), so an
        /// unmerged single cell with the planned address is exact;
        /// wider headings must be merged over exactly the planned
        /// range.</summary>
        public static bool HeadingFrameMatches(string plannedAddress,
            bool mergeCells, string mergeAreaAddress)
        {
            int l, t, r, b;
            if (!TryParseRange(plannedAddress, out l, out t, out r, out b))
                return false;
            if (l == r && t == b)
                return !mergeCells ||
                    TableRangeMatches(plannedAddress, mergeAreaAddress, false);
            return mergeCells &&
                TableRangeMatches(plannedAddress, mergeAreaAddress, false);
        }

        /// <summary>Canonical formula form for comparison: Excel
        /// rewrites case, spacing, $ anchors and sheet quoting on
        /// entry, so exact-string equality fails on correct formulas.
        /// String literals are preserved verbatim.</summary>
        public static string NormalizeFormula(string formula)
        {
            if (formula == null) return "";
            string f = formula.Trim();
            if (f.StartsWith("=", StringComparison.Ordinal))
                f = f.Substring(1);
            var sb = new StringBuilder(f.Length);
            bool inString = false;
            for (int i = 0; i < f.Length; i++)
            {
                char ch = f[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (ch == '"')
                    {
                        if (i + 1 < f.Length && f[i + 1] == '"')
                        { sb.Append('"'); i++; }
                        else inString = false;
                    }
                    continue;
                }
                if (ch == '"') { inString = true; sb.Append(ch); continue; }
                if (char.IsWhiteSpace(ch) || ch == '$') continue;
                if (ch == '\'')
                {
                    // Quoted sheet name 'Name'! -> Name! ('' = literal ')
                    int j = i + 1;
                    var name = new StringBuilder();
                    bool closed = false;
                    while (j < f.Length)
                    {
                        if (f[j] == '\'')
                        {
                            if (j + 1 < f.Length && f[j + 1] == '\'')
                            { name.Append('\''); j += 2; continue; }
                            closed = true; j++; break;
                        }
                        name.Append(f[j]); j++;
                    }
                    if (closed && j < f.Length && f[j] == '!')
                    {
                        sb.Append(name.ToString().ToUpperInvariant());
                        sb.Append('!');
                        i = j;
                        continue;
                    }
                    sb.Append(ch);
                    continue;
                }
                sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        /// <summary>Translate this-row structured references
        /// ([@label], [@[label]], Table[@[label]],
        /// Table[[#This Row],[label]]) to the A1 cell they denote,
        /// using the containing table's headers. Excel converts
        /// in-table same-row formulas to this form when the table is
        /// created/expanded; unknown labels are left untouched so a
        /// genuinely different formula still fails.</summary>
        public static string TranslateStructuredReferences(string formula,
            IList<string> headers, int firstColumn, int row)
        {
            if (string.IsNullOrEmpty(formula) || headers == null ||
                headers.Count == 0 || row < 1) return formula ?? "";
            string result = formula;
            for (int c = 0; c < headers.Count; c++)
            {
                string label = headers[c];
                if (string.IsNullOrEmpty(label)) continue;
                string cell = ColumnName(firstColumn + c) + row;
                string[] forms =
                {
                    "[@[" + label + "]]",
                    "[@" + label + "]",
                    "[[#This Row],[" + label + "]]",
                    "[[#THIS ROW],[" + label + "]]"
                };
                foreach (string form in forms)
                {
                    int at;
                    while ((at = result.IndexOf(form,
                               StringComparison.OrdinalIgnoreCase)) >= 0)
                    {
                        // Drop a preceding table name (Table[@x] /
                        // 'Table Name'[@x]) so only the cell remains.
                        int start = at;
                        if (start > 0 && result[start - 1] == '\'')
                        {
                            int open = result.LastIndexOf('\'', start - 2);
                            if (open >= 0) start = open;
                        }
                        else
                        {
                            while (start > 0 &&
                                   (char.IsLetterOrDigit(result[start - 1]) ||
                                    result[start - 1] == '_' ||
                                    result[start - 1] == '.'))
                                start--;
                        }
                        result = result.Substring(0, start) + cell +
                                 result.Substring(at + form.Length);
                    }
                }
            }
            return result;
        }

        public static bool FormulasEqual(string expected, string actual,
            IList<string> tableHeaders, int tableFirstColumn, int row)
        {
            if (expected == null || actual == null) return false;
            string translated = TranslateStructuredReferences(actual,
                tableHeaders, tableFirstColumn, row);
            return string.Equals(NormalizeFormula(expected),
                NormalizeFormula(translated), StringComparison.Ordinal);
        }

        /// <summary>True only when a read-back formula can carry a
        /// this-row structured reference the translator rewrites
        /// ([@label] / [[#This Row],[label]]). The checker used to
        /// enumerate the sheet's ListObjects, Intersect each table
        /// range and read every ListColumn name for EVERY formula
        /// check — plain A1 totals/aggregate formulas paid ~10 COM
        /// calls whose result was never used. Headers are fetched
        /// only when translation can actually happen.</summary>
        public static bool NeedsTableHeaders(string actualFormula)
        {
            if (string.IsNullOrEmpty(actualFormula)) return false;
            return actualFormula.IndexOf("[@",
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   actualFormula.IndexOf("[#This Row]",
                       StringComparison.OrdinalIgnoreCase) >= 0;
        }
#if !OMNIX_PURE_TEST
        private static object PageSetupExpected(JToken value,
            string property, string valueKind)
        {
            if(value==null) return null;
            if(value.Type==JTokenType.Boolean) return (bool)value;
            if(value.Type==JTokenType.Integer) return (long)value;
            if(value.Type==JTokenType.Float) return (double)value;
            string text=(string)value;
            if(valueKind=="enum")
            {
                // Friendly enum names for the common properties.
                string t=text.Trim().ToLowerInvariant();
                if(property=="Orientation")
                    return t=="landscape"
                        ? (object)Excel.XlPageOrientation.xlLandscape
                        : Excel.XlPageOrientation.xlPortrait;
                if(property=="PaperSize")
                {
                    if(t=="a3") return Excel.XlPaperSize.xlPaperA3;
                    if(t=="a5") return Excel.XlPaperSize.xlPaperA5;
                    if(t=="letter") return Excel.XlPaperSize.xlPaperLetter;
                    if(t=="legal") return Excel.XlPaperSize.xlPaperLegal;
                    if(t=="tabloid") return Excel.XlPaperSize.xlPaperTabloid;
                    return Excel.XlPaperSize.xlPaperA4;
                }
                if(property=="Order")
                    return t=="overthendown" || t=="over_then_down"
                        ? (object)Excel.XlOrder.xlOverThenDown
                        : Excel.XlOrder.xlDownThenOver;
            }
            return text;
        }
        // Lane D: verification readback with real expected vs
        // actual. VerifyAll re-reads every check after every
        // stage; identical repeats dedupe, a changed actual
        // always emits.
        private static readonly System.Collections.Generic.HashSet<string>
            ReadbackSeen = new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        private static string FormatActual(object value)
        {
            if(value==null) return "<null>";
            if(value is bool) return ((bool)value)?"true":"false";
            if(value is double || value is float ||
               value is decimal || value is int ||
               value is long)
                return Convert.ToString(value,
                    CultureInfo.InvariantCulture);
            return Convert.ToString(value,
                CultureInfo.InvariantCulture) ?? "<null>";
        }
        private static void RecordReadback(JObject c,bool passed,
            string actual)
        {
            try {
                string expected=c.ToString(
                    Newtonsoft.Json.Formatting.None);
                string key=expected+"|"+actual+"|"+passed;
                lock(ReadbackSeen) {
                    if(ReadbackSeen.Count>50000)
                        ReadbackSeen.Clear();
                    if(!ReadbackSeen.Add(key)) return;
                }
                RuntimeDiagnosticJournal.VerificationCheck(
                    passed,expected,actual,
                    "checkKind="+((string)c["kind"] ?? "unknown")+
                    ";sheet="+((string)c["sheet"] ?? "")+
                    ";address="+((string)c["address"] ?? "")+
                    ";source=excel_readback");
            } catch { }
        }
        public static string ExcelCheck(Excel.Application app,JObject c)
        {
            ExecutionPlan.ValidateCheck(c,HostType.Excel);
            // Missing sheet is a failed postcondition, not a COM
            // exception: Worksheets[name] throws DISP_E_BADINDEX
            // (Ali bug file: heading/table postcondition_error).
            // Direct name lookup first (one COM call; Excel sheet
            // names match case-insensitively): enumerating every
            // worksheet and reading each Name per check cost
            // ~sheet-count COM calls × hundreds of final-pass
            // checks. Only the missing-sheet throw is caught, and
            // it lands in the same failed postcondition below.
            Excel.Worksheet sheet=null;
            var workbook=app.ActiveWorkbook;
            if(workbook!=null)
            {
                try { sheet=workbook.Worksheets[(string)c["sheet"]]
                    as Excel.Worksheet; }
                catch(System.Runtime.InteropServices.COMException)
                { sheet=null; }
            }
            if(sheet==null) {
                RecordReadback(c,false,
                    "sheet does not exist: "+(string)c["sheet"]);
                return "Planned sheet does not exist yet: "+(string)c["sheet"];
            }
            if((string)c["kind"]=="page_setup")
            {
                // Typed PageSetup postcondition: exact property,
                // value kind and expected value, read back natively
                // with a monitor particle (expected/observed).
                var setup=sheet.PageSetup;
                string property=(string)c["property"];
                string valueKind=(string)c["valueKind"];
                object observed;
                switch(property)
                {
                    case "Orientation": observed=setup.Orientation; break;
                    case "PaperSize": observed=setup.PaperSize; break;
                    case "Zoom": observed=setup.Zoom; break;
                    case "FitToPagesWide": observed=setup.FitToPagesWide; break;
                    case "FitToPagesTall": observed=setup.FitToPagesTall; break;
                    case "PrintArea": observed=setup.PrintArea; break;
                    case "PrintTitleRows": observed=setup.PrintTitleRows; break;
                    case "PrintTitleColumns": observed=setup.PrintTitleColumns; break;
                    case "TopMargin": observed=setup.TopMargin; break;
                    case "BottomMargin": observed=setup.BottomMargin; break;
                    case "LeftMargin": observed=setup.LeftMargin; break;
                    case "RightMargin": observed=setup.RightMargin; break;
                    case "CenterHorizontally": observed=setup.CenterHorizontally; break;
                    case "CenterVertically": observed=setup.CenterVertically; break;
                    case "PrintGridlines": observed=setup.PrintGridlines; break;
                    case "PrintHeadings": observed=setup.PrintHeadings; break;
                    case "Order": observed=setup.Order; break;
                    case "CenterHeader": observed=setup.CenterHeader; break;
                    case "CenterFooter": observed=setup.CenterFooter; break;
                    case "LeftHeader": observed=setup.LeftHeader; break;
                    case "RightHeader": observed=setup.RightHeader; break;
                    case "LeftFooter": observed=setup.LeftFooter; break;
                    case "RightFooter": observed=setup.RightFooter; break;
                    default: return "Unsupported PageSetup property: "+property;
                }
                object expected=PageSetupExpected(c["value"],property,valueKind);
                bool verified=PageSetupValue.Matches(expected,observed,valueKind,0);
                RuntimeDiagnosticJournal.PageSetupParticle(
                    "verify_execution_plan","postcondition",
                    sheet.Name,(string)c["address"] ?? "unknown",null,
                    true,property,valueKind,
                    verified?"readback_verified":"readback_mismatch",
                    "expected="+PageSetupValue.Format(expected,valueKind)+
                    ";observed="+PageSetupValue.Format(observed,valueKind)+
                    ";verified="+verified+
                    ";provenance="+((string)c["provenance"] ?? "model")+
                    (verified?"":";rootCause=page_setup_readback_mismatch"),
                    null);
                RecordReadback(c,verified,
                    property+"="+PageSetupValue.Format(
                        observed,valueKind));
                return verified?null:
                    "PageSetup "+property+" expected "+
                    PageSetupValue.Format(expected,valueKind)+
                    " but read back "+
                    PageSetupValue.Format(observed,valueKind)+".";
            }
            var range=sheet.Range[(string)c["address"]];
            long cellCount=Convert.ToInt64(range.Cells.CountLarge);
            if(range.Areas.Count!=1 || cellCount>512) return "Check range must be contiguous and at most 512 cells.";
            string kind=(string)c["kind"];
            if(kind=="cell_value" || kind=="formula")
            {
                if(cellCount!=1) return "Value/formula checks require one cell.";
                string actualFormula=null;
                if(kind=="formula")
                {
                    if(!Convert.ToBoolean(range.HasFormula)) {
                        object noFormulaValue=range.Value2;
                        RecordReadback(c,false,
                            "no formula; value="+
                            FormatActual(noFormulaValue));
                        return "Expected a real formula at "+(string)c["address"]+
                            " expected="+Describe((string)c["formula"])+
                            " actual="+Describe(noFormulaValue);
                    }
                    range.Calculate();
                    if(c["formula"]!=null)
                    {
                        actualFormula=Convert.ToString(range.Formula);
                        // Excel rewrites in-table formulas to
                        // structured references and normalises
                        // quoting/anchors: compare semantics, using
                        // the containing table's headers if any.
                        // Headers only when a structured reference
                        // is actually present (NeedsTableHeaders):
                        // plain A1 formulas skip the ListObjects /
                        // Intersect / ListColumn COM walk entirely.
                        var headers=new List<string>();
                        int firstColumn=1;
                        int formulaRow=1;
                        if(NeedsTableHeaders(actualFormula))
                        {
                            firstColumn=range.Column;
                            formulaRow=range.Row;
                            foreach(Excel.ListObject table in sheet.ListObjects)
                                if(app.Intersect(range,table.Range)!=null)
                                {
                                    firstColumn=table.Range.Column;
                                    foreach(Excel.ListColumn column in table.ListColumns)
                                        headers.Add(column.Name);
                                    break;
                                }
                        }
                        if(!FormulasEqual((string)c["formula"],actualFormula,
                               headers,firstColumn,formulaRow)) {
                            RecordReadback(c,false,
                                "formula="+actualFormula+
                                ";value="+FormatActual(range.Value2));
                            return "Formula differs from the plan at "+(string)c["address"]+
                                " expected="+Describe((string)c["formula"])+
                                " actual="+Describe(actualFormula);
                        }
                    }
                }
                object actualValue=range.Value2;
                bool valueOk=ValuesEqual(actualValue,c["value"]);
                RecordReadback(c,valueOk,
                    (actualFormula==null?"":"formula="+
                        actualFormula+";")+
                    "value="+FormatActual(actualValue));
                return valueOk?null:
                    "Computed value/type differs from the plan at "+(string)c["address"]+
                    " expected="+Describe(c["value"])+
                    " actual="+Describe(actualValue);
            }
            if(kind=="format")
            {
                // One Font object, each property read once: the
                // final pass runs a format check per column, and
                // range.Font / repeated property reads are COM
                // round trips (failure messages re-read them too).
                string at=" at "+(string)c["address"];
                Excel.Font font=null;
                if(c["bold"]!=null || c["italic"]!=null ||
                   c["fontSize"]!=null) font=range.Font;
                if(c["bold"]!=null) { object v=font.Bold; if(!ValuesEqual(v,c["bold"])) return "Bold differs from the plan"+at+" expected="+Describe(c["bold"])+" actual="+Describe(v)+"."; }
                if(c["italic"]!=null) { object v=font.Italic; if(!ValuesEqual(v,c["italic"])) return "Italic differs from the plan"+at+" expected="+Describe(c["italic"])+" actual="+Describe(v)+"."; }
                if(c["wrapText"]!=null) { object v=range.WrapText; if(!ValuesEqual(v,c["wrapText"])) return "Text wrapping differs from the plan"+at+" expected="+Describe(c["wrapText"])+" actual="+Describe(v)+"."; }
                if(c["fontSize"]!=null) { object v=font.Size; if(!ValuesEqual(v,c["fontSize"])) return "Font size differs from the plan"+at+" expected="+Describe(c["fontSize"])+" actual="+Describe(v)+"."; }
                if(c["numberFormat"]!=null) { object v=range.NumberFormat; if(!ValuesEqual(v,c["numberFormat"])) return "Number format differs from the plan"+at+" expected="+Describe(c["numberFormat"])+" actual="+Describe(v)+"."; }
                if(c["horizontalAlignment"]!=null)
                {
                    string alignment=(string)c["horizontalAlignment"];
                    int expected=alignment=="center"?(int)Excel.XlHAlign.xlHAlignCenter:alignment=="right"?(int)Excel.XlHAlign.xlHAlignRight:alignment=="left"?(int)Excel.XlHAlign.xlHAlignLeft:(int)Excel.XlHAlign.xlHAlignGeneral;
                    object v=range.HorizontalAlignment;
                    if(!ValuesEqual(v,new JValue(expected))) return "Horizontal alignment differs from the plan"+at+" expected="+Describe(alignment)+" actual="+Describe(v)+".";
                }
                if(c["verticalAlignment"]!=null)
                {
                    string alignment=(string)c["verticalAlignment"];
                    int expected=alignment=="center"?(int)Excel.XlVAlign.xlVAlignCenter:alignment=="bottom"?(int)Excel.XlVAlign.xlVAlignBottom:(int)Excel.XlVAlign.xlVAlignTop;
                    object v=range.VerticalAlignment;
                    if(!ValuesEqual(v,new JValue(expected))) return "Vertical alignment differs from the plan"+at+" expected="+Describe(alignment)+" actual="+Describe(v)+".";
                }
                return null;
            }
            bool allowExpansion=c["allowExpansion"]!=null &&
                c["allowExpansion"].Type==JTokenType.Boolean &&
                (bool)c["allowExpansion"];
            if(kind=="heading")
            {
                var first=(Excel.Range)range.Cells[1,1];
                bool merged=Convert.ToBoolean(first.MergeCells);
                string mergeArea=merged
                    ? first.MergeArea.Address[false,false] : "<unmerged>";
                object headingText=first.Value2;
                if(!HeadingFrameMatches((string)c["address"],merged,
                       merged?mergeArea:null)) {
                    RecordReadback(c,false,
                        "mergeArea="+mergeArea+
                        ";text="+FormatActual(headingText));
                    return "Heading frame does not match the planned range"+
                        " expected="+Describe((string)c["address"])+
                        " actual="+Describe(mergeArea)+".";
                }
                if(!ValuesEqual(headingText,c["text"])) {
                    RecordReadback(c,false,
                        "text="+FormatActual(headingText));
                    return "Heading text differs from the plan at "+
                        (string)c["address"]+
                        " expected="+Describe(c["text"])+
                        " actual="+Describe(headingText)+".";
                }
                RecordReadback(c,true,
                    "text="+FormatActual(headingText));
                // One ListObjects walk for overlap + aboveTable +
                // actual ranges (was up to three enumerations,
                // each re-reading table.Range.Address per table).
                var tableRanges=new List<Excel.Range>();
                var tableAddresses=new List<string>();
                foreach(Excel.ListObject table in sheet.ListObjects)
                {
                    var tableRange=table.Range;
                    tableRanges.Add(tableRange);
                    tableAddresses.Add(
                        tableRange.Address[false,false]);
                }
                for(int t=0;t<tableRanges.Count;t++)
                    if(app.Intersect(range,tableRanges[t])!=null)
                        return "Heading overlaps a data table expected="+
                            Describe((string)c["address"])+
                            " actual="+Describe(tableAddresses[t])+".";
                if(c["aboveTable"]!=null)
                {
                    var target=sheet.Range[(string)c["aboveTable"]];
                    string foundRange=null;
                    foreach(string tableAddress in tableAddresses)
                        if(TableRangeMatches((string)c["aboveTable"],
                               tableAddress,allowExpansion))
                        { foundRange=tableAddress; break; }
                    if(foundRange==null)
                        return "The table below the heading is absent"+
                            " expected="+Describe((string)c["aboveTable"])+
                            " actual="+Describe(tableAddresses.Count==0
                                ? "<no table>"
                                : string.Join("+",tableAddresses.ToArray()))+".";
                    if(range.Row+range.Rows.Count>target.Row)
                        return "Heading is not above the requested table"+
                            " expected=above "+Describe((string)c["aboveTable"])+
                            " actual="+Describe((string)c["address"])+".";
                }
                return null;
            }
            if(kind=="table")
            {
                var actualRanges=new List<string>();
                foreach(Excel.ListObject table in sheet.ListObjects)
                {
                    string tableAddress=
                        table.Range.Address[false,false];
                    actualRanges.Add(tableAddress);
                    if(TableRangeMatches((string)c["address"],
                           tableAddress,allowExpansion))
                    {
                        if(c["rows"]!=null &&
                           (allowExpansion
                               ? table.ListRows.Count<(int)c["rows"]
                               : table.ListRows.Count!=(int)c["rows"]))
                            return "Table data row count differs from the plan"+
                                " expected="+(allowExpansion?">=":"")+
                                Describe(c["rows"])+
                                " actual="+Describe(table.ListRows.Count)+".";
                        var headers=c["headers"] as JArray;
                        if(headers!=null)
                        {
                            if(table.ListColumns.Count!=headers.Count)
                                return "Table column count differs from the plan"+
                                    " expected="+Describe(headers.Count)+
                                    " actual="+Describe(table.ListColumns.Count)+".";
                            for(int i=0;i<headers.Count;i++)
                                if(!string.Equals(table.ListColumns[i+1].Name,(string)headers[i],StringComparison.Ordinal))
                                    return "Table header differs from the plan at column "+(i+1)+
                                        " expected="+Describe(headers[i])+
                                        " actual="+Describe(table.ListColumns[i+1].Name)+".";
                        }
                        var keys=c["keys"] as JArray;
                        if(keys!=null && keys.Count>0)
                        {
                            int column=(int)c["keyColumn"];
                            if(column>table.ListColumns.Count || table.DataBodyRange==null) return "Table key column is absent.";
                            // A single bulk read; no per-row COM traversal.
                            object stored=table.ListColumns[column].DataBodyRange.Value2;
                            var values=stored as Array;
                            for(int i=0;i<keys.Count;i++)
                                if(!ValuesEqual(values==null?stored:values.GetValue(i+1,1),keys[i]))
                                    return "Table record ID/type differs from the plan at data row "+(i+1)+
                                        " expected="+Describe(keys[i])+
                                        " actual="+Describe(values==null?stored:values.GetValue(i+1,1))+".";
                        }
                        return null;
                    }
                }
                return "No native table matches the planned range"+
                    " expected="+Describe((string)c["address"])+
                    " actual="+Describe(actualRanges.Count==0
                        ? "<no table>"
                        : string.Join("+",actualRanges.ToArray()))+".";
            }
            // One bounded calculation instead of hundreds of cross-COM calls on the UI thread.
            // The expression is fixed; only Office's normalized A1 address is interpolated.
            string address = range.Address[true, true, Excel.XlReferenceStyle.xlA1];
            object errors = sheet.Evaluate("SUMPRODUCT(--ISERROR(" + address + "))");
            if (!(errors is double || errors is int)) return "Excel error scan could not be evaluated.";
            return Convert.ToDouble(errors, CultureInfo.InvariantCulture) == 0 ? null : "Excel errors exist in the checked range.";
        }
#endif
        // Remove only Office's terminal structural marker, preserving meaningful spaces and lines.
        public static string WordText(string text)
        {
            text = text ?? "";
            if (text.EndsWith("\r\a", StringComparison.Ordinal)) return text.Substring(0, text.Length - 2);
            if (text.EndsWith("\r", StringComparison.Ordinal)) return text.Substring(0, text.Length - 1);
            return text;
        }
        public static string NormalizeLineEndings(string text)
        {
            return text == null ? null : text.Replace("\r\n", "\n").Replace("\r", "\n");
        }
        public static bool TextMatches(string actual, string expected, bool exact)
        {
            if (actual == null || expected == null || actual.Length > 10000) return false;
            return exact ? string.Equals(NormalizeLineEndings(actual), NormalizeLineEndings(expected), StringComparison.Ordinal) : actual.Contains(expected);
        }
#if !OMNIX_PURE_TEST
        public static string WordCheck(Word.Application app,JObject c)
        {
            ExecutionPlan.ValidateCheck(c,HostType.Word);
            var doc=app.ActiveDocument; string kind=(string)c["kind"];
            if(kind=="table_count") return doc.Tables.Count==(int)c["count"]?null:"Word table count differs from the plan.";
            if(kind=="table_content")
            {
                var table=doc.Tables[Index(c,"table",1,doc.Tables.Count)];
                var cells=(JArray)c["cells"]; int rows=cells.Count, columns=((JArray)cells[0]).Count;
                if(!table.Uniform || table.Rows.Count!=rows || table.Columns.Count!=columns)
                    return "Word table dimensions or merged structure differ from the plan.";
                for(int row=1;row<=rows;row++) for(int column=1;column<=columns;column++)
                {
                    var range=table.Cell(row,column).Range;
                    if(range.End-range.Start>502) return "Word table cell exceeds the bounded content check.";
                    if(!TextMatches(WordText(range.Text),(string)cells[row-1][column-1],true))
                        return "Word table cell content differs at row "+row+", column "+column+".";
                }
                return null;
            }
            int index=Index(c,"paragraph",1,doc.Paragraphs.Count);
            var p=doc.Paragraphs[index];
            if(kind=="paragraph_style")
            {
                var style=p.Range.get_Style() as Word.Style;
                string expected=c["styleId"]!=null?doc.Styles[(object)(int)c["styleId"]].NameLocal:(string)c["style"];
                return style!=null && style.NameLocal==expected?null:"Paragraph style differs from the plan.";
            }
            if(kind=="paragraph_format")
            {
                var font=p.Range.Font; var format=p.Format;
                int alignment=(string)c["alignment"]=="center"?(int)Word.WdParagraphAlignment.wdAlignParagraphCenter:
                    (string)c["alignment"]=="right"?(int)Word.WdParagraphAlignment.wdAlignParagraphRight:(int)Word.WdParagraphAlignment.wdAlignParagraphLeft;
                return font.Size==(int)c["fontSize"] && font.Bold==((bool)c["bold"]?-1:0) && (int)format.Alignment==alignment &&
                    format.ReadingOrder==((bool)c["rtl"]?Word.WdReadingOrder.wdReadingOrderRtl:Word.WdReadingOrder.wdReadingOrderLtr)?null:
                    "Paragraph formatting differs from the plan.";
            }
            var r=p.Range.Duplicate;
            if(r.End-r.Start>10002) return "Paragraph exceeds the bounded text check; choose a smaller target.";
            bool exact=(bool?)c["exact"]??false;
            return TextMatches(exact?WordText(r.Text):r.Text,(string)c["text"],exact)?null:"Paragraph text differs from the plan.";
        }
        public static string PowerPointCheck(Ppt.Application app,JObject c)
        {
            ExecutionPlan.ValidateCheck(c,HostType.PowerPoint);
            var p=app.ActivePresentation; string kind=(string)c["kind"];
            if(kind=="slide_count") return p.Slides.Count==(int)c["count"]?null:"Slide count differs from the plan.";
            var slide=p.Slides[Index(c,"slide",1,p.Slides.Count)];
            Ppt.Shape shape;
            if(c["placeholder"]!=null)
            {
                // Resolve by placeholder type, exactly as insert_slide
                // wrote it; shape indices are the master's to order.
                Ppt.Shape titleShape, bodyShape;
                PowerPointMasterCom.FindTitleBody(slide,out titleShape,out bodyShape);
                shape=(string)c["placeholder"]=="title"?titleShape:bodyShape;
                if(shape==null) return "Slide has no "+(string)c["placeholder"]+" placeholder to check.";
            }
            else shape=slide.Shapes[Index(c,"shape",1,slide.Shapes.Count)];
            if(kind=="shape_bounds") return shape.Width>0 && shape.Height>0 && shape.Left>=0 && shape.Top>=0 && shape.Left+shape.Width<=p.PageSetup.SlideWidth+1 && shape.Top+shape.Height<=p.PageSetup.SlideHeight+1?null:"Shape extends outside the slide.";
            if(kind=="table_content")
            {
                if(shape.HasTable!=Microsoft.Office.Core.MsoTriState.msoTrue) return "Target shape is not a native PowerPoint table.";
                var table=shape.Table; var cells=(JArray)c["cells"];
                int rows=cells.Count, columns=((JArray)cells[0]).Count;
                if(table.Rows.Count!=rows || table.Columns.Count!=columns) return "PowerPoint table dimensions differ from the plan.";
                for(int row=1;row<=rows;row++) for(int column=1;column<=columns;column++)
                {
                    var textRange=table.Cell(row,column).Shape.TextFrame.TextRange;
                    if(textRange.Length>500 || !TextMatches(textRange.Text,(string)cells[row-1][column-1],true))
                        return "PowerPoint table cell content differs at row "+row+", column "+column+".";
                }
                return null;
            }
            if(shape.HasTextFrame!=Microsoft.Office.Core.MsoTriState.msoTrue) return "Target shape has no text frame.";
            if(kind=="text_alignment")
            {
                string alignment=(string)c["alignment"];
                var expected=alignment=="right"?Ppt.PpParagraphAlignment.ppAlignRight:alignment=="center"?Ppt.PpParagraphAlignment.ppAlignCenter:
                    alignment=="justify"?Ppt.PpParagraphAlignment.ppAlignJustify:Ppt.PpParagraphAlignment.ppAlignLeft;
                return shape.TextFrame.TextRange.ParagraphFormat.Alignment==expected?null:"Shape text alignment differs from the plan.";
            }
            var text=shape.TextFrame.TextRange;
            if(text.Length>10000) return "Shape exceeds the bounded text check.";
            return TextMatches(text.Text,(string)c["text"],(bool?)c["exact"]??false)?null:"Shape text differs from the plan.";
        }
#endif
    }
}
